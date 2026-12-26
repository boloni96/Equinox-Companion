namespace EquinoxCompanion;

internal static class VentureRewardPolicy
{
    internal static bool LowSpace(int free)=>free is >=0 and <5;
    internal static bool Due(SupplySettings cfg,SupplyForecast forecast,int free)=>
        cfg.Enabled && (LowSpace(free) || cfg.Buy && forecast.Below(cfg.Restock));

    // ComArmGcArmyEnterLobby_00325 maps the unlocked squadron quest and
    // entrance to each company. Exit prompts are separate localized Warp rows.
    internal sealed record BarracksRoute(string Name,uint Quest,uint City,uint Crystal,uint Interior,
        uint Entrance,uint Exit,uint ExitWarp,System.Numerics.Vector3 Officer)
    {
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

    internal static bool InRun(SupplyPiece piece,SupplyPiece[]? captured)=>
        piece.Verified && (captured==null || captured.Any(p=>p.Verified && p.SameDrop(piece)));

    // Keep the same 50% margin as the final reward-dialog check. Buying
    // space is permitted above the hourly target only for an actual GC offer.
    internal static int SealRoom(int reward)=>checked((reward*3+1)/2);
    internal static int RoomBatch(SupplySettings cfg,int tokens,int seals,int max,int today,int reward)
    {
        if(!cfg.Enabled || !cfg.Buy || !cfg.Deliver || !cfg.Valid() || tokens is <0 or >=65000 ||
            today<0 || today>=cfg.Daily || seals<0 || seals>max || max<=0 || reward is <=0 or >10000)return 0;
        int deficit=SealRoom(reward)-(max-seals);
        if(deficit<=0)return 0;
        int need=(deficit+199)/200;
        if(need>cfg.Daily-today || need>65000-tokens || (seals-cfg.KeepSeals)/200<need)return 0;
        return Math.Min(cfg.Batch,need);
    }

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
