namespace EquinoxCompanion;

internal enum WorkshopChapter { Registration, Originals, Modified, Other }
internal enum WorkshopBatchAction { Blocked, Withdraw, Craft, TurnIn }
// Only applied to a newly created list after the bridge verifies its identity.
// Automatic lists contain exact craft counts. Stock was allocated by quality.
internal static class WorkshopListOptions
{
    internal static void Apply(object list,bool quick)
    {
        var type=list.GetType();
        void Field(string name,bool value)
        {
            var field=type.GetField(name);
            if(field==null || field.FieldType!=typeof(bool))throw new InvalidOperationException("Unsupported Artisan option · "+name);
            field.SetValue(list,value);
        }
        void Flag(object target,string name,bool value)
        {
            var flag=target.GetType().GetProperty(name);
            if(flag is not {CanRead:true,CanWrite:true} || flag.PropertyType!=typeof(bool))
                throw new InvalidOperationException("Unsupported Artisan option · "+name);
            flag.SetValue(target,value);
            if(!Equals(flag.GetValue(target),value))throw new InvalidOperationException("Artisan rejected "+name);
        }
        if(type.GetProperty("Recipes")?.GetValue(list) is not System.Collections.IList {Count:>0} rows)
            throw new InvalidOperationException("Cannot read the new Artisan list.");
        Flag(list,"SkipIfEnough",false);
        Field("AddAsQuickSynth",quick);
        foreach(object row in rows)
        {
            var options=row.GetType().GetProperty("ListItemOptions")?.GetValue(row)
                ?? throw new InvalidOperationException("Artisan recipe settings unavailable.");
            Flag(options,"NQOnly",quick);
        }
        Field("RemoveCraftedItems",true);
        Field("DeleteWhenEmpty",true);
    }
}
internal sealed record WorkshopWindow(RetrievalEntry[] Remaining,WorkshopChapter[] Stages)
{
    internal WorkshopChapter Current=>Stages[0];
    // Remaining is the full schedule used to validate a resume. Only the
    // actionable prefix stops at a group or recipe chapter boundary.
    internal int GroupLength=>WorkshopPartPlan.GroupLength(Remaining,0);
    internal int Length=>Math.Min(GroupLength,Stages.TakeWhile(s=>s==Current).Count());
    internal string Label=>Current switch {
        WorkshopChapter.Registration=>"1 · Missing submarines",
        WorkshopChapter.Originals=>"2 · Normal parts and spares",
        WorkshopChapter.Modified=>"3 · Modified parts",
        _=>"Workshop projects"
    };
}
internal sealed record WorkshopAmounts(PreparationPlan Plan,RetrievalEntry[] Outputs,RetrievalEntry[] Nq,RetrievalEntry[] Hq,
    Dictionary<(uint Item,int Set),Queue<bool>> Qualities,string[] Notes)
{
    // A turn-in can also be a raw ingredient. Only the unfilled HQ sets
    // require HQ purchases; the rest of that row can use normal materials.
    internal Dictionary<uint,int> MissingHq {get;init;}=[];
    // A turn-in can also feed a later recipe. Keep its allocated copies in
    // bags and its exact stored quality out of the split ingredient budget.
    internal Dictionary<uint,(int ReservedBags,int FreeNq)> TurnInStock {get;init;}=[];
}
internal sealed record WorkshopSpace(int Slots,int Free,string Crystal)
{
    internal int WithdrawSlots {get;init;}
    internal int MissingSlots {get;init;}
    internal int CraftSlots {get;init;}
    internal int FinishedSlots {get;init;}
    internal int ReserveSlots {get;init;}
    internal bool Fits=>Crystal=="" && Slots<=Free;
}
internal sealed record WorkshopArtisanBatch(WorkshopWindow Window,int Count,WorkshopAmounts Materials,WorkshopSpace Space)
{
    internal int Frames=>Materials.Plan.Missing.Where(r=>r.ItemId is >=26508 and <=26527).Sum(r=>r.Quantity);
    internal bool Ready(bool automatic)=>Materials.Plan.Steps.Length==0 &&
        Materials.Plan.Missing.All(x=>automatic && Window.Current==WorkshopChapter.Modified && x.ItemId is >=26508 and <=26527);
}

