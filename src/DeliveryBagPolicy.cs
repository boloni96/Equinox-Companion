namespace EquinoxCompanion;

internal sealed record DeliveryItem(uint ItemId,bool Hq,int Quantity);

internal static class DeliveryHoldings
{
    // Owned copies satisfy a final recipient. A relay carrier can forward
    // only usable copies. Use the same basis for the check and reconciliation.
    internal static Dictionary<TradeItemKey,int> Counts(TradeBagSlot[] bags, bool forwarding) =>
        ItemTradePlan.BagCounts(forwarding ? bags.Where(b => b.Tradable) : bags);
}

internal readonly record struct DeliveryRecipientFilter(string Group,string Owner,string Search)
{
    internal bool Matches(SharedCharacter character,(string Company,string Master,string Person,string OwnerId) fc,
        string? workshopCompany=null)
    {
        if(Group.Length!=0 && SharedCharacterGrouping.Group(character)!=Group ||
            Owner.Length!=0 && Owner!=fc.OwnerId)return false;
        var query=Search.Trim();
        bool Hit(string value)=>value.Contains(query,StringComparison.OrdinalIgnoreCase);
        return query.Length==0 || Hit(character.Name) || Hit(character.World) || Hit(character.FcId) ||
            Hit(fc.Company) || Hit(fc.Master) || Hit(fc.Person) || workshopCompany!=null && Hit(workshopCompany);
    }
}

internal sealed record DeliveryKitCheck(string Fc,int[] Slots);
// Keep the original targets on every remaining stop for the live recipient check.
internal readonly record struct DeliveryRoundStop(string Recipient, DeliveryItem[] Items, bool CheckEstate,DeliveryKitCheck? Kit=null)
{
    [System.Text.Json.Serialization.JsonIgnore]
    internal DeliveryOrganizerLoad? Organizer {get;init;}
    internal static DeliveryRoundStop[] Visits(DeliveryRoundStop[] selected, bool topUp,
        Func<string, TradeItemKey, int?> onHand)
    {
        if (!topUp) return selected;
        bool NeedsVisit(DeliveryRoundStop stop)
        {
            if (stop.Items.Length == 0) throw new InvalidOperationException("Choose at least one item per recipient.");
            foreach (var item in stop.Items)
            {
                var held = onHand(stop.Recipient, new(item.ItemId, item.Hq));
                if (!held.HasValue || held.Value < item.Quantity) return true;
            }
            return false;
        }
        return selected.Where(NeedsVisit).ToArray();
    }
}

