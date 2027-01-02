namespace EquinoxCompanion;

// Send a snapshot, since the two clients do not necessarily share Organizer presets.
internal sealed record CollectionRule(string Name, RetrievalQuality Quality, uint[][] Items, uint[][] Categories, uint[] Exclude)
{
    // The receiver applies the union of the selected plans. Send each item and
    // quality once, with the strongest Keep, without expanding any categories.
    // Keep the original names so both clients can still review their selection.
    internal static CollectionRule[] ForDelivery(CollectionRule[] rules)
    {
        if(rules.Length<2)return rules;
        var highest=new Dictionary<(RetrievalQuality Quality,uint Id),uint>();
        foreach(var rule in rules)
            foreach(var row in rule.Items){
                var key=(rule.Quality,row[0]);
                highest[key]=Math.Max(highest.GetValueOrDefault(key),row[1]);
            }
        var sent=new HashSet<uint>();
        var emitted=new HashSet<(RetrievalQuality Quality,uint Id)>();
        return rules.Select(rule=>rule with{
            Items=rule.Items.Where(row=>{
                var key=(rule.Quality,row[0]);
                if(row[1]!=highest[key])return false;
                if(rule.Quality!=RetrievalQuality.Any &&
                    highest.TryGetValue((RetrievalQuality.Any,row[0]),out var both) && both>=row[1])return false;
                return emitted.Add(key);
            }).ToArray(),
            Exclude=rule.Exclude.Where(sent.Add).ToArray()
        }).ToArray();
    }

    internal static CollectionRule Snapshot(RetrievalPreset plan, Func<uint,uint> category)
    {
        var cats=plan.SendCategories??[];
        var listed=PlanItemScope.Filter(plan.Items,plan.FilterPlanCategories??(cats.Length>0),cats,category);
        uint[] Row(uint id,int keep)=>[id,checked((uint)Math.Max(0,keep))];
        var items=listed.Select(i=>i.ItemId).Distinct().Select(id=>
            Row(id,plan.Entrust?.Keep.GetValueOrDefault(id)??0)).ToArray();
        // A category filter on an explicit list must never expand that list.
        var categories=plan.Items.Length==0?cats.Distinct().Select(c=>
            Row(c,plan.Entrust?.CategoryKeep.GetValueOrDefault(c)??plan.CategoryKeepQuantity)).ToArray():[];
        return new(plan.Name,plan.Quality,items,categories,plan.Entrust?.Protected??[]);
    }
}

internal sealed record CollectionPlan(string Alt,int Sources,CollectionRule[] Rules,bool MainStock=false)
{
    internal const int Bags=64, Retainers=128;
    internal bool IncludesBags=>(Sources&Bags)!=0;
    internal bool IncludesRetainers=>(Sources&Retainers)!=0;
    internal CollectionStorageSource Storage=>(CollectionStorageSource)(Sources&63);
}

internal sealed record CollectionSpaceFailure(DeliveryTradeKey Owner,int Trades,DateTimeOffset Observed)
{
    internal int Checks;
    internal bool Matches(string session,int index,int attempt,DeliveryTradeKey? current,
        int completed,DateTimeOffset now) =>
        Owner == current && Owner.Run==session && Owner.Attempt==$"{session}:{index}:{attempt}" &&
        Trades==completed && now>=Observed && now-Observed<TimeSpan.FromMinutes(2);
}

internal sealed class CollectionPolicy
{
    private readonly Dictionary<TradeItemKey,int> items=[],categories=[];
    private readonly HashSet<uint> excluded=[];
    internal CollectionPolicy(CollectionPlan plan)
    {
        foreach(var rule in plan.Rules)
        {
            excluded.UnionWith(rule.Exclude);
            void Add(uint[][] rows,Dictionary<TradeItemKey,int> map)
            {
                foreach(var row in rows)
                foreach(bool hq in new[]{false,true}){
                    if(!RetainerRetrieval.AllowsQuality(hq,rule.Quality))continue;
                    var key=new TradeItemKey(row[0],hq);
                    map[key]=Math.Max(map.GetValueOrDefault(key),checked((int)row[1]));
                }
            }
            Add(rule.Items,items);
            Add(rule.Categories,categories);
        }
    }

