using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.Game.UI;

namespace EquinoxCompanion;

public sealed partial class Plugin
{
    private VentureSupplies VS=>ventureBook.Supplies;
    private SupplySettings SupplyFor(string cid)
    {
        var settings=VS.Custom.GetValueOrDefault(cid)??VS.Defaults;
        return settings.Valid()?settings:new();
    }
    private static long SupplyNow=>DateTimeOffset.UtcNow.ToUnixTimeSeconds();
    private static unsafe (int Company,int Rank,int Balance,int Max) SupplyFunds()
    {
        var state=PlayerState.Instance();
        var inv=InventoryManager.Instance();
        if(state==null || !state->IsLoaded || inv==null || state->GrandCompany is <1 or >3)return (0,0,0,0);
        byte gc=state->GrandCompany;
        return (gc,state->GetGrandCompanyRank(),(int)inv->GetCompanySeals(gc),(int)inv->GetMaxCompanySeals(gc));
    }
    private unsafe void SupplyObserve(string cid)
    {
        var state=PlayerState.Instance();
        if(state==null || !state->IsLoaded)return;
        var old=VS.Owners.GetValueOrDefault(cid);
        var (gc,rank,balance,max)=SupplyFunds();
        var levels=new int[64];
        foreach(var job in DataManager.GetExcelSheet<Lumina.Excel.Sheets.ClassJob>())
            if(job.RowId>0 && job.RowId<levels.Length && job.ExpArrayIndex>=0)
                levels[job.RowId]=state->GetClassJobLevel((int)job.RowId,false);
        if(old!=null && old.Company==gc && old.Rank==rank && old.Seals==balance && old.Max==max && levels.SequenceEqual(old.Levels))return;
        if(old?.Seals!=balance && supplyEmpty.Remove(cid))supplyRetry.Remove(cid);
        VS.Owners[cid]=new(gc,rank,balance,max,levels);
        ventureDirty=true;
    }
    private string DeliveryWaitReason(string cid,int seals,SupplySettings cfg)
    {
        var preview=SupplyPreview(cid);
        int ready=preview.Count(p=>p.Automatic);
        if(ready>0)return $"{ready} candidates for Expert Delivery";
        int needed=Math.Max(0,cfg.KeepSeals+200-seals);
        var blocked=preview.FirstOrDefault(p=>p.Verified);
        string why=blocked!=null?SearchItemName(blocked.Id)+" · "+blocked.Block:"No eligible venture gear";
        if(VSnapshot(cid) is {} current)
        {
            var forecast=Forecast(cid,current with{Tokens=VentureTokens()});
            int missing=forecast.DispatchSealShortfall(cfg,seals);
            if(missing>0)return $"{why} · need {missing:N0} more seals for all ready orders"+
                (cfg.UseReserveForAssignments?"":" plus reserve");
        }
        return needed>0?$"{why} · need {needed:N0} more seals for 1 Venture":why;
    }

    private string SupplyWaitReason(SharedCharacter c,DateTimeOffset now)
    {
        const string waiting="Watching paired return timers";
        string cid=c.Id;
        var cfg=SupplyFor(cid);
        if(!cfg.Enabled || VSnapshot(cid) is not {} roster)return waiting;
        var forecast=Forecast(cid,roster);
        if(!forecast.Recovery(cfg,VS.Recovering.Contains(cid)) && forecast.DispatchGap(cfg)==0)return waiting;
        if(VS.Review.Contains(cid))return "Recovery on hold · check Preparation";
        if(!cfg.Buy)return "Venture purchases disabled";
        if(Player.CurrentWorld.RowId!=Player.HomeWorld.RowId)return "Recovery needs the home world";
        var funds=SupplyFunds();
        if(SupplyToday(cid)>=cfg.Daily)return "Daily Venture purchase limit reached";
        if(funds.Balance>=cfg.KeepSeals+200)return waiting;
        if(!cfg.Deliver)return "Expert Delivery disabled · need more Company Seals";
        if(funds.Rank<6)return "Check Grand Company rank for Expert Delivery";
        if(rewardRead?.Cid==cid)return "Checking recent venture gear in bags and Armoury Chest";
        if(supplyRetry.GetValueOrDefault(cid)>now && !supplyEmpty.Contains(cid))
            return "Supply checks resume after "+supplyRetry[cid].ToLocalTime().ToString("HH:mm");
        return DeliveryWaitReason(cid,funds.Balance,cfg);
    }

