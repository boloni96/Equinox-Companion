namespace EquinoxCompanion;

internal enum WorkshopChapter { Registration, Originals, Modified, Other }
internal sealed record WorkshopWindow(RetrievalEntry[] Remaining,WorkshopChapter[] Stages)
{
    internal WorkshopChapter Current=>Stages[0];
    internal int Length=>Stages.TakeWhile(s=>s==Current).Count();
    internal string Label=>Current switch {
        WorkshopChapter.Registration=>"1 · Missing submarines",
        WorkshopChapter.Originals=>"2 · Normal parts and spares",
        WorkshopChapter.Modified=>"3 · Modified parts",
        _=>"Workshop projects"
    };
}
internal sealed record WorkshopAmounts(PreparationPlan Plan,RetrievalEntry[] Outputs,RetrievalEntry[] Nq,RetrievalEntry[] Hq,
    Dictionary<(uint Item,int Set),Queue<bool>> Qualities,string[] Notes);
internal sealed record WorkshopSpace(int Slots,int Free,string Crystal)
{
    internal bool Fits=>Crystal=="" && Slots<=Free;
}
internal sealed record WorkshopArtisanBatch(WorkshopWindow Window,int Count,WorkshopAmounts Materials,WorkshopSpace Space)
{
    internal int Frames=>Materials.Plan.Missing.Where(r=>r.ItemId is >=26508 and <=26527).Sum(r=>r.Quantity);
    internal bool Ready(bool automatic)=>Materials.Plan.Steps.Length==0 &&
        Materials.Plan.Missing.All(x=>automatic && Window.Current==WorkshopChapter.Modified && x.ItemId is >=26508 and <=26527);
}

internal static class WorkshopBatchPolicy
{
    // Project the same ordering as Start / resume on a private queue. Viewing
    // or exporting a batch never rearranges a project, receipt or old upgrade.
    internal static WorkshopWindow Window(WorkshopQueueSave q,Func<ushort,uint> item,WorkshopPhase? live)
    {
        if(q.PendingDeposit!=0 || q.DepositInFlight!=0 || q.PendingCollection!=0 || q.ReadyToCollect!=0)
            throw new InvalidOperationException("Resume the pending collection or deposit before planning the next batch.");
        var copy=new WorkshopQueueSave{Items=q.Items,Completed=q.Completed,UpgradeBatches=q.UpgradeBatches,
            AutoFrames=q.AutoFrames,FrameBases=q.FrameBases};
        if(live==null)WorkshopPartPlan.Schedule(copy,item);
        var parts=WorkshopPartPlan.Assignments(copy);
        var remaining=copy.Items.SelectMany(e=>Enumerable.Repeat(e,e.Quantity))
            .Select((e,i)=>e with{Quantity=1,Purpose=parts[i].Purpose}).Skip(copy.Completed).ToArray();
        if(remaining.Length==0)throw new InvalidOperationException("No unfinished projects.");
        if(live!=null && live.ItemId!=remaining[0].ItemId)
            throw new InvalidOperationException("Resume the active workshop project before planning this queue.");
        var normal=Enumerable.Range(1,20).Select(i=>item((ushort)i)).Where(x=>x!=0).ToHashSet();
        var modified=Enumerable.Range(21,20).Select(i=>item((ushort)i)).Where(x=>x!=0).ToHashSet();
        var stages=remaining.Select(e=>e.Purpose==WorkshopPurpose.Registration?WorkshopChapter.Registration:
            modified.Contains(e.ItemId)?WorkshopChapter.Modified:normal.Contains(e.ItemId)?WorkshopChapter.Originals:
            WorkshopChapter.Other).ToArray();
        return new(remaining,stages);
    }

    internal static WorkshopAmounts Prepare(IEnumerable<WorkshopSupply> supplies,int quality,
        Dictionary<uint,int> allBags,Dictionary<uint,int> hqBags,WorkshopBulkStock[] stock,
        IReadOnlyDictionary<uint,RetrievalRecipe[]> recipes,bool complete)
    {
        var outputs=new List<RetrievalEntry>();
        var nqWithdraw=new List<RetrievalEntry>();
        var hqWithdraw=new List<RetrievalEntry>();
        var choices=new Dictionary<(uint,int),Queue<bool>>();
        var reserved=new Dictionary<uint,PreparationStockAllocation>();
        var notes=new List<string>();
        var recorded=stock.GroupBy(s=>(s.Item,s.Hq)).ToDictionary(g=>g.Key,g=>g.Sum(s=>s.Quantity));
        foreach(var group in supplies.GroupBy(r=>r.ItemId))
        {
            var id=group.Key;
            var name=group.First().Name;
            int hq=hqBags.GetValueOrDefault(id),nq=allBags.GetValueOrDefault(id)-hq;
            var a=WorkshopSetAllocator.Allocate(group,nq,hq,recorded.GetValueOrDefault((id,false)),
                recorded.GetValueOrDefault((id,true)),quality);
            foreach(var sets in a.Choices.GroupBy(c=>c.SetSize))choices[(id,sets.Key)]=new(sets.Select(c=>c.Hq));
            reserved[id]=new(a.Bags,a.WithdrawNq+a.WithdrawHq);
            if(a.Required>0)outputs.Add(new(id,name,a.Required));
            if(a.WithdrawNq>0)nqWithdraw.Add(new(id,name,a.WithdrawNq));
            if(a.WithdrawHq>0)hqWithdraw.Add(new(id,name,a.WithdrawHq));
            if(a.Missing>0)notes.Add($"{name} · prepare {a.Missing} {(quality==2?"HQ":"NQ")} to complete the planned sets. HQ remnants are kept separate.");
        }
        var allRet=stock.GroupBy(s=>s.Item).ToDictionary(g=>g.Key,g=>g.Sum(s=>s.Quantity));
        var plan=CraftingPreparation.Build(outputs,recipes,allBags,allRet,complete,reserved);
        return new(plan,outputs.ToArray(),nqWithdraw.ToArray(),hqWithdraw.ToArray(),choices,notes.ToArray());
    }