// A relay is one shared round. Client roles change only after the last outward
// stop is confirmed by Journal. That stop must run even if the saved bags look full.
internal sealed record DeliveryRelayPlan(string Source,string SecondCarrier,bool TopUp,DeliveryRoundStop[] Stops,
    DeliveryRoundStop[] Returns,DeliveryItem[] SourceReserve,DeliveryItem[] SecondReserve)
{
    private static DeliveryItem[] Combine(IEnumerable<DeliveryItem> items)
    {
        var totals=items.GroupBy(i=>(i.ItemId,i.Hq)).Select(g=>new DeliveryItem(g.Key.ItemId,g.Key.Hq,g.Sum(i=>i.Quantity)))
            .OrderBy(i=>i.ItemId).ThenBy(i=>i.Hq).ToArray();
        if(totals.Length>100 || totals.Any(i=>i.Quantity is <=0 or >999999))
            throw new InvalidOperationException("The second carrier load is too large. Select fewer recipients.");
        return totals;
    }

    internal static DeliveryRelayPlan Build(string source,string second,DeliveryRoundStop[] outbound,
        DeliveryRoundStop[] returning,bool topUp,Func<string,TradeItemKey,int?> onHand,
        DeliveryItem[]? sourceReserve=null,DeliveryItem[]? secondReserve=null)
    {
        if(source.Length==0 || second.Length==0 || source==second || returning.Length==0 ||
           returning.Any(s=>s.Recipient==source || s.Recipient==second) || outbound.Any(s=>s.Recipient==source) ||
           outbound.Concat(returning).Select(s=>s.Recipient).Distinct().Count()!=outbound.Length+returning.Length)
            throw new InvalidOperationException("Review both carriers and choose distinct recipients.");
        var back=DeliveryRoundStop.Visits(returning,topUp,onHand);
        if(back.Length==0)return new(source,"",topUp,DeliveryRoundStop.Visits(outbound,topUp,onHand),[],sourceReserve??[],[]);
        var needs=Combine(back.SelectMany(s=>s.Items.Select(i=>i with {
            Quantity=topUp?DeliverySupplyTotal.Missing(i.Quantity,onHand(s.Recipient,new(i.ItemId,i.Hq)))??i.Quantity:i.Quantity
        })).Where(i=>i.Quantity>0));
        var personal=outbound.FirstOrDefault(s=>s.Recipient==second);
        // If the carrier also needs supplies, combine both targets into one visit.
        // Unselected carrier stock stays protected but is never a shopping list.
        var reserve=personal.Items??secondReserve??[];
        var load=Combine(needs.Concat(reserve.Where(i=>personal.Items!=null || needs.Any(n=>n.ItemId==i.ItemId && n.Hq==i.Hq))));
        var direct=DeliveryRoundStop.Visits(outbound.Where(s=>s.Recipient!=second).ToArray(),topUp,onHand);
        return new(source,second,topUp,[..direct,new(second,load,false,personal.Kit)],back,sourceReserve??[],reserve);
    }

    private static bool Same(DeliveryRoundStop[] a,DeliveryRoundStop[] b)=>a.Length==b.Length && a.Zip(b).All(pair=>
        pair.First.Recipient==pair.Second.Recipient && pair.First.CheckEstate==pair.Second.CheckEstate &&
        pair.First.Items.SequenceEqual(pair.Second.Items) && pair.First.Kit?.Fc==pair.Second.Kit?.Fc &&
        (pair.First.Kit?.Slots??[]).SequenceEqual(pair.Second.Kit?.Slots??[]));
    internal bool Matches(DeliveryRelayPlan other)=>Source==other.Source && SecondCarrier==other.SecondCarrier &&
        TopUp==other.TopUp && Same(Stops,other.Stops) && Same(Returns,other.Returns) &&
        SourceReserve.SequenceEqual(other.SourceReserve) && SecondReserve.SequenceEqual(other.SecondReserve);
}

// Saved inventory can avoid a visit. Only a live recipient read may authorize a trade.
internal sealed class DeliveryBagIndex
{
    private sealed record Page(DateTimeOffset At, StorageStack[]? Stacks);
    private readonly Dictionary<(string Owner, int Bag), Page> pages = [];

    // Inventory snapshots carry both item IDs and quantified stacks. Check the
    // same evidence for bags and FC tabs in one pass, even on large pages.
    internal static bool CompleteStacks(uint[] items,StorageStack[] stacks)
    {
        HashSet<uint>? ids=items.Length==0?null:new(stacks.Length);
        foreach(var stack in stacks){
            if(stack.Quantity<=0)return false;
            ids?.Add(stack.ItemId);
        }
        foreach(uint id in items)if(!ids!.Contains(id))return false;
        return true;
    }

    internal void Observe(string owner, string key, DateTimeOffset at, uint[] items, StorageStack[]? stacks)
    {
        int bag = key switch { "bag:0" => 0, "bag:1" => 1, "bag:2" => 2, "bag:3" => 3, "bag:2001" => 4, _ => -1 };
        if (bag < 0 || string.IsNullOrEmpty(owner) || at == default) return;
        var id = (owner, bag);
        if (pages.TryGetValue(id, out var existing) && existing.At > at) return;
        // Old item-ID-only snapshots and incomplete pages do not establish quantities.
        if (stacks != null && !CompleteStacks(items,stacks)) stacks = null;
        if (existing?.At == at && stacks == null) return;
        pages[id] = new(at, stacks);
    }

