using Dalamud.Game.ClientState.Conditions;
using FFXIVClientStructs.FFXIV.Client.Game;
namespace EquinoxCompanion;

public sealed partial class Plugin
{
    private enum VentureGearPhase { Inspect, Read, Close, Plan, Provision, Bank, BankMenu, Amount, Confirm, Received, BankClose,
        Leave, Travel, Menu, Purchase, Receipt, Exit, Return, Fit, FitMenu, FitClose }
    private sealed record GearWork(VentureRetainer Row,VentureOrder Order,GearChange[] Changes,int Starter=0,uint Goal=0);
    private sealed class GearBatch
    {
        public bool Started,Checked,Travelling,Shard,Asked,Interrupted,OwnedOnly,FittingStock;
        public VentureGearPhase Phase;
        public VentureGearRules Rules=new();
        public VentureRetainer[] Rows=[];
        public Queue<VentureRetainer> Inspect=new();
        public Dictionary<string,GearWorn[]> Readings=[];
        public GearWorn[]? PreviousReading;
        public Dictionary<string,GearWork> Jobs=[];
        public Dictionary<uint,int> Expected=[];
        public Queue<GearOffer> Buy=new();
        public List<string> Lines=[];
        public Queue<(ulong Id,uint Amount)> Donors=new();
        public int Price,Cost,Index,Count,Reserved;
        public GearVendorMenu VendorMenu=new();
        public uint Wallet,Source;
        public ulong Npc;
        public string Outcome="",ReceiptStatus="",Deferred="";
        public DateTimeOffset Changed;
        public GearChange? Moving;
        public InventoryType Bag;
        public ushort Slot;
        public void To(VentureGearPhase phase,DateTimeOffset now){Phase=phase;Changed=now;Asked=false;}
    }
    private readonly Dictionary<string,DateTimeOffset> gearCooldown=[];
    private bool HasIdleGearTarget(SharedCharacter c) => VSnapshot(c.Id)?.Rows.Any(row=>
        row.Task==0 && row.Job>0 && GearGoal(VK(c.Id,row),row,VOrder(VK(c.Id,row)))!=null)==true;
    private string OwnerCapMessage(VRun run,VentureRetainer row)=>
        $"Level paused · {run.Target.Name}'s {VentureJob(row.Job)} cap is {VentureSupplyPolicy.Cap(VS.Owners.GetValueOrDefault(run.Target.Id),row.Job)}";
    private bool GearRetryDue(string cid,VentureRetainer row,VentureOrder order,DateTimeOffset now)
    {
        if(row.Task!=0 || !GearRules(cid).Auto || VS.Review.Contains(cid) || gearCooldown.GetValueOrDefault(cid)>now)return false;
        var goal=GearGoal(VK(cid,row),row,order);
        return goal!=null && (row.Gear<0 || goal.Gear>row.Gear || goal.Gathering>row.Gathering);
    }
    private bool BeginGearBatch(VRun run,VentureRoster data,DateTimeOffset now)
    {
        var b=run.Gear;
        if(b.Started)return false;
        b.Started=true;
        string cid=run.Target.Id;
        b.Rules=GearRules(cid);
        bool scan=run.Request.Action==SupplyAction.Scan;
        bool prepare=run.Request.Action==SupplyAction.Prepare;
        b.OwnedOnly=!scan && VS.CanFitOwned(cid);
        if(!scan && (!b.Rules.Auto || run.Request.AtBell || run.Request.Joint ||
            !b.OwnedOnly && (VS.Review.Contains(cid) || !prepare && run.Request.Watch && gearCooldown.GetValueOrDefault(cid)>now)))return false;
        if(!scan && !prepare && run.Request.Action!=SupplyAction.Normal)return false;
        b.Rows=data.Rows;
        foreach(var row in b.Rows)
        {
            string key=VK(cid,row);
            if(row.Job==0)continue;
            if(!scan && (!VentureGearPolicy.MayInspect(row,prepare,now.ToUnixTimeSeconds()) ||
                (!prepare || b.OwnedOnly) && GearGoal(key,row,VOrder(key))==null))continue;
            b.Inspect.Enqueue(row);
        }
        if(b.Inspect.Count==0 && !scan && !prepare)return false;
        run.Port??=new(this){Character=Player.ContentId,World=Player.CurrentWorld.RowId};
        b.To(VentureGearPhase.Inspect,now);
        run.Go(VStage.Gear,now,900);
        return true;
    }
    private void GearSummary(VRun run,string outcome)
    {
        var b=run.Gear;
        b.Outcome=outcome;
        VS.GearReports[run.Target.Id]=new(SupplyNow,b.Lines.ToArray(),b.Price,outcome);
        ventureDirty=true;
        VentureNote(run.Target.Name,outcome);
    }
    private void GearResume(VRun run,DateTimeOffset now,string outcome,bool discard=false)
    {
        var b=run.Gear;
        if(discard){b.Jobs.Clear();b.Buy.Clear();}
        b.Checked=true;
        // Manual preparation cannot fit an away retainer. Its next Auto collection
        // must still get a chance to inspect and equip before redispatching.
        if(run.Request.Action==SupplyAction.Normal)gearCooldown[run.Target.Id]=now.AddHours(1);
        else if(run.Request.Action==SupplyAction.Prepare)gearCooldown.Remove(run.Target.Id);
        GearSummary(run,b.Deferred==""?outcome:b.Deferred+" · "+outcome);
        run.Go(VStage.List,now);
    }
    private unsafe void TickVentureGear(VRun run,DateTimeOffset now)
    {
        var b=run.Gear;
        var cid=run.Target.Id;
        if(sellerRun.Running || organizeRunning || retainerGilRunning || chestRunning || retrievalRun.Running ||
            TraderRunning || Player.CurrentWorld.RowId!=Player.HomeWorld.RowId || b.Interrupted ||
            b.Rules!=GearRules(cid) || (VisibleFollowAddon("SelectYesno") && b.Phase!=VentureGearPhase.Receipt))
            throw new InvalidOperationException("Gear context changed. Check the last action before resuming.");
        if(now-b.Changed>TimeSpan.FromSeconds(b.Phase==VentureGearPhase.Travel?240:35))
        {
            // A stalled walk before the first purchase is safe to defer. Never
            // release an unresolved transaction or continue through an open shop.
            if(b.Phase==VentureGearPhase.Travel && run.Request.Action==SupplyAction.Normal &&
                run.Walking && !b.Shard && !b.Travelling && !independentUserPaused &&
                (independentSearch!=null || independentRetryAt!=default) &&
                b.Cost==0 && b.Moving==null && !VS.Review.Contains(cid) &&
                !VisibleFollowAddon("Shop") && !VisibleFollowAddon("Bank") && !VisibleFollowAddon("Talk") &&
                !VisibleFollowAddon("SelectString") && !VisibleFollowAddon("SelectIconString") &&
                !WorkflowTravelActive() && WorkflowWait(now)==null)
            {
                CheckGearOrders(run);
                CheckGearStock(b);
                StopIndependentWalk("Vendor route timed out · returning to the bell");
                run.Walking=false;
                b.Jobs.Clear();b.Buy.Clear();b.Checked=true;
                gearCooldown[cid]=now.AddHours(1);
                GearSummary(run,"Vendor route timed out before purchase · gear deferred for 1h · returning to the bell");
                b.To(VentureGearPhase.Return,now);
                return;
            }
            if(b.Phase==VentureGearPhase.Menu)
                throw new InvalidOperationException(b.VendorMenu.Status+" · check the vendor menu.");
            if(b.Phase==VentureGearPhase.Receipt)
                throw new InvalidOperationException("Purchase unverified · "+b.ReceiptStatus+
                    (run.Selection is {Wait.Length:>0} pending?" · "+pending.Wait:"")+" · no repeat purchase. Check items and gil in Preparation.");
            if(b.Phase==VentureGearPhase.Read && b.Inspect.TryPeek(out var waiting))
                throw new InvalidOperationException(waiting.Name+" · "+(VisibleFollowAddon("Talk")
                    ? "Retainer dialogue is still open. Check the message at the bell."
                    : "Could not verify the retainer menu for gear inspection."));
            throw new InvalidOperationException("Gear step unverified · "+b.Phase+" · check the game window.");
        }
        ventureStatus=run.Target.Name+" · gear · "+b.Phase;
        if(b.Phase>=VentureGearPhase.Leave && b.Phase<=VentureGearPhase.Return){TickGearShop(run,now);return;}
        if(!Conditions[ConditionFlag.OccupiedSummoningBell] || Client.TerritoryType!=run.Territory ||
            run.Port==null || run.Port.Character!=Player.ContentId || run.Port.World!=Player.CurrentWorld.RowId)
            throw new InvalidOperationException("Gear bell context changed.");
        if(!run.Port.Prepare())return;
        if(b.Phase is >=VentureGearPhase.Bank and <=VentureGearPhase.BankClose){TickGearFunds(run,now);return;}
        if(b.Phase is VentureGearPhase.Plan or VentureGearPhase.Provision)
        {
            if(!VisibleFollowAddon("RetainerList") || CaptureVentures(run.Target,now) is not {} live)return;
            if(b.Phase==VentureGearPhase.Plan)PlanGearBatch(run,live,now);
            else ProvisionGear(run,live,now);
            return;
        }
        bool fit=b.Phase>=VentureGearPhase.Fit;
        if(b.Inspect.Count==0)
        {
            if(fit && b.FittingStock)
            {
                b.FittingStock=false;
                if(b.Buy.Count==0){StartFitting(run,now);return;}
                b.To(VentureGearPhase.Provision,now);
                return;
            }
            if(fit){GearResume(run,now,$"Gear visit complete · {b.Cost:N0} gil spent");return;}
            b.To(VentureGearPhase.Plan,now);return;
        }
        var row=b.Inspect.Peek();
        var id=ulong.Parse(row.Id);
        ventureStatus=run.Target.Name+" · "+row.Name+(fit?" · equipping":" · checking gear")+" · "+b.Inspect.Count+" left";
        if(WaitForRetainerDialogue(id))return;
        if(b.Phase is VentureGearPhase.Inspect or VentureGearPhase.Fit)
        {
            if(!run.Port.Select(id)){VentureRetainerTalk(run,id,now);return;}
            b.PreviousReading=null;
            b.To(fit?VentureGearPhase.FitMenu:VentureGearPhase.Read,now);return;
        }
        if(b.Phase is VentureGearPhase.Close or VentureGearPhase.FitClose)
        {
            if(!VisibleFollowAddon("RetainerList") && !run.Port.Close(id))return;
            b.Inspect.Dequeue();
            b.To(fit?VentureGearPhase.Fit:VentureGearPhase.Inspect,now);return;
        }
        if(!RetrieverActive(id) || !VisibleFollowAddon("SelectString")){VentureRetainerTalk(run,id,now);return;}
        var liveRow=CaptureVentures(run.Target,now)?.Rows.FirstOrDefault(x=>x.Id==row.Id);
        if(fit && liveRow is {Task:>0} && b.Moving==null)
        {
            if(b.FittingStock)throw new InvalidOperationException(row.Name+" is away. Recheck the gear list before shopping.");
            b.Jobs.Remove(row.Id);
            b.Index=0;
            VentureNote(run.Target.Name,row.Name+" · gear deferred until the venture reward is collected");
            b.To(VentureGearPhase.FitClose,now);
            return;
        }
        if(liveRow==null || liveRow.Job!=row.Job || liveRow.Task!=row.Task || liveRow.Level!=row.Level)
            throw new InvalidOperationException("Retainer changed during gear inspection.");
        if(fit)
        {
            if(!FitGear(run,liveRow,now))return;
            run.Deadline=now.AddSeconds(600);
            b.To(VentureGearPhase.FitClose,now);return;
        }
        var reading=SupplyGearSets() is {} sets?GearReading(row.Job,sets):null;
        if(reading!=null && b.PreviousReading!=null && reading.SequenceEqual(b.PreviousReading))
            b.Readings[row.Id]=reading;
        else if(now-b.Changed<TimeSpan.FromSeconds(5))
        {
            b.PreviousReading=reading;
            ventureStatus=run.Target.Name+" · "+row.Name+" · verifying equipped gear";
            return;
        }
        b.To(VentureGearPhase.Close,now);
    }

