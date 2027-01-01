using Step=EquinoxCompanion.RetainerRetrieval.CraftStep;
namespace EquinoxCompanion;

// Work from the same full-group recipe tree after every confirmed storage
// pass. Crop a topological prefix, crediting intermediate yields only once.
internal static class WorkshopSplitPolicy
{
    internal static WorkshopAmounts Slice(WorkshopAmounts all,IReadOnlyDictionary<uint,RetrievalRecipe[]> recipes,
        IReadOnlyDictionary<uint,int> bags, int crafts)
    {
        if(crafts<1)throw new InvalidOperationException("Select at least one craft.");
        List<Step> steps=[];
        Dictionary<uint,int> made=[],used=[],produced=[];
        foreach(var step in all.Plan.Steps){
            if(crafts==0)break;
            var n=Math.Min(crafts,step.Crafts);
            var recipe=recipes.GetValueOrDefault(step.ItemId)?.FirstOrDefault(r=>r.Id==step.RecipeId)
                ??throw new InvalidOperationException("Recipe changed for "+step.Name);
            steps.Add(step with{Crafts=n});
            foreach(var part in recipe.Ingredients){
                int need=checked(part.Quantity*n);
                int reuse=Math.Min(need,made.GetValueOrDefault(part.ItemId));
                made[part.ItemId]=made.GetValueOrDefault(part.ItemId)-reuse;
                used[part.ItemId]=checked(used.GetValueOrDefault(part.ItemId)+need-reuse);
            }
            produced[step.ItemId]=checked(produced.GetValueOrDefault(step.ItemId)+n*step.Yield);
            made[step.ItemId]=checked(made.GetValueOrDefault(step.ItemId)+n*step.Yield);
            crafts-=n;
        }
        if(crafts!=0)throw new InvalidOperationException("The group recipe list changed.");
        List<PreparationRow> rows=[];
        List<RetrievalEntry> withdraw=[],missing=[],outputs=[];
        List<RetrievalEntry> nq=[],hq=[];
        var reserved=all.Nq.Concat(all.Hq).GroupBy(e=>e.ItemId).ToDictionary(g=>g.Key,g=>g.Sum(e=>e.Quantity));
        foreach(var row in all.Plan.Rows){
            uint id=row.ItemId;
            int needed=used.GetValueOrDefault(id),production=produced.GetValueOrDefault(id);
            if(needed==0 && production==0)continue;
            int have=bags.GetValueOrDefault(id);
            bool direct=all.TurnInStock.TryGetValue(id,out var turnIn);
            int held=Math.Min(needed,Math.Max(0,have-turnIn.ReservedBags));
            int pull=Math.Min(needed-held,Math.Max(0,row.Retainers-reserved.GetValueOrDefault(id)));
            int left=needed-held-pull;
            if(pull>0){
                withdraw.Add(new(id,row.Name,pull));
                // The withdrawal controller subtracts these quality-specific
                // pulls from Plan.Withdraw before allocating any other inputs.
                if(direct){
                    int normal=Math.Min(pull,turnIn.FreeNq);
                    if(normal>0)nq.Add(new(id,row.Name,normal));
                    if(normal<pull)hq.Add(new(id,row.Name,pull-normal));
                }
            }
            if(left>0)missing.Add(new(id,row.Name,left));
            int output=made.GetValueOrDefault(id);
            if(output>0)outputs.Add(new(id,row.Name,checked(Math.Max(0,have-needed+pull)+output)));
            rows.Add(row with{Required=needed,Bags=held,Retainers=pull,CraftQuantity=production,Missing=left,
                Available=Math.Max(0L,row.Available-turnIn.ReservedBags-reserved.GetValueOrDefault(id)),
                RequestedQuantity=output});
        }
        return new(new(rows.ToArray(),steps.ToArray(),withdraw.ToArray(),missing.ToArray()),
            outputs.ToArray(),nq.ToArray(),hq.ToArray(),[],[]);
    }

    // Size the optional shopping reserve as well as the exact withdrawals.
    // Do not pass the buffered projection into the actual recipe or GBR call.
    internal static WorkshopAmounts ForSpace(WorkshopAmounts part,int percent,
        IReadOnlyDictionary<uint,uint>? other=null)
    {
        if(percent<=0 && (other==null || other.Count==0))return part;
        var missing=WorkshopGatherList.WithBuffer(part.Plan,percent,other).Missing.ToDictionary(e=>e.ItemId,e=>e.Quantity);
        var rows=part.Plan.Rows.Select(r=>{
            int extra=Math.Max(0,missing.GetValueOrDefault(r.ItemId)-r.Missing);
            return extra==0?r:r with{Missing=checked(r.Missing+extra),Required=checked(r.Required+extra)};
        }).ToArray();
        return part with{Plan=part.Plan with{Rows=rows}};
    }

    internal static WorkshopArtisanBatch Fit(WorkshopWindow window,WorkshopAmounts all,
        IReadOnlyDictionary<uint,RetrievalRecipe[]> recipes,IReadOnlyDictionary<uint,int> bags,
        Func<WorkshopAmounts,WorkshopSpace> measure,int maxCrafts=int.MaxValue,int buffer=0,
        IReadOnlyDictionary<uint,uint>? other=null,bool suppliedOnly=false)
    {
        int low=1,high=Math.Min(maxCrafts,all.Plan.Steps.Sum(s=>s.Crafts));
        WorkshopArtisanBatch? best=null;
        while(low<=high){
            int n=low+(high-low)/2;
            var part=Slice(all,recipes,bags,n);
            var space=measure(ForSpace(part,buffer,other));
            // A partly crafted load freed space. Do not pull recipes from
            // the next gathering trip into the interrupted Artisan batch.
            bool fits=space.Fits && (!suppliedOnly || part.Plan.Missing.Length==0);
            if(fits || n==1)best=new(window,window.Length,part,space);
            if(fits)low=n+1;
            else high=n-1;
        }
        return best??throw new InvalidOperationException("All turn-in materials are prepared.");
    }
}