    // Use the chosen supplier's four inventory pages and optional crystals.
    // Unlike the vessel-part view, preserve both qualities and verify each
    // mixed stack against its recorded positions. No retainer or house items.
    internal Dictionary<TradeItemKey,int>? RecordedTradeStock(string owner)
    {
        HashSet<TradeItemKey> keys=[];
        for(int i=0;i<=4;i++)
        {
            if(pages.GetValueOrDefault((owner,i))?.Stacks is not {} rows)
            {
                if(i<4)return null;
                continue;
            }
            foreach(var row in rows)if(row.ItemId>1 && row.Quantity>0)keys.Add(new(row.ItemId,row.Hq));
        }
        Dictionary<TradeItemKey,int> result=[];
        foreach(var key in keys)
            if(Copies(owner,key) is {Tradable:>0} copies)result[key]=copies.Tradable;
        return result;
    }

    // Evidence of a specific owned part only requires that bag page.
    // The delivery code still requires all pages before proving absence.
    internal IEnumerable<StorageStack> RecentBagItems(string owner,DateTimeOffset now)
    {
        for(int i=0;i<4;i++){
            if(!pages.TryGetValue((owner,i),out var page) || page.Stacks==null ||
                page.At<now.AddDays(-7) || page.At>now.AddMinutes(5))continue;
            foreach(var stack in page.Stacks)if(!stack.Hq && stack.Quantity>0)yield return stack;
        }
    }

    // Partial pages can prove an item is present. Only four complete pages
    // can prove it is missing. Crystal storage never holds vessel components.
    internal (DateTimeOffset? Oldest,StorageStack[] Known) PartBags(string owner)
    {
        var bags=Enumerable.Range(0,4).Select(i=>pages.GetValueOrDefault((owner,i))).ToArray();
        return (bags.All(p=>p?.Stacks!=null)?bags.Min(p=>p!.At):null,
            bags.SelectMany(p=>p?.Stacks??[]).Where(s=>!s.Hq && s.Quantity>0).ToArray());
    }

    // A mixed stack summary may have no single Tradable value. Use the actual
    // positions and require complete pages before reducing a remote supplier's load.
    internal DeliveryCopies? Copies(string owner, TradeItemKey key)
    {
        bool crystal = CrystalStorage.IsItem(key.Item);
        long total = 0, tradable = 0;
        for (int bag = crystal ? 4 : 0; bag < (crystal ? 5 : 4); bag++) {
            if (!pages.TryGetValue((owner, bag), out var page) || page.Stacks == null) return null;
            foreach (var stack in page.Stacks) {
                if (stack.ItemId != key.Item || stack.Hq != key.Hq) continue;
                total += stack.Quantity;
                if (stack.Positions is { Length: > 0 } positions) {
                    long observed = 0;
                    foreach (var slot in positions) {
                        if (slot.Quantity <= 0) return null;
                        observed += slot.Quantity;
                        if (slot.Bound == true) continue;
                        if ((slot.Tradable ?? stack.Tradable) is not bool allowed) return null;
                        if (allowed) tradable += slot.Quantity;
                    }
                    if (observed != stack.Quantity) return null;
                } else if (stack.Bound != true) {
                    if (stack.Tradable is not bool allowed) return null;
                    if (allowed) tradable += stack.Quantity;
                }
            }
        }
        return total <= int.MaxValue ? new DeliveryCopies((int)total, (int)tradable) : null;
    }

