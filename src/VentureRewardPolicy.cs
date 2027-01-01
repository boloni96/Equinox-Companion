namespace EquinoxCompanion;

internal static class VentureRewardPolicy
{
    internal static bool LowSpace(int free)=>free is >=0 and <5;
    internal static bool Due(SupplySettings cfg,SupplyForecast forecast,int free)=>
        cfg.Enabled && (LowSpace(free) || cfg.Buy && forecast.Below(cfg.Restock));

    // The first-copy setting governs the manual button. Unattended trips
    // additionally need permission to visit storage during automatic cleanup.
    internal static bool StoreFirst(SupplySettings cfg,bool manual)=>
        cfg.KeepAppearances && (manual || cfg.Enabled && cfg.StoreRewards);

    internal static string CleanupLabel(SupplySettings cfg,bool seller)
    {
        var actions=new List<string>();
        if(StoreFirst(cfg,true))actions.Add("Store");
        if(cfg.SaleLimit>0){
            actions.Add("check prices");
            if(seller)actions.Add("post");
        }
        if(cfg.Deliver)actions.Add("deliver");
        if(cfg.Enabled && cfg.Buy)actions.Add("restock");
        if(actions.Count==0)return "Cleanup disabled";
        var label=string.Join(" + ",actions);
        return char.ToUpperInvariant(label[0])+label[1..];
    }

    // After the bell a new lookup may shrink the pre-approved group, never
    // promote a failed sale. A verified low bell or cross-world price can add its exact drop.
    internal static bool AfterListing(SupplyPiece piece,SupplyPiece[] approved,
        IReadOnlyDictionary<SupplyStamp,VentureMarket.BellPrice> prices)=>
        piece.Verified && !piece.RelicProtected && (approved.Any(p=>p.Automatic && p.SameDrop(piece)) || prices.ContainsKey(piece.Receipt!));

    // ComArmGcArmyEnterLobby_00325 maps the unlocked squadron quest and
    // entrance to each company. Exit prompts are separate localized Warp rows.
    internal sealed record BarracksRoute(string Name,uint Quest,uint City,uint Crystal,uint Interior,
        uint Entrance,uint Exit,uint ExitWarp,System.Numerics.Vector3 Officer)
    {
        // The barracks door can briefly disappear on the stairs. Only keep
        // the current approach, never use a stale target to open the door.
        internal bool KeepApproach(uint zone,ulong seen,ulong target,TimeSpan missing)=>
            zone==City && seen!=0 && target==seen && missing>=TimeSpan.Zero && missing<TimeSpan.FromSeconds(8);

        internal bool ProbeClimb(uint zone,uint target,float rise,float distance)=>
            zone==City && target==Entrance && rise>=2 && distance is >=12 and <=90;
    }
    internal static BarracksRoute? Barracks(int company)=>company switch
    {
        1=>new("Maelstrom Barracks",67926,128,41,536,2007527,2007528,131243,new(93,40,75)),
        2=>new("Twin Adder Barracks",67925,132,2,534,2006962,2006963,131219,new(-67,0,-8)),
        3=>new("Flame Barracks",67927,130,9,535,2007529,2007530,131244,new(-141,4,-106)),
        _=>null
    };

    // Manual storage is independent of delivery rarity, prices and first-copy automation.
    // Never substitute a different slot, a receipt, or a different destination.
    internal static bool OtherStorageMatch(SupplyPiece live,SupplyPiece[]? captured)=>
        live.CanStoreOther && captured?.Any(p=>p.CanStoreOther && VenturePopupPolicy.Key(p)==VenturePopupPolicy.Key(live))==true;

    internal static bool SelectedStorageMatch(SupplyPiece live,SupplyPiece[]? captured)=>
        live.Receipt==null?OtherStorageMatch(live,captured):
        live.CanStoreSelected && captured?.Any(p=>p.Verified && p.CanStoreSelected &&
            VenturePopupPolicy.Key(p)==VenturePopupPolicy.Key(live))==true;