// Consent to withdraw one more batch is tied to this exact queue and the
// projected schedule, even if the initial turn-in requires a trip to the FC.
internal sealed class WorkshopBatchAdvance(WorkshopQueueSave queue,int end,RetrievalEntry[] expected,uint world,int quality)
{
    private readonly ulong owner=queue.Character;
    private readonly bool automatic=queue.AutoFrames;
    internal WorkshopBatchAdvance(WorkshopQueueSave queue,WorkshopArtisanBatch selected,uint world,int quality)
        :this(queue,checked(queue.Completed+selected.Count),selected.Window.Remaining.Skip(selected.Count).ToArray(),world,quality){}

    internal bool Matches(WorkshopQueueSave current,ulong character,uint home,int filter,bool deposit,WorkshopWindow next)=>
        deposit && ReferenceEquals(queue,current) && owner!=0 && owner==character && current.Character==owner &&
        world!=0 && world==home && quality==filter && current.AutoFrames==automatic && current.Completed==end &&
        current.PendingCollection==0 && current.ReadyToCollect==0 && current.PendingDeposit==0 &&
        current.DepositInFlight==0 && expected.Length>0 && next.Remaining.SequenceEqual(expected);
}

internal static class WorkshopResumePolicy
{
    internal static bool CanRecoverAll(WorkshopQueueSave q)=>
        q.BatchCheckpoint==null && WorkshopQueueBook.CanSwitch(q) && q.Completed>0 && WorkshopPolicy.Next(q)!=null;

    // A stop in older clients left only the running list. Its label selects a
    // candidate, never permission to start a saved list. The bridge must still
    // verify the selected object, options, recipe order and current position.
    internal static WorkshopBatchCheckpoint RecoverActive(WorkshopQueueSave q,WorkshopWindow window,
        (int Id,string Name) active,uint world,ulong company,int quality,int reserve)
    {
        if(q.BatchCheckpoint!=null || !WorkshopQueueBook.CanSwitch(q) || active.Id<=0 ||
            !TryRead(active.Name,q.Name,q.Completed,q.Items.Sum(e=>e.Quantity),out int end,out int topUp) ||
            end-q.Completed>window.Length)
            throw new InvalidOperationException("The active Artisan list does not match the next batch in this queue.");
        var saved=WorkshopBatchCheckpoint.Capture(q,world,company,q.Completed,end,quality,reserve,
            "Crafting",window.Remaining);
        saved.ListId=active.Id;
        saved.Lists=topUp+1;
        return saved;
    }

    internal static bool CanSettlePausedList(WorkshopQueueSave q,ulong owner,uint world,ulong company)=>
        q.BatchCheckpoint is {Stage:"Crafting",ListId:>0,Lists:>=1 and <=3,VerifyFrames:false} saved &&
        saved.Matches(q,owner,world,company) && saved.RecipeIds.Length>0 &&
        WorkshopQueueBook.CanSwitch(q);

    internal static string Label(string queue,int start,int end,int topUp)=>
        $"Equinox · {queue} · {start+1}–{end}"+(topUp==0?"":$" · Top-up {topUp}");

    // Older releases could leave only the original generated name in Artisan.
    // Match the whole queue name, even when it contains the separator.
    internal static bool TryRead(string name,string queue,int completed,int total,out int end,out int topUp)
    {
        end=topUp=0;
        string prefix=$"Equinox · {queue} · {completed+1}–";
        if(completed<0 || completed>=total || !name.StartsWith(prefix,StringComparison.Ordinal))return false;
        string[] fields=name[prefix.Length..].Split(" · Top-up ");
        return fields.Length<=2 && int.TryParse(fields[0],out end) && end>completed && end<=total &&
            (fields.Length==1 || int.TryParse(fields[1],out topUp) && topUp is 1 or 2) &&
            name==Label(queue,completed,end,topUp);
    }

    internal static bool SameRecipes(uint[] ids,int[] counts,uint[] actual)
    {
        if(ids.Length==0 || ids.Length!=counts.Length)return false;
        int index=0;
        for(int i=0;i<ids.Length;i++)
        {
            if(ids[i]==0 || counts[i]<=0 || counts[i]>actual.Length-index)return false;
            for(int j=0;j<counts[i];j++)if(actual[index++]!=ids[i])return false;
        }
        return index==actual.Length;
    }