    // -1 means out of scope. The strictest reserve wins for an overlapping key.
    internal int Keep(TradeItemKey key,Func<uint,uint> category)
    {
        if(key.Item<=1||excluded.Contains(key.Item))return -1;
        var keep=items.GetValueOrDefault(key,-1);
        return categories.Count==0?keep:Math.Max(keep,categories.GetValueOrDefault(new(category(key.Item),key.Hq),-1));
    }

    internal static Dictionary<TradeItemKey,int> Counts(IEnumerable<DeliveryItem> items)=>
        items.GroupBy(i=>new TradeItemKey(i.ItemId,i.Hq)).ToDictionary(g=>g.Key,g=>g.Sum(i=>i.Quantity));

    // Keep applies to a character’s own items. Relayed quantities were already
    // filtered on their original donor and must not pay Alt’s reserve a second time.
    internal static int Reserve(int keep,int held,int relay,int untouched)
    {
        if(keep<0 || held<relay)return -1;
        return Math.Max(untouched,relay==0?keep:Math.Min(keep,held-relay));
    }

    internal static DeliveryItem[] Select(Dictionary<TradeItemKey,int> stock,Func<TradeItemKey,int> keep,
        bool bags,IReadOnlyDictionary<TradeItemKey,int> credited)
    {
        var offer=new List<DeliveryItem>();
        foreach(var (key,count) in stock){
            var floor=keep(key);
            if(floor<0 || count<=floor)continue;
            var take=Math.Min(count-floor,bags?int.MaxValue:credited.GetValueOrDefault(key));
            if(take>0)offer.Add(new(key.Item,key.Hq,take));
        }
        return offer.ToArray();
    }

    // Journal carries the unaccepted remainder into the next stop. Fill existing
    // stacks first, then re-read bags before spending any ordinary slots.
    internal static DeliveryItem[] FitBatch(DeliveryItem[] offered,TradeBagSlot[] bags,Func<uint,int> limit,
        bool requireSpace=false,IReadOnlySet<TradeItemKey>? rejected=null)
    {
        if(!requireSpace){
            var partial=bags.Where(b=>b.Container==2001 || b.Container<=3 && b.Item>1 &&
                b.Tradable && b.Quantity>0 && b.Quantity<b.Limit && rejected?.Contains(b.Key)!=true).ToArray();
            var merges=Fit(offered,partial,limit);
            if(merges.Length!=0)return merges.Take(100).ToArray();
        }
        // A rejected stack must have a real slot. Other matching stacks can
        // still receive their share, even with no ordinary slots left.
        var empty=bags.Where(b=>b.Container==2001 || b.Container<=3 && b.Item==0).ToArray();
        return Fit(offered,empty,limit).Take(100).ToArray();
    }

    internal const string SpacePause="Collection trade rejected for inventory space. Checking both inventories.";
    internal static bool SpaceMessage(string text,bool sending) => sending
        ? text.StartsWith("Trade not complete. ",StringComparison.Ordinal) &&
          text.EndsWith(" does not have sufficient inventory space.",StringComparison.Ordinal)
        : text=="Trade not complete. Insufficient inventory space.";

    internal static DeliveryItem[] Fit(DeliveryItem[] offered, TradeBagSlot[] bags,Func<uint,int> limit)
    {
        var free=bags.Count(x=>x.Container<=3 && x.Item==0);
        var result=new List<DeliveryItem>();
        foreach(var (key,count) in Counts(offered)){
            var crystal=CrystalStorage.IsItem(key.Item);
            var size=crystal?9999:limit(key.Item);
            if(size<=0||count<=0)continue;
            var room=bags.Where(x=>x.Key==key&&(crystal?x.Container==2001:x.Container<=3))
                .Sum(x=>Math.Max(0,x.Limit-x.Quantity));
            int quantity=(int)Math.Min(count,room+(crystal?0L:(long)size*free));
            if(quantity==0)continue;
            if(quantity>room)free-=(quantity-room+size-1)/size;
            result.Add(new(key.Item,key.Hq,quantity));
        }
        return result.ToArray();
    }
}


// The board and the game have different identifiers. Validate both before
// asking Journal to reserve either client. Only donors can be omitted.
internal sealed record CollectionParticipants(SharedCharacter[] Donors, string[] Skipped, string Blocked)
{
    internal string[] VerifyOnLogin { get; init; } = [];

