using P=EquinoxCompanion.SubmarineProgression;
using W=EquinoxCompanion.WeeklySparePlan;
using X=EquinoxCompanion.SubmarineExchange;

namespace EquinoxCompanion;

// The workshop and report use the same two shifts. A part released by a
// projected refit stays separate from the operator's current inventory.
internal record WeeklySpareCheck(W.Summary Current,W.Summary Next,string Hold,string RankWait,
    bool StockVerified,ushort[] Returned)
{
    internal uint[] Need=>Current.Missing.Union(Next.Missing).Order().ToArray();
    internal bool Preview=>RankWait.Length>0;
    internal bool Complete=>Hold.Length==0 && !Current.Blocked && !Next.Blocked;
    internal bool Verified=>Complete && !Preview && StockVerified;
    internal ushort[] Reused=>Current.Bags.Union(Next.Bags).Intersect(Returned).ToArray();
    internal ushort[] BagParts=>Current.Bags.Union(Next.Bags).Except(Returned).ToArray();
    internal ushort[] ChestParts=>Current.Chest.Union(Next.Chest).ToArray();
    internal bool UsesParts=>Current.Missing.Length+Next.Missing.Length+Current.Bags.Length+Current.Chest.Length+
        Next.Bags.Length+Next.Chest.Length>0;
    internal bool RefitOnly=>Complete && UsesParts && Current.Missing.Length+Next.Missing.Length==0 &&
        Current.Chest.Length+Next.Chest.Length==0 && Current.Bags.All(id=>Returned.Contains(id)) && Next.Bags.All(id=>Returned.Contains(id));
    internal bool CheckStock=>Complete && UsesParts && !StockVerified && !RefitOnly;

    internal string Status(bool refit)
    {
        if(Hold.Length!=0)return "On hold · "+Hold;
        if(!Complete)return "Unresolved · check routes and builds";
        if(Current.Missing.Length+Next.Missing.Length>0)
            return !StockVerified?"Possible shortage · verify stock":Preview || refit?"Projected shortage":"Missing spares";
        if(!UsesParts)return Preview || refit?"No temporary parts projected":"No temporary parts needed";
        if(RefitOnly)return "Covered by parts released after fitting";
        if(CheckStock)return "Verify recorded spares";
        return Preview || refit?"Projected coverage":"Covered";
    }

    // No plugin state is read on the report worker.
    internal sealed record Details(string Fc,string Operator,string Coverage,int Mask,int NextMask,
        WorkshopFitSelection[] Fits,Dictionary<uint,int[]> ChestTabs,bool SameBuild,bool Refit);

    internal AutomationReport.Row Describe(Details input,Dictionary<ushort,uint> parts,Dictionary<uint,string> names,
        uint[] local,uint[] lastLiveRequest,(string Name,uint[] Items)[] outbound)
    {
        var lines=new List<string>();
        var flags=new List<string>();
        string Name(uint id)=>names.GetValueOrDefault(id)??("Item "+id);
        string Items(IEnumerable<uint> ids)=>string.Join(", ",ids.GroupBy(i=>i)
            .Select(g=>(g.Count()>1?g.Count()+" × ":"")+Name(g.Key)));
        string Labels(IEnumerable<ushort> ids)=>Items(ids.Select(id=>parts[id]));
        string Source(ushort id){
            var tabs=input.ChestTabs.GetValueOrDefault(parts[id])??[];
            return Name(parts[id])+(tabs.Length==0?"":" · tab "+string.Join("/",tabs));
        }
        var status=Status(input.Refit);
        var missing=Need;
        var bags=BagParts;
        var chest=ChestParts;
        var released=W.LooseAfterFit(input.Fits);
        var reused=Reused;
        lines.Add(status);
        if(input.Operator.Length>0)lines.Add(input.Operator+" · "+input.Coverage);
        if(Preview)lines.Add($"R{P.Start} forecast · waiting for "+RankWait);
        if(input.Refit){
            foreach(var f in input.Fits){
                var kept=f.Fitted.Where((id,i)=>f.Target[i]==id).ToArray();
                var off=f.Fitted.Except(kept).ToArray();
                lines.Add(f.Name+" · "+P.Code(f.Fitted)+" → "+P.Code(f.Target)+
                    (kept.Length>0?" · keep "+Labels(kept):"")+(off.Length>0?" · remove "+Labels(off):""));
            }
            if(W.ReuseForTraining(input.Fits) is {Length:>0} used)lines.Add("Reused for leveling · "+Labels(used));
            if(released.Length>0)lines.Add("Released normals after fitting · "+Labels(released));
            if(reused.Length>0)lines.Add("Reusable for swaps after fitting · "+Labels(reused));
        }else{
            lines.Add("Frame exchange keeps one bound original per part type. Local reservations · "+(local.Length>0?Items(local):"none recorded"));
            foreach(var order in outbound)lines.Add("Protected for delivery · "+order.Name+" · "+Items(order.Items));
            if(lastLiveRequest.Length>0)lines.Add("Last live spare request · "+Items(lastLiveRequest));
        }
        void Shift(string label,W.Summary s){
            var pool=new List<string>();
            if(s.Bags.Except(Returned).ToArray() is {Length:>0} held)pool.Add("bags · "+Labels(held));
            if(s.Bags.Intersect(Returned).ToArray() is {Length:>0} freed)pool.Add("from refit · "+Labels(freed));
            if(s.Chest.Length>0)pool.Add("FC chest · "+string.Join(", ",s.Chest.Select(Source)));
            if(s.Missing.Length>0)pool.Add((Verified?"missing · ":"verify · ")+Items(s.Missing));
            if(s.Blocked)pool.Add("check routes / builds");
            lines.Add(label+" · "+(pool.Count==0?"no temporary parts":string.Join(" / ",pool)));
        }
        if(Hold.Length==0){
            Shift("This week · "+X.Labels(input.Mask),Current);
            Shift("Next week · "+X.Labels(input.NextMask),Next);
            if(Complete && !UsesParts && input.SameBuild)
                lines.Add("Identical builds · rotate jobs only · no temporary parts");
            if(!Complete)flags.Add(status);
            else if(missing.Length>0)flags.Add(status+" · once per FC · "+Items(missing));
            if(CheckStock && (bags.Length>0 || chest.Length>0)){
                var sources=new List<string>();
                if(bags.Length>0)sources.Add("bags · "+Labels(bags));
                if(chest.Length>0)sources.Add("FC chest · "+string.Join(", ",chest.Select(Source)));
                flags.Add("Verify "+string.Join(" / ",sources));
            }
        }
        // Both names must remain distinct under the exporter's camel-case policy.
        return new(new{input.Fc,input.Operator,input.Coverage,RankWait,Hold,Verified,StockVerified,Complete,
            status,projected=input.Refit || Preview,checkStock=CheckStock,refitOnly=RefitOnly,
            fittedChanges=input.Fits,bagParts=Labels(bags),chestParts=chest.Select(Source).ToArray(),
            released=Labels(released),reuse=Labels(reused),missing,
            local,lastLiveRequest,outbound=outbound.Select(o=>new{o.Name,o.Items}).ToArray(),Current,Next},
            lines.ToArray(),flags.ToArray());
    }
}