    // Restarting a remove-crafted-items list rebuilds ExpandedList from
    // remaining rows and resets its index. Only a previously observed prefix
    // may disappear. The entire tail and its order must still agree.
    internal static int? RestartPosition(uint[] ids,int[] counts,int saved,uint[] actual)
    {
        if(saved<=0 || actual.Length==0 || ids.Length==0 || ids.Length!=counts.Length)return null;
        long total=counts.Sum(c=>(long)c);
        long removed=total-actual.Length;
        if(removed<=0 || removed>saved || total<saved)return null;
        int skip=(int)removed,index=0;
        for(int i=0;i<ids.Length;i++)
        {
            if(ids[i]==0 || counts[i]<=0)return null;
            int taken=Math.Min(skip,counts[i]);
            skip-=taken;
            int kept=counts[i]-taken;
            if(kept>actual.Length-index)return null;
            for(int j=0;j<kept;j++)if(actual[index++]!=ids[i])return null;
        }
        return index==actual.Length?saved-(int)removed:null;
    }

    internal static (uint[] Ids,int[] Counts) RecipeRuns(uint[] expanded)
    {
        var ids=new List<uint>();
        var counts=new List<int>();
        foreach(uint id in expanded)
        {
            if(ids.Count>0 && ids[^1]==id)counts[^1]++;
            else{ids.Add(id);counts.Add(1);}
        }
        return (ids.ToArray(),counts.ToArray());
    }

    internal static bool ValidProgress(uint[] expanded,int saved,int current,IEnumerable<(uint Recipe,int Count)> remaining)
    {
        if(expanded.Length==0 || saved<0 || current<saved || current>expanded.Length)return false;
        foreach(var (recipe,count) in remaining)
        {
            if(recipe==0 || count<=0 || count>expanded.Length-current)return false;
            for(int i=0;i<count;i++)if(expanded[current++]!=recipe)return false;
        }
        return current==expanded.Length;
    }

    // Stock may have covered any of the ingredients before the first update.
    // Require a nonempty ordered subset of the recipes for these projects.
    internal static bool PossibleRecipes(RetainerRetrieval.CraftStep[] full,uint[] actual)
    {
        int index=0;
        foreach(var step in full)
        {
            int start=index;
            while(index<actual.Length && actual[index]==step.RecipeId)index++;
            if(index-start>step.Crafts)return false;
        }
        return index>0 && index==actual.Length;
    }
}

internal static class WorkshopLivePolicy
{
    // Use the batch's scheduled order. A full queue can include later chapters.
    internal static WorkshopSupply[][] Supplies(RetrievalEntry[] remaining,int count,
        IReadOnlyDictionary<uint,WorkshopProject> projects,WorkshopPhase? phase)
    {
        if(count<=0 || count>remaining.Length)throw new InvalidOperationException("Check the active batch range.");
        if(phase!=null && phase.ItemId!=remaining[0].ItemId)
            throw new InvalidOperationException("The active project differs from this batch.");
        return remaining.Take(count).Select((part,i)=>{
            if(!projects.TryGetValue(part.ItemId,out var project))
                throw new InvalidOperationException("Missing workshop recipe · "+part.Name);
            return i==0 && phase!=null?
                phase.Rows.Concat(project.Phases.Skip(phase.Phase+1).SelectMany(x=>x)).ToArray():
                project.Phases.SelectMany(x=>x).ToArray();
        }).ToArray();
    }

    // Rate-limit from the previous read, so a continuous stream of quick
    // synthesis events cannot keep postponing the refresh.
    internal static bool Refresh(DateTimeOffset now,DateTimeOffset last,bool changed)=>
        last==default || now-last>=TimeSpan.FromSeconds(changed?1:5);

    internal static bool Show(PreparationRow row,int filter)=>filter switch
    {
        0=>row.CraftQuantity>0 || row.Missing>0,
        1=>row.Missing>0,
        2=>row.CraftQuantity>0,
        4 or 5=>row.MatchesView(filter-3),
        _=>true
    };
}