    internal static CollectionParticipants Review((SharedPerson Person,SharedCharacter Character)[] roster,
        SharedCharacter main, SharedCharacter alt, IReadOnlySet<string> selected, IReadOnlySet<string> worlds)
    {
        var byId = roster.ToLookup(x => x.Character.Id);
        var used = new HashSet<ulong>();
        List<string> skipped = [];
        List<SharedCharacter> eligible = [];
        List<string> verifyOnLogin = [];
        var accountsByFingerprint = roster
            .Where(x => !string.IsNullOrWhiteSpace(x.Character.GameAccountKey) && !string.IsNullOrWhiteSpace(x.Character.AccountId))
            .ToLookup(x => x.Character.GameAccountKey, x => x.Person.Id + "/" + x.Character.AccountId);
        string Check(SharedCharacter c)
        {
            if (string.IsNullOrWhiteSpace(c.Id) || byId[c.Id].Count() != 1)
                return "missing or duplicate Journal character. Refresh the roster.";
            var saved = byId[c.Id].First().Character;
            if (saved.AccountId != c.AccountId || saved.ContentId != c.ContentId ||
                saved.World != c.World || saved.GameAccountKey != c.GameAccountKey)
                return "roster changed. Refresh the synced characters.";
            if (string.IsNullOrWhiteSpace(c.AccountId) || string.IsNullOrWhiteSpace(c.GameAccountKey))
                return "missing service account link. Log in on this character with sync enabled.";
            if (string.IsNullOrWhiteSpace(byId[c.Id].First().Person.Id))
                return "missing Journal owner. Refresh the synced characters.";
            if (c.GameAccountKey.Length != 64 || !c.GameAccountKey.All(char.IsAsciiHexDigit))
                return "invalid service account link. Log in on this character with sync enabled.";
            if (!ulong.TryParse(c.ContentId,out var id) || id == 0)
                return "missing game character ID. Log in on this character with sync enabled.";
            if (string.IsNullOrWhiteSpace(c.World) || !worlds.Contains(c.World))
                return "unrecognized home world. Check the Journal profile.";
            if (DeliveryTeleport.Blocked(saved)) return DeliveryTeleport.Note(saved);
            if (used.Contains(id)) return "same game character as an earlier selection.";
            return "";
        }
        string Account(SharedCharacter c) => byId[c.Id].First().Person.Id + "/" + c.AccountId;
        foreach (var (role,c) in new[] { ("Main",main), ("Alt",alt) })
        {
            var problem = Check(c);
            if (problem.Length > 0) return new([],[], $"{role} · {c.Name} @ {c.World} · {problem}");
            used.Add(ulong.Parse(c.ContentId));
        }
        string first = Account(main), second = Account(alt);
        if (first == second || main.GameAccountKey == alt.GameAccountKey)
            return new([],[], $"Choose an Alt on a different service account from {main.Name}.");
        foreach (var c in roster.Select(x => x.Character).Where(c => selected.Contains(c.Id))
                     .DistinctBy(c => c.Id).OrderBy(c => c.Name))
        {
            var problem = Check(c);
            if (problem.Length == 0)
            {
                var key = Account(c);
                var carrier = key == first ? main : key == second ? alt : null;
                // Journal routes by person/account. A pairing-specific login observation
                // can change between visits. Never use it to reassign a donor. The live
                // character, content ID and service slot are checked again before work.
                if (carrier == null)
                    problem = "outside the two selected Journal accounts. Check the account assignment.";
                else if (carrier.GameAccountKey != c.GameAccountKey)
                {
                    if (accountsByFingerprint[c.GameAccountKey].Any(account => account != key))
                        problem = "this login is linked to another Journal account too. Check the account assignment.";
                    else verifyOnLogin.Add($"{c.Name} @ {c.World}");
                }
            }
            if (problem.Length != 0) skipped.Add($"{c.Name} @ {c.World} · {problem}");
            else { used.Add(ulong.Parse(c.ContentId)); eligible.Add(c); }
        }
        foreach (string id in selected)
            if (!byId.Contains(id)) skipped.Add("A selected donor is missing from the Journal. Clear and reselect donors.");
        var blocked = selected.Count > 0 && eligible.Count == 0
            ? "No valid donors selected. Fix the selections or clear them for an Alt-only handoff." : "";
        return new(eligible.ToArray(),skipped.ToArray(),blocked) { VerifyOnLogin = [..verifyOnLogin] };
    }
}
