using FFXIVClientStructs.FFXIV.Client.Game;
using Lumina.Excel.Sheets;
using P=EquinoxCompanion.SubmarineProgression;
using X=EquinoxCompanion.SubmarineExchange;
using L=EquinoxCompanion.SubmarineLevelKits;

namespace EquinoxCompanion;

public sealed partial class Plugin
{
    private readonly Dictionary<(string Fc,string Name),(long Return,long Until,string Partner,long Anchor,string Level,int Mask)> weeklyReturns=[];
    private readonly Dictionary<string,string> weeklyPartNotes=[];
    private sealed record ShiftSub(string Name,P.Boat Boat,ushort[] Parts,long Return);
    private sealed record ExchangePreview(string Schedule,Dictionary<int,string> Hints);
    private readonly UiProjectionCache<ExchangePreview> exchangePreview=new(0);

    private ExchangePreview? WeeklyPreview(FleetView view,RosterSub[] crew,long now)
    {
        if(crew.FirstOrDefault()?.Rotation is not {Active:true,Work:not null} plan ||
            crew.Length!=4 || crew.Any(s=>!X.Valid(s.Parts)))return null;
        var fc=crew[0].Row.Fc;
        var fleet=crew.Select(s=>s.Boat).ToArray();
        var current=P.PartShift(fleet,plan.Settings,CurrentSubCap(),now);
        var next=P.PartShift(fleet,plan.Settings,CurrentSubCap(),now+P.Week);
        if(current==null || next==null)return null;
        string heading=$"Gil target · {current.Label} this week · {next.Label} next week";
        if(current.Single){
            var pair=current.Pairs[0];
            heading+=$"\nSharing pair · #{pair.Receiver+1} and #{pair.Donor+1}. Only swap if needed.";
        }
        if(L.Automatic(LevelPreference(fc)))return new($"Automatic · {heading}\n{SpareSourceText()}",[]);
        return exchangePreview.Get(RosterSubs(view),fc+"/"+current.Mask+"/"+config.RestockSubmarinesFromChest,Environment.TickCount64,()=>{
            var schedule=heading;
            var hints=new Dictionary<int,string>();
            var spare=new HashSet<string>();
            foreach(var shift in new[]{current,next}){
                foreach(var (receiver,donor) in shift.Pairs){
                    var a=crew[receiver];var b=crew[donor];
                    if(!b.Boat.Fit)continue;
                    var swap=WeeklyOptions(new(a.Row.Name,a.Boat,a.Parts,a.Row.Return),new(b.Row.Name,b.Boat,b.Parts,b.Row.Return),LevelPreference(fc)).FirstOrDefault();
                    if(swap==null)continue;
                    string when=shift==current?"On return":"Next week";
                    hints[receiver]=$"{when} · {P.Code(swap.Receiver)} via {b.Row.Name}";
                    foreach(int index in X.Indices(swap.Mask))spare.Add(SearchItemName(WeeklyItem(a.Parts[index])));
                }
            }
            if(spare.Count!=0)schedule+="\n"+SpareSourceText()+" One per component type, e.g. "+string.Join(", ",spare)+
                ". The first sub waits for its partner. Without a spare, eligible subs keep farming.";
            else if(new[]{current,next}.All(s=>s.Pairs.All(p=>crew[p.Receiver].Boat.Fit)))schedule+=" · No part changes needed";
            else schedule+=" · No suitable exchange for the missing build";
            return new(schedule,hints);
        });
    }

    private static uint WeeklyItem(ushort id)=>(uint)(submarineArt.Value.Parts.FirstOrDefault(p=>p.Id==id)?.Item??0);
    private int WeeklyHeld(ushort id)
    {
        uint item=WeeklyItem(id);
        return item>0?RetrievalHeld(item):0;
    }

    private bool CanFitWeekly(int rank,ushort[] parts)
    {
        if(!X.Valid(parts) || !DataManager.GetExcelSheet<SubmarineRank>().TryGetRow((uint)rank,out var level))return false;
        var sheet=DataManager.GetExcelSheet<SubmarinePart>();
        int cost=0;
        foreach(var id in parts){
            if(!sheet.TryGetRow(id,out var part) || part.Rank>rank)return false;
            cost+=part.Components;
        }
        return cost<=level.Capacity;
    }

