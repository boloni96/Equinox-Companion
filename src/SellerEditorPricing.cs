namespace EquinoxCompanion;

// A new item's editor opens with a game-supplied value. Only a slot in
// RetainerMarket has an existing listing to reprice or protect from increases.
internal static class SellerEditorPricing
{
    internal static SellerDecision Suggest(MarketStock item,bool existing,uint world,SellerComparison? comparison,
        ISet<ulong> own,SellerSettings settings,DateTimeOffset now,bool outfit)=>
        SellerPricing.Decide(item.ItemId,world,item.Hq,existing?item.Price:0,comparison,
            own,settings,now,item.Materia,outfit);

    internal static bool SearchNeeded(MarketStock item,bool existing,uint world,SellerSettings settings,
        SellerComparisonCapture capture,DateTimeOffset opened,DateTimeOffset now,
        SellerComparison? comparison,SellerDecision local,bool outfit)
    {
        if(existing || local.Status!=SellerStatus.Skipped || !settings.Enabled || settings.ExcludedItems.Contains(item.ItemId) ||
            item.ItemId==0 || item.Quantity!=1 || item.Materia!="" || world==0 ||
            capture.Item!=item.ItemId || capture.World!=world || capture.Hq!=item.Hq || capture.Materia!="" ||
            capture.RequestedAt<opened || capture.RequestedAt>now || now-capture.RequestedAt>TimeSpan.FromMinutes(1))return false;
        if(VentureRewardPolicy.Unavailable(capture,item.ItemId,world,opened,now,item.Hq)!=null)return true;
        if(comparison==null || !comparison.Complete || comparison.Error.Length!=0 || comparison.ItemId!=item.ItemId ||
            comparison.WorldId!=world || comparison.At!=capture.RequestedAt)return false;
        return !comparison.Offers.Any(x=>x.Quantity==0 || x.Price is <=0 or >SellerPricing.MaxPrice ||
            (!x.Mannequin && (x.Hq==item.Hq || outfit && settings.CombineLevelOneOutfitQuality) &&
                (x.Materia=="" || !SellerMateria.Known(x.Materia))));
    }

    // This is a suggestion only. It never changes the editor, reprices an
    // existing listing or supplies a price to Expert Delivery.
    internal static SellerDecision SuggestReference(MarketStock item,SellerSettings rules,MarketResult result,
        DateTimeOffset requested,DateTimeOffset now)
    {
        const string source="Where Is Cheap";
        SellerDecision Hold(string reason)=>new(SellerStatus.Skipped,null,reason,source);
        if(!rules.Enabled || rules.ExcludedItems.Contains(item.ItemId) || item.Quantity!=1 || item.Materia!="" ||
            item.ItemId==0 || result.PlainItem!=item.ItemId || result.FetchedAt<requested ||
            result.FetchedAt>now || now-result.FetchedAt>TimeSpan.FromMinutes(1))
            return Hold("Item, rules or search time changed");
        if(result.FailedRegions.Length>0)return Hold("Incomplete search · "+string.Join(", ",result.FailedRegions));
        var cheapest=result.RecentSingles(item.Hq,now).MinBy(x=>x.Price);
        string quality=item.Hq?"HQ":"NQ";
        if(cheapest==null)return Hold($"No matching {quality} listings reviewed in the past hour");
        int price=SellerPricing.Adjust(cheapest.Price,rules,rules.MinimumPrices.GetValueOrDefault(item.ItemId,1));
        return new(SellerStatus.Update,price,$"{cheapest.World} · {quality} · {cheapest.Price:N0} gil · adjusted by your pricing rules",source);
    }
}