    internal static bool InRun(SupplyPiece piece,SupplyPiece[]? captured)=>
        piece.Verified && (captured==null || captured.Any(p=>p.Verified && p.SameDrop(piece)));

    // Keep the same 50% margin as the final reward-dialog check. A blocked
    // GC offer has its own budget even when ordinary restocks use a target.
    internal static int SealRoom(int reward)=>checked((reward*3+1)/2);
    internal static int RoomBudget(SupplySettings cfg,int tokens,int seals,int max,int today,int reward,bool started=false)
    {
        if(!cfg.Enabled || !cfg.Buy || !cfg.Deliver || !cfg.Valid() || tokens is <0 or >=65000 ||
            today<0 || today>=cfg.Daily || seals<0 || seals>max || max<=0 || reward is <=0 or >10000)return 0;
        int deficit=SealRoom(reward)-(max-seals);
        if(!started && deficit<=0)return 0;
        int available=cfg.AffordableVentures(tokens,seals,today);
        // Don't start a trip that cannot fit even the blocked offer. Once
        // started, use all spendable seals on this visit, one receipt at a time.
        return available*200>=deficit?available:0;
    }

    internal static int RoomBatch(SupplySettings cfg,int tokens,int seals,int max,int today,int reward,
        int remaining=int.MaxValue,bool started=false)=>
        Math.Max(0,Math.Min(Math.Min(remaining,cfg.Batch),RoomBudget(cfg,tokens,seals,max,today,reward,started)));

    // Require positive evidence for this character and exact item. Shared
    // models, locked pieces of an outfit and old cabinet-only scans do not count.
    internal static string CollectionBlock(OrganizerDresserSnapshot? saved,uint id,bool cabinet,DateTimeOffset now,bool? liveCabinet=null)
    {
        bool Fresh(DateTimeOffset at)=>at<=now && now-at<=TimeSpan.FromHours(24);
        if(cabinet && (liveCabinet==true || liveCabinet==null && saved?.CabinetKnown==true &&
            saved.CabinetAt is {} stamp && Fresh(stamp) && Array.BinarySearch(saved.Stored,id)>=0))return "";
        if(saved==null || saved.DresserItems==null || !Fresh(saved.At))return "Keep · refresh Glamour Dresser";
        if(Array.BinarySearch(saved.DresserItems,id)>=0)return "";
        if(!cabinet)return "Keep first copy · Glamour Dresser";
        if(liveCabinet==null && (!saved.CabinetKnown || saved.CabinetAt is not {} at || !Fresh(at)))return "Keep · check Armoire";
        return "Keep first copy · Armoire";
    }

    // Manual sales have no venture receipt. Bind them to one reviewed batch
    // and the exact slots. A moved item requires a fresh selection.
    internal static bool OtherBatch(SupplyPiece[]? batch)=>batch is {Length:>0} &&
        batch.All(p=>p.CanPostOther) && batch.DistinctBy(p=>p.Id).Count()==batch.Length &&
        batch.DistinctBy(p=>(p.Bag,p.Slot)).Count()==batch.Length;

    internal static bool OtherMatches(SupplyPiece current,SupplyPiece original,SupplyPiece? moved)=>
        current.SameOther(original) || original.CanPostOther && original.Bag>3 &&
        moved!=null && moved.Bag is >=0 and <=3 && original.Id==moved.Id &&
        original.OtherHq==moved.OtherHq && current.SameOther(moved);

    internal static MarketListing? OtherAsk(MarketResult result,uint item,uint home,bool hq,
        IReadOnlyDictionary<uint,string> worlds,DateTimeOffset now)
    {
        if(item==0 || home==0 || !worlds.ContainsKey(home) || result.PlainItem!=item ||
            result.FailedRegions.Length>0 || result.FetchedAt>now || now-result.FetchedAt>TimeSpan.FromMinutes(15))
            return null;
        // Prefer home, then the rest of its DC. Break price ties in favour
        // of the actual quality so equal NQ offers keep the usual rules.
        return result.RecentSingles(hq ? true : null,now)
            .Where(x=>worlds.TryGetValue(x.WorldId,out var name) && name==x.World)
            .OrderByDescending(x=>x.WorldId==home).ThenBy(x=>x.Price)
            .ThenByDescending(x=>x.Hq==hq).ThenBy(x=>x.WorldId).FirstOrDefault();
    }