    private string LevelSetting(string fc)=>config.VoyageOrders.GetValueOrDefault(L.Key(fc),"Off");
    private ushort[]? LevelPreference(string fc)=>Handoff(fc) is {Weekly:true,ShareParts:true}?L.Decode(LevelSetting(fc)):null;
    private bool LevelReach(int rank,ushort[] parts)
    {
        if(!CanFitWeekly(rank,parts))return false;
        var stats=FleetStats((uint)rank,parts);
        if(stats.Speed<=0 || stats.Range<=0)return false;
        var rows=DataManager.GetExcelSheet<SubmarineExploration>();
        foreach(var port in rows.Where(r=>r.StartingPoint))
            foreach(var stop in rows.Where(s=>!s.StartingPoint && s.Map.RowId==port.Map.RowId && s.RankReq<=rank &&
                s.RowId is >0 and <=255 && s.ExpReward>0))
                if(FleetLeg(port,stop,stats.Speed).Distance<=stats.Range && AvailableRoute([stop.RowId],rank))return true;
        return false;
    }

    private X.Option[] WeeklyOptions(ShiftSub receiver,ShiftSub donor,ushort[]? preference,bool live=false)
    {
        if(receiver.Boat.Fit && preference==null || !donor.Boat.Fit || receiver.Boat.Rank<P.Start || donor.Boat.Rank>=CurrentSubCap())return [];
        X.Grade Check(int slot,ushort[] parts){
            int rank=slot==receiver.Boat.Slot?receiver.Boat.Rank:donor.Boat.Rank;
            if(!CanFitWeekly(rank,parts))return default;
            var stats=FleetStats((uint)rank,parts);
            bool training=preference!=null && slot==donor.Boat.Slot && (L.Normal(parts) ||
                parts.SequenceEqual(receiver.Parts) && L.KeepLevelSet(preference,parts,donor.Parts));
            bool legal=training?(live?LevelReach(rank,parts):stats.Range>0 && stats.Speed>0):stats.Range>=OjMinimumRange();
            return new(legal,OjBuildStatus(rank,parts).Ready,stats.Speed);
        }
        return preference==null?X.Options(receiver.Boat.Slot,donor.Boat.Slot,receiver.Parts,donor.Parts,Check):
            L.Exchange(receiver.Boat.Slot,donor.Boat.Slot,receiver.Parts,donor.Parts,Check,preference);
    }

    private unsafe ShiftSub[] WorkshopShift(string fc)
    {
        var fleet=HousingManager.Instance()->WorkshopTerritory;
        var crew=new List<ShiftSub>();
        for(int i=0;i<4 && i<fleet->Submersible.Data.Length;i++){
            ref var sub=ref fleet->Submersible.Data[i];
            if(sub.RegisterTime==0 || string.IsNullOrWhiteSpace(sub.NameString))continue;
            ushort[] parts=[sub.HullId,sub.SternId,sub.BowId,sub.BridgeId];
            var fit=OjBuildStatus(sub.RankId,parts).Ready && AvailableRoute(PopularVoyagePlans["Fight Club · OJ"],sub.RankId);
            crew.Add(new(sub.NameString,new(i,(uint)sub.RegisterTime,sub.RankId,Order(fc,sub.NameString),fit),parts,sub.ReturnTime));
        }
        return crew.ToArray();
    }