internal static class WorkshopBatchPolicy
{
    // A space search tries several batch sizes against exactly the same
    // storage observation. Build both indexes once, not on each probe.
    internal sealed class StockTotals
    {
        internal readonly Dictionary<(uint Item,bool Hq),int> ByQuality=[];
        internal readonly Dictionary<uint,int> All=[];
        internal StockTotals(WorkshopBulkStock[] rows)
        {
            foreach(var row in rows){
                var key=(row.Item,row.Hq);
                ByQuality[key]=checked(ByQuality.GetValueOrDefault(key)+row.Quantity);
                All[row.Item]=checked(All.GetValueOrDefault(row.Item)+row.Quantity);
            }
        }
    }

    // Remember how many modified projects we have just supplied originals
    // for. A different batch size may add demand, but never manufacture the
    // same shortfall twice if a transfer or a stock read went wrong.
    internal static Dictionary<uint,int> FrameCoverage(IReadOnlyDictionary<uint,int> previous,
        FrameDemand[] demand,FrameCost[] missing)
    {
        var coverage=new Dictionary<uint,int>(previous);
        foreach(var gap in missing)
        {
            uint modified=gap.Recipe.Modified;
            int needed=demand.Single(d=>d.Recipe==gap.Recipe).Quantity;
            if(gap.Quantity<=0 || gap.Quantity>needed-coverage.GetValueOrDefault(modified))
                throw new InvalidOperationException("The same frame originals are still missing. Check stock and reservations before crafting more.");
            coverage[modified]=needed;
        }
        return coverage;
    }

    internal static void FrameProjectCollected(Dictionary<uint,int> coverage,uint item)
    {
        if(!coverage.TryGetValue(item,out var count))return;
        if(count<=1)coverage.Remove(item);
        else coverage[item]=count-1;
    }

    internal static bool CanReplanFrames(WorkshopQueueSave q,WorkshopBatchFollowUp followUp,
        int start,int end,RetrievalEntry[] remaining,WorkshopWindow current)=>
        followUp==WorkshopBatchFollowUp.Artisan && q.AutoFrames && q.FrameBases==0 &&
        WorkshopQueueBook.CanSwitch(q) && start>=0 && q.Completed>=start && q.Completed<end &&
        current.Remaining.Length>0 && current.Current==WorkshopChapter.Modified &&
        end-q.Completed<=current.Length && current.Remaining.SequenceEqual(remaining.Skip(q.Completed-start));

    internal static WorkshopBatchAction NextAction(WorkshopArtisanBatch batch,bool automatic)
    {
        var plan=batch.Materials.Plan;
        if(!batch.Space.Fits || plan.Missing.Any(x=>!automatic || batch.Window.Current!=WorkshopChapter.Modified ||
            !WorkshopFrames.IsFrame(x.ItemId)))return WorkshopBatchAction.Blocked;
        if(plan.Withdraw.Length>0)return WorkshopBatchAction.Withdraw;
        return plan.Steps.Length>0?WorkshopBatchAction.Craft:WorkshopBatchAction.TurnIn;
    }

    // A stopped list can also report idle. Only a confirmed list whose
    // output is present can advance to quality reconciliation and turn-in.
    internal static bool OutputsPresent(PreparationPlan plan,IReadOnlyDictionary<uint,int> held)=>
        OutputsPresent(plan.Rows.Where(r=>r.RequestedQuantity>0).Select(r=>new RetrievalEntry(r.ItemId,r.Name,r.RequestedQuantity)),held);
    internal static bool OutputsPresent(IEnumerable<RetrievalEntry> outputs,IReadOnlyDictionary<uint,int> held)=>
        outputs.Where(r=>!WorkshopFrames.IsFrame(r.ItemId)).All(r=>held.GetValueOrDefault(r.ItemId)>=r.Quantity);

    // Project the same ordering as Run full queue on a private queue. Viewing
    // or exporting a batch never rearranges a project, receipt or old upgrade.
    internal static WorkshopWindow Window(WorkshopQueueSave q,Func<ushort,uint> item,WorkshopPhase? live)
    {
        if(q.PendingDeposit!=0 || q.DepositInFlight!=0 || q.PendingCollection!=0 || q.ReadyToCollect!=0)
            throw new InvalidOperationException("Resume the pending collection or deposit before planning the next batch.");
        return TurnInWindow(q,item,live);
    }