    internal int? Count(string owner, TradeItemKey key, int? supplyCount = null, DateTimeOffset supplyAt = default)
    {
        long quantity = 0;
        var latest = DateTimeOffset.MinValue;
        bool complete = true;
        bool crystals = CrystalStorage.IsItem(key.Item);
        for (int bag = crystals ? 4 : 0; bag < (crystals ? 5 : 4); bag++)
        {
            if (!pages.TryGetValue((owner, bag), out var page)) { complete = false; continue; }
            if (page.At > latest) latest = page.At;
            if (page.Stacks == null) { complete = false; continue; }
            foreach (var stack in page.Stacks)
                if (stack.ItemId == key.Item && stack.Hq == key.Hq) quantity += stack.Quantity;
        }
        if (supplyCount.HasValue && supplyAt >= latest) return supplyCount;
        // A newer partial scan may have invalidated an older full supply reading.
        return complete && quantity <= int.MaxValue ? (int)quantity : null;
    }
}

internal readonly record struct DeliverySupplyTotal(long Needed, long Maximum, int Unknown, bool Estimated)
{
    internal static int? Missing(int target, int? seen) => seen is int count ? Math.Max(0, target - count) : null;

    internal DeliverySupplyTotal Add(int quantity, bool pending, int? seen)
    {
        var need = pending ? Missing(quantity, seen) : quantity;
        return new(Needed + (need ?? 0), Maximum + (need ?? quantity),
            Unknown + (need.HasValue ? 0 : 1), Estimated || pending);
    }
}

// A reconnect belongs to one side of one attempt. Either account can be the
// carrier after a relay. Never infer the character from the original source.
internal sealed record DeliveryReconnectKey(string Session,int Index,string Leg,int Attempt,
    string Account,int Slot,string Character,string ContentId,bool Sending)
{
    internal static string Target(string account,string fromAccount,string from,string toAccount,string to) =>
        account.Length==0 || fromAccount==toAccount ? "" :
        account==fromAccount ? from : account==toAccount ? to : "";

    internal bool MatchesLogin(string account,int slot,string character,string contentId) =>
        Slot is >=0 and <=15 && slot==Slot && account==Account && Character==character &&
        ContentId.Length>0 && ContentId==contentId;

    internal static bool NeedsReview(bool started,int attempt,int receipts) =>
        started || attempt!=0 || receipts!=0;

    // A queue, loading screen or manual login must never lead to a second
    // login request. Do not log out a new character who arrived after the click.
    internal DeliveryLoginStep Next(bool busy,bool requested,string source,string current) =>
        busy ? DeliveryLoginStep.Wait :
        current==ContentId ? DeliveryLoginStep.Verify :
        requested || source!=current ? DeliveryLoginStep.Changed : DeliveryLoginStep.Login;

    internal static bool CanCancelLogin(string delivery,string owner) =>
        delivery.Length>0 && owner==delivery;
}

internal enum DeliveryLoginStep { Wait, Login, Changed, Verify }

// One explicit Start belongs to one client and one stop. Heartbeats can change
// the revision while the login queue, character sync or Journal request finishes.
internal sealed record DeliveryJoinIntent(string Session, int Index, string Leg, int Attempt,
    string Target, string ContentId, string Account, string Pairing, DateTimeOffset Deadline, bool FromMenu)
{
    internal DateTimeOffset RetryAt { get; init; }
    internal int Failures { get; init; }

    internal static string MenuTarget(bool collection, string secondAccount, string fromAccount, string from, string to)
        => collection && fromAccount == secondAccount ? from : to;

    internal bool MatchesStop(string session, int index, string leg, int attempt, string pairing) =>
        Session == session && Index == index && Leg == leg && Attempt == attempt && Pairing == pairing;

    internal bool MatchesCharacter(string character, string contentId, string account) =>
        Target == character && ContentId.Length > 0 && ContentId != "0" && ContentId == contentId &&
        Account.Length > 0 && Account == account;

    internal static bool Retryable(string error) =>
        error.StartsWith("Delivery connection:", StringComparison.OrdinalIgnoreCase) ||
        error is "Delivery request failed." or "Log in on the selected account to verify this client." or
            "That account is already assigned to the other client." or
            "Delivery changed; refresh before retrying" or "Another client updated the delivery. Refresh first.";

    internal DeliveryJoinIntent? Retry(string error, DateTimeOffset now)
    {
        if (!Retryable(error)) return null;
        var next = now.AddSeconds(Math.Min(8, 1 << Math.Min(Failures, 3)));
        var end = Failures == 0 && Deadline > now.AddSeconds(90) ? now.AddSeconds(90) : Deadline;
        return next >= end ? null : this with { Failures = Failures + 1, RetryAt = next, Deadline = end };
    }
}