    private bool PrepareWeeklyParts(FleetRun run,DateTimeOffset now,IReadOnlyList<string> choices,Action<FleetStep,string> step)
    {
        run.WeeklyReports.Clear();
        if(config.PendingVoyageExchanges.ContainsKey(run.Fc)){
            step(FleetStep.RotateParts,"Verifying the interrupted part exchange");
            return true;
        }
        if(SettleSpareLoans(run,now,step))return true;
        // A shared R77 kit is assigned until the live panel confirms its first fit.
        // Leave permanent targets and all saved voyage orders intact.
        if(OwnFleetWorkshop() && IsVoyagePanel(Targets.Target) && CurrentSharedCharacter()?.FcId==run.Fc){
            bool changed=false;
            foreach(var sub in WorkshopShift(run.Fc)){
                if(WorkshopTarget(run.Fc,sub.Boat) is not {Once:true} target || sub.Boat.Rank<target.Rank ||
                    !sub.Parts.SequenceEqual(target.Parts))continue;
                config.VoyageOrders[X.TargetKey(run.Fc,sub.Boat)]="Off";
                changed=true;
            }
            if(changed)VoyageEdited();
        }
        // Freeze the original gil pair before a refit changes who qualifies.
        if(run.Only==null && !run.FromOpenRoute && LevelPreference(run.Fc) is {} level &&
            Handoff(run.Fc) is {FirstPair:0} choice && OwnFleetWorkshop() && IsVoyagePanel(Targets.Target) &&
            CurrentSharedCharacter()?.FcId==run.Fc){
            var initial=WorkshopShift(run.Fc);
            var pin=L.Anchor(choice,initial.Select(s=>s.Boat).ToArray(),CurrentSubCap(),level,
                i=>initial[i].Parts,now.ToUnixTimeSeconds());
            if(pin!=choice)SetHandoff(run.Fc,pin);
        }
        bool savedFirst=Handoff(run.Fc)==null && run.Only==null && !run.FromOpenRoute;
        if(savedFirst && PrepareCustomParts(run,now,choices,step))return true;
        if(run.WeeklyReports.Count>0)return false;
        if(PrepareUpgrades(run,now,choices,step))return true;
        if(run.WeeklyReports.Count>0)return false;
        if(!savedFirst && PrepareCustomParts(run,now,choices,step))return true;
        if(run.WeeklyReports.Count>0)return false;
        if(run.Only!=null || run.FromOpenRoute || Handoff(run.Fc) is not {Weekly:true,ShareParts:true} settings ||
            !OwnFleetWorkshop() || !IsVoyagePanel(Targets.Target) || CurrentSharedCharacter()?.FcId!=run.Fc)return false;
        var crew=WorkshopShift(run.Fc);
        var preference=LevelPreference(run.Fc);
        bool auto=L.Automatic(preference);
        if(!auto && (crew.Length!=4 || crew.Any(s=>!P.Enabled(s.Boat))))return false;
        if(crew.Any(s=>!X.Valid(s.Parts) || P.Enabled(s.Boat) && !choices.Any(c=>SubmarineVoyagePolicy.IsVesselEntry(c,s.Name))))return false;
        var anchored=L.Anchor(settings,crew.Select(s=>s.Boat).ToArray(),CurrentSubCap(),preference,
            i=>crew[i].Parts,now.ToUnixTimeSeconds());
        if(anchored!=settings)SetHandoff(run.Fc,anchored);
        var boats=crew.Select(s=>s.Boat).ToArray();
        var shift=auto && config.AutoFitSubmarineUpgrades?P.JobShift(boats,anchored,CurrentSubCap(),now.ToUnixTimeSeconds()):
            P.PartShift(boats,anchored,CurrentSubCap(),now.ToUnixTimeSeconds());
        if(shift==null)return false;
        if(!FleetBagsLoaded() || StorageOperationsPending())return true;
        long utc=now.ToUnixTimeSeconds();
        if(crew.All(s=>s.Boat.Fit))weeklyPartNotes.Remove(run.Fc);
        if(L.Automatic(preference))return PrepareJobParts(run,now,anchored,shift,crew,step);
        foreach(var (receiver,donor) in shift.Pairs){
            var a=crew[receiver];var b=crew[donor];
            if(preference is {Length:0} && (WorkshopTarget(run.Fc,a.Boat) is {Once:true} ||
                WorkshopTarget(run.Fc,b.Boat) is {Once:true}))continue;
            int pairMask=(1<<receiver)|(1<<donor);
            if((run.SpareFailed&pairMask)!=0 || !b.Boat.Fit || run.Attempted.Contains(a.Name) || run.Attempted.Contains(b.Name) ||
                run.Upgraded.Contains(a.Name) || run.Upgraded.Contains(b.Name) ||
                Math.Min(a.Return,b.Return)>utc || a.Return<0 || b.Return<0)continue;
            var options=WeeklyOptions(a,b,preference,true);
            if(options.Length==0)continue;
            var stock=new Dictionary<ushort,int>();
            int Held(ushort id){
                if(!stock.TryGetValue(id,out int count))stock[id]=count=WeeklyHeld(id);
                return count;
            }
            bool Legal(int slot,ushort[] parts)=>CanFitWeekly(slot==receiver?a.Boat.Rank:b.Boat.Rank,parts);
            // Never spend an extra component to work around a missing temporary spare.
            var changes=X.Indices(options[0].Mask).Count();
            VoyageFit[]? TryMoves(int[]? offers)=>options.TakeWhile(o=>X.Indices(o.Mask).Count()==changes)
                .Select(o=>X.Moves(o,receiver,donor,a.Parts,b.Parts,Held,Legal,offers)).FirstOrDefault(m=>m.Length>0);
            var moves=TryMoves(null);
            var stamp=JobStamp(run.Fc,crew,anchored,shift.Mask);
            if(moves==null && !run.Jobs.Scanned && config.RestockSubmarinesFromChest){
                if(KnownUpgradeParts(run,now) is {} saved && TryMoves(saved.Offers())==null){
                    run.SpareFailed|=pairMask;
                    var reason="2+2 · Skipped FC chest visit · no compatible temporary parts in saved tabs";
                    weeklyPartNotes[run.Fc]=reason;LogVoyage(a.Name,reason);
                    continue;
                }
                run.Jobs.Scanned=true;
                run.Upgrades=new([]){SpareStamp=stamp};
                run.RestockGoals=[];run.Step=FleetStep.Restock;run.Deadline=now.AddMinutes(5);
                fleetMessage="2+2 · Checking FC chest for temporary parts";return true;
            }
            if(moves==null){
                var offers=config.RestockSubmarinesFromChest && run.Jobs.Available!=null?SpareOffers(run.Jobs.Available):null;
                if(offers!=null)moves=TryMoves(offers);
                if(moves==null){
                    string note=config.RestockSubmarinesFromChest?"Check FC chest access or put compatible spares in bags.":
                        "Enable FC chest restocking or bring spares in bags.";
                    if(offers!=null){
                        var assumed=offers.Select(priority=>priority>0?2:0).ToArray();
                        for(int id=1;id<=4;id++)if(assumed[id]==0)assumed[id]=1;
                        if(TryMoves(assumed) is {} possible){
                            var missing=X.Temporary(possible).Where(id=>Held(id)==0 && offers[id]==0).ToArray();
                            if(missing.Length>0){SpareNeeds(run,pairMask,missing);note=SpareRequest(missing);}
                        }
                    }
                    weeklyPartNotes[run.Fc]=note;LogVoyage(a.Name,note);
                    continue;
                }
            }
            SpareNeeds(run,pairMask,[]);
            var early=a.Return<=b.Return?a:b;
            var other=early==a?b:a;
            long latest=X.WaitUntil(early.Return,other.Return,utc,moves.Length>0);
            if(latest>0){
                run.Attempted.Add(early.Name);
                weeklyReturns[(run.Fc,early.Name)]=(early.Return,latest,other.Name,anchored.WeeklyFrom,
                    LevelSetting(run.Fc),anchored.WaitKey(utc));
                LogVoyage(early.Name,$"2+2 · Waiting for {other.Name} until {DisplayTime.Local(DateTimeOffset.FromUnixTimeSeconds(latest))} to share parts");
                continue;
            }
            foreach(var sub in new[]{a,b}){
                run.WeeklyNames.Add(sub.Name);
                weeklyReturns.Remove((run.Fc,sub.Name));
                if(SubmarineVoyagePolicy.PendingReport(sub.Return,utc,run.Collected.Contains(sub.Name)))
                    run.WeeklyReports.Add(sub.Name);
            }
            if(run.WeeklyReports.Count>0)return false;
            if(!run.Jobs.Scanned && CheckBoundParts(run,now,X.Temporary(moves).Select(WeeklyItem))){
                run.Jobs.Scanned=true;
                run.Upgrades=new([]){SpareStamp=stamp};
                run.RestockGoals=[];run.Step=FleetStep.Restock;run.Deadline=now.AddMinutes(5);
                fleetMessage="2+2 · Checking for bound copies of temporary parts";return true;
            }
            // Only start after both reports and rank gains have been processed.
            var inventory=moves.SelectMany(m=>new[]{m.From,m.To}).Distinct().ToDictionary(x=>x,Held);
            run.ProposedExchange=new(run.Owner,receiver,donor,a.Boat.Registration,b.Boat.Registration,
                a.Name,b.Name,a.Parts,b.Parts,moves,inventory);
            if(BorrowForExchange(run,now,stamp,pairMask))return true;
            step(FleetStep.RotateParts,$"2+2 · Sharing parts between {a.Name} and {b.Name}");
            return true;
        }
        return false;
    }

