using System.Text.Json;
namespace EquinoxCompanion;

public enum RetrievalQuality { Any, NqOnly, HqOnly }
public enum RetrievalMode { FinalItems, AllMaterials, CompletedItems, DirectIngredients }
public enum WorkshopPurpose { General, FrameOriginal, Registration, Upgrade, WeeklySpare }
public sealed record RetrievalEntry(uint ItemId, string Name, int Quantity, uint RecipeId = 0, bool ReadyMaterial = false)
{
    // Old queues and ordinary retrieval lists have no workshop assignment.
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public WorkshopPurpose Purpose {get;init;}
    public string WorkshopGroup {get;init;}="";
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public bool ExtraFrameOriginal {get;init;}
}
public sealed record RetrievalPreset(string Name, RetrievalEntry[] Items, int Multiplier = 1, bool IncludesSubcrafts = false, bool ArtisanPreset = false, RetrievalMode Mode = RetrievalMode.CompletedItems, Dictionary<uint,uint>? RecipeChoices = null, RetrievalQuality Quality = RetrievalQuality.Any, ulong DestinationRetainer = 0, uint[]? SendCategories = null, EntrustSelection? Entrust = null, string PlanId = "", int CategoryWithdrawQuantity = 1, int CategoryKeepQuantity = 0, bool? FilterPlanCategories = null);
internal sealed record RetrievalRecipe(uint Id,uint ItemId,int Yield,RetrievalEntry[] Ingredients,string Job);
internal sealed record RetrievalPreview(uint ItemId,string Name,int Required,int Held,int? Available,int RecordedAvailable=0)
{
    public int Need=>Math.Max(0,Required-Held);
    public int? Missing=>Need<=RecordedAvailable?0:Available.HasValue?Math.Max(0,Need-Available.Value):null;
}
internal sealed class RetrievalRecipeChoiceException(uint itemId,string name):ArgumentException("Choose the recipe to use for "+name+"."){internal uint ItemId=>itemId;}
internal static class RetainerRetrieval
{
    internal sealed record ArtisanLists(RetrievalPreset[] Lists, string[] Warnings);
    internal static ArtisanLists ReadArtisan(string json, IReadOnlyDictionary<uint,RetrievalRecipe> recipes, IReadOnlyDictionary<uint,string> names)
    {
        using var doc=JsonDocument.Parse(json,new JsonDocumentOptions{AllowTrailingCommas=true,CommentHandling=JsonCommentHandling.Skip});
        var root=doc.RootElement;
        if(root.ValueKind==JsonValueKind.Object&&root.TryGetProperty("Payload",out var payload)&&payload.ValueKind==JsonValueKind.Object)root=payload;
        var lists=root;
        if(root.ValueKind!=JsonValueKind.Array&&!root.TryGetProperty("NewCraftingLists",out lists))throw new IOException("This Artisan file has no saved crafting lists (NewCraftingLists).");
        static JsonElement Array(JsonElement value)=>value.ValueKind==JsonValueKind.Object&&value.TryGetProperty("$values",out var values)?values:value;
        var result=new List<RetrievalPreset>();var warnings=new List<string>();
        foreach(var list in Array(lists).EnumerateArray())
        {
            var name=list.TryGetProperty("Name",out var n)?n.GetString()??"Artisan list":"Artisan list";
            try
            {
                var entries=new List<RetrievalEntry>();
                foreach(var item in Array(list.GetProperty("Recipes")).EnumerateArray())
                {
                    if(item.TryGetProperty("ListItemOptions",out var options)&&options.ValueKind==JsonValueKind.Object&&options.TryGetProperty("Skipping",out var skip)&&skip.ValueKind==JsonValueKind.True)continue;
                    var id=item.GetProperty("ID").GetUInt32();var count=item.GetProperty("Quantity").GetInt32();if(count<=0)continue;
                    if(!recipes.TryGetValue(id,out var recipe))throw new IOException("unknown recipe "+id);
                    entries.Add(new(recipe.ItemId,names.GetValueOrDefault(recipe.ItemId,"Item "+recipe.ItemId),checked(count*recipe.Yield),id));
                }
                // Equivalent job recipes can produce the same item. Finished retrieval needs the total,
                // while material expansion still checks ambiguity if no unique recipe was chosen.
                var merged=entries.GroupBy(e=>e.ItemId).Select(g=>new RetrievalEntry(g.Key,g.First().Name,checked(g.Sum(e=>e.Quantity)),g.Select(e=>e.RecipeId).Distinct().Count()==1?g.First().RecipeId:0));
                result.Add(new(name,Combine(merged),Mode:RetrievalMode.DirectIngredients));
            }
            catch(Exception e) when(e is IOException or InvalidOperationException or KeyNotFoundException or FormatException or OverflowException or ArgumentException)
            {warnings.Add(name+": "+e.Message);}
        }
        return new(result.ToArray(),warnings.ToArray());
    }
    internal static bool AllowsQuality(bool hq,RetrievalQuality quality)=>quality==RetrievalQuality.Any||(quality==RetrievalQuality.HqOnly)==hq;
    internal static bool IsRetainerStorage(ulong container)=>container is >=10000 and <=10006 or 12001;
    internal const int MaxQuantity=1_000_000;
    // The catalogue defines the item set. Adding a whole search result never
    // increases amounts already in the plan. Repeated workshop materials still
    // combine across projects in the new batch.
    internal static RetrievalEntry[] Additions(IEnumerable<RetrievalEntry> current,IEnumerable<RetrievalEntry> matches)
    {
        var existing=current.Select(e=>e.ItemId).ToHashSet();
        return matches.Where(e=>!existing.Contains(e.ItemId)).ToArray();
    }
    internal static RetrievalEntry[] Combine(IEnumerable<RetrievalEntry> entries)
    {
        var result=new Dictionary<uint,RetrievalEntry>();
        foreach(var e in entries){if(e.ItemId==0||e.Quantity is <1 or >MaxQuantity)throw new ArgumentException("Invalid item or quantity.");
            if(result.TryGetValue(e.ItemId,out var old)){if(old.RecipeId!=0&&e.RecipeId!=0&&old.RecipeId!=e.RecipeId)throw new ArgumentException("Choose one recipe for "+e.Name);result[e.ItemId]=old with {Quantity=checked(old.Quantity+e.Quantity),RecipeId=old.RecipeId==0?e.RecipeId:old.RecipeId,ReadyMaterial=old.ReadyMaterial&&e.ReadyMaterial};}
            else result[e.ItemId]=e;
            if(result[e.ItemId].Quantity>MaxQuantity)throw new ArgumentException($"Requested quantity for {e.Name} exceeds {MaxQuantity:N0}.");}
        return result.Values.ToArray();
    }
    internal static RetrievalPreview[] Preview(RetrievalEntry[] plan,IReadOnlyDictionary<uint,int>? bags,
        IEnumerable<(uint Item,int Quantity,bool Hq)> stock,RetrievalQuality quality,bool complete)
    {
        var totals=new Dictionary<uint,int>();
        foreach(var row in stock)
            if(AllowsQuality(row.Hq,quality))
                totals[row.Item]=checked(totals.GetValueOrDefault(row.Item)+row.Quantity);
        var result=new RetrievalPreview[plan.Length];
        for(int i=0;i<plan.Length;i++){
            var entry=plan[i];
            int count=totals.GetValueOrDefault(entry.ItemId);
            result[i]=new(entry.ItemId,entry.Name,entry.Quantity,bags?.GetValueOrDefault(entry.ItemId)??0,
                complete?count:null,count);
        }
        return result;
    }
    internal sealed record CraftStep(uint RecipeId,uint ItemId,string Name,int Crafts,int Yield);
    internal sealed record CraftPlan(RetrievalEntry[] Materials,CraftStep[] Steps);
    internal static RetrievalRecipe? Recipe(RetrievalEntry e,IReadOnlyDictionary<uint,RetrievalRecipe[]> recipes)
    {
        if(!recipes.TryGetValue(e.ItemId,out var choices)||choices.Length==0){if(e.RecipeId!=0)throw new ArgumentException("Saved recipe is unavailable for "+e.Name+". Choose a current recipe.");return null;}
        var same=choices.Select(x=>x.Yield+"|"+string.Join(";",x.Ingredients.OrderBy(i=>i.ItemId).Select(i=>i.ItemId+":"+i.Quantity))).Distinct().Count()==1;
        // Job alternatives using identical ordinary materials may differ only in crystal type.
        // Keep the chosen recipe's actual crystals; genuinely different material recipes need a choice.
        var jobAlternates=choices.All(x=>x.Ingredients.Any(i=>i.ItemId>19))&&choices.Select(x=>x.Yield+"|"+string.Join(";",x.Ingredients.Where(i=>i.ItemId>19).OrderBy(i=>i.ItemId).Select(i=>i.ItemId+":"+i.Quantity))).Distinct().Count()==1;
        var r=e.RecipeId!=0?choices.FirstOrDefault(r=>r.Id==e.RecipeId):(same||jobAlternates)?choices.OrderBy(x=>x.Id).First():null;
        return r??throw new RetrievalRecipeChoiceException(e.ItemId,e.Name);
    }
    internal static RetrievalEntry[] Requested(IEnumerable<RetrievalEntry> entries,int multiplier,bool includesSubcrafts,IReadOnlyDictionary<uint,RetrievalRecipe[]> recipes)
    {
        if(multiplier is <1 or >MaxQuantity)throw new ArgumentException("Multiplier must be 1–1,000,000.");
        var listed=Combine(entries.Select(e=>e with{Quantity=e.Quantity is <1 or >MaxQuantity || (long)e.Quantity*multiplier>MaxQuantity ? throw new ArgumentException($"Requested quantity for {e.Name} must be between 1 and {MaxQuantity:N0}.") : e.Quantity*multiplier}));
        if(!includesSubcrafts)return listed;
        // Explicit opt-in: listed intermediate outputs are consumed by the other listed recipes.
        // Preserve any surplus as a requested output; do not infer intent from a list title.
        var consumed=new Dictionary<uint,int>();
        foreach(var e in listed){var r=Recipe(e,recipes);if(r is null)continue;if(r.Yield<1)throw new ArgumentException("Invalid recipe yield.");
            var crafts=checked((e.Quantity+r.Yield-1)/r.Yield);
            foreach(var i in r.Ingredients)consumed[i.ItemId]=checked(consumed.GetValueOrDefault(i.ItemId)+i.Quantity*crafts);}
        var outputs=listed.Select(e=>e with{Quantity=Math.Max(0,e.Quantity-consumed.GetValueOrDefault(e.ItemId))}).Where(e=>e.Quantity>0).ToArray();
        if(listed.Length>0&&outputs.Length==0)throw new ArgumentException("No final outputs remain. Check the list and its subcraft option.");
        return outputs;
    }
    internal static RetrievalEntry[] WorkshopTurnIns(IEnumerable<RetrievalEntry> entries,IReadOnlyDictionary<uint,RetrievalEntry[]> projects)
    {
        var expanded=new List<RetrievalEntry>();
        foreach(var e in entries)
        {
            if(projects.TryGetValue(e.ItemId,out var supplies))
            {
                if(supplies.Length==0)throw new ArgumentException("Workshop requirements unavailable for "+e.Name);
                expanded.AddRange(supplies.Select(i=>i with{Quantity=checked(i.Quantity*e.Quantity)}));
            }
            else expanded.Add(e);
        }
        return Combine(expanded);
    }
    internal static CraftPlan BuildPlan(IEnumerable<RetrievalEntry> entries,int multiplier,bool includesSubcrafts,RetrievalMode mode,IReadOnlyDictionary<uint,RetrievalRecipe[]> recipes,IReadOnlyDictionary<uint,RetrievalEntry[]> workshop,IReadOnlyDictionary<uint,RetrievalEntry[]>? outfits=null)
    {
        var requested=Requested(entries,multiplier,includesSubcrafts,recipes);
        if(mode==RetrievalMode.CompletedItems)return new(requested,[]);
        if(outfits!=null)requested=WorkshopTurnIns(requested,outfits);
        if(mode==RetrievalMode.AllMaterials)return PlanCrafts(WorkshopTurnIns(requested,workshop),recipes);
        if(mode==RetrievalMode.FinalItems)return new(WorkshopTurnIns(requested,workshop),[]); // Legacy exact-list mode.
        var materials=new List<RetrievalEntry>();var steps=new List<CraftStep>();
        foreach(var e in requested)
        {
            if(workshop.ContainsKey(e.ItemId)){materials.AddRange(WorkshopTurnIns([e],workshop));continue;}
            var r=e.ReadyMaterial?null:Recipe(e,recipes);
            if(r is null){materials.Add(e);continue;}
            if(r.Yield<1)throw new ArgumentException("Invalid recipe yield for "+e.Name);
            var crafts=checked((e.Quantity+r.Yield-1)/r.Yield);
            materials.AddRange(r.Ingredients.Select(i=>i with{Quantity=checked(i.Quantity*crafts)}));
            steps.Add(new(r.Id,e.ItemId,e.Name,crafts,r.Yield));
        }
        return new(Combine(materials),steps.ToArray());
    }
    internal static CraftPlan PlanCrafts(IEnumerable<RetrievalEntry> entries,IReadOnlyDictionary<uint,RetrievalRecipe[]> recipes)
    {
        var leaves=new List<RetrievalEntry>();var spare=new Dictionary<uint,int>();var steps=new List<CraftStep>();
        void Visit(RetrievalEntry e,HashSet<uint> path){
            var r=Recipe(e,recipes);if(r is null){leaves.Add(e with{RecipeId=0});return;}
            if(r.Yield<1||!path.Add(e.ItemId)||path.Count>32)throw new ArgumentException("Invalid or cyclic recipe for "+e.Name);
            var needed=Math.Max(0,e.Quantity-spare.GetValueOrDefault(e.ItemId));spare[e.ItemId]=Math.Max(0,spare.GetValueOrDefault(e.ItemId)-e.Quantity);
            var crafts=checked((needed+r.Yield-1)/r.Yield);spare[e.ItemId]+=crafts*r.Yield-needed;
            if(crafts>0){foreach(var i in r.Ingredients)Visit(i with{Quantity=checked(i.Quantity*crafts)},new(path));steps.Add(new(r.Id,e.ItemId,e.Name,crafts,r.Yield));}
        }
        foreach(var e in Combine(entries))Visit(e,[]);
        return new(Combine(leaves),steps.GroupBy(s=>s.RecipeId).Select(g=>g.First() with{Crafts=checked(g.Sum(s=>s.Crafts))}).ToArray());
    }
    internal static RetrievalEntry[] Expand(IEnumerable<RetrievalEntry> entries,int multiplier,RetrievalMode mode,IReadOnlyDictionary<uint,RetrievalRecipe[]> recipes)
    {
        var requested=Requested(entries,multiplier,false,recipes);
        return mode!=RetrievalMode.AllMaterials?requested:PlanCrafts(requested,recipes).Materials;
    }
    internal static string ExportArtisan(string name,CraftStep[] steps,bool skipIfEnough=false,bool quick=false)
    {
        if(steps.Length==0)throw new ArgumentException("There are no craftable items in this selection.");
        // Artisan's documented UI import reads plain NewCraftingList JSON and assigns its own ID.
        return JsonSerializer.Serialize(new{Name=name,ID=0,Recipes=steps.Select(s=>new{ID=s.RecipeId,Quantity=s.Crafts,ListItemOptions=new{Skipping=false,NQOnly=quick}}).ToArray(),AddAsQuickSynth=quick,SkipIfEnough=skipIfEnough,SkipLiteral=true,IsPremade=false},new JsonSerializerOptions{WriteIndented=true});
    }
    internal static string Export(RetrievalPreset list)=>JsonSerializer.Serialize(new {Format="EquinoxRetrieval",Version=1,List=list});
    internal static RetrievalPreset Import(string text,Func<string,RetrievalEntry?> resolve, Func<uint[]>? protectedItems = null)
    {
        // Bound clipboard memory separately from the number of items in a plan.
        const int maxImportChars=32*1024*1024;
        if(text.Length>maxImportChars)throw new ArgumentException($"Import up to {maxImportChars:N0} characters at once.");
        if(text.TrimStart().StartsWith('{')){using var doc=JsonDocument.Parse(text);var root=doc.RootElement;if(root.TryGetProperty("EntrustItems",out _))return EntrustSelection.Import(root,resolve,protectedItems);if(root.GetProperty("Format").GetString()!="EquinoxRetrieval"||root.GetProperty("Version").GetInt32()!=1)throw new ArgumentException("Unsupported preset format.");var p=root.GetProperty("List").Deserialize<RetrievalPreset>()??throw new ArgumentException("Missing list.");if(string.IsNullOrWhiteSpace(p.Name)||p.Name.Length>100)throw new ArgumentException("List name must be 1–100 characters.");if(p.Multiplier is <1 or >MaxQuantity)throw new ArgumentException("Invalid preset multiplier.");return p with{Items=Combine(p.Items.Select(e=>{var found=resolve(e.ItemId.ToString())??throw new ArgumentException("Unknown item ID: "+e.ItemId);return e with{Name=found.Name};}))};}
        var parsed=MarketShopping.Parse(text);if(parsed.Errors.Length>0)throw new ArgumentException(string.Join("\n",parsed.Errors));
        return new("Imported list",Combine(parsed.Items.Select(e=>(resolve(e.Name)??throw new ArgumentException("Unknown or ambiguous item: "+e.Name)) with{Quantity=e.Quantity})));
    }
}
internal sealed record RetrievalSlot(uint ItemId,int Quantity,int Container,int Slot,bool Hq=false);
// The game chooses the receiving stack (or the Armoury Chest). Track the raw
// source slot and destination totals by quality, independent of plan filters.
internal sealed record WithdrawalObservation(ulong Retainer,RetrievalSlot Source,int Matching,int Other)
{
    internal bool Matches(ulong id,RetrievalSlot selected)=>Retainer==id && Source.Container==selected.Container &&
        Source.Slot==selected.Slot && Source.ItemId==selected.ItemId && Source.Hq==selected.Hq &&
        (Source.Quantity==selected.Quantity || Source.Container==12001 && Source.Quantity>selected.Quantity);