    private bool VentureVisitCleanup(string cid,SupplySettings cfg,SupplyForecast forecast,int free,DateTimeOffset now)
    {
        if(VentureRewardPolicy.Due(cfg,forecast,free))return true;
        // Allow the usual appearance and price checks for a dispatch gap
        // only if seals are short. A direct purchase needs no gear cleanup.
        if(forecast.DispatchGap(cfg)==0 || !cfg.Enabled || !cfg.Deliver || !cfg.Buy ||
            VS.Review.Contains(cid) || supplyRetry.GetValueOrDefault(cid)>now ||
            Player.CurrentWorld.RowId!=Player.HomeWorld.RowId)return false;
        var funds=SupplyFunds();
        return funds.Company>0 && funds.Rank>=6 && funds.Max>0 &&
            forecast.NeedsDeliveryForRestock(cfg,funds.Balance,SupplyToday(cid),VS.Recovering.Contains(cid));
    }

    // Snapshot only. Manual purchases count in bags but cannot be attributed
    // to automatic spending from an inventory change alone.
    private object MaterialBagDiagnostic()
    {
        try
        {
            var bags=MaterialBags();
            var rows=VentureMaterialPolicy.SealItems.Select(id=>new{
                item=id,name=SearchItemName(id),price=VentureMaterialPolicy.UnitSeals(id),
                nq=bags.Where(s=>s.Item==id && !s.Hq).Sum(s=>s.Quantity),
                hq=bags.Where(s=>s.Item==id && s.Hq).Sum(s=>s.Quantity)
            }).ToArray();
            return new{available=true,rows};
        }
        catch(InvalidOperationException e){return new{available=false,reason=e.Message};}
    }

    private object? SupplyDiagnostic()
    {
        if(!Player.IsLoaded || CurrentSharedCharacter() is not {} c || c.ContentId!=Player.ContentId.ToString())return null;
        string cid=c.Id;
        var cfg=SupplyFor(cid);
        var funds=SupplyFunds();
        var preview=SupplyPreview(cid,delivery:ventureRun);
        // One live inventory read. Index that exact preview, including duplicate
        // receipt identities, without sharing the indexes with any real hand-in.
        var reasons=new Dictionary<SupplyStamp,string>();
        foreach(var piece in preview)
            if(piece.Receipt is {} receipt)reasons.TryAdd(receipt,piece.Block);
        var names=new Dictionary<string,string>();
        foreach(var person in config.SharedRoster?.People??[])
            foreach(var member in person.Characters)names.TryAdd(member.Id,member.Name);
        long now=SupplyNow;
        return new{character=c.Name,custom=VS.Custom.ContainsKey(cid),permissions=cfg,
            seals=funds.Balance,rank=funds.Rank,tokens=VentureTokens(),today=SupplyToday(cid),materialSealsToday=MaterialSealsToday(cid),
            materialBags=MaterialBagDiagnostic(),materialSealsScope="Companion-confirmed exchanges only",
            quickHelperSample7Days=VS.QuickSample(cid,now),
            gearChecks=VS.GearReports.OrderByDescending(pair=>pair.Value.At).Take(12).Select(pair=>new{
                character=names.GetValueOrDefault(pair.Key),
                pair.Value.At,pair.Value.Outcome,pair.Value.Price,lines=pair.Value.Lines.Take(48).ToArray()}).ToArray(),
            review=VS.ReviewMessage(cid),reviewAction=VS.ReviewDetails.GetValueOrDefault(cid),
            starterMove=VS.PendingStarters.GetValueOrDefault(cid),receipt=receiptReasons.GetValueOrDefault(cid),
            retry=supplyRetry.GetValueOrDefault(cid),emptyCheck=supplyEmpty.Contains(cid),
            candidates=preview.Count(p=>p.Automatic),
            clearedAtBell=preview.Where(p=>p.Automatic).Select(p=>new{item=p.Id,p.Bag,p.Slot,via=ActiveGcPrice(cid,p,cfg)})
                .Where(p=>p.via!=null).ToArray(),
            blocks=preview.Where(p=>p.Block!="").GroupBy(p=>p.Block).ToDictionary(g=>g.Key,g=>g.Count()),
            pendingRewards=VS.Loot.GetValueOrDefault(cid)?.Count(s=>!s.Retired)??0,
            bagHistoryThrough=VS.RewardBagHistoryThrough.GetValueOrDefault(cid),
            armouryHistoryThrough=VS.RewardHistoryThrough.GetValueOrDefault(cid),
            rewards=(VS.Loot.GetValueOrDefault(cid)??[]).Where(s=>!s.Retired || s.At>=now-VentureReceiptPolicy.RecoverySeconds)
                .Select(s=>new{s.Item,s.At,s.Bag,s.Slot,s.Quick,s.Retainer,s.Retired,s.Moves,
                    reason=s.Retired?(string.IsNullOrEmpty(s.Ended)?"No longer tracked":s.Ended):reasons.GetValueOrDefault(s)??"Gear set or unavailable"}).ToArray(),
            otherReceiptChecks=receiptReasons.Take(30).Select(entry=>new{
                character=names.GetValueOrDefault(entry.Key),
                reason=entry.Value}).ToArray()};
    }