    // Include inputs and the full output of every intermediate craft together.
    // Existing allocated ingredients may be used up later, but we never count
    // on their slots becoming free. Split NQ and HQ as separate stacks.
    internal static WorkshopSpace Space(WorkshopAmounts materials,ChestStack[] bags,WorkshopBulkStock[] stock,
        Func<uint,int> limit,int finished,int reserve)
    {
        var additions=new Dictionary<(uint Item,bool High),int>();
        void Add(uint id,bool hq,int count)
        {
            if(count>0)additions[(id,hq)]=checked(additions.GetValueOrDefault((id,hq))+count);
        }
        foreach(var e in materials.Nq)Add(e.ItemId,false,e.Quantity);
        foreach(var e in materials.Hq)Add(e.ItemId,true,e.Quantity);
        var ingredients=CraftingPreparation.IngredientWithdrawals(materials.Plan,materials.Nq.Concat(materials.Hq));
        var normal=stock.Where(s=>!s.Hq).GroupBy(s=>s.Item).ToDictionary(g=>g.Key,g=>g.Sum(s=>s.Quantity));
        foreach(var e in ingredients)
        {
            int nq=Math.Clamp(normal.GetValueOrDefault(e.ItemId)-additions.GetValueOrDefault((e.ItemId,false)),0,e.Quantity);
            Add(e.ItemId,false,nq);Add(e.ItemId,true,e.Quantity-nq);
        }
        int slots=checked(Math.Max(1,finished)+Math.Max(0,reserve));
        var room=bags.Where(s=>s.Item!=0).GroupBy(s=>(s.Item,s.Hq))
            .ToDictionary(g=>g.Key,g=>g.Sum(s=>Math.Max(0,s.Limit-s.Quantity)));
        string crystal="";
        foreach(var row in materials.Plan.Rows)
        {
            uint id=row.ItemId;
            if(CrystalStorage.IsItem(id))
            {
                if(row.Required>9999)crystal=$"{row.Name} · {row.Required:N0} exceeds 9,999";
                continue;
            }
            int size=Math.Max(1,limit(id));
            int nq=additions.GetValueOrDefault((id,false))+row.Missing;
            int hq=additions.GetValueOrDefault((id,true));
            int n=room.GetValueOrDefault((id,false)),h=room.GetValueOrDefault((id,true));
            int New(int amount,int space)=>WorkshopBulkPolicy.NewSlots(amount,space,size);
            int known=New(nq,n)+New(hq,h);
            slots=checked(slots+known);
            if(row.CraftQuantity>0)
            {
                int nFree=n+New(nq,n)*size-nq, hFree=h+New(hq,h)*size-hq;
                // Maximum new stacks across any mix of NQ and HQ outputs.
                int made=row.CraftQuantity;
                int extra=New(made,Math.Min(nFree,hFree));
                if(made>=nFree+hFree+2)
                    extra=Math.Max(extra,2+(made-nFree-hFree-2)/size);
                slots=checked(slots+extra);
            }
        }
        return new(slots,bags.Count(s=>s.Item==0),crystal);
    }

    internal static WorkshopArtisanBatch Fit(WorkshopWindow window,int maximum,Func<int,WorkshopAmounts> prepare,
        Func<WorkshopAmounts,int,WorkshopSpace> cost)
    {
        int lo=1,hi=Math.Min(window.Length,Math.Max(1,maximum));
        WorkshopArtisanBatch? best=null;
        while(lo<=hi)
        {
            int n=(lo+hi)/2;
            var materials=prepare(n);
            var space=cost(materials,n);
            if(space.Fits || n==1)best=new(window,n,materials,space);
            if(space.Fits)lo=n+1;
            else hi=n-1;
        }
        return best!;
    }
}