    internal static SellerDecision OtherReference(SupplyPiece piece,uint home,int limit,MarketResult result,
        IReadOnlyDictionary<uint,string> worlds,DateTimeOffset requested,SellerSettings rules,DateTimeOffset now)
    {
        SellerDecision Keep(string why)=>new(SellerStatus.Skipped,null,why,"Home data center");
        if(!piece.CanPostOther || limit<=0 || !rules.Enabled || rules.ExcludedItems.Contains(piece.Id) ||
            result.FetchedAt<requested || now-result.FetchedAt>TimeSpan.FromMinutes(1) ||
            OtherAsk(result,piece.Id,home,piece.OtherHq,worlds,now) is not {} ask)
            return Keep("No fresh matching home or data center listing");
        if(ask.Hq && !piece.OtherHq)return MatchHqPrice(piece.Id,ask.Price,limit,rules,"Home data center · "+ask.World);
        string detail=$"{ask.World} · {ask.Price:N0} gil";
        int price=SellerPricing.Adjust(ask.Price,rules,rules.MinimumPrices.GetValueOrDefault(piece.Id,1));
        if(!piece.OtherHq && price>ask.Price &&
            OtherAsk(result,piece.Id,home,true,worlds,now) is {} high &&
            (high.WorldId==home)==(ask.WorldId==home) && price>high.Price)
            return Keep("Seller minimum exceeds the HQ price");
        if(ask.Price<=limit || price<=limit)return Keep(detail+" · at or below the sale threshold");
        return new(SellerStatus.Update,price,detail,"Home data center");
    }

    internal static bool Candidate(SupplyPiece piece,SupplySettings cfg,SupplyPiece? chosen=null)=>
        cfg.SaleLimit>0 && !piece.RelicProtected && piece.Verified && piece.PriceCandidate && piece.Market && !piece.StoreReward &&
        VentureReceiptPolicy.EligibleSource(cfg,piece.Bag,true) && (chosen==null || chosen.SameDrop(piece));

    // Known-high and unresolved prices can both enter Compare Prices.
    // Neither grants permission to submit the editor.
    internal static bool CanCompare(SupplyPiece piece,SupplySettings cfg,VentureMarket market,uint home,DateTimeOffset now)=>
        Candidate(piece,cfg) && !piece.Automatic && home!=0 && !market.Within(home,piece.Id,cfg.SaleLimit,now);

    internal static bool CanInspect(SupplyPiece current,SupplyPiece original,SupplySettings cfg,VentureMarket market,
        VentureMarket.Check check,ulong owner,uint home,DateTimeOffset now)=>
        check.Tracks(owner,home,original) && Candidate(original,cfg) && CanCompare(current,cfg,market,home,now) &&
        (current.SameDrop(original) || original.Verified && original.Bag>3 && current.Bag is >=0 and <=3 &&
            current.Id==original.Id && current.Receipt==(original.Receipt! with{Bag=current.Bag,Slot=current.Slot}));

    // An HQ single can cap the price of plain NQ gear, never the reverse.
    // Unidentified NQ materia cannot establish that there is no cheaper match.
    private static SellerOffer? PlainHq(IEnumerable<SellerOffer> offers)=>
        offers.Where(x=>x.Hq && !x.Mannequin && x.Materia=="" && x.Quantity==1 &&
            x.Price is >0 and <=SellerPricing.MaxPrice).MinBy(x=>x.Price);

    internal static long? HqReference(IEnumerable<SellerOffer> offers,bool hq)=>
        !hq && PlainHq(offers) is {} high && !offers.Any(x=>!x.Hq && !x.Mannequin &&
            (!SellerMateria.Known(x.Materia) || x.Materia=="" && (x.Quantity!=1 || x.Price<=high.Price)))
            ?high.Price:null;

