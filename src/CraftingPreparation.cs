namespace EquinoxCompanion;

internal enum PreparationCoverage { Bags, Retainers, Craftable, Missing, Incomplete }
internal sealed record PreparationUse(string Name,int Quantity);
internal sealed record PreparationStockAllocation(int Bags,int Retainers);
internal sealed record PreparationRow(uint ItemId,string Name,int Required,int Bags,int Retainers,int CraftQuantity,int Missing,bool Complete,string[] UsedFor,PreparationCoverage Coverage)
{
    public PreparationUse[] DemandSources {get;init;}=[];
    public int RequestedQuantity {get;init;}
    // Allocated Bags and Retainers are capped at demand. Shopping also needs
    // to know when spare raw materials are already in storage.
    internal bool IsRaw {get;init;}
    internal long Available {get;init;}
    public string[] MissingIngredients {get;init;}=[];
    public bool MatchesView(int view)=>view switch{1=>RequestedQuantity>0,2=>Required>RequestedQuantity,_=>true};
}
internal sealed record PreparationPlan(PreparationRow[] Rows,RetainerRetrieval.CraftStep[] Steps,RetrievalEntry[] Withdraw,RetrievalEntry[] Missing);
internal static class CraftingPreparation
{
    internal static RetrievalEntry[] IngredientWithdrawals(PreparationPlan plan,IEnumerable<RetrievalEntry> turnIns)
    {
        var reserved=RetainerRetrieval.Combine(turnIns).ToDictionary(e=>e.ItemId,e=>e.Quantity);
        return plan.Withdraw.Select(e=>e with{Quantity=Math.Max(0,e.Quantity-reserved.GetValueOrDefault(e.ItemId))}).Where(e=>e.Quantity>0).ToArray();
    }
    internal static PreparationPlan ArtisanPlan(PreparationPlan missing,IEnumerable<RetrievalEntry> outputs,IReadOnlyDictionary<uint,RetrievalRecipe[]> recipes,bool missingOnly)=>
        missingOnly?missing:Build(outputs,recipes,new Dictionary<uint,int>(),new Dictionary<uint,int>(),true);
    internal static RetainerRetrieval.CraftStep[] ArtisanTargets(PreparationPlan plan)
    {
        var required=plan.Rows.ToDictionary(r=>r.ItemId,r=>r.Required);
        return plan.Steps.Select(s=>s with{Crafts=checked((required[s.ItemId]+s.Yield-1)/s.Yield)}).ToArray();
    }
    // Aggregate demand before allocating stock, so shared subcrafts and recipe yields are counted once.
    internal static PreparationPlan Build(IEnumerable<RetrievalEntry> outputs,IReadOnlyDictionary<uint,RetrievalRecipe[]> recipes,IReadOnlyDictionary<uint,int> bags,IReadOnlyDictionary<uint,int> retainers,bool complete,IReadOnlyDictionary<uint,PreparationStockAllocation>? outputStock=null)
    {
        var roots=RetainerRetrieval.Combine(outputs);var entries=new Dictionary<uint,RetrievalEntry>();
        var chosen=new Dictionary<uint,RetrievalRecipe?>();var order=new List<uint>();var visiting=new HashSet<uint>();
        void Discover(RetrievalEntry e,int depth)
        {
            if(depth>32||visiting.Contains(e.ItemId))throw new ArgumentException("Cyclic crafting recipe: "+e.Name);
            if(entries.TryGetValue(e.ItemId,out var old)){
                if(e.RecipeId!=0&&chosen[e.ItemId]?.Id!=e.RecipeId)throw new ArgumentException("Conflicting recipes for "+old.Name);
                return;
            }
            entries[e.ItemId]=e;visiting.Add(e.ItemId);var recipe=RetainerRetrieval.Recipe(e,recipes);chosen[e.ItemId]=recipe;
            if(recipe!=null){if(recipe.Yield<1)throw new ArgumentException("Invalid recipe yield.");foreach(var i in recipe.Ingredients)Discover(i,depth+1);}
            visiting.Remove(e.ItemId);order.Add(e.ItemId);
        }
        foreach(var root in roots)Discover(root,0);
        var rootDemand=roots.ToDictionary(x=>x.ItemId,x=>x.Quantity);var demand=new Dictionary<uint,int>(rootDemand);var used=new Dictionary<uint,Dictionary<string,int>>();
        var rows=new Dictionary<uint,PreparationRow>();var crafts=new Dictionary<uint,RetainerRetrieval.CraftStep>();
        foreach(var id in order.AsEnumerable().Reverse()){
            var e=entries[id];var need=demand.GetValueOrDefault(id);if(need==0)continue;
            if(need>RetainerRetrieval.MaxQuantity)throw new ArgumentException("Crafting quantity exceeds limit.");
            var bag=Math.Min(need,Math.Max(0,bags.GetValueOrDefault(id)));var ret=Math.Min(need-bag,Math.Max(0,retainers.GetValueOrDefault(id)));
            if(outputStock!=null&&outputStock.TryGetValue(id,out var reserved)){
                // Delivery needs complete sets of one quality. Other crafts can
                // use leftover stock of either quality, without allocating the
                // delivery portion twice or discarding its unused remainder.
                if(reserved.Bags<0||reserved.Retainers<0||(long)reserved.Bags+reserved.Retainers>rootDemand.GetValueOrDefault(id)||
                    reserved.Bags>bags.GetValueOrDefault(id)||reserved.Retainers>retainers.GetValueOrDefault(id))
                    throw new InvalidOperationException("Stock changed for "+e.Name+"; refresh materials before preparing.");
                var ingredientNeed=Math.Max(0,need-rootDemand.GetValueOrDefault(id));
                var extraBags=Math.Min(ingredientNeed,Math.Max(0,bags.GetValueOrDefault(id)-reserved.Bags));
                var extraRetainers=Math.Min(ingredientNeed-extraBags,Math.Max(0,retainers.GetValueOrDefault(id)-reserved.Retainers));
                bag=checked(reserved.Bags+extraBags);ret=checked(reserved.Retainers+extraRetainers);
            }
            var remaining=need-bag-ret;var recipe=chosen[id];var made=0;
            if(remaining>0&&recipe!=null){
                var count=checked((remaining+recipe.Yield-1)/recipe.Yield);made=checked(count*recipe.Yield);
                crafts[id]=new(recipe.Id,id,e.Name,count,recipe.Yield);
                foreach(var i in recipe.Ingredients){demand[i.ItemId]=checked(demand.GetValueOrDefault(i.ItemId)+count*i.Quantity);if(!used.TryGetValue(i.ItemId,out var parents))used[i.ItemId]=parents=[];parents[e.Name]=checked(parents.GetValueOrDefault(e.Name)+count*i.Quantity);}
            }
            rows[id]=new(id,e.Name,need,bag,ret,made,recipe==null?remaining:0,complete,[],bag==need?PreparationCoverage.Bags:bag+ret==need?PreparationCoverage.Retainers:PreparationCoverage.Craftable){
                IsRaw=recipe==null,Available=(long)Math.Max(0,bags.GetValueOrDefault(id))+Math.Max(0,retainers.GetValueOrDefault(id))};
        }
        // Children precede parents: shortages propagate through every affected recipe.
        foreach(var id in order){if(!rows.TryGetValue(id,out var row))continue;
            var blocked=row.Missing>0||(crafts.ContainsKey(id)&&chosen[id]!.Ingredients.Any(i=>rows.TryGetValue(i.ItemId,out var child)&&child.Coverage is PreparationCoverage.Missing or PreparationCoverage.Incomplete));
            var missingIngredients=crafts.ContainsKey(id)?chosen[id]!.Ingredients
                .SelectMany(i=>rows.TryGetValue(i.ItemId,out var child)?child.Missing>0?new[]{child.Name}:child.MissingIngredients:Array.Empty<string>())
                .Distinct().Order().ToArray():Array.Empty<string>();
            rows[id]=row with{UsedFor=used.TryGetValue(id,out var parents)?parents.Keys.Order().ToArray():["Requested output"],MissingIngredients=missingIngredients,Coverage=blocked?(complete?PreparationCoverage.Missing:PreparationCoverage.Incomplete):row.Coverage};
        }
        foreach(var id in rows.Keys.ToArray()){
            var sources=new List<PreparationUse>();
            var direct=roots.FirstOrDefault(e=>e.ItemId==id);
            if(direct!=null)sources.Add(new("Workshop / requested output",direct.Quantity));
            if(used.TryGetValue(id,out var parents))sources.AddRange(parents.OrderBy(e=>e.Key).Select(e=>new PreparationUse(e.Key,e.Value)));
            rows[id]=rows[id] with{DemandSources=sources.ToArray(),RequestedQuantity=direct?.Quantity??0};
        }
        return new(rows.Values.ToArray(),order.Where(crafts.ContainsKey).Select(id=>crafts[id]).ToArray(),rows.Values.Where(r=>r.Retainers>0).Select(r=>new RetrievalEntry(r.ItemId,r.Name,r.Retainers)).ToArray(),rows.Values.Where(r=>r.Missing>0).Select(r=>new RetrievalEntry(r.ItemId,r.Name,r.Missing)).ToArray());
    }
}

