namespace EquinoxCompanion;

internal static class VentureRewardPolicy
{
    internal static bool LowSpace(int free)=>free is >=0 and <5;
    internal static bool Due(SupplySettings cfg,SupplyForecast forecast,int free)=>
        cfg.Enabled && (LowSpace(free) || cfg.Buy && forecast.Below(cfg.Restock));

    // Require positive evidence for this character and exact item. Shared
    // models, locked pieces of an outfit and old cabinet-only scans do not count.
    internal static string CollectionBlock(OrganizerDresserSnapshot? saved,uint id,bool cabinet,DateTimeOffset now)
    {
        bool Fresh(DateTimeOffset at)=>at<=now && now-at<=TimeSpan.FromHours(24);
        if(saved==null || saved.DresserItems==null || !Fresh(saved.At))return "Keep · refresh Glamour Dresser";
        if(Array.BinarySearch(saved.DresserItems,id)>=0)return "";
        if(!cabinet)return "Keep first copy · Glamour Dresser";
        if(!saved.CabinetKnown || saved.CabinetAt is not {} at || !Fresh(at))return "Keep · check Armoire";
        return Array.BinarySearch(saved.Stored,id)>=0?"":"Keep first copy · Armoire";
    }

    internal static bool Candidate(SupplyPiece piece,SupplySettings cfg,SupplyPiece? chosen=null)=>
        cfg.SaleLimit>0 && piece.Verified && piece.PriceCandidate && piece.Market && !piece.StoreReward &&
        VentureReceiptPolicy.EligibleSource(cfg,piece.Bag,true) && (chosen==null || chosen.SameDrop(piece));

    internal static bool CanPost(SupplyPiece piece,SupplySettings cfg,VentureMarket market,uint home,DateTimeOffset now)=>
        Candidate(piece,cfg) && !piece.Automatic && home!=0 && market.Above(home,piece.Id,cfg.SaleLimit,now);

    internal static SellerDecision Price(uint item,uint world,int ceiling,SellerComparison comparison,
        ISet<ulong> own,SellerSettings rules,DateTimeOffset now,bool outfit)
    {
        // A new offer has no previous sale price. Never use the editor's
        // initial vendor value as an existing listing or an increase limit.
        var decision=SellerPricing.Decide(item,world,false,0,comparison,own,rules,now,"",outfit);
        if(!decision.CanApply)return decision;
        return ceiling>0 && decision.Price>ceiling?decision:
            new(SellerStatus.Skipped,null,$"Seller price {decision.Price:N0} gil does not exceed {ceiling:N0} gil. Gear kept.",decision.Source);
    }

    internal static bool TransferConfirmed(SupplyPiece from,(int Bag,int Slot) to,
        Dictionary<(int Bag,int Slot),uint> before,Dictionary<(int Bag,int Slot),uint> after)
    {
        var key=(from.Bag,from.Slot);
        return from.Verified && from.Bag>3 && to.Bag is >=0 and <=3 && to.Slot is >=0 and <35 &&
            before.GetValueOrDefault(key)==from.Id && before.TryGetValue(to,out var empty) && empty==0 &&
            before.Values.Count(v=>v==from.Id)==1 && before.Count==after.Count &&
            before.All(p=>after.TryGetValue(p.Key,out var value) &&
                value==(p.Key==key?0u:p.Key==to?from.Id:p.Value));
    }

    internal static bool SameStock(MarketStock[] before,MarketStock[] after)=>
        before.Length==after.Length && before.All(old=>after.Any(x=>old.SamePricingItem(x) && x.Price==old.Price));

    internal static bool Posted(MarketStock[] before,MarketStock[] after,uint item,int price,bool sourceGone)=>
        sourceGone && item>0 && price>0 && before.Length<20 && after.Length==before.Length+1 &&
        after.Any(x=>x.Slot is >=0 and <20 && before.All(o=>o.Slot!=x.Slot) && x.ItemId==item &&
            x.Price==price && x.Quantity==1 && !x.Hq && x.Materia=="") &&
        before.All(old=>after.Any(x=>old.SamePricingItem(x) && x.Price==old.Price));
}