    internal static bool CanSubmitPrice(int price,int ceiling)=>ceiling>0 && price>ceiling && price<=SellerPricing.MaxPrice;

    private static SellerDecision MatchHqPrice(uint item,long price,int ceiling,SellerSettings rules,string source)
    {
        // This is an exact match. Neither rounding nor an undercut should move
        // the listing, and a conflicting minimum means we keep the piece.
        source+=" · HQ reference for NQ";
        if(!rules.Enabled || rules.ExcludedItems.Contains(item) || price is <=0 or >SellerPricing.MaxPrice ||
            rules.MinimumPrices.GetValueOrDefault(item,1)>price)
            return new(SellerStatus.Skipped,null,"Seller rules prevent matching the HQ price",source);
        if(!CanSubmitPrice((int)price,ceiling))
            return new(SellerStatus.Skipped,null,$"{source} · {price:N0} gil at or below the ceiling",source);
        return new(SellerStatus.Update,(int)price,$"{source} · {price:N0} gil",source);
    }

    private static bool CurrentComparison(uint item,uint world,SellerComparison result,DateTimeOffset now)=>
        item!=0 && world!=0 && result.Complete && result.Error.Length==0 && result.ItemId==item &&
        result.WorldId==world && result.At<=now && now-result.At<=TimeSpan.FromMinutes(5) &&
        !result.Offers.Any(x=>x.Quantity==0 || x.Price is <=0 or >SellerPricing.MaxPrice);

    internal static SellerDecision Price(uint item,uint world,int ceiling,SellerComparison comparison,
        ISet<ulong> own,SellerSettings rules,DateTimeOffset now,bool outfit)=>
        Price(item,world,ceiling,comparison,own,rules,now,outfit,out _);

    internal static SellerDecision Price(uint item,uint world,int ceiling,SellerComparison comparison,
        ISet<ulong> own,SellerSettings rules,DateTimeOffset now,bool outfit,out int? calculated,bool hq=false,bool other=false)
    {
        calculated=null;
        if(!rules.Enabled || ceiling<=0 || !CurrentComparison(item,world,comparison,now))
            return new(SellerStatus.Skipped,null,"Seller disabled or comparison unavailable","Live listings");
        if(rules.ExcludedItems.Contains(item))
            return new(SellerStatus.Skipped,null,"Excluded by your item rule.","Live listings");
        if(HqReference(comparison.Offers,hq) is {} match)
        {
            // Retain the raw ask for the independent delivery check, even
            // when the sale is blocked. Never send it to the editor directly.
            calculated=(int)match;
            return MatchHqPrice(item,match,ceiling,rules,"Live listings");
        }
        var high=hq?null:PlainHq(comparison.Offers);
        var ask=comparison.Offers.Where(x=>x.Hq==hq && !x.Mannequin && x.Materia=="").MinBy(x=>x.Price);
        if(other && ask==null)
            return new(SellerStatus.Skipped,null,"No matching home listing","Live listings");
        // A minimum, rounding or outlier adjustment cannot promote a low ask.
        if(ask!=null && ask.Price<=ceiling)
        {
            calculated=(int)ask.Price;
            return new(SellerStatus.Skipped,null,"Home price at or below the ceiling","Live listings");
        }
        // A new offer has no previous sale price. Never use the editor's
        // initial vendor value as an existing listing or an increase limit.
        var decision=SellerPricing.Decide(item,world,hq,0,comparison,own,rules,now,"",outfit);
        if(!decision.CanApply)return decision;
        if(high!=null && decision.Price>high.Price)
            return new(SellerStatus.Skipped,null,"Seller price exceeds the HQ listing. Gear kept.",decision.Source);
        calculated=decision.Price;
        return decision.Price>ceiling?decision:
            new(SellerStatus.Skipped,null,$"Seller price {decision.Price:N0} gil does not exceed {ceiling:N0} gil. Gear kept.",decision.Source);
    }