// Upgrade selections are separate from the editable project list. They never
// dispatch a vessel, pin a build, authorize a delivery or create stock.
public sealed record WorkshopFitSelection(string Fc,string Name,int Slot,uint Registration,ushort[] Fitted,ushort[] Target);
public sealed record WorkshopSpareSelection(string Fc,string Company,string Operator,uint[] Need,bool Included,bool Estimate)
{
    public string Recipient {get;init;}="";
    public uint[] Held {get;init;}=[];
}
public sealed record WorkshopUpgradeBatch(DateTimeOffset At,WorkshopFitSelection[] Fits,WorkshopSpareSelection[] Companies,
    RetrievalEntry[] Originals,RetrievalEntry[] Upgrades,RetrievalEntry[] Spares);
// Previously saved batches were always automatic. Keep that as the default
// for existing checkpoints. Manual turn-ins never grant permission to craft.
public enum WorkshopBatchFollowUp { Artisan, Stop, Withdraw }

// Keep durable facts only. Re-read the current phase and inventory on resume.
public sealed class WorkshopBatchCheckpoint
{
    public ulong Character {get;set;}
    public ulong Company {get;set;}
    public uint World {get;set;}
    public string House {get;set;}="";
    public string Queue {get;set;}="";
    public string Stage {get;set;}="";
    public WorkshopBatchFollowUp FollowUp {get;set;}
    public int Start {get;set;}
    public int End {get;set;}
    public int Completed {get;set;}
    public int FrameBases {get;set;}
    public bool Automatic {get;set;}
    public bool Quick {get;set;}
    public bool VerifyFrames {get;set;}
    public bool SplitRun {get;set;}
    public bool SplitPreparation {get;set;}
    public bool SplitReturning {get;set;}
    public WorkshopMaterialFloor[] SplitReturnStock {get;set;}=[];
    public WorkshopMaterialFloor[] SplitDeposited {get;set;}=[];
    public bool SplitStopAfter {get;set;}
    public string SplitThroughGroup {get;set;}="";
    public int SplitWaves {get;set;}
    // Optional UI hint only. Older checkpoints can resume without an estimate.
    public int? SplitEstimatedLoads {get;set;}
    public int? SplitLaterCrafts {get;set;}
    public int SplitAheadLoads {get;set;}
    public int SplitWaveLimit {get;set;}=int.MaxValue;
    public int SplitTurnLimit {get;set;}=int.MaxValue;
    public int Quality {get;set;}
    public int Reserve {get;set;}
    public RetrievalEntry[] Items {get;set;}=[];
    public RetrievalEntry[] Remaining {get;set;}=[];
    public int Lists {get;set;}
    public int ListId {get;set;}
    public int ListPosition {get;set;}
    public uint[] RecipeIds {get;set;}=[];
    public int[] Counts {get;set;}=[];
    public RetrievalEntry[] Outputs {get;set;}=[];
    public WorkshopMaterialFloor[] MaterialFloors {get;set;}=[];
    public Dictionary<uint,int> FrameCoverage {get;set;}=[];
    public long LastCrafts {get;set;}=long.MaxValue;

