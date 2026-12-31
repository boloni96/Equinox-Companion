using P=EquinoxCompanion.SubmarineProgression;
using W=EquinoxCompanion.WeeklySparePlan;
using X=EquinoxCompanion.SubmarineExchange;

namespace EquinoxCompanion;

public sealed partial class Plugin
{
    // Do not replace the stock or selections in an active Item Delivery draft.
    private IEnumerable<object?> CaptureSwapStock(AutomationReport report)
    {
        var view=GetFleetView();
        if(view?.Roster==null)yield break;
        string actor="";
        Dictionary<TradeItemKey,int>? bags=null;
        if(Player.IsLoaded && FleetBagsLoaded() && !StorageOperationsPending() &&
            CurrentSharedCharacter() is {} current && current.ContentId==Player.ContentId.ToString()){
            try{bags=ItemTradePlan.BagCounts(ReadItemTradeBags());actor=current.Id;}
            catch(InvalidOperationException){ }
        }
        var snapshot=new SpareSnapshot(RecordedOperatorBags(),actor,bags,RecordedSparePages());
        yield return null;
        var review=new SpareReview(Player.ContentId,config.PairingKey);
        var live=ReadSpareInputs(view,review,snapshot).Where(r=>r.Settings is {Weekly:true,ShareParts:true}).ToArray();
        if(live.Length==0)yield break;
        yield return null;
        var projected=new SpareReview(Player.ContentId,config.PairingKey){AtRank=true};
        var names=Enumerable.Range(1,40).Select(i=>WeeklyItem((ushort)i)).Where(i=>i!=0).Distinct()
            .ToDictionary(i=>i,i=>SearchItemName(i));
        var parts=Enumerable.Range(1,40).ToDictionary(i=>(ushort)i,i=>WeeklyItem((ushort)i));
        var crew=RosterSubs(view).ToLookup(s=>s.Row.Fc);
        var known=view.Roster.People.SelectMany(p=>p.Characters).ToLookup(c=>c.ContentId);
        var history=config.WorkshopQueues.Where(q=>q.Character==Player.ContentId || known.Contains(q.Character.ToString()))
            .SelectMany(q=>q.UpgradeBatches).OrderBy(b=>b.At).ToArray();
        var saved=W.Latest(history);
        var captions=new Dictionary<string,string>();
        long now=DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        foreach(var input in live){
            yield return null;
            var fc=input.Fleet.Id;
            string caption=input.Fleet.Company+" · "+input.Fleet.World+" · Swap spares";
            var held=(config.LocalVoyageSpares.GetValueOrDefault(fc)??[]).ToArray();
            var lastLiveRequest=(config.MissingVoyageSpares.GetValueOrDefault(fc)??[]).Where(parts.ContainsKey).Select(id=>parts[id]).ToArray();
            var shipments=config.OutboundVoyageSpares.Where(p=>p.Value.ContainsKey(fc))
                .Select(p=>(Name:known[p.Key.ToString()].FirstOrDefault()?.Name??"Carrier",Items:p.Value[fc].ToArray())).ToArray();
            var check=PrepareSpareCheck(input);
            var details=SpareReportDetails(input,false);
            report.Forecast("Submarines",caption,()=>check().Describe(details,parts,names,held,lastLiveRequest,shipments));
            var selected=new Dictionary<string,ushort[]>();
            bool assigned=false;
            foreach(var s in crew[fc]){
                var pinned=WorkshopTarget(fc,s.Boat);
                var recorded=saved.FirstOrDefault(f=>f.Fc==fc && f.Slot==s.Boat.Slot &&
                    f.Registration==s.Boat.Registration && f.Registration!=0 && f.Name==s.Row.Name &&
                    (f.Fitted.SequenceEqual(s.Parts) || f.Target.SequenceEqual(s.Parts)));
                if(pinned!=null){assigned=true;selected[s.Key]=pinned.Parts;}
                else if(recorded!=null)selected[s.Key]=recorded.Target;
            }
            var title=assigned?"Assigned refits and recorded selections":"Recorded workshop selection";
            if(selected.Count==0){
                if(crew[fc].Count()!=4 || crew[fc].Any(s=>!P.Enabled(s.Boat) || !X.Valid(s.Parts)))continue;
                title="What if all four fit W+S+U+C+ · example only";
                foreach(var s in crew[fc])selected[s.Key]=P.GilKit();
            }
            projected.Refits[fc]=selected;
            if(selected.Count==4 && selected.Values.All(X.Valid) &&
                selected.Values.Count(set=>set.SequenceEqual(P.GilKit()))==2){
                int mask=crew[fc].Where(s=>s.Boat.Slot is >=0 and <4 && selected[s.Key].SequenceEqual(P.GilKit()))
                    .Sum(s=>1<<s.Boat.Slot);
                if(X.Pairs(mask).Any())projected.Pairs[fc]=input.Settings with{
                    BestGil=true,FirstPair=input.Settings.WeekIndex(now)%2==0?mask:15^mask};
            }
            captions[fc]=caption+" · "+title;
        }
        if(projected.Refits.Count==0)yield break;
        yield return null;
        foreach(var input in ReadSpareInputs(view,projected,snapshot)){
            yield return null;
            var check=PrepareSpareCheck(input);
            var details=SpareReportDetails(input,true);
            report.Forecast("Submarines",captions[input.Fleet.Id],()=>check().Describe(details,parts,names,[],[],[]));
        }
    }

    private static WeeklySpareCheck.Details SpareReportDetails(SpareInput input,bool refit)=>
        new(input.Fleet.Id,input.Member is {} op?op.Label+" · "+op.AccountLabel:"",input.Coverage,input.Mask,input.NextMask,
            input.Fits,input.ChestTabs,W.SameBuild(input.Ships.Select(s=>s.Parts)),refit);
}