    private unsafe void PlanGearBatch(VRun run,VentureRoster live,DateTimeOffset now)
    {
        var b=run.Gear;
        var cid=run.Target.Id;
        bool scan=run.Request.Action==SupplyAction.Scan;
        bool prepare=run.Request.Action==SupplyAction.Prepare;
        var inv=InventoryManager.Instance();
        var sets=SupplyGearSets();
        var stock=GearStock();
        if(inv==null || sets==null || stock==null)return;
        var owned=stock.ToDictionary(x=>x.Key,x=>x.Value.Count);
        var fares=GearFares();
        if(b.OwnedOnly)
        {
            if(!VS.CanFitOwned(cid))throw new InvalidOperationException("Gear review changed during inspection.");
            b.Lines.Add("Owned gear only · purchases and withdrawals on hold");
        }
        var blocked=new Dictionary<uint,bool>();
        bool Safe(uint item)
        {
            if(!blocked.TryGetValue(item,out bool protect))blocked[item]=protect=sets.Contains(item)||SupplyReserved(item);
            return !protect;
        }
        foreach(var row in live.Rows)
        {
            var key=VK(cid,row);
            var order=VOrder(key);
            var name=row.Name+" · ";
            if(row.Task!=0 && !VentureGearPolicy.MayInspect(row,prepare || scan,now.ToUnixTimeSeconds()))
            {
                var reason=row.Return<=0?"return time unknown":row.Return<=now.ToUnixTimeSeconds()?
                    "reward awaiting collection":"away on a venture";
                b.Lines.Add(name+reason+" · check upgrades after collection");
                continue;
            }
            if(b.OwnedOnly && row.Job==0)continue;
            int starter=VS.Prepare.GetValueOrDefault(key);
            if(row.Job==0 || !b.OwnedOnly && (prepare || scan) && starter==row.Job && b.Readings.GetValueOrDefault(row.Id)?.FirstOrDefault()?.Item==0)
            {
                if((scan || prepare) && starter>0 && (row.Job==0 || starter==row.Job) && row.Task==0 &&
                    VentureSupplyPolicy.Cap(VS.Owners.GetValueOrDefault(cid),starter)>0)
                {
                    var first=VentureSupplyPolicy.Starter(starter);
                    var offer=VendorPieces(starter).FirstOrDefault(x=>x.Item==first.Item && x.Price==first.Price && x.Level<=1 && Safe(x.Item));
                    if(offer==null){b.Lines.Add(name+"verify starter gear manually");continue;}
                    bool buy=owned.GetValueOrDefault(offer.Item)==0;
                    if(!buy)owned[offer.Item]--;
                    b.Jobs[row.Id]=new(row,order,[new(new(0,0,0,0,0),offer,buy)],starter);
                    b.Lines.Add(name+SearchItemName(offer.Item)+(buy?$" · {offer.Price:N0} gil":" · owned"));
                }
                else if(scan || prepare)b.Lines.Add(name+(starter>0?"starter class unavailable":"no class selected"));
                continue;
            }
            if(!b.Readings.TryGetValue(row.Id,out var worn))
            {
                if(!scan && !prepare && order.Enabled && row.Task==0 && order.Mode==VentureMode.Level && AtOwnerCap(key,row))
                    b.Lines.Add(name+OwnerCapMessage(run,row)+" · no gear check needed for leveling");
                else if(scan || prepare || b.Rows.Any(r=>r.Id==row.Id && r.Job>0) && order.Enabled && row.Task==0)
                    b.Lines.Add(name+"equipment unverified · check manually");
                continue;
            }
            int points=worn.Sum(x=>x.Ilvl),gather=worn.Sum(x=>x.Gathering),perception=worn.Sum(x=>x.Perception);
            if(scan || prepare)name+=row.Job is 16 or 17 or 18?$"Gathering {gather} · Perception {perception} · ":$"iLvl {points/12} · ";
            if(GearGoal(key,row,order) is not {} goal)
            {
                if(scan || prepare)b.Lines.Add(name+(!order.Enabled?"disabled":"no gear target"));
                continue;
            }
            int target=goal.Gear*12;
            int bonus=0;
            if(b.Rules.Yield && goal.Item>0 && goal.Yields.Length>0 && goal.Yield(row)<goal.Yields.Max())
            {
                if(goal.Category==34)target=Math.Max(target,goal.Thresholds.Where(t=>t>points/12).DefaultIfEmpty(0).Min()*12);
                else bonus=goal.Thresholds.Where(t=>t>perception).DefaultIfEmpty(0).Min();
            }
            var need=new GearNeed(target-points,goal.Gathering-gather,bonus-perception,worn[0].Item==0);
            if(need.Met){if(scan || prepare)b.Lines.Add(name+"ready");continue;}
            var offers=VendorPieces(row.Job).Where(x=>x.Level<=row.Level && (owned.GetValueOrDefault(x.Item)>0 ||
                fares.ContainsKey(GearCity(x.Npc).City) || Client.TerritoryType==GearCity(x.Npc).Zone) && Safe(x.Item)).ToArray();
            var changes=VentureGearPolicy.Plan(need,worn,offers,row.Level,owned,b.OwnedOnly);
            if(changes.Length==0 && b.Rules.Yield)
                changes=VentureGearPolicy.Plan(new(goal.Gear*12-points,goal.Gathering-gather,0,need.MainHand),worn,offers,row.Level,owned,b.OwnedOnly);
            if(changes.Length==0 && !scan && !b.OwnedOnly)
                changes=VentureGearPolicy.Plan(need,worn,offers,row.Level,owned,ownedOnly:true);
            if(changes.Length==0)
            {
                var gap=goal.Category==34?$"iLvl {target/12}":$"Gathering {goal.Gathering} · Perception {bonus}";
                b.Lines.Add(name+goal.Name+" · "+gap+(b.OwnedOnly?" · no matching owned upgrade":" · manual upgrade needed (Market Board or other source)"));
                continue;
            }
            b.Jobs[row.Id]=new(row,order,changes,Goal:goal.Id);
            b.Lines.Add(name+string.Join(", ",changes.Select(x=>SearchItemName(x.Offer.Item)+(x.Buy?$" ({x.Offer.Price:N0} gil)":" (owned)"))));
        }
        var shopping=b.Jobs.Values.SelectMany(x=>x.Changes).Where(x=>x.Buy).Select(x=>x.Offer)
            .OrderByDescending(x=>GearCity(x.Npc).Zone==Client.TerritoryType).ThenBy(x=>GearCity(x.Npc).City)
            .ThenBy(x=>x.Npc).ThenBy(x=>x.Shop).ThenBy(x=>x.Item).ToArray();
        b.Buy=new(shopping);
        b.Expected=b.Jobs.Values.SelectMany(x=>x.Changes).Select(x=>x.Offer.Item).Distinct()
            .ToDictionary(x=>x,x=>stock.GetValueOrDefault(x)?.Count??0);
        b.Price=shopping.Sum(x=>x.Price);
        foreach(var group in shopping.GroupBy(x=>(x.Item,x.Price)))
            b.Lines.Add($"Buy {group.Count()} × {SearchItemName(group.Key.Item)} · {group.Count()*group.Key.Price:N0} gil");
        b.Lines.Add($"Free bag slots · {live.Free}"+(shopping.Length>0?$" · {shopping.Length+2} needed for shopping":""));
        if(scan){GearResume(run,now,$"Scanned {live.Rows.Length} retainers · {shopping.Length} missing pieces · {b.Price:N0} gil · preview only",true);return;}
        if(shopping.Length==0){StartFitting(run,now);return;}
        if(b.OwnedOnly)throw new InvalidOperationException("Owned gear only. No purchases or withdrawals allowed.");
        // Build this quote once. Timer refreshes must never append duplicate lines or
        // reserve another copy of the same piece while the fleet index is rebuilding.
        b.To(VentureGearPhase.Provision,now);
    }
    private unsafe void ProvisionGear(VRun run,VentureRoster live,DateTimeOffset now)
    {
        var b=run.Gear;
        var cid=run.Target.Id;
        var inv=InventoryManager.Instance();
        if(inv==null)return;
        var ready=VentureGearPolicy.Ready(live.Free,b.Buy.Count,FleetPriorityState(now,false),now-b.Changed);
        if(ready==GearReadiness.Wait)
        {
            ventureStatus=$"{run.Target.Name} · checking submarine timers · {b.Buy.Count} pieces reserved for shopping";
            return;
        }
        if(ready is GearReadiness.Submarines or GearReadiness.TimersUnavailable)
        {
            var reason=ready==GearReadiness.Submarines?"Submarines first":"Submarine timers unavailable";
            run.RecheckGear=ready==GearReadiness.Submarines &&
                VentureBellPolicy.SafeToRequote(MayPauseForFleet(run),VS.Review.Contains(cid),b.Cost,b.Moving!=null,b.Interrupted);
            if(run.RecheckGear)
                GearSummary(run,"Gear paused before shopping · rechecking at the bell after submarines");
            else
            {
                run.LastSkip=run.Target.Name+" · gear deferred · "+reason;
                run.Skipped++;
                GearSummary(run,$"Gear deferred · {reason} · {live.Free} free slots · class choices kept");
            }
            ReleaseVentureWork(run);
            CloseSellerAddon("RetainerList");
            run.Go(VStage.Leave,now,40);
            return;
        }
        CheckGearOrders(run);
        if(VS.Review.Contains(cid) || b.Jobs.Values.Any(j=>!live.Rows.Any(r=>r.Id==j.Row.Id &&
            r.Job==j.Row.Job && r.Level==j.Row.Level && r.Task==j.Row.Task && r.Return==j.Row.Return)))
            throw new InvalidOperationException("Gear or retainer changed. Recheck the list before shopping.");
        CheckGearStock(b);
        void UseStock(string reason)
        {
            b.Deferred=reason;
            // Preserve the quantities already reserved by Plan. Do not take another retainer's piece.
            foreach(var (id,job) in b.Jobs.ToArray())
            {
                var available=job.Changes.Where(change=>!change.Buy).ToArray();
                if(available.Length==0)b.Jobs.Remove(id);
                else b.Jobs[id]=job with{Changes=available};
            }
            b.Buy.Clear();
            if(b.Jobs.Count==0){GearResume(run,now,"No purchases",true);return;}
            b.Lines.Add(reason+" · using owned gear only");
            VentureNote(run.Target.Name,b.Lines[^1]);
            StartFitting(run,now);
        }
        if(ready==GearReadiness.NoSpace)
        {UseStock($"Shopping deferred · {live.Free} free bag slots · need {b.Buy.Count+2}");return;}
        var owned=b.Jobs.Values.Where(j=>VentureGearPolicy.FitBeforeShopping(j.Row.Task,j.Starter,j.Changes))
            .Select(j=>j.Row).ToArray();
        if(owned.Length>0)
        {
            b.FittingStock=true;
            b.Inspect=new(owned);
            GearSummary(run,$"Fitting owned gear first · {b.Buy.Count} missing pieces · {b.Price:N0} gil quoted");
            b.To(VentureGearPhase.Fit,now);
            return;
        }
        var fares=GearFares();
        long fare=0;
        foreach(var city in b.Buy.Select(x=>GearCity(x.Npc)).Distinct().Where(x=>x.Zone!=Client.TerritoryType))
        {
            if(!fares.TryGetValue(city.City,out uint fee)){UseStock("Gear vendor city unavailable");return;}
            fare+=fee;
        }
        b.Wallet=inv->GetGil();
        b.Reserved=Math.Min(b.Rules.Keep,(int)b.Wallet);
        long needGil=VentureGearPolicy.Shortfall(b.Rules with{Keep=b.Reserved},b.Price,fare,b.Wallet,GearSpent(cid));
        if(needGil<0){UseStock("Gear batch exceeds the gil limit");return;}
        GearSummary(run,$"{b.Buy.Count} pieces · {b.Price:N0} gil + estimated travel {fare:N0} · shortfall {needGil:N0}");
        if(needGil>0)
        {
            var donors=VentureGearPolicy.Funding(GearBalances(),needGil);
            if(!b.Rules.Withdraw || donors.Length==0)
            {UseStock($"Need {needGil:N0} more gil · no withdrawal or purchases");return;}
            b.Donors=new(donors);b.To(VentureGearPhase.Bank,now);return;
        }
        b.To(VentureGearPhase.Leave,now);
    }
    private void StartFitting(VRun run,DateTimeOffset now)
    {
        var b=run.Gear;
        b.Checked=true;
        // Completed assignments can only be fitted after their reward has been collected.
        b.Inspect=new(b.Jobs.Values.Where(x=>x.Starter==0 && x.Row.Task==0).Select(x=>x.Row));
        if(b.Inspect.Count==0){GearResume(run,now,$"Gear review complete · {b.Cost:N0} gil spent");return;}
        run.Port??=new(this){Character=Player.ContentId,World=Player.CurrentWorld.RowId};
        b.To(VentureGearPhase.Fit,now);run.Go(VStage.Gear,now,600);
    }
}