    internal static WorkshopBatchCheckpoint Capture(WorkshopQueueSave queue,uint world,ulong company,
        int start,int end,int quality,int reserve,string stage,RetrievalEntry[] remaining,
        WorkshopBatchFollowUp followUp=WorkshopBatchFollowUp.Artisan)=>new()
    {
        Character=queue.Character,Company=company,World=world,House=queue.House,Queue=queue.Name,
        Stage=stage,FollowUp=followUp,Start=start,End=end,Completed=queue.Completed,FrameBases=queue.FrameBases,
        Automatic=queue.AutoFrames,Quick=queue.QuickSynthesisAll,Quality=quality,Reserve=reserve,
        SplitThroughGroup=queue.SplitThroughGroup,Items=queue.Items.ToArray(),Remaining=remaining.ToArray()
    };

    internal static bool WaitingForTurnIn(WorkshopQueueSave queue,int end)=>
        queue.Completed<end || queue.Completed==end && !WorkshopQueueBook.CanSwitch(queue);

    internal int Left=>Math.Max(0,End-Completed);

    internal bool Matches(WorkshopQueueSave queue,ulong character,uint world,ulong company)=>
        Character!=0 && Character==character && Character==queue.Character && World!=0 && World==world &&
        (queue.World==0 || queue.World==world) && (Company==0 || Company==company) &&
        House==queue.House && Queue==queue.Name && Completed==queue.Completed && FrameBases==queue.FrameBases &&
        Automatic==queue.AutoFrames && Quick==queue.QuickSynthesisAll && Items.SequenceEqual(queue.Items) &&
        Quality is >=0 and <=2 && Reserve is >=0 and <=30 && Start>=0 && Enum.IsDefined(FollowUp) &&
        (!SplitReturning || SplitPreparation && Stage=="Review" && ListId==0) &&
        (End>Start || End==Start && Stage=="TurnIn" && FollowUp==WorkshopBatchFollowUp.Stop && queue.PendingCollection==0 && queue.ReadyToCollect==0) &&
        Completed>=Start && Completed<=End && End<=Items.Sum(e=>e.Quantity) &&
        (Stage=="TurnIn" || FollowUp==WorkshopBatchFollowUp.Artisan && Completed==Start && Stage is "Crafting" or "Review" or "Travel" or "Storage");
}
public sealed class WorkshopQueueSave
{
    public string LibraryId {get;set;}="";
    public WorkshopSplitPause? SplitPause {get;set;}
    public WorkshopBatchCheckpoint? BatchCheckpoint {get;set;}
    public string Name {get;set;}="Main";
    public bool QuickSynthesisAll {get;set;}
    public int MaterialBufferPercent {get;set;}=5;
    // Inclusive terminal group. Older saves and unrestricted runs use all remaining groups.
    public string SplitThroughGroup {get;set;}="";
    public bool SplitGcVisit {get;set;}
    public WorkshopUpgradeBatch[] UpgradeBatches {get;set;}=[];
    // Old queues wrote AutoFrames=false on every clear. Only an explicit
    // character opt-out can disable frames, including after a config reload.
    public bool AutoFramesDisabled {get;set;}
    [System.Text.Json.Serialization.JsonIgnore,Newtonsoft.Json.JsonIgnore]
    public bool AutoFrames {get=>!AutoFramesDisabled;set=>AutoFramesDisabled=!value;}
    public int FrameBases {get;set;}
    public ulong Character {get;set;}
    public uint World {get;set;}
    public string House {get;set;}="";
    public RetrievalEntry[] Items {get;set;}=[];
    public int Completed {get;set;}
    public uint ReadyToCollect {get;set;}
    public uint PendingDeposit {get;set;}
    public int DepositInFlight {get;set;}
    public uint PendingCollection {get;set;}
    public int CollectionBefore {get;set;}
}
// A trip belongs to one explicit Start request. An idle travel controller alone
// cannot distinguish a successful workshop entry from cancellation or failure.
internal enum WorkshopJourneyStep { Depart, Wait, Stop, Resume }
internal sealed class WorkshopJourney(WorkshopQueueSave queue, uint world, ulong company, int batchCount)
{
    internal WorkshopQueueSave Queue { get; } = queue;
    internal int BatchCount { get; } = batchCount;
    internal bool SplitReturn { get; init; }
    private readonly ulong characterId = queue.Character, companyId = company;
    private readonly uint worldId = world;
    private readonly RetrievalEntry[] items = queue.Items;
    private readonly int completed = queue.Completed;
    private bool started, confirmed;