    // A failed search is never a comparison or evidence for a hand-in.
    // Distinguish an explicit zero-row error or no reply at all from a partial,
    // conflicting or differently owned response.
    internal readonly record struct LookupFailure(uint Item,uint World,DateTimeOffset At,int Error)
    {
        internal string Reason=>Error==0?"retainer comparison timed out":$"retainer comparison error {Error}";
    }
    internal static LookupFailure? Unavailable(SellerComparisonCapture capture,uint item,uint home,
        DateTimeOffset opened,DateTimeOffset now,bool hq=false)
    {
        if(item==0 || home==0 || capture.Item!=item || capture.World!=home || capture.Hq!=hq || capture.Materia!="" ||
            capture.RequestedAt<opened || capture.RequestedAt>now || now-capture.RequestedAt>TimeSpan.FromMinutes(1) ||
            capture.ReceivedCount!=0 || capture.PacketRequest!=null || capture.HistoryReceived)return null;
        bool failed=capture.Expected==0 && capture.Error!=0 && capture.RespondedAt>=capture.RequestedAt && capture.RespondedAt<=now;
        bool silent=capture.Expected<0 && capture.Error==0 && capture.RespondedAt==default &&
            now-capture.RequestedAt>=TimeSpan.FromSeconds(9);
        return failed || silent?new LookupFailure(item,home,capture.RequestedAt,capture.Error):null;
    }

    internal enum ReferenceUse { None, Information, Listing, CheckNq, HqOrDelivery }

    // A sale-only check against an existing live HQ price can omit HQ pages.
    // Expert Delivery always compares both qualities on other worlds.
    internal static bool NeedsHqListings(ReferenceUse use,bool checkForDelivery)=>
        use is ReferenceUse.Listing or ReferenceUse.HqOrDelivery ||
        checkForDelivery && use is ReferenceUse.Information or ReferenceUse.CheckNq;

    internal static bool NeedsReference(uint item,uint home,int ceiling,SellerComparison result,DateTimeOffset opened,
        SellerSettings rules,DateTimeOffset now,bool outfit,int? calculated,MarketSearch.LootPrices? quote)=>
        ReferencePlan(item,home,ceiling,result,null,opened,rules,now,outfit,calculated,quote)==ReferenceUse.Listing;

    internal static ReferenceUse ReferencePlan(uint item,uint home,int ceiling,SellerComparison? result,LookupFailure? failure,
        DateTimeOffset opened,SellerSettings rules,DateTimeOffset now,bool outfit,int? calculated,MarketSearch.LootPrices? quote,
        bool checkForDelivery=false,bool hq=false,bool other=false)
    {
        if(!rules.Enabled || rules.ExcludedItems.Contains(item) || ceiling<=0 || item==0 || home==0)
            return ReferenceUse.None;
        if(failure is {} missing)
        {
            if(result!=null || calculated!=null || missing.Item!=item || missing.World!=home || missing.At<opened ||
                missing.At>now || now-missing.At>TimeSpan.FromMinutes(1))return ReferenceUse.None;
        }
        else if(result==null || result.At<opened || !CurrentComparison(item,home,result,now))return ReferenceUse.None;
        else
        {
            if(HqReference(result.Offers,hq) is {} match)
            {
                if(match<=ceiling)
                {
                    // A low ask can never be replaced with a higher sale. When
                    // home history is thin, seek an independent GC reference.
                    if(other || !checkForDelivery || !result.HistoryComplete || rules.MinimumPrices.ContainsKey(item))
                        return ReferenceUse.None;
                    var history=VentureMarket.RecentSales(result,now);
                    return history.Count<3 && history.Median<=ceiling ? ReferenceUse.Information:ReferenceUse.None;
                }
                // With only a home HQ offer, look for a cheaper NQ reference
                // before posting. Manual Other Gear stays home-first.
                return !other && !result.Offers.Any(x=>!x.Hq && !x.Mannequin && x.Materia=="")
                    ?ReferenceUse.CheckNq:ReferenceUse.None;
            }
            if(calculated>ceiling)return ReferenceUse.None;
            var comparable=result.Offers.Where(x=>(x.Hq==hq || outfit && rules.CombineLevelOneOutfitQuality) && !x.Mannequin).ToArray();
            if(comparable.Any(x=>!SellerMateria.Known(x.Materia)))return ReferenceUse.None;
            if(comparable.Any(x=>x.Materia==""))
            {
                // A low live ask with too few sales can seek corroboration for
                // delivery only. Never replace a valid home decision or use
                // the undercut to cross the ceiling.
                if(!checkForDelivery || calculated is not >0 || !result.HistoryComplete ||
                   !comparable.Any(x=>!x.Hq && x.Materia=="" && x.Price<=ceiling))return ReferenceUse.None;
                var sales=VentureMarket.RecentSales(result,now);
                return sales.Count<3 && sales.Median<=ceiling ? ReferenceUse.Information : ReferenceUse.None;
            }
        }

        // A low NQ ask still protects the ordinary home decision. Sales
        // history alone is not a competing listing. It can block a regional
        // NQ sale without disqualifying an exact HQ match.
        var fresh=quote!=null && quote.Item==item && quote.Checked<=now && now-quote.Checked<=TimeSpan.FromMinutes(15)
            ?quote:null;
        if(fresh?.EffectiveAsk is >0 && fresh.EffectiveAsk<=ceiling)return ReferenceUse.Information;
        if(calculated!=null || fresh is {Sales:>=3,Median:>0} && fresh.Median<=ceiling)
            return hq || other || fresh?.Asking is >0 ? ReferenceUse.Information : ReferenceUse.HqOrDelivery;
        return ReferenceUse.Listing;
    }