    // Recovery may still owe a collection or deposit. Read the order without
    // ever rescheduling a pending receipt or changing the actual queue.
    internal static WorkshopWindow TurnInWindow(WorkshopQueueSave q,Func<ushort,uint> item,WorkshopPhase? live)
    {
        var copy=new WorkshopQueueSave{Items=q.Items,Completed=q.Completed,UpgradeBatches=q.UpgradeBatches,
            AutoFrames=q.AutoFrames,FrameBases=q.FrameBases};
        if(live==null && WorkshopQueueBook.CanSwitch(q))WorkshopPartPlan.Schedule(copy,item);
        var parts=WorkshopPartPlan.Assignments(copy);
        var remaining=copy.Items.SelectMany(e=>Enumerable.Repeat(e,e.Quantity))
            .Select((e,i)=>e with{Quantity=1,Purpose=parts[i].Purpose}).Skip(copy.Completed).ToArray();
        if(remaining.Length==0 && q.PendingDeposit!=0)return new([],[]);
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

    // Older saves have no batch end. Suggest only the consecutive projects
    // covered by complete sets in bags. This is a preview, not consent to run.
    internal static int PreparedProjects(IEnumerable<WorkshopSupply[]> projects,int quality,
        IReadOnlyDictionary<uint,int> bags,IReadOnlyDictionary<uint,int> high)
    {
        var available=new Dictionary<uint,(int Nq,int Hq)>();
        int count=0;
        foreach(var project in projects)
        {
            foreach(var row in project)
            {
                if(!available.TryGetValue(row.ItemId,out var have))
                {
                    int hq=high.GetValueOrDefault(row.ItemId);
                    have=(Math.Max(0,bags.GetValueOrDefault(row.ItemId)-hq),hq);
                }
                var allocation=WorkshopSetAllocator.Allocate([row],have.Nq,have.Hq,0,0,quality);
                if(allocation.Missing!=0)return count;
                foreach(var choice in allocation.Choices)
                    if(choice.Hq)have.Hq-=choice.SetSize;else have.Nq-=choice.SetSize;
                available[row.ItemId]=have;
            }
            count++;
        }
        return count;
    }

    internal static WorkshopAmounts Prepare(IEnumerable<WorkshopSupply> supplies,int quality,
        Dictionary<uint,int> allBags,Dictionary<uint,int> hqBags,WorkshopBulkStock[] stock,
        IReadOnlyDictionary<uint,RetrievalRecipe[]> recipes,bool complete)=>
        PrepareIndexed(supplies,quality,allBags,hqBags,new StockTotals(stock),recipes,complete);

    internal static WorkshopAmounts PrepareIndexed(IEnumerable<WorkshopSupply> supplies,int quality,
        Dictionary<uint,int> allBags,Dictionary<uint,int> hqBags,StockTotals stock,
        IReadOnlyDictionary<uint,RetrievalRecipe[]> recipes,bool complete)
    {
        var outputs=new List<RetrievalEntry>();
        var nqWithdraw=new List<RetrievalEntry>();
        var hqWithdraw=new List<RetrievalEntry>();
        var choices=new Dictionary<(uint,int),Queue<bool>>();
        var reserved=new Dictionary<uint,PreparationStockAllocation>();
        var turnInStock=new Dictionary<uint,(int ReservedBags,int FreeNq)>();
        var missingHq=new Dictionary<uint,int>();
        var notes=new List<string>();
        var recorded=stock.ByQuality;
        foreach(var group in supplies.GroupBy(r=>r.ItemId))
        {
            var id=group.Key;
            var name=group.First().Name;
            int hq=hqBags.GetValueOrDefault(id),nq=allBags.GetValueOrDefault(id)-hq;
            var a=WorkshopSetAllocator.Allocate(group,nq,hq,recorded.GetValueOrDefault((id,false)),
                recorded.GetValueOrDefault((id,true)),quality);
            foreach(var sets in a.Choices.GroupBy(c=>c.SetSize))choices[(id,sets.Key)]=new(sets.Select(c=>c.Hq));
            reserved[id]=new(a.Bags,a.WithdrawNq+a.WithdrawHq);
            turnInStock[id]=(a.Bags,Math.Max(0,recorded.GetValueOrDefault((id,false))-a.WithdrawNq));
            if(a.Required>0)outputs.Add(new(id,name,a.Required));
            if(a.WithdrawNq>0)nqWithdraw.Add(new(id,name,a.WithdrawNq));
            if(a.WithdrawHq>0)hqWithdraw.Add(new(id,name,a.WithdrawHq));
            if(quality==2 && a.Missing>0)missingHq.Add(id,a.Missing);
            if(a.Missing>0)notes.Add($"{name} · prepare {a.Missing} {(quality==2?"HQ":"NQ")} to complete the planned sets. HQ remnants are kept separate.");
        }
        var plan=CraftingPreparation.Build(outputs,recipes,allBags,stock.All,complete,reserved);
        return new(plan,outputs.ToArray(),nqWithdraw.ToArray(),hqWithdraw.ToArray(),choices,notes.ToArray()){
            MissingHq=missingHq,TurnInStock=turnInStock};
    }

    // Include inputs and the full output of every intermediate craft together.
    // Existing allocated ingredients may be used up later, but we never count
    // on their slots becoming free. Split NQ and HQ as separate stacks.
    internal static WorkshopSpace Space(WorkshopAmounts materials,ChestStack[] bags,WorkshopBulkStock[] stock,
        Func<uint,int> limit,int finished,int reserve)=>
        SpaceIndexed(materials,bags,new StockTotals(stock),limit,finished,reserve);

    internal static WorkshopSpace SpaceIndexed(WorkshopAmounts materials,ChestStack[] bags,StockTotals stock,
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
        foreach(var e in ingredients)
        {
            int nq=Math.Clamp(stock.ByQuality.GetValueOrDefault((e.ItemId,false))-additions.GetValueOrDefault((e.ItemId,false)),0,e.Quantity);
            Add(e.ItemId,false,nq);Add(e.ItemId,true,e.Quantity-nq);
        }
        finished=Math.Max(1,finished);
        reserve=Math.Max(0,reserve);
        int withdraw=0,missing=0,craft=0;
        var room=bags.Where(s=>s.Item!=0).GroupBy(s=>(s.Item,s.Hq))
            .ToDictionary(g=>g.Key,g=>g.Sum(s=>Math.Max(0,s.Limit-s.Quantity)));
        var crystals=new List<string>();
        foreach(var row in materials.Plan.Rows)
        {
            uint id=row.ItemId;
            if(CrystalStorage.IsItem(id))
            {
                if(row.Required>9999)crystals.Add($"{row.Name} · {row.Required:N0} exceeds 9,999");
                continue;
            }
            int size=Math.Max(1,limit(id));
            int nq=additions.GetValueOrDefault((id,false));
            int hq=additions.GetValueOrDefault((id,true));
            int n=room.GetValueOrDefault((id,false)),h=room.GetValueOrDefault((id,true));
            int New(int amount,int space)=>WorkshopBulkPolicy.NewSlots(amount,space,size);
            int pulled=New(nq,n)+New(hq,h);
            withdraw=checked(withdraw+pulled);
            int high=Math.Min(row.Missing,materials.MissingHq.GetValueOrDefault(id));
            nq=checked(nq+row.Missing-high);
            hq=checked(hq+high);
            missing=checked(missing+New(nq,n)+New(hq,h)-pulled);
            if(row.CraftQuantity>0)
            {
                int nFree=n+New(nq,n)*size-nq, hFree=h+New(hq,h)*size-hq;
                // Maximum new stacks across any mix of NQ and HQ outputs.
                int made=row.CraftQuantity;
                int extra=New(made,Math.Min(nFree,hFree));
                if(made>=nFree+hFree+2)
                    extra=Math.Max(extra,2+(made-nFree-hFree-2)/size);
                craft=checked(craft+extra);
            }
        }
        return new(checked(withdraw+missing+craft+finished+reserve),bags.Count(s=>s.Item==0),string.Join("\n",crystals)){
            WithdrawSlots=withdraw,MissingSlots=missing,CraftSlots=craft,FinishedSlots=finished,ReserveSlots=reserve};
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