    internal bool Matches(WorkshopQueueSave? selected, ulong character, uint world, ulong company) =>
        ReferenceEquals(selected, Queue) && Queue.Character == characterId && characterId == character &&
        worldId == world && (companyId == 0 || company == 0 || companyId == company) &&
        ReferenceEquals(items, Queue.Items) && completed == Queue.Completed;

    internal void Depart() => started = true;
    internal void ConfirmArrival() => confirmed = started;
    internal WorkshopJourneyStep Step(bool ownTrip, bool verifiedInside) =>
        !started ? WorkshopJourneyStep.Depart : ownTrip ? WorkshopJourneyStep.Wait :
        !confirmed ? WorkshopJourneyStep.Stop : verifiedInside ? WorkshopJourneyStep.Resume : WorkshopJourneyStep.Wait;
}
internal sealed record WorkshopSupply(uint ItemId,string Name,int SetSize,int SetsRequired,int SetsDelivered=0)
{
    internal int RemainingSets=>Math.Max(0,SetsRequired-SetsDelivered);
    internal int RemainingQuantity=>checked(RemainingSets*SetSize);
}
internal sealed record WorkshopComponent(string Name,int Length);
internal sealed record WorkshopProject(uint Sequence,uint ItemId,string Name,WorkshopSupply[][] Phases,uint Category=0,uint CraftType=0)
{
    internal WorkshopComponent[] Components {get;init;}=[];
    internal string Singular {get;init;}="";
}
internal sealed record WorkshopPhase(uint ItemId,int Phase,int TotalPhases,WorkshopSupply[] Rows)
{
    internal string ResultSingular {get;init;}="";
}
// The empty fabrication station can reopen after the item receipt. Keep
// checking during the approach in case it arrives after the initial delay.
internal sealed class WorkshopStationExit
{
    private DateTimeOffset clearSince, nextClose;