    internal static SellerDecision ReferencePrice(uint item,uint home,int ceiling,MarketResult result,
        DateTimeOffset requested,SellerSettings rules,DateTimeOffset now)=>
        ReferencePrice(item,home,ceiling,result,requested,rules,now,out _);

    internal static SellerDecision ReferencePrice(uint item,uint home,int ceiling,MarketResult result,
        DateTimeOffset requested,SellerSettings rules,DateTimeOffset now,out VentureMarket.WorldPrice? delivery,
        SellerComparison? liveHq=null,bool hqOrDelivery=false)
    {
        delivery=null;
        const string source="Where Is Cheap";
        SellerDecision Keep(string why)=>new(SellerStatus.Skipped,null,source+" · "+why,source);
        if(result.FailedRegions.Length>0)return Keep("incomplete search · "+string.Join(", ",result.FailedRegions));
        if(!rules.Enabled || ceiling<=0 || rules.ExcludedItems.Contains(item) || home==0 || item==0 ||
           item!=result.PlainItem || result.FetchedAt<requested || result.FetchedAt>now ||
           now-result.FetchedAt>TimeSpan.FromMinutes(1))return Keep("incomplete or stale search");
        var recent=result.RecentSingles(null,now).ToArray();
        // A live HQ-only comparison can cap a sale. It cannot serve as its
        // own independent reference, and must still be current on Apply.
        long? cap=null;
        string hqSource=source;
        if(liveHq!=null)
        {
            if(!CurrentComparison(item,home,liveHq,now) || liveHq.At>requested ||
                HqReference(liveHq.Offers,false) is not {} livePrice || liveHq.Offers.Any(x=>!x.Hq && !x.Mannequin && x.Materia==""))
                return Keep("home HQ comparison changed");
            cap=livePrice;
            hqSource="Live listings";
        }
        else if(recent.Where(x=>x.Hq).MinBy(x=>x.Price) is {} high)
        {
            cap=high.Price;
            hqSource+=" · "+high.World;
        }
        // Rank raw single-item prices before any Seller adjustments. On a
        // tie use NQ, and retain the original listing through confirmation.
        var local=recent.Where(x=>x.WorldId==home).MinBy(x=>x.Price);
        var external=recent.Where(x=>x.WorldId!=home).MinBy(x=>(x.Price,x.Hq,x.WorldId));
        if(external!=null && external.Price<=ceiling)
        {
            var proof=new VentureMarket.WorldPrice(item,home,ceiling,external,result.FetchedAt);
            if(external.Price==ceiling)return Keep(proof.SourceLabel+" · at ceiling");
            if(local!=null && local.Price>ceiling)return Keep(proof.SourceLabel+" · home listing above ceiling");
            if(rules.MinimumPrices.ContainsKey(item))return Keep(proof.SourceLabel+" · Seller minimum price");
            delivery=proof;
            return Keep(proof.SourceLabel+" · below ceiling");
        }
        if(cap is {} match && !recent.Any(x=>!x.Hq && x.Price<=match))
            return MatchHqPrice(item,match,ceiling,rules,hqSource);
        var cheapest=recent.Where(x=>!x.Hq && x.WorldId!=home).MinBy(x=>x.Price);
        if(cheapest==null)return Keep("no recent matching listings on other worlds");
        string detail=$"{cheapest.World} · {cheapest.Price:N0} gil";
        if(hqOrDelivery)return Keep(detail+" · low home sales history");
        if(local!=null && local.Price<=ceiling)return Keep("low home listing conflicts with the live comparison");
        int price=SellerPricing.Adjust(cheapest.Price,rules,rules.MinimumPrices.GetValueOrDefault(item,1));
        if(price>cap)return Keep(detail+" · Seller price exceeds the HQ listing");
        if(price<=ceiling)return Keep(detail+$" · final {price:N0} gil at or below ceiling");
        return new(SellerStatus.Update,price,source+" · "+detail,source);
    }