    private unsafe void TickWeeklyParts(FleetRun run,DateTimeOffset now,Action<FleetStep,string> step)
    {
        var plan=config.PendingVoyageExchanges.GetValueOrDefault(run.Fc)??run.ProposedExchange;
        if(plan==null){
            step(FleetStep.Select,"Checking weekly roles");return;
        }
        bool custom=plan.JobStamp?.StartsWith(CustomStampPrefix,StringComparison.Ordinal)==true;
        var label=custom?"Custom plan":plan.Refit?"Auto-fit":"2+2";
        void Stop(string reason){
            weeklyPartNotes[run.Fc]=label+" · Part change paused · "+reason;
            EndFleet(weeklyPartNotes[run.Fc]);
        }
        if(!OwnFleetWorkshop() || !IsVoyagePanel(Targets.Target) || CurrentSharedCharacter()?.FcId!=run.Fc ||
            run.Owner!=plan.Operator || (plan.Refit?
                !config.AutoFitSubmarineUpgrades || run.Only!=null && run.Only!=plan.ReceiverName:
                run.Only!=null || (custom?!config.AutoFitSubmarineUpgrades || Handoff(run.Fc)!=null:
                    Handoff(run.Fc) is not {Weekly:true,ShareParts:true}))){
            Stop("Resume with the original operator and settings.");return;
        }
        if(!FleetBagsLoaded() || StorageOperationsPending())return;
        var crew=WorkshopShift(run.Fc);
        var a=crew.FirstOrDefault(s=>s.Boat.Slot==plan.Receiver);
        var b=crew.FirstOrDefault(s=>s.Boat.Slot==plan.Donor);
        bool Home(ShiftSub sub)=>sub.Return==0 || (sub.Return>0 && sub.Return<=now.ToUnixTimeSeconds() && run.Collected.Contains(sub.Name));
        if(a==null || a.Name!=plan.ReceiverName || a.Boat.Registration!=plan.ReceiverId || !P.Enabled(a.Boat) || !Home(a) ||
            (plan.Refit ? b!=null || a.Boat.Rank<(plan.JobStamp!=null?1:P.Start) :
            !custom && (crew.Length!=4 || crew.Any(s=>!P.Enabled(s.Boat))) || b==null || a==b || !P.Enabled(b.Boat) ||
            b.Name!=plan.DonorName || b.Boat.Registration!=plan.DonorId || !Home(b))){
            Stop("Check the registered sub, return time and enabled orders.");return;
        }
        if(SellerAddon("SelectYesno")!=null || SellerAddon("SelectOk")!=null)return;
        var panel=SellerAddon("CompanyCraftSupply");
        var picker=SellerAddon("ContextIconMenu");
        var menu=SellerAddon("SelectString");
        var options=TransportChoices(menu);
        bool vesselMenu=options.Any(o=>o.StartsWith("Deploy submersible",StringComparison.OrdinalIgnoreCase));
        int index=X.Stage(plan,a.Parts,b?.Parts??[],WeeklyHeld);
        if(run.ExchangeSent>=0){
            if(index!=run.ExchangeSent+1 || picker!=null)return;
            var changed=plan.Moves[run.ExchangeSent].Slot==a.Boat.Slot?a:b!;
            if(ReadSubmarineStains(changed.Boat.Slot,changed.Parts,out _)==null)return;
            LogVoyage(changed.Name,label+" · Verified "+P.Code(changed.Parts)+" and returned component");
            run.ExchangeSent=-1;run.ExchangePicker=false;run.ExchangeClosing=true;
            if(panel!=null)FleetCallback(panel,5);
            fleetNext=now.AddSeconds(1);return;
        }
        if(index<0){Stop("Fitted parts or bag counts changed. Check components before resuming.");return;}
        if(run.ExchangeClosing){
            if(panel!=null || picker!=null || menu==null)return;
            if(vesselMenu){
                int quit=options.FindIndex(o=>o.Trim().TrimEnd('.').Equals("Quit",StringComparison.OrdinalIgnoreCase));
                if(FleetChoiceEnabled(menu,quit)==true){SelectTravelChoice(menu,quit);fleetNext=now.AddSeconds(1);}
                return;
            }
            if(!options.Any(o=>SubmarineVoyagePolicy.IsVesselEntry(o,a.Name)))return;
            run.ExchangeClosing=false;
        }
        if(index==plan.Moves.Length){
            if(ReadSubmarineStains(a.Boat.Slot,a.Parts,out _)==null ||
                b!=null && ReadSubmarineStains(b.Boat.Slot,b.Parts,out _)==null)return;
            // Stage has verified both builds and every involved bag count.
            // Commit the new spare and clear the resumable plan in the same save.
            if(plan.SpareChanges is {Count:>0} changes){
                var local=config.LocalVoyageSpares.GetValueOrDefault(run.Fc)??[];
                var confirmed=SubmarineJobSpares.Confirm(plan,index,JobBagStock(),local,WeeklyItem);
                if(confirmed==null){Stop("Verify the replacement swap spare in bags.");return;}
                config.LocalVoyageSpares[run.Fc]=confirmed;
                if(config.MissingVoyageSpares.TryGetValue(run.Fc,out var missing)){
                    var remaining=missing.Where(id=>!changes.ContainsKey(id)).ToArray();
                    if(remaining.Length==0)config.MissingVoyageSpares.Remove(run.Fc);
                    else config.MissingVoyageSpares[run.Fc]=remaining;
                }
                foreach(var (old,spare) in changes){
                    run.Jobs.ChestSpares&=~SubmarineJobSpares.Flag(old);
                    LogVoyage(a.Name,$"2+2 · Swap spare changed · {SearchItemName(WeeklyItem(old))} → {SearchItemName(WeeklyItem(spare))} verified in bags");
                }
            }
            run.Removed.Complete(plan,FrameBags(),WeeklyItem);
            config.PendingVoyageExchanges.Remove(run.Fc);
            weeklyPartNotes.Remove(run.Fc);
            run.ProposedExchange=null;
            run.WeeklyNames.Add(a.Name);run.Attempted.Remove(a.Name);
            if(b!=null){
                run.WeeklyNames.Add(b.Name);run.Attempted.Remove(b.Name);
                if(custom){
                    run.UpgradeChecked.Add(a.Name);run.UpgradeChecked.Add(b.Name);
                    run.Upgraded.Add(a.Name);run.Upgraded.Add(b.Name);
                    LogVoyage(a.Name,$"Custom refit verified · {P.Code(a.Parts)} · {b.Name} {P.Code(b.Parts)}");
                }
            }else{
                run.UpgradeChecked.Add(a.Name);
                run.Upgraded.Add(a.Name);
                weeklyReturns.Remove((run.Fc,a.Name));
                LogVoyage(a.Name,"Auto-fit complete · "+P.Code(a.Parts)+" · replaced parts in bags");
            }
            run.Points=[];run.Point=0;run.RouteSummary="";
            run.SupplyPlanned=run.RoutePrepared=false;
            rosterRevision++;kitRefresh=default;SaveConfiguration();
            RefreshFleetBudget(now);
            step(FleetStep.Select,label+" · Parts verified. Rechecking repair, fuel and voyages.");
            return;
        }
        var move=plan.Moves[index];
        var vessel=move.Slot==a.Boat.Slot?a:b;
        if(vessel==null || move.Slot!=vessel.Boat.Slot || move.Part is <0 or >3 ||
            move.To is 0 or >40 || move.From!=vessel.Parts[move.Part] || WeeklyHeld(move.To)<=0){
            Stop("The next required component is unavailable.");return;
        }
        if(plan.JobStamp is {} stamp && index==0 && (!SameJobs(run.Fc,stamp) ||
            stamp.StartsWith(CustomStampPrefix,StringComparison.Ordinal) &&
                (!CustomOrder(run.Fc,a) || !AvailableRoute(ResolveVoyagePlan(a.Boat.Mode),a.Boat.Rank) ||
                    b!=null && (WorkshopTarget(run.Fc,b.Boat)!=null || !P.Leveling(b.Boat.Mode) &&
                        (!CustomOrder(run.Fc,b) || !AvailableRoute(ResolveVoyagePlan(b.Boat.Mode),b.Boat.Rank)))))){
            if(config.PendingVoyageExchanges.Remove(run.Fc))SaveConfiguration();
            run.ProposedExchange=null;
            Stop("Automatic plan changed. Recheck rank, build and voyage settings.");return;
        }
        if(plan.JobStamp==null && plan.Refit && index==0 && (NeededUpgrade(run.Fc,a) is not {} need || !need.Moves.SequenceEqual(plan.Moves))){
            Stop("The upgrade target changed. Check the workshop selection.");return;
        }
        if(plan.JobStamp==null && !plan.Refit && index==0 && b!=null){
            var current=Handoff(run.Fc);
            if(current==null || P.PartShift(crew.Select(s=>s.Boat).ToArray(),current.Value,CurrentSubCap(),
                now.ToUnixTimeSeconds()) is not {} work || !work.Pairs.Contains((plan.Receiver,plan.Donor)) ||
                !WeeklyOptions(a,b,LevelPreference(run.Fc),true).Any(o=>X.Moves(o,plan.Receiver,plan.Donor,
                    a.Parts,b.Parts,WeeklyHeld,(slot,set)=>CanFitWeekly(slot==plan.Receiver?a.Boat.Rank:b.Boat.Rank,set))
                    .SequenceEqual(plan.Moves))){
                if(config.PendingVoyageExchanges.Remove(run.Fc))SaveConfiguration();
                run.ProposedExchange=null;
                Stop("Weekly roles or parts changed before the first move. Check the new plan.");return;
            }
        }
        var fitted=vessel.Parts.ToArray();fitted[move.Part]=move.To;
        if(!CanFitWeekly(vessel.Boat.Rank,fitted)){Stop("Rank or component capacity changed.");return;}
        var active=HousingManager.Instance()->WorkshopTerritory->Submersible.DataPointers[4].Value;
        bool selected=active!=null && active->RegisterTime==vessel.Boat.Registration && active->NameString==vessel.Name;
        if(panel==null){
            if(menu==null || picker!=null)return;
            if(vesselMenu && !selected){Stop("A different submarine is selected.");return;}
            int choice=vesselMenu?options.FindIndex(o=>o.Trim().TrimEnd('.').Equals("Change submersible components",StringComparison.OrdinalIgnoreCase)):
                options.FindIndex(o=>SubmarineVoyagePolicy.IsVesselEntry(o,vessel.Name));
            if(choice<0 || FleetChoiceEnabled(menu,choice)==false){
                if((plan.Refit || custom) && index==0 && vesselMenu && !config.PendingVoyageExchanges.ContainsKey(run.Fc)){
                    run.ProposedExchange=null;
                    run.UpgradeChecked.Add(a.Name);
                    if(b!=null)run.UpgradeChecked.Add(b.Name);
                    run.BackToRoster=true;
                    LogVoyage(a.Name,"Auto-fit deferred · check FC access to Change submersible components");
                    step(FleetStep.Select,"Continuing with the equipped build");return;
                }
                Stop("Check access to Change submersible components.");return;
            }
            if(FleetChoiceEnabled(menu,choice)!=true)return;
            SelectTravelChoice(menu,choice);fleetNext=now.AddSeconds(1);return;
        }
        if(!selected || !panel->IsReady || ReadSubmarineStains(move.Slot,vessel.Parts,out _)==null)return;
        if(!run.ExchangePicker && picker==null){
            RequestVesselPart(panel,move.Part);run.ExchangePicker=true;fleetNext=now.AddSeconds(1);
        }else if(run.ExchangePicker && picker!=null){
            if(index==0 && plan.JobStamp!=null && !SubmarineJobSpares.CanStart(JobBagStock(run.Jobs.ChestSpares),plan)){
                if(config.PendingVoyageExchanges.Remove(run.Fc))SaveConfiguration();
                run.ProposedExchange=null;
                Stop("Spare or committed stock changed. Recheck the automatic build.");return;
            }
            if(index==0 && config.EntrustReplacedSubmarineParts)
                run.Removed.Begin(plan,FrameBags());
            if(!PickVesselPart(picker,WeeklyItem(move.To)))return;
            if(config.PendingVoyageExchanges.TryAdd(run.Fc,plan))SaveConfiguration();
            run.ExchangeSent=index;
            step(FleetStep.RotateParts,$"{label} · Verifying {vessel.Name} · component {index+1}/{plan.Moves.Length}");
        }
    }
}