    internal static int ExitIndex(IReadOnlyList<string> choices) =>
        choices is ["View company crafting log.", "Nothing."] ? 1 : -1;

    internal bool Ready(DateTimeOffset now, bool occupied)
    {
        if (occupied) { clearSince=default; return false; }
        if (clearSince==default) clearSince=now;
        return now-clearSince >= TimeSpan.FromMilliseconds(1500);
    }

    internal bool TryClose(DateTimeOffset now)
    {
        if (now<nextClose) return false;
        nextClose=now.AddMilliseconds(750);
        return true;
    }
}

internal static class WorkshopPolicy
{
    // A queued deposit is only an intention. Once a transfer has been submitted
    // its receipt must be verified, even if the user then turns entrusting off.
    internal static bool ReleaseDisabledDeposit(WorkshopQueueSave queue, bool enabled)
    {
        if (enabled || queue.PendingDeposit == 0 || queue.DepositInFlight != 0) return false;
        queue.PendingDeposit = 0;
        return true;
    }

    internal static bool CanDeposit(WorkshopQueueSave queue, bool enabled) =>
        enabled && queue.PendingDeposit != 0 && queue.DepositInFlight == 0;

    internal static bool Collect(WorkshopQueueSave queue, bool deposit)
    {
        if (queue.PendingCollection == 0)
            throw new InvalidOperationException("No finished project is awaiting collection.");
        if (queue.DepositInFlight != 0 || deposit && queue.PendingDeposit != 0)
            throw new InvalidOperationException("Review the previous deposit in Workshop options before resuming.");
        ReleaseDisabledDeposit(queue, deposit);
        queue.SplitPause=null;
        queue.Completed++;
        if (queue.FrameBases > 0) queue.FrameBases--;
        else if (deposit) queue.PendingDeposit = queue.PendingCollection;
        queue.PendingCollection = queue.ReadyToCollect = 0;
        return CanDeposit(queue, deposit);
    }

    // Queue mode chooses the delivery algorithm. Only live work owns the
    // workshop, including the intervals spent walking or collecting materials.
    internal static bool InProgress(bool running,int combinedStage,bool withdrawing,bool frames)=>
        running || combinedStage!=0 || withdrawing || frames;