    internal static void MoveSelection(SupplyPiece[]? batch,SupplyPiece from,SupplyPiece to)
    {
        if(batch==null || !from.Verified || !to.Verified || from.Bag<=3 || to.Bag is <0 or >3 ||
            to.Receipt!=(from.Receipt! with{Bag=to.Bag,Slot=to.Slot}))return;
        int index=Array.FindIndex(batch,from.SameDrop);
        if(index>=0)batch[index]=to;
    }

    // Only a complete set of separately verified drops may share an item ID.
    // Freeze the set when opening an editor or selecting an officer row.
    private static bool ValidCopies(SupplyPiece p)=>
        p.VerifiedLocations is not {} copies || p.Verified && copies.Length>1 &&
        copies.Contains((p.Bag,p.Slot)) && copies.Distinct().Count()==copies.Length &&
        copies.All(k=>VentureReceiptPolicy.GearLocation(k.Bag,k.Slot));

    internal static bool SameCopies(SupplyPiece expected,SupplyPiece live)=>
        expected.SameDrop(live) && ValidCopies(expected) && ValidCopies(live) &&
        (expected.VerifiedLocations is {} copies
            ? live.VerifiedLocations is {} current && copies.ToHashSet().SetEquals(current)
            : live.VerifiedLocations==null);

    // The exact selected slot must disappear. A second copy elsewhere is
    // expected only if it was verified there and is still in that very slot.
    private static bool CopiesAt(SupplyPiece piece,Dictionary<(int Bag,int Slot),uint> live,bool removed)
    {
        var source=(piece.Bag,piece.Slot);
        if(piece.Id==0 || !ValidCopies(piece) || !live.TryGetValue(source,out uint id) ||
            id!=(removed?0u:piece.Id))return false;
        var slots=piece.VerifiedLocations;
        return live.Values.Count(x=>x==piece.Id)==(slots?.Length??1)-(removed?1:0) &&
            (slots==null || slots.All(k=>k==source || live.GetValueOrDefault(k)==piece.Id));
    }

    internal static bool SelectedGone(SupplyPiece piece,Dictionary<(int Bag,int Slot),uint> live)=>
        CopiesAt(piece,live,true);

    internal static SupplyPiece StagedPiece(SupplyPiece source,(int Bag,int Slot) to,SupplyStamp relocated)=>
        source with{Bag=to.Bag,Slot=to.Slot,Receipt=relocated,
            VerifiedLocations=source.VerifiedLocations?.Select(k=>k==(source.Bag,source.Slot)?to:k).ToArray()};

