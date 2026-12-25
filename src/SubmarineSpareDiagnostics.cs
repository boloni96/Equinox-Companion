using P=EquinoxCompanion.SubmarineProgression;
using W=EquinoxCompanion.WeeklySparePlan;
using X=EquinoxCompanion.SubmarineExchange;
using L=EquinoxCompanion.SubmarineLevelKits;

namespace EquinoxCompanion;

public sealed partial class Plugin
{
    // Do not replace the stock or selections in an active Item Delivery draft.
    private void CaptureSwapStock(AutomationReport report)
    {
        var view=GetFleetView();
        if(view?.Roster==null)return;
        string actor="";
        Dictionary<TradeItemKey,int>? bags=null;
        if(Player.IsLoaded && FleetBagsLoaded() && !StorageOperationsPending() &&
            CurrentSharedCharacter() is {} current && current.ContentId==Player.ContentId.ToString()){
            try{bags=ItemTradePlan.BagCounts(ReadItemTradeBags());actor=current.Id;}
            catch(InvalidOperationException){ }
        }
        var snapshot=new SpareSnapshot(RecordedOperatorBags(),actor,bags,RecordedSparePages());
        var review=new SpareReview(Player.ContentId,config.PairingKey);
        var live=ReadSpareInputs(view,review,snapshot).Where(r=>r.Settings is {Weekly:true,ShareParts:true}).ToArray();
        if(live.Length==0)return;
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
            var fc=input.Fleet.Id;
            string caption=input.Fleet.Company+" · "+input.Fleet.World+" · Swap spares";
            var held=(config.LocalVoyageSpares.GetValueOrDefault(fc)??[]).ToArray();
            var waiting=(config.MissingVoyageSpares.GetValueOrDefault(fc)??[]).Where(parts.ContainsKey).Select(id=>parts[id]).ToArray();
            var shipments=config.OutboundVoyageSpares.Where(p=>p.Value.ContainsKey(fc))
                .Select(p=>(Name:known[p.Key.ToString()].FirstOrDefault()?.Name??"Carrier",Items:p.Value[fc].ToArray())).ToArray();
            var check=PrepareSpareCheck(input);
            report.Forecast("Submarines",caption,()=>DescribeStock(check(),parts,names,held,waiting,shipments));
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
            if(selected.Count==4 && selected.Values.Count(L.Normal)==2 &&
                selected.Values.Count(set=>set.SequenceEqual(P.GilKit()))==2){
                int mask=crew[fc].Where(s=>s.Boat.Slot is >=0 and <4 && selected[s.Key].SequenceEqual(P.GilKit()))
                    .Sum(s=>1<<s.Boat.Slot);
                if(X.Pairs(mask).Any())projected.Pairs[fc]=input.Settings with{
                    BestGil=true,FirstPair=input.Settings.WeekIndex(now)%2==0?mask:15^mask};
            }
            captions[fc]=caption+" · "+title;
        }
        if(projected.Refits.Count==0)return;
        foreach(var input in ReadSpareInputs(view,projected,snapshot)){
            var check=PrepareSpareCheck(input);
            report.Forecast("Submarines",captions[input.Fleet.Id],()=>DescribeStock(check(),parts,names,[],[],[]));
        }
    }

    private static AutomationReport.Row DescribeStock(SpareResult r,Dictionary<ushort,uint> parts,Dictionary<uint,string> names,
        uint[] local,uint[] waiting,(string Name,uint[] Items)[] outbound)
    {
        var input=r.Input;
        var lines=new List<string>();
        var flags=new List<string>();
        string Name(uint id)=>names.GetValueOrDefault(id)??("Item "+id);
        string Items(IEnumerable<uint> ids)=>string.Join(", ",ids.GroupBy(i=>i)
            .Select(g=>(g.Count()>1?g.Count()+" × ":"")+Name(g.Key)));
        string Labels(IEnumerable<ushort> ids)=>Items(ids.Select(id=>parts[id]));
        string Source(ushort id){
            var tabs=input.ChestTabs.GetValueOrDefault(parts[id])??[];
            return Name(parts[id])+" · tab "+string.Join("/",tabs);
        }
        if(input.Member is {} op)lines.Add(op.Label+" · "+op.AccountLabel+" · "+input.Coverage);
        if(r.Preview)lines.Add($"R{P.Start} forecast · waiting for "+input.Waiting);
        if(input.Fits.Length>0){
            foreach(var f in input.Fits){
                var kept=f.Fitted.Where((id,i)=>f.Target[i]==id).ToArray();
                var off=f.Fitted.Except(kept).ToArray();
                lines.Add(f.Name+" · "+P.Code(f.Fitted)+" → "+P.Code(f.Target)+
                    (kept.Length>0?" · keep "+Labels(kept):"")+(off.Length>0?" · remove "+Labels(off):""));
            }
            if(W.ReuseForTraining(input.Fits) is {Length:>0} used)lines.Add("Reused for leveling · "+Labels(used));
            if(W.LooseAfterFit(input.Fits) is {Length:>0} loose)lines.Add("Released normals after fitting · "+Labels(loose));
            if(r.Reused.Length>0)lines.Add("Reusable for swaps after fitting · "+Labels(r.Reused));
        }else{
            lines.Add("Frame exchange keeps one bound original per part type. Local reservations · "+(local.Length>0?Items(local):"none recorded"));
            foreach(var order in outbound)lines.Add("Protected for delivery · "+order.Name+" · "+Items(order.Items));
            if(waiting.Length>0)lines.Add("Last live spare request · "+Items(waiting));
        }
        void Shift(string label,W.Summary s){
            var pool=new List<string>();
            if(s.Bags.Except(input.Returned).ToArray() is {Length:>0} held)pool.Add("bags · "+Labels(held));
            if(s.Bags.Intersect(input.Returned).ToArray() is {Length:>0} freed)pool.Add("from refit · "+Labels(freed));
            if(s.Chest.Length>0)pool.Add("FC chest · "+string.Join(", ",s.Chest.Select(Source)));
            if(s.Missing.Length>0)pool.Add((r.Verified?"missing · ":"verify · ")+Items(s.Missing));
            if(s.Blocked)pool.Add("check routes / builds");
            lines.Add(label+" · "+(pool.Count==0?"no temporary parts":string.Join(" / ",pool)));
        }
        if(input.Hold!="")lines.Add(input.Hold);
        else{
            Shift("This week · "+X.Labels(input.Mask),r.Current);
            Shift("Next week · "+X.Labels(input.NextMask),r.Next);
            if(r.Complete && !r.UsesParts && W.SameBuild(input.Ships.Select(s=>s.Parts)))
                lines.Add("Identical builds · rotate jobs only · no temporary parts");
            if(r.Need.Length>0){
                string advice=(r.Verified?"Missing":"Verify")+" once per FC · "+Items(r.Need);
                if(input.Fits.Length>0)lines.Add(advice);else flags.Add(advice);
            }
        }
        return new(new{fc=input.Fleet.Id,input.Coverage,input.Waiting,input.Hold,r.Verified,
            fittedChanges=input.Fits,bagParts=Labels(BagSpares(r)),chestParts=ChestSpares(r).Select(Source).ToArray(),
            released=Labels(W.LooseAfterFit(input.Fits)),reuse=Labels(r.Reused),missing=r.Need,
            local,waiting,outbound=outbound.Select(o=>new{o.Name,o.Items}).ToArray(),r.Current,r.Next},
            lines.ToArray(),flags.ToArray());
    }
}