    internal static void BindForRun(WorkshopQueueSave queue,uint world,string house)
    {
        if(world==0||string.IsNullOrEmpty(house))throw new InvalidOperationException("Enter the company workshop to run this queue.");
        if(queue.House.Length==0){queue.World=world;queue.House=house;return;}
        if(queue.World!=world||queue.House!=house)throw new InvalidOperationException("Return to the workshop where this queue was started.");
    }
    internal static int MinimumRemaining(WorkshopQueueSave queue,int index)
    {
        var before=queue.Items.Take(index).Sum(e=>e.Quantity);
        var first=before<=queue.Completed&&queue.Completed<before+queue.Items[index].Quantity;
        return first&&(queue.ReadyToCollect!=0||queue.PendingCollection!=0)?1:0;
    }
    internal static void EditRemaining(WorkshopQueueSave queue,int index,int remaining)
    {
        if(index<0||index>=queue.Items.Length)throw new ArgumentOutOfRangeException(nameof(index));
        var entry=queue.Items[index];var before=queue.Items.Take(index).Sum(e=>e.Quantity);
        var done=Math.Clamp(queue.Completed-before,0,entry.Quantity);
        if(remaining<MinimumRemaining(queue,index)||remaining<0)throw new InvalidOperationException("Collect the pending part before removing its final copy.");
        if((long)queue.Items.Sum(e=>e.Quantity)-entry.Quantity+done+remaining>999)throw new InvalidOperationException("Queue is limited to 999 projects.");
        if(remaining!=entry.Quantity-done && before<queue.Completed+queue.FrameBases && before+entry.Quantity>queue.Completed)
            queue.FrameBases=0;
        // A fully completed row is in the immutable receipt prefix. New copies
        // belong after the unfinished work, or later completed rows would shift.
        if(done==entry.Quantity&&remaining>0){queue.Items=[..queue.Items,entry with{Quantity=remaining}];return;}
        queue.Items=queue.Items.Select((e,i)=>i==index?e with{Quantity=done+remaining}:e).Where(e=>e.Quantity>0).ToArray();
    }
    internal static bool MatchesProject(uint sequence,uint itemId,WorkshopProject project)=>sequence==project.Sequence&&itemId==project.ItemId;
    internal static (RetrievalEntry[] Items,RetrievalQuality Quality)[] WithdrawalBatches(RetrievalEntry[] nq,RetrievalEntry[] hq,int filter)
    {
        if(filter is <0 or >2)throw new ArgumentException("Unknown quality filter.");
        var result=new List<(RetrievalEntry[],RetrievalQuality)>();
        if(filter!=2&&nq.Length>0)result.Add((nq,RetrievalQuality.NqOnly));
        if(filter!=1&&hq.Length>0)result.Add((hq,RetrievalQuality.HqOnly));
        return result.ToArray();
    }
    internal static int ClearCompleted(WorkshopQueueSave queue,int? row=null)
    {
        // Completed counts individual copies from the start of the queue. Always
        // use the original count while walking rows, even for a single-row edit.
        if(queue.Completed<=0)return 0;
        var remainingDone=queue.Completed;
        var removed=0;
        var kept=new List<RetrievalEntry>(queue.Items.Length);
        for(int i=0;i<queue.Items.Length;i++){
            var entry=queue.Items[i];
            var done=Math.Min(remainingDone,entry.Quantity);
            remainingDone-=done;
            if(done==0 || row.HasValue && row.Value!=i){kept.Add(entry);continue;}
            removed+=done;
            if(done<entry.Quantity)kept.Add(entry with{Quantity=entry.Quantity-done});
        }
        if(removed==0)return 0;
        queue.Items=kept.ToArray();
        queue.Completed-=removed;
        // A collected part can still be waiting to go into this workshop's chest.
        if(kept.Count==0 && queue.PendingDeposit==0 && queue.PendingCollection==0 && queue.ReadyToCollect==0)
            Clear(queue,0,"");
        return removed;
    }
    internal static void Clear(WorkshopQueueSave queue,uint world,string house)
    {
        queue.BatchCheckpoint=null;queue.SplitPause=null;
        queue.FrameBases=0;queue.UpgradeBatches=[];queue.SplitThroughGroup="";queue.SplitGcVisit=false;
        queue.Items=[];queue.Completed=0;queue.PendingCollection=0;queue.ReadyToCollect=0;queue.CollectionBefore=0;queue.PendingDeposit=0;queue.DepositInFlight=0;
        queue.World=world;queue.House=house;
    }
    internal static string NormalizePrompt(string text)=>string.Join(" ",text.Split((char[]?)null,StringSplitOptions.RemoveEmptyEntries));
    internal static bool ContributionPrompt(string prompt,int quantity,string name,string plural,string singular="")
    {
        if(quantity<=0)return false;
        prompt=NormalizePrompt(prompt);
        bool Matches(string amount,string item)=>item.Length>0&&string.Equals(prompt,
            $"Contribute {amount} {item} to the company project?",StringComparison.OrdinalIgnoreCase);
        // The game uses an article for one frame, and can include a unit in the sheet noun.
        // Match the complete noun so a hull can never stand in for its frame or vice versa.
        bool Single(string item)=>Matches("a",item)||Matches("an",item)||Matches("1",item);
        name=NormalizePrompt(name);
        if(quantity==1)return Single(name)||Single(NormalizePrompt(singular));
        var count=quantity.ToString(System.Globalization.CultureInfo.InvariantCulture);
        return Matches(count,name)||Matches(count,NormalizePrompt(plural));
    }
    internal static (bool Hq,int Quantity)? Restock(WorkshopSupply row,int nq,int hq,int rn,int rh,int filter)
    {
        if(row.SetSize<=0||row.RemainingSets<=0||filter is <0 or >2)return null;
        foreach(var high in new[]{false,true}){
            if(high&&filter==1||!high&&filter==2)continue;
            var held=high?hq:nq;var stock=high?rh:rn;
            var sets=Math.Min(row.RemainingSets,(held+stock)/row.SetSize);
            var take=sets*row.SetSize-held;
            if(sets>0&&take>0&&take<=stock)return (high,take);
        }
        return null;
    }
    internal static bool PreferRecordedChest(int needed,int retainers,int chest,float chestDistance,float bellDistance)=>
        needed>0&&chest>0&&float.IsFinite(chestDistance)&&(retainers<needed||chest>=needed&&chestDistance<=bellDistance);
    internal static bool DepositReceived(int before,int after,int remaining)=>before>0&&after==before-1&&remaining==0;
    internal static bool StationNearby(float distanceSquared)=>float.IsFinite(distanceSquared)&&distanceSquared>=0&&distanceSquared<=36;
    // Components can restart at 1/3 or 1/1. Always expose the project-wide
    // index to planning, receipts, scene recovery and the collection gate.
    internal static WorkshopPhase? ResolvePhase(WorkshopPhase live,WorkshopProject project,string label)
    {
        if(!Valid(live)||project.ItemId!=live.ItemId)return null;
        if(project.Components.Length<=1)return live with{ResultSingular=project.Singular};
        var part=label[(label.LastIndexOfAny([':','：'])+1)..].Trim();
        bool known=part.Length!=0 && project.Components.Any(c=>string.Equals(c.Name,part,StringComparison.OrdinalIgnoreCase));
        int offset=0,found=-1;
        foreach(var component in project.Components)
        {
            if(component.Length<=0 || component.Length>project.Phases.Length-offset)return null;
            int local=live.TotalPhases==project.Phases.Length ? live.Phase-offset :
                live.TotalPhases==component.Length ? live.Phase : -1;
            if(local>=0 && local<component.Length &&
                (!known || string.Equals(part,component.Name,StringComparison.OrdinalIgnoreCase)) &&
                SameSupplies(live.Rows,project.Phases[offset+local]))
            {
                // Several exteriors have identical window and fence materials.
                // Wait for the component label instead of choosing the first.
                if(found>=0)return null;
                found=offset+local;
            }
            offset+=component.Length;
        }
        return found<0 || offset!=project.Phases.Length ? null :
            live with{Phase=found,TotalPhases=offset,ResultSingular=project.Singular};
    }