    internal static bool TransferConfirmed(SupplyPiece from,(int Bag,int Slot) to,
        Dictionary<(int Bag,int Slot),uint> before,Dictionary<(int Bag,int Slot),uint> after,bool other=false)
    {
        var key=(from.Bag,from.Slot);
        return (other?from.CanPostOther:from.Verified) && from.Bag>3 && to.Bag is >=0 and <=3 && to.Slot is >=0 and <35 &&
            before.TryGetValue(to,out var empty) && empty==0 && before.Count==after.Count &&
            CopiesAt(from,before,false) &&
            before.All(p=>after.TryGetValue(p.Key,out var value) &&
                value==(p.Key==key?0u:p.Key==to?from.Id:p.Value));
    }

    // Return to Inventory chooses its own destination. Only accept one new
    // slot, the original slot emptied, and every other slot unchanged.
    internal static (int Bag,int Slot)? ReturnedToInventory(SupplyPiece from,
        Dictionary<(int Bag,int Slot),uint> before,Dictionary<(int Bag,int Slot),uint> live,bool other=false)
    {
        if((other?!from.CanPostOther:!from.Verified) || from.Id==0 || from.Bag is <3200 or >3500 || from.Slot<0)return null;
        foreach(var (key,item) in live)
            if(key.Bag is >=0 and <=3 && item==from.Id && TransferConfirmed(from,key,before,live,other))
                return key;
        return null;
    }

    // Only the one in-flight command has a pre-move snapshot. Never search
    // old receipts or follow a matching item to another slot.
    internal static bool ReversedTransfer(SupplyPiece original,SupplyPiece sent,
        Dictionary<(int Bag,int Slot),uint> before,Dictionary<(int Bag,int Slot),uint> live,
        MarketStock[] stock,MarketStock[] reopened)=>
        original.Verified && original.Id>0 && original.Bag is >=3200 and <=3500 && original.Slot>=0 &&
        sent.Verified && sent.Bag is >=0 and <=3 && sent.Slot is >=0 and <35 &&
        SameCopies(StagedPiece(original,(sent.Bag,sent.Slot),original.Receipt! with{Bag=sent.Bag,Slot=sent.Slot}),sent) &&
        CopiesAt(original,before,false) &&
        before.TryGetValue((sent.Bag,sent.Slot),out var empty) && empty==0 &&
        before.Count==live.Count &&
        before.All(pair=>live.TryGetValue(pair.Key,out var id) && id==pair.Value) &&
        SameStock(stock,reopened);

    internal static bool SameStock(MarketStock[] before,MarketStock[] after)=>
        before.Length==after.Length && before.All(old=>after.Any(x=>old.SamePricingItem(x) && x.Price==old.Price));

    internal static bool ListingReturned(SupplyPiece sent,Dictionary<(int Bag,int Slot),uint> inventory,
        MarketStock[] before,MarketStock[] reopened)=>
        VentureReceiptPolicy.GearLocation(sent.Bag,sent.Slot) && CopiesAt(sent,inventory,false) && SameStock(before,reopened);

    internal static bool ListingConfirmed(MarketStock[] before,MarketStock[]? observed,MarketStock[] reopened,
        SupplyPiece sent,int price,Dictionary<(int Bag,int Slot),uint> inventory,bool other=false)=>
        observed!=null && (other?sent.CanPostOther:sent.Verified) && VentureReceiptPolicy.GearLocation(sent.Bag,sent.Slot) &&
        SelectedGone(sent,inventory) &&
        Posted(before,observed,sent.Id,price,true,other && sent.OtherHq) && SameStock(observed,reopened) &&
        Posted(before,reopened,sent.Id,price,true,other && sent.OtherHq);

    internal static bool Posted(MarketStock[] before,MarketStock[] after,uint item,int price,bool sourceGone,bool hq=false)=>
        sourceGone && item>0 && price>0 && before.Length<20 && after.Length==before.Length+1 &&
        after.Any(x=>x.Slot is >=0 and <20 && before.All(o=>o.Slot!=x.Slot) && x.ItemId==item &&
            x.Price==price && x.Quantity==1 && x.Hq==hq && x.Materia=="") &&
        before.All(old=>after.Any(x=>old.SamePricingItem(x) && x.Price==old.Price));
}
