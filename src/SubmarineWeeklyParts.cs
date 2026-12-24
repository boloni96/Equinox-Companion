using FFXIVClientStructs.FFXIV.Client.Game;
using Lumina.Excel.Sheets;
using P=EquinoxCompanion.SubmarineProgression;
using X=EquinoxCompanion.SubmarineExchange;

namespace EquinoxCompanion;

public sealed partial class Plugin
{
    private readonly Dictionary<(string Fc,string Name),(long Return,long Until,string Partner,long Anchor)> weeklyReturns=[];
    private readonly Dictionary<string,string> weeklyPartNotes=[];
    private sealed record ShiftSub(string Name,P.Boat Boat,ushort[] Parts,long Return);
    private sealed record ExchangePreview(string Schedule,Dictionary<int,string> Hints);
    private readonly UiProjectionCache<ExchangePreview> exchangePreview=new(0);

    private ExchangePreview? WeeklyPreview(FleetView view,RosterSub[] crew,long now)
    {
        if(crew.FirstOrDefault()?.Rotation is not {Active:true,Capped:0} plan ||
            !plan.Settings.Weekly || !plan.Settings.ShareParts || plan.Settings.FirstPair==0 ||
            crew.Length!=4 || crew.Any(s=>s.Row.Rank<P.Start || s.Row.Rank>=CurrentSubCap()))return null;
        var fc=crew[0].Row.Fc;
        int target=plan.Settings.Target(now);
        return exchangePreview.Get(RosterSubs(view),fc+"/"+target,Environment.TickCount64,()=>{
            var schedule=$"Gil pair · {X.Labels(target)} this week · {X.Labels(15^target)} next week";
            var hints=new Dictionary<int,string>();
            var spare=new HashSet<string>();
            foreach(int mask in new[]{target,15^target}){
                foreach(var (receiver,donor) in X.Pairs(mask)){
                    var a=crew[receiver];var b=crew[donor];
                    if(a.Boat.Fit || !b.Boat.Fit)continue;
                    var swap=WeeklyOptions(new(a.Row.Name,a.Boat,a.Parts,a.Row.Return),new(b.Row.Name,b.Boat,b.Parts,b.Row.Return)).FirstOrDefault();
                    if(swap==null)continue;
                    string when=mask==target?"On return":"Next week";
                    hints[receiver]=$"{when} · {P.Code(swap.Receiver)} via {b.Row.Name}";
                    foreach(int index in X.Indices(swap.Mask))spare.Add(SearchItemName(WeeklyItem(a.Parts[index])));
                }
            }
            if(spare.Count!=0)schedule+="\nTemporary spares in bags · One per component type, e.g. "+string.Join(", ",spare)+
                ". The first sub waits for its partner. Without a spare, eligible subs keep farming.";
            else if(plan.Ready==4)schedule+=" · No part changes needed";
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

    private X.Option[] WeeklyOptions(ShiftSub receiver,ShiftSub donor)
    {
        if(receiver.Boat.Fit || !donor.Boat.Fit || receiver.Boat.Rank<P.Start || donor.Boat.Rank>=CurrentSubCap())return [];
        X.Grade Check(int slot,ushort[] parts){
            int rank=slot==receiver.Boat.Slot?receiver.Boat.Rank:donor.Boat.Rank;
            if(!CanFitWeekly(rank,parts))return default;
            var stats=FleetStats((uint)rank,parts);
            return new(stats.Range>=OjMinimumRange(),OjBuildStatus(rank,parts).Ready,stats.Speed);
        }
        return X.Options(receiver.Boat.Slot,donor.Boat.Slot,receiver.Parts,donor.Parts,Check);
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
        if(run.Only!=null || run.FromOpenRoute || Handoff(run.Fc) is not {Weekly:true,ShareParts:true} settings ||
            !OwnFleetWorkshop() || !IsVoyagePanel(Targets.Target) || CurrentSharedCharacter()?.FcId!=run.Fc)return false;
        var crew=WorkshopShift(run.Fc);
        if(crew.Length!=4 || crew.Any(s=>!P.Enabled(s.Boat) || s.Boat.Rank<P.Start || s.Boat.Rank>=CurrentSubCap() ||
            !X.Valid(s.Parts) || !choices.Any(c=>SubmarineVoyagePolicy.IsVesselEntry(c,s.Name))))return false;
        var anchored=X.Anchor(settings,crew.Select(s=>s.Boat).ToArray(),CurrentSubCap());
        if(anchored!=settings)SetHandoff(run.Fc,anchored);
        if(anchored.FirstPair==0 || crew.Count(s=>s.Boat.Fit)<2)return false;
        if(!FleetBagsLoaded() || StorageOperationsPending())return true;
        long utc=now.ToUnixTimeSeconds();
        if(crew.All(s=>s.Boat.Fit))weeklyPartNotes.Remove(run.Fc);
        foreach(var (receiver,donor) in X.Pairs(anchored.Target(utc))){
            var a=crew[receiver];var b=crew[donor];
            if(a.Boat.Fit || !b.Boat.Fit || run.Attempted.Contains(a.Name) || run.Attempted.Contains(b.Name) ||
                Math.Min(a.Return,b.Return)>utc || a.Return<0 || b.Return<0)continue;
            var options=WeeklyOptions(a,b);
            if(options.Length==0)continue;
            var stock=new Dictionary<ushort,int>();
            int Held(ushort id){
                if(!stock.TryGetValue(id,out int count))stock[id]=count=WeeklyHeld(id);
                return count;
            }
            bool Legal(int slot,ushort[] parts)=>CanFitWeekly(slot==receiver?a.Boat.Rank:b.Boat.Rank,parts);
            // Never spend an extra component to work around a missing temporary spare.
            var changes=X.Indices(options[0].Mask).Count();
            var moves=options.TakeWhile(o=>X.Indices(o.Mask).Count()==changes)
                .Select(o=>X.Moves(o,receiver,donor,a.Parts,b.Parts,Held,Legal)).FirstOrDefault(m=>m.Length>0);
            if(moves==null){
                var items=string.Join(", ",X.Indices(options[0].Mask).Select(i=>SearchItemName(WeeklyItem(a.Parts[i]))));
                weeklyPartNotes[run.Fc]=$"No swap for {a.Name}. Bring a temporary spare in bags, for example {items}.";
                LogVoyage(a.Name,weeklyPartNotes[run.Fc]);
                continue;
            }
            var early=a.Return<=b.Return?a:b;
            var other=early==a?b:a;
            long latest=X.WaitUntil(early.Return,other.Return,utc,moves.Length>0);
            if(latest>0){
                run.Attempted.Add(early.Name);
                weeklyReturns[(run.Fc,early.Name)]=(early.Return,latest,other.Name,anchored.WeeklyFrom);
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
            // Only start after both reports and rank gains have been processed.
            var inventory=moves.SelectMany(m=>new[]{m.From,m.To}).Distinct().ToDictionary(x=>x,Held);
            run.ProposedExchange=new(run.Owner,receiver,donor,a.Boat.Registration,b.Boat.Registration,
                a.Name,b.Name,a.Parts,b.Parts,moves,inventory);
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
        void Stop(string reason){
            weeklyPartNotes[run.Fc]="Part exchange paused · "+reason;
            EndFleet(weeklyPartNotes[run.Fc]);
        }
        if(!OwnFleetWorkshop() || !IsVoyagePanel(Targets.Target) || CurrentSharedCharacter()?.FcId!=run.Fc ||
            run.Owner!=plan.Operator || run.Only!=null || Handoff(run.Fc) is not {Weekly:true,ShareParts:true}){
            Stop("Resume with the original operator and 2+2 settings.");return;
        }
        if(!FleetBagsLoaded() || StorageOperationsPending())return;
        var crew=WorkshopShift(run.Fc);
        if(crew.Length!=4 || plan.Receiver is <0 or >3 || plan.Donor is <0 or >3 || plan.Receiver==plan.Donor ||
            crew.Any(s=>!P.Enabled(s.Boat))){Stop("Check workshop slots and enabled orders.");return;}
        var a=crew[plan.Receiver];var b=crew[plan.Donor];
        bool Home(ShiftSub sub)=>sub.Return==0 || (sub.Return<=now.ToUnixTimeSeconds() && run.Collected.Contains(sub.Name));
        if(a.Name!=plan.ReceiverName || b.Name!=plan.DonorName || a.Boat.Registration!=plan.ReceiverId ||
            b.Boat.Registration!=plan.DonorId || !Home(a) || !Home(b)){
            Stop("The registered pair changed or a sub is away.");return;
        }
        if(SellerAddon("SelectYesno")!=null || SellerAddon("SelectOk")!=null)return;
        var panel=SellerAddon("CompanyCraftSupply");
        var picker=SellerAddon("ContextIconMenu");
        var menu=SellerAddon("SelectString");
        var options=TransportChoices(menu);
        bool vesselMenu=options.Any(o=>o.StartsWith("Deploy submersible",StringComparison.OrdinalIgnoreCase));
        int index=X.Stage(plan,a.Parts,b.Parts,WeeklyHeld);
        if(run.ExchangeSent>=0){
            if(index!=run.ExchangeSent+1 || picker!=null)return;
            var changed=crew[plan.Moves[run.ExchangeSent].Slot];
            if(ReadSubmarineStains(changed.Boat.Slot,changed.Parts,out _)==null)return;
            LogVoyage(changed.Name,"2+2 · Verified "+P.Code(changed.Parts)+" and returned component");
            run.ExchangeSent=-1;run.ExchangePicker=false;run.ExchangeClosing=true;
            if(panel!=null)FleetCallback(panel,5);
            fleetNext=now.AddSeconds(1);return;
        }
        if(index<0){Stop("Fitted parts or bag counts changed. Check the pair before resuming.");return;}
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
            config.PendingVoyageExchanges.Remove(run.Fc);
            weeklyPartNotes.Remove(run.Fc);
            run.ProposedExchange=null;
            run.WeeklyNames.Add(a.Name);run.WeeklyNames.Add(b.Name);
            run.Attempted.Remove(a.Name);run.Attempted.Remove(b.Name);
            run.SupplyPlanned=run.RoutePrepared=false;
            rosterRevision++;kitRefresh=default;SaveConfiguration();
            RefreshFleetBudget(now);
            step(FleetStep.Select,"2+2 · Parts verified. Rechecking repair, fuel and voyages.");
            return;
        }
        var move=plan.Moves[index];
        if((move.Slot!=plan.Donor && move.Slot!=plan.Receiver) || move.Part is <0 or >3 ||
            move.To is 0 or >40 || move.From!=crew[move.Slot].Parts[move.Part] || WeeklyHeld(move.To)<=0){
            Stop("The next required component is unavailable.");return;
        }
        var vessel=crew[move.Slot];
        var fitted=vessel.Parts.ToArray();fitted[move.Part]=move.To;
        if(!CanFitWeekly(vessel.Boat.Rank,fitted)){Stop("Rank or component capacity changed.");return;}
        var active=HousingManager.Instance()->WorkshopTerritory->Submersible.DataPointers[4].Value;
        bool selected=active!=null && active->RegisterTime==vessel.Boat.Registration && active->NameString==vessel.Name;
        if(panel==null){
            if(menu==null || picker!=null)return;
            if(vesselMenu && !selected){Stop("A different submarine is selected.");return;}
            int choice=vesselMenu?options.FindIndex(o=>o.Trim().TrimEnd('.').Equals("Change submersible components",StringComparison.OrdinalIgnoreCase)):
                options.FindIndex(o=>SubmarineVoyagePolicy.IsVesselEntry(o,vessel.Name));
            if(choice<0 || FleetChoiceEnabled(menu,choice)==false){Stop("Check access to Change submersible components.");return;}
            if(FleetChoiceEnabled(menu,choice)!=true)return;
            SelectTravelChoice(menu,choice);fleetNext=now.AddSeconds(1);return;
        }
        if(!selected || !panel->IsReady || ReadSubmarineStains(move.Slot,vessel.Parts,out _)==null)return;
        if(!run.ExchangePicker && picker==null){
            RequestVesselPart(panel,move.Part);run.ExchangePicker=true;fleetNext=now.AddSeconds(1);
        }else if(run.ExchangePicker && picker!=null && PickVesselPart(picker,WeeklyItem(move.To))){
            if(config.PendingVoyageExchanges.TryAdd(run.Fc,plan))SaveConfiguration();
            run.ExchangeSent=index;
            step(FleetStep.RotateParts,$"2+2 · Verifying {vessel.Name} · component {index+1}/{plan.Moves.Length}");
        }
    }
}