    private static bool SameSupplies(WorkshopSupply[] live,WorkshopSupply[] recipe)
    {
        if(live.Length!=recipe.Length)return false;
        // Match one-to-one without rearranging the native callback indices.
        int used=0;
        foreach(var row in live)
        {
            int i=0;
            for(;i<recipe.Length;i++)
                if((used&(1<<i))==0 && recipe[i].ItemId==row.ItemId && recipe[i].SetSize==row.SetSize &&
                    recipe[i].SetsRequired==row.SetsRequired)break;
            if(i==recipe.Length)return false;
            used|=1<<i;
        }
        return true;
    }

    internal static bool RecordCompletion(WorkshopQueueSave queue,WorkshopPhase phase)
    {
        if(queue.ReadyToCollect!=0 && queue.ReadyToCollect!=phase.ItemId)return false;
        uint ready=phase.Phase==phase.TotalPhases-1 && phase.Rows.All(r=>r.RemainingSets==0) ? phase.ItemId : 0;
        if(queue.ReadyToCollect==ready)return false;
        queue.ReadyToCollect=ready;
        return true;
    }

    internal static bool ProjectPrompt(string prompt,string name,string singular,bool collect)
    {
        bool Match(string item)=>item.Length!=0 && (collect
            ? string.Equals(prompt,$"Retrieve the {item} from the company workshop?",StringComparison.OrdinalIgnoreCase)
            : string.Equals(prompt,$"Craft a {item}?",StringComparison.OrdinalIgnoreCase) ||
              string.Equals(prompt,$"Craft an {item}?",StringComparison.OrdinalIgnoreCase));
        return Match(name)||Match(singular);
    }