// A change of character may give the client a different observed account key.
// Keep the original server reservation and require proof of this exact assigned login.
internal sealed record DeliveryLoginProof(string Session, int Leg, int Slot, string Recipient, string ContentId)
{
    internal static bool PendingIdentity(string recorded, string recordedContent, string current, string currentContent) =>
        recorded != current || recordedContent != currentContent;

    // Journal pauses a previously active round if a heartbeat expires. Only an
    // untouched next stop with no explicit pause reason may recover automatically.
    internal static bool BetweenStops(int index, string reason, bool checkedBags, bool started, int attempt,
        int armed, int baselines, int receipts) =>
        index > 0 && reason == "" && !checkedBags && !started && attempt == 0 &&
        armed == 0 && baselines == 0 && receipts == 0;

    internal bool Matches(string session, int leg, int slot, bool sending, string expected,
        string loaded, string contentId) =>
        !sending && Slot is >= 0 and <= 15 && Slot == slot && Session == session && Leg == leg &&
        Recipient == expected && Recipient == loaded && ContentId.Length > 0 && ContentId == contentId;
}

// A visiting carrier can return home through a verified DC login and finish
// the journey with World Visit. Keep that login scoped to the original trip.
internal sealed record DeliveryCarrierRoute(string Session, int Leg, int Slot, ulong Character, uint Home,
    uint Destination, bool VerifiedLogin = false)
{
    // A rejected World Visit can follow a successful DC return. Retain proof
    // of that login for the very same assignment, never as arrival at the visit.
    internal DeliveryReconnectKey? Departure { get; init; }

    internal DeliveryCarrierRoute? RejectedReturn(bool rejected, NativeTravelStage stage, bool committed,
        uint source, uint refused) =>
        rejected && stage == NativeTravelStage.WorldConfirm && !committed && VerifiedLogin &&
        Home != 0 && Home == source && Home != Destination && Destination != 0 && Destination == refused &&
        Departure is { Leg.Length: > 0, Attempt: >= 0 } key && key.Session == Session &&
        key.Index == Leg && key.Slot == Slot && Character != 0 && key.ContentId == Character.ToString() ? this : null;

    internal bool MatchesReturn(DeliveryReconnectKey current, string account, int slot, string actor,
        ulong character, uint home, uint world, bool started, int armed, int baselines, int receipts) =>
        VerifiedLogin && Departure == current && current.MatchesLogin(account, slot, actor, character.ToString()) &&
        Slot == slot && Character == character && Home == home && Home == world && Home != Destination &&
        !started && armed == 0 && baselines == 0 && receipts == 0;

    internal DeliveryCarrierRoute? Arrive(ulong character, uint home, uint world, NativeTravelStage stage,
        bool committed, bool confirmedLogin)
    {
        if (!committed || Character == 0 || Character != character || Home == 0 || Home != home ||
            Destination == 0 || Slot is < 0 or > 15) return null;
        if (stage == NativeTravelStage.Login && confirmedLogin && (world == Home || world == Destination))
            return this with { VerifiedLogin = true };
        return stage == NativeTravelStage.WorldQueue && VerifiedLogin && world == Destination ? this : null;
    }

    internal bool Matches(string session, int leg, int slot, ulong character, uint home, uint world) =>
        VerifiedLogin && Session == session && Leg == leg && Slot == slot &&
        Character == character && Home == home && Destination == world;
}