    internal bool Received(WithdrawalObservation current,int amount)
    {
        var seen=current.Source;
        bool same=seen.ItemId==Source.ItemId && seen.Hq==Source.Hq;
        int left=Source.Quantity-amount;
        bool debited=seen.Quantity==left && (same || left==0 && seen.ItemId==0);
        if(amount<=0 || left<0 || current.Retainer!=Retainer || seen.Container!=Source.Container ||
            seen.Slot!=Source.Slot || !debited && (!same || seen.Quantity!=Source.Quantity) ||
            current.Other!=Other || current.Matching!=Matching && current.Matching!=Matching+amount)
            throw new InvalidOperationException("Withdrawal inventory changed unexpectedly. No retry sent.");
        return debited && current.Matching==Matching+amount;
    }
}
internal interface IWithdrawalObserver
{
    WithdrawalObservation? ObserveWithdrawal(ulong retainer,RetrievalSlot slot);
}
internal interface IRetrievalPort
{
    bool ContextMatches {get;}
    void Begin(IEnumerable<uint> items) {}
    bool Prepare();
    bool CheckWithdrawal(ulong retainer,IReadOnlyDictionary<uint,int> targets)=>true;
    bool Select(ulong retainer);
    bool OpenInventory(ulong retainer);
    RetrievalSlot[]? Read(ulong retainer);
    int Held(uint item);
    bool Withdraw(ulong retainer,RetrievalSlot slot,int quantity);
    void CheckCrystalWithdrawal(WithdrawalObservation start,int amount,bool unchanged) {}
    bool Close(ulong retainer);
    void Confirmed(ulong retainer,RetrievalSlot slot,int quantity) {}
    void Release();
}
internal sealed class RetrievalRun(IRetrievalPort port)
{
    internal enum Phase{Idle,Prepare,Select,Open,Read,Withdraw,Confirm,Close}
    internal Phase State{get;private set;}
    internal bool Running=>State!=Phase.Idle;
    internal int Visited=>index;
    internal int HolderCount=>retainers.Length;
    internal int SkippedEmpty{get;private set;}
    private bool selecting;
    private WithdrawalObservation? original;
    private bool reopeningReceipt;
    internal uint PendingWithdrawalItem=>State==Phase.Confirm || reopeningReceipt ? slot?.ItemId ?? 0 : 0;
    internal RetrievalSlot? ActiveSlot=>State is Phase.Withdraw or Phase.Confirm?slot:null;
    internal string Status{get;private set;}="Ready";
    private Func<RetrievalSlot,int>? slotLimit;
    private HashSet<uint> optionalCategoryItems=[];private bool allAvailable;
    private ulong[] retainers=[];private int index,before,quantity,knownHolders;private RetrievalSlot? slot;private Dictionary<uint,int> targets=[];private DateTimeOffset deadline;
    internal void Start(ulong[] ids,RetrievalEntry[] plan,bool subtractHeld,DateTimeOffset now,int preferredCount=-1,IEnumerable<uint>? categoryItems=null,bool allAvailable=false,Func<RetrievalSlot,int>? slotLimit=null){if(Running)throw new InvalidOperationException("Retrieval already running.");if(ids.Length==0||plan.Length==0)throw new ArgumentException("Select items and open the retainer list first.");port.Begin(plan.Select(e=>e.ItemId));this.allAvailable=allAvailable;this.slotLimit=slotLimit;optionalCategoryItems=(categoryItems??[]).ToHashSet();retainers=ids;knownHolders=preferredCount<0?ids.Length:Math.Clamp(preferredCount,0,ids.Length);index=0;SkippedEmpty=0;targets=plan.ToDictionary(e=>e.ItemId,e=>allAvailable?int.MaxValue:checked((subtractHeld?0:port.Held(e.ItemId))+e.Quantity));Transition(Phase.Prepare,now);}
    // Retain absolute targets, including the pre-run bag count when "additional"
    // was chosen. Only the menu, slot binding and deadline need rebuilding.
    internal bool ResumeRetrieval(DateTimeOffset now)
    {
        if(!Running || !port.ContextMatches)return false;
        if(original!=null && (State==Phase.Confirm || reopeningReceipt))
        {
            // Reopen this same retainer even if its last stack disappeared or
            // the bag target is already satisfied. Do not dispatch Withdraw.
            reopeningReceipt=true;
            Transition(Phase.Prepare,now);
            return true;
        }
        if(State is Phase.Withdraw or Phase.Confirm && slot is {} pending)
        {
            int held=port.Held(pending.ItemId);
            if(port is not IWithdrawalObserver && held==before+quantity)port.Confirmed(retainers[index],pending,quantity);
            else if(State==Phase.Confirm || held!=before)
            {
                Stop("Stopped: interrupted withdrawal could not be verified. Check bags before resuming.");
                return true;
            }
        }
        original=null;slot=null;quantity=before=0;
        Transition(Phase.Prepare,now);
        return true;
    }
    internal void Stop(string reason){original=null;reopeningReceipt=false;State=Phase.Idle;Status=reason;port.Release();}
    private void Transition(Phase phase,DateTimeOffset now){State=phase;selecting=false;deadline=now.AddSeconds(20);Status=index<knownHolders?phase+" · known holder "+(index+1)+"/"+knownHolders:phase+" · checking missing stock "+(index-knownHolders+1)+"/"+(retainers.Length-knownHolders);}
    private void FinishSearch()
    {
        var result=allAvailable?"Complete · all available matching items withdrawn (subject to inventory capacity).":
            targets.Where(x=>!optionalCategoryItems.Contains(x.Key)).All(x=>port.Held(x.Key)>=x.Value)?
            "Complete · available category items withdrawn.":"Finished checking retainers · some requested items are still missing.";
        Stop(SkippedEmpty==0?result:result+$" Skipped {SkippedEmpty} empty for this plan.");
    }
    internal void Tick(DateTimeOffset now){if(!Running)return;try{
        if(!port.ContextMatches){Stop("Stopped: character, world or bell changed.");return;}if(now>deadline){Stop("Stopped: "+State+" was not confirmed. Check the game window.");return;}
        var id=retainers[index];switch(State){
        case Phase.Prepare:if(!reopeningReceipt && targets.All(x=>port.Held(x.Key)>=x.Value)){Stop("Complete · requested quantities are already available.");return;}if(port.Prepare())Transition(Phase.Select,now);break;
        case Phase.Select:
            // Use the live list before starting selection, including for a stale
            // recorded holder. Never skip an already dispatched selection.
            while(!reopeningReceipt && !selecting && !port.CheckWithdrawal(id,targets)){
                SkippedEmpty++;
                if(++index>=retainers.Length){FinishSearch();return;}
                id=retainers[index];
                Transition(Phase.Select,now);
            }
            selecting=true;
            if(port.Select(id))Transition(Phase.Open,now);
            break;
        case Phase.Open:if(port.OpenInventory(id))Transition(reopeningReceipt?Phase.Confirm:Phase.Read,now);break;
        case Phase.Read:
            var stock=port.Read(id);if(stock is null)return;slot=stock.FirstOrDefault(s=>targets.TryGetValue(s.ItemId,out var target)&&port.Held(s.ItemId)<target && (slotLimit==null||slotLimit(s)>0));
            if(slot is null){Transition(Phase.Close,now);break;}before=port.Held(slot.ItemId);quantity=Math.Min(Math.Min(slot.Quantity,slotLimit?.Invoke(slot)??slot.Quantity),targets[slot.ItemId]-before);Transition(Phase.Withdraw,now);break;
        case Phase.Withdraw:
            if(port is IWithdrawalObserver observer)
            {
                var snapshot=observer.ObserveWithdrawal(id,slot!);
                if(snapshot==null)break;
                if(!snapshot.Matches(id,slot!) || original!=null && snapshot!=original || port.Held(slot!.ItemId)!=before)
                {Stop("Stopped: withdrawal stock changed before submission.");return;}
                original=snapshot;
            }
            if(port.Withdraw(id,slot!,quantity))Transition(Phase.Confirm,now);
            break;
        case Phase.Confirm:
            if(port is IWithdrawalObserver live)
            {
                var current=live.ObserveWithdrawal(id,slot!);
                if(current==null)break;
                bool received=original!.Received(current,quantity);
                if(original.Source.Container==12001)
                    port.CheckCrystalWithdrawal(original,quantity,!reopeningReceipt && current==original);
                if(!received)break;
            }
            int held=port.Held(slot!.ItemId);
            if(held==before+quantity)
            {
                original=null;reopeningReceipt=false;
                Transition(Phase.Read,now);
                port.Confirmed(id,slot,quantity);
            }
            else if(held!=before)Stop("Stopped: withdrawal quantity changed unexpectedly. No retry sent.");
            break;
        case Phase.Close:if(port.Close(id)){if(targets.All(x=>port.Held(x.Key)>=x.Value)){Stop("Complete · requested quantities received in bags / Armoury Chest.");return;}if(++index>=retainers.Length){FinishSearch();return;}Transition(Phase.Select,now);}break;
        }
    }catch(Exception e){Stop("Stopped: "+e.Message);}}
}