    internal static bool FinalDeliveryMenuReceipt(WorkshopPhase before,WorkshopSupply supply,int bagBefore,int bagNow,IEnumerable<string> choices)
    {
        if(supply.RemainingSets!=1||bagNow!=bagBefore-supply.SetSize||!before.Rows.Contains(supply)||before.Rows.Any(r=>r.ItemId!=supply.ItemId&&r.RemainingSets!=0))return false;
        return choices.Any(s=>before.Phase<before.TotalPhases-1
            ?s.StartsWith("Advance to the next phase of production.",StringComparison.Ordinal)
            :s.StartsWith("Complete the construction of the ",StringComparison.Ordinal));
    }
    internal static bool MenuArrived(bool phaseReady,bool bookReady,bool menuReady,bool sameMenu)=>phaseReady||bookReady||menuReady&&!sameMenu;
    internal static bool PrioritizeActive(WorkshopQueueSave queue,uint item)
    {
        if(Next(queue)?.ItemId==item)return true;
        if(queue.PendingCollection!=0||queue.ReadyToCollect!=0)return false;
        var expanded=queue.Items.SelectMany(e=>Enumerable.Repeat(e with{Quantity=1},e.Quantity)).ToList();
        var index=expanded.FindIndex(Math.Clamp(queue.Completed,0,expanded.Count),WorkshopPartPlan.GroupLength(queue),e=>e.ItemId==item);
        if(index<0)return false;
        var active=expanded[index];expanded.RemoveAt(index);expanded.Insert(queue.Completed,active);
        var packed=new List<RetrievalEntry>();
        foreach(var e in expanded){if(packed.Count>0&&(packed[^1] with{Quantity=1})==e)packed[^1]=packed[^1] with{Quantity=packed[^1].Quantity+1};else packed.Add(e);}
        queue.Items=packed.ToArray();return true;
    }
    internal static int CompleteSets(int nq,int hq,int size)=>size>0?Math.Max(0,nq)/size+Math.Max(0,hq)/size:0;
    internal static (int Nq,int Hq) Supplements(int nq,int hq,int size,int sets)
    {
        if(size<1||sets<0)throw new ArgumentException("Invalid workshop set.");
        var missing=Math.Max(0,sets-CompleteSets(nq,hq,size));
        return missing==0?(0,0):(checked(missing*size-Math.Max(0,nq)%size),checked(missing*size-Math.Max(0,hq)%size));
    }
    internal static bool? PickerQuality(int nqOption,int hqOption,bool preferHq,int mode)
    {
        bool nq=nqOption>=0 && mode!=2;
        bool hq=hqOption>=0 && mode!=1;
        if(preferHq && hq)return true;
        if(nq)return false;
        return hq ? true : null;
    }

    internal static bool? ChooseHq(int nq,int hq,int size)=>size<1?null:nq>=size?false:hq>=size?true:null;
    internal static bool ManualRequestMatches(WorkshopPhase phase,uint project,int index,uint item,int quantity)=>
        Valid(phase)&&phase.ItemId==project&&index>=0&&index<phase.Rows.Length&&
        phase.Rows[index].RemainingSets>0&&phase.Rows[index].ItemId==item&&phase.Rows[index].SetSize==quantity;
    internal static bool Valid(WorkshopPhase p)=>p.ItemId>0&&p.TotalPhases is >0 and <=12&&p.Phase>=0&&p.Phase<p.TotalPhases&&p.Rows.Length is >0 and <=12&&p.Rows.All(r=>r.ItemId>0&&r.SetSize is >0 and <=999&&r.SetsRequired is >0 and <=99&&r.SetsDelivered>=0&&r.SetsDelivered<=r.SetsRequired);
    internal static RetrievalEntry? Next(WorkshopQueueSave q)=>q.Items.SelectMany(e=>Enumerable.Repeat(e with{Quantity=1},e.Quantity)).Skip(q.Completed).FirstOrDefault();
}