    private void SupplyLog(string cid,SupplyRecord record)
    {
        if(!VS.Ledger.TryGetValue(cid,out var rows))VS.Ledger[cid]=rows=[];
        // Hour buckets keep 30 days bounded even for fully staffed accounts.
        long hour=record.At/3600*3600;
        rows.RemoveAll(x=>x.At<hour-30*86400);
        var old=rows.LastOrDefault();
        if(old?.At==hour)
            rows[^1]=new(hour,old.Spent+record.Spent,old.Bought+record.Bought,old.Seals+record.Seals,
                old.Quick+record.Quick,old.FromQuick+record.FromQuick,old.Gear+record.Gear)
                {MaterialSeals=old.MaterialSeals+record.MaterialSeals};
        else rows.Add(record with{At=hour});
        ventureDirty=true;
    }
    private int SupplyToday(string cid)=>VS.Ledger.GetValueOrDefault(cid)?.Where(x=>x.At>=SupplyNow/86400*86400).Sum(x=>x.Bought)??0;
    private int SupplyMinutes(string key,VentureRetainer row,VentureInfo task)=>
        VS.Timings.GetValueOrDefault(key) is {} m && m.Task==task.Id && m.Level==row.Level?m.Minutes:task.Duration(row.Level);
    private SupplyForecast Forecast(string cid,VentureRoster data)
    {
        int active=0,unknown=0,due=0;
        var next=default(VentureReturnCost);
        long now=SupplyNow;
        double rate=0;
        foreach(var row in data.Rows)
        {
            var key=VK(cid,row);
            var order=VOrder(key);
            if(!order.Enabled || row.Job==0 || order.Mode==VentureMode.Collect)continue;
            // Use normal work for the thresholds. Switching helpers must not move their own goalposts.
            if(order.EffectiveMode(row.Level)==VentureMode.Level && AtOwnerCap(key,row))continue;
            var info=NextVenture(key,row,order);
            if(info==null)
            {
                if(order.Mode==VentureMode.Plan && VPlan(order.Plan) is {} p && p.Next(VenturePolicy.Index(p,order,VProgress(key)))==0)continue;
                if(order.Mode==VentureMode.Repeat && row.Task==0 && VProgress(key)==null && !VS.Overrides.ContainsKey(key))continue;
                unknown++;continue;
            }
            if(info.Block(row)!="")continue;
            int minutes=SupplyMinutes(key,row,info);
            if(minutes<=0){unknown++;continue;}
            due+=SupplyForecast.CostDue(row,info.Cost,now);
            next=next.Include(row,info.Cost,now);
            if(order.Mode==VentureMode.Plan && VPlan(order.Plan) is {} plan && plan.Steps.Length>0)
            {
                double normal=VentureSupplyPolicy.PlanRate(plan,VenturePolicy.Index(plan,order,VProgress(key)),1440,
                    task=>VInfo(task) is {} step && step.Block(row)=="" ? (step.Cost,SupplyMinutes(key,row,step)) : (0,0));
                rate+=normal>0?normal:VentureSupplyPolicy.Rate(info.Cost,minutes);
            }
            else rate+=VentureSupplyPolicy.Rate(info.Cost,minutes);
            active++;
        }
        return new(rate,data.Tokens,active,unknown){DispatchCost=due,NextReturn=next};
    }
    private bool AtOwnerCap(string key,VentureRetainer row)
    {
        var max=VentureSupplyPolicy.Cap(VS.Owners.GetValueOrDefault(key[..key.LastIndexOf('/')]),row.Job);
        return max>0 && row.Level>=max;
    }
    private void PrepareSupplyRound(VRun run,VentureRoster data)
    {
        if(run.Forecast!=null)return;
        string cid=run.Target.Id;
        var cfg=SupplyFor(cid);
        var f=Forecast(cid,data);
        run.Forecast=f;
        if(!cfg.Enabled || !f.Known)return;
        var was=VS.Recovering.Contains(cid);
        bool recover=f.Recovery(cfg,was);
        if(was!=recover)
        {
            if(recover)VS.Recovering.Add(cid);else VS.Recovering.Remove(cid);
            VentureNote(run.Target.Name,(recover?"Recovery active":"Resuming saved assignments")+" · "+f.Time);
        }
        if(!recover || !cfg.Buy || !cfg.Deliver || VS.Review.Contains(cid) || run.Request.Joint)return;
        var funds=SupplyFunds();
        if(funds.Rank<6 || SupplyToday(cid)>=cfg.Daily || f.Tokens<2 || !cfg.UseReserveForAssignments && f.Tokens<=f.For(cfg.Reserve))return;
        if(f.Buy(cfg,funds.Balance,SupplyToday(cid))>0)return;
        long now=SupplyNow;
        var sample=VS.QuickSample(cid,now);
        var candidates=new List<(VentureRetainer Row,int Cost)>();
        int existing=0,underway=0;
        foreach(var r in data.Rows)
        {
            var key=VK(cid,r);var order=VOrder(key);
            if(r.Task==VenturePolicy.Quick && r.Return>now && VS.Overrides.GetValueOrDefault(key)?.Timer==r.Return)
            {underway++;continue;}
            if(!order.Enabled || r.Job==0 || r.Level<10 || NextVenture(key,r,order) is not {} regular || regular.Block(r)!="")continue;
            if(regular.Id==VenturePolicy.Quick){existing++;continue;}
            if(VS.Locked.Contains(key) || order.Mode is not (VentureMode.Plan or VentureMode.Repeat) ||
                r.Task!=0 && (r.Return<=0 || r.Return>now) || VInfo(VenturePolicy.Quick)?.Block(r)!="")continue;
            candidates.Add((r,regular.Cost));
        }
        int count=VentureSupplyPolicy.HelperCount(cfg,f,candidates.Count,sample,existing,underway);
        int extra=Math.Max(0,f.Tokens-f.DispatchCost);
        foreach(var candidate in candidates.OrderByDescending(x=>VJobGroup(x.Row.Job)==4).ThenByDescending(x=>x.Row.Level))
        {
            if(run.Helpers.Count>=count)break;
            if(VentureSupplyPolicy.FundHelper(candidate.Cost,2,ref extra))run.Helpers.Add(candidate.Row.Id);
        }
        count=run.Helpers.Count;
        if(candidates.Count==0)return;
        if(!sample.Trial && !sample.CoversCost)
            VentureNote(run.Target.Name,$"No extra helpers · {sample.Rated} rated Quick results · {sample.Value:N0} seals offered vs {400L*sample.Rated:N0} cost · {sample.Unrated} unrated");
        else
            VentureNote(run.Target.Name,(sample.Trial?$"Quick trial · {sample.Rated}/8 rated":"Quick recovery")+
                $" · {existing} planned · {underway} helpers away · {count} extra selected · {sample.Unrated} unrated");
    }
    private VentureInfo? SupplyAssignment(VRun run,VentureRetainer row)
    {
        var regular=NextVenture(run.Id,row,run.Order);
        run.Original=null;
        if(!run.Helpers.Contains(row.Id) || regular==null || regular.Id==VenturePolicy.Quick ||
            VS.Locked.Contains(run.Id) || !SupplyFor(run.Target.Id).Enabled || regular.Block(row)!="")return regular;
        if(run.Forecast is {} f && VentureTokens()>=f.For(SupplyFor(run.Target.Id).Resume))return regular;
        var quick=VInfo(VenturePolicy.Quick);
        if(quick==null || quick.Cost!=2 || VentureTokens()<quick.Cost || quick.Block(row)!="")return regular;
        run.Original=regular;
        return quick;
    }
    private string SupplyBlock(VRun run,int tokens,int cost,VentureRetainer? candidate=null)
    {
        var cfg=SupplyFor(run.Target.Id);
        bool eligible=run.Request.Action==SupplyAction.Normal &&
            (run.Stage==VStage.List && candidate!=null ? VOrder(VK(run.Target.Id,candidate)).Enabled :
                run.Order.Enabled && (run.Original==null ||
                    run.Helpers.Contains(run.Row.Id) && cfg.Assist && cfg.Buy && cfg.Deliver &&
                    !VS.Locked.Contains(run.Id) && run.Task?.Id==VenturePolicy.Quick));
        var reason=VenturePlanReport.SpendingBlock(tokens,cost,run.Forecast,cfg,eligible);
        if(candidate!=null && reason.Length>0 && cfg.Enabled && cfg.Buy && tokens>=0 &&
            run.Forecast is {Known:true} forecast && !(forecast with{Tokens=tokens}).CanSpend(cfg,cost))
            run.FundingHolds.Add(candidate.Id);
        return reason;
    }
    private void SupplyDispatch(VRun run,VentureInfo task,long timer,long now)
    {
        if(run.AssigningFromReserve)
        {
            run.AssigningFromReserve=false;
            run.UsedReserve=true;
            VentureNote(run.Target.Name,run.Row.Name+(run.Original==null?" · sent":" · Quick helper sent")+" using the Venture reserve");
        }
        SupplyLog(run.Target.Id,new(now,Spent:task.Cost));
        int minutes=(int)Math.Round((timer-now)/60d);
        if(minutes is 40 or 50 or 60 or 1080 && run.Original==null)
            VS.Timings[run.Id]=new(task.Id,run.Row.Level,minutes);
        if(run.Original!=null)
            VS.Overrides[run.Id]=new(run.Original.Id,run.Order.Reset,timer);
        else VS.Overrides.Remove(run.Id);
        ventureDirty=true;
    }
}
