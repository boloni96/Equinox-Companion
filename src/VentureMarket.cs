namespace EquinoxCompanion;

// The cache belongs to the price display. A delivery requires a successful
// result for that particular visit, owner, world and inventory receipt.
internal sealed class VentureMarket
{
    internal sealed class Check(ulong owner,uint world,SupplyPiece[] pieces,DateTimeOffset until)
    {
        internal readonly ulong Owner=owner;
        internal readonly uint World=world;
        internal readonly DateTimeOffset Until=until;
        internal readonly uint[] Items=pieces.Select(p=>p.Id).Distinct().ToArray();
        internal readonly HashSet<uint> Received=[];
        internal int Offset;
        internal bool Done,Aborted;
        // A failed lookup can still identify the item to compare at the bell.
        // Only an actual quote can authorize the delivery path.
        internal bool Tracks(ulong character,uint home,SupplyPiece live)=>
            Done && !Aborted && Owner==character && World==home && pieces.Any(p=>p.SameDrop(live));
        internal bool Includes(ulong character,uint home,SupplyPiece live)=>
            Received.Contains(live.Id) && Tracks(character,home,live);
    }

    // A Where Is Cheap listing belongs only to this drop in this run. It
    // cannot populate the home cache, supply sale history or price a copy.
    internal sealed record WorldPrice(uint Item,uint Home,int Limit,MarketListing Listing,DateTimeOffset Checked)
    {
        internal bool Valid(uint home,uint item,int limit,DateTimeOffset now)=>
            Home==home && Item==item && Limit==limit && Listing.WorldId!=0 && Listing.WorldId!=home &&
            !Listing.Hq && Listing.Quantity==1 && Listing.Price is >0 and <=SellerPricing.MaxPrice && Listing.Price<limit &&
            Checked<=now && now-Checked<=TimeSpan.FromMinutes(15) &&
            Listing.Reviewed>=now.AddHours(-1).ToUnixTimeSeconds() && Listing.Reviewed<=now.ToUnixTimeSeconds();
    }

    internal sealed record BellPrice(ulong Owner,uint World,SupplyStamp Drop,MarketSearch.LootPrices? Quote,WorldPrice? Reference=null)
    {
        internal bool ForDrop(ulong owner,uint home,SupplyStamp drop)=>
            Owner!=0 && World!=0 && Owner==owner && World==home && !drop.Retired && Drop==drop;
        internal bool Matches(ulong owner,uint home,SupplyPiece piece,DateTimeOffset now)=>
            piece.Verified && ForDrop(owner,home,piece.Receipt!) && !piece.RelicProtected &&
            piece.Market && piece.PriceCandidate && !piece.StoreReward &&
            (Reference is {} other ? Quote==null && other.Valid(home,piece.Id,other.Limit,now) :
                Quote is {} q && piece.Id==q.Item && q.Checked<=now && now-q.Checked<=TimeSpan.FromMinutes(15));
    }

    // A complete live comparison may replace missing public data for this
    // reward. A cheaper HQ ask can cap the price but cannot replace NQ sales.
    internal static BellPrice? FromBell(ulong owner,uint home,SupplyPiece piece,int limit,
        SellerComparison result,DateTimeOffset opened,DateTimeOffset now)
    {
        if(owner==0 || home==0 || limit<=0 || !piece.Verified || piece.RelicProtected || !piece.Market || !piece.PriceCandidate || piece.StoreReward ||
           !result.Complete || !result.HistoryComplete || result.Error.Length!=0 || result.WorldId!=home ||
           result.ItemId!=piece.Id || result.At<opened || result.At>now || now-result.At>TimeSpan.FromMinutes(5) ||
           result.Offers.Any(o=>o.Quantity==0 || o.Price is <=0 or >SellerPricing.MaxPrice))return null;
        var ask=result.Offers.Where(o=>!o.Hq && !o.Mannequin && o.Materia=="").Select(o=>(long?)o.Price).Min();
        var (median,n)=RecentSales(result,now);
        var quote=new MarketSearch.LootPrices(piece.Id,median,n,ask,home.ToString(),result.At)
            {HqAsking=VentureRewardPolicy.HqReference(result.Offers,false)};
        if(!VentureSupplyPolicy.PriceAllowed(limit,median,quote.EffectiveAsk,n,now-result.At))return null;
        return new(owner,home,piece.Receipt!,quote);
    }

    internal static (long Median,int Count) RecentSales(SellerComparison result,DateTimeOffset now)
    {
        var sales=result.History.Where(h=>!h.Hq && !h.Mannequin && h.Quantity>0 &&
            h.Price is >0 and <=SellerPricing.MaxPrice && h.At>=now.AddDays(-7) && h.At<=now)
            .OrderByDescending(h=>h.At).Take(20).Select(h=>h.Price).Order().ToArray();
        int n=sales.Length;
        return (n==0?0:(sales[(n-1)/2]+sales[n/2]+1)/2,n);
    }

    internal bool Record(BellPrice price,ulong owner,uint home,SupplyPiece piece,int limit,DateTimeOffset now)
    {
        if(!price.Matches(owner,home,piece,now) || Above(home,piece.Id,limit,now))return false;
        if(price.Reference is {} other)return other.Limit==limit && piece.Rarity is 2 or 3;
        if(price.Quote is not {} q ||
            !VentureSupplyPolicy.PriceAllowed(limit,q.Median,q.EffectiveAsk,q.Sales,now-q.Checked))return false;
        prices[(home,piece.Id)]=q;
        retry.Remove((home,piece.Id));
        return true;
    }

    internal bool AllowsReference(BellPrice price,ulong owner,uint home,SupplyStamp drop,SupplySettings cfg,
        SellerSettings rules,DateTimeOffset now)=>
        cfg.Deliver && rules.Enabled && !rules.ExcludedItems.Contains(drop.Item) && !rules.MinimumPrices.ContainsKey(drop.Item) &&
        price.Quote==null && price.Reference is {} other && price.ForDrop(owner,home,drop) &&
        other.Valid(home,drop.Item,cfg.SaleLimit,now) && !Above(home,drop.Item,cfg.SaleLimit,now);

    private readonly Dictionary<(uint World,uint Item),MarketSearch.LootPrices> prices=[];
    private readonly Dictionary<(uint World,uint Item),DateTimeOffset> retry=[];
    private Task<MarketSearch.LootBatch>? request;
    private CancellationTokenSource? cancel;
    private uint[] batch=[];
    internal Check? Pending {get;private set;}
    internal DateTimeOffset Next {get;private set;}
    internal MarketSearch.LootPrices? Get(uint world,uint item)=>prices.GetValueOrDefault((world,item));

    internal bool Due(uint world,SupplyPiece piece,DateTimeOffset now)=>
        piece.Market && piece.PriceCandidate && world!=0 && now>=retry.GetValueOrDefault((world,piece.Id)) &&
        (Get(world,piece.Id) is not {} price || price.Checked>now || now-price.Checked>TimeSpan.FromMinutes(15));

    internal bool Within(uint world,uint item,int limit,DateTimeOffset now)=>
        Get(world,item) is {} q && VentureSupplyPolicy.PriceAllowed(limit,q.Median,q.EffectiveAsk,q.Sales,now-q.Checked);

    internal bool Above(uint world,uint item,int limit,DateTimeOffset now)=>
        limit>0 && Get(world,item) is {} q && q.Checked<=now && now-q.Checked<=TimeSpan.FromMinutes(15)
        && (q.Median>limit || q.EffectiveAsk>limit);

    internal string Block(uint world,uint item,int limit,DateTimeOffset now,bool verified=false)
    {
        if(limit<=0)return "Marketable · protected";
        if(Get(world,item) is not {} quote || quote.Checked>now || now-quote.Checked>TimeSpan.FromMinutes(15))
            return "Home market price unverified";
        // Only a verified NQ reward may use the HQ price for delivery.
        // An unrelated manual piece with the same ID still needs its own NQ ask.
        if(!verified && quote.HqAsking!=null)quote=quote with{HqAsking=null};
        if(VentureSupplyPolicy.PriceAllowed(limit,quote.Median,quote.EffectiveAsk,quote.Sales,now-quote.Checked))return "";
        if(quote.Median>limit || quote.EffectiveAsk>limit)return "Above market ceiling";
        return MissingQuote(quote);
    }

    internal static string MissingQuote(MarketSearch.LootPrices quote)
    {
        bool missingAsk=quote.EffectiveAsk is not >0;
        if(quote.Sales<3)return $"Home market · {quote.Sales}/3 NQ sales"+(missingAsk?" · no NQ listing":"");
        return missingAsk?"Home market · no NQ listing":"Home market · no verified median";
    }

    internal static SupplyPiece[] Candidates(IEnumerable<SupplyPiece> pieces,int limit,SupplyPiece[]? selected)=>
        limit<=0?[]:pieces.Where(p=>p.Id>0 && !p.RelicProtected && p.Market && p.PriceCandidate &&
            (selected==null?p.Verified:selected.Any(s=>s.CanDeliver && s.SameDrop(p)))).ToArray();

    // Rebuild the approved list from live inventory. A manual selection can
    // shrink after pricing, but can never expand to other rewards.
    internal static SupplyPiece[] Approve(IEnumerable<SupplyPiece> live,SupplyPiece[]? selected,
        Check? check,ulong owner,uint home)=>live.Where(p=>
            (selected==null?p.Automatic:selected.Any(s=>s.Approves(p))) &&
            (!p.Market || check?.Includes(owner,home,p)==true)).ToArray();

    internal Check? Begin(ulong owner,uint home,SupplyPiece[] pieces,DateTimeOffset now,
        IReadOnlyDictionary<SupplyStamp,BellPrice>? bell=null)
    {
        if(owner==0 || home==0 || pieces.Length==0)return null;
        Cancel();
        // The display cache alone is never sufficient. Carry only unchanged
        // live evidence from the same run, after the sale editor closed.
        var covered=new HashSet<uint>();
        if(bell is {Count:>0}){
            // Transport requests are grouped by item ID. Each individual
            // piece still needs fresh evidence from its own editor.
            foreach(var group in pieces.GroupBy(p=>p.Id))
                if(group.DistinctBy(p=>(p.Bag,p.Slot)).Count()==group.Count() &&
                   group.All(p=>p.Receipt is {} stamp && bell.TryGetValue(stamp,out var price) &&
                       price.Matches(owner,home,p,now) &&
                       (price.Reference!=null?p.Automatic:ReferenceEquals(Get(home,p.Id),price.Quote))))
                    covered.Add(group.Key);
            pieces=pieces.OrderByDescending(p=>covered.Contains(p.Id)).ToArray();
        }
        var check=new Check(owner,home,pieces,now.AddSeconds(15));
        foreach(uint id in check.Items){
            if(covered.Contains(id)){check.Received.Add(id);check.Offset++;continue;}
            prices.Remove((home,id));
            retry[(home,id)]=now.AddMinutes(1);
        }
        if(check.Offset==check.Items.Length)check.Done=true;
        else Pending=check;
        return check;
    }

    internal void Cancel(bool clear=false)
    {
        Finish(true);
        if(clear){prices.Clear();retry.Clear();}
    }

    private void Finish(bool aborted)
    {
        cancel?.Cancel();
        cancel?.Dispose();
        cancel=null;
        if(request?.IsFaulted==true)_=request.Exception;
        request=null;
        if(Pending is {} check){
            check.Aborted=aborted;
            if(aborted)check.Received.Clear();
            check.Done=true;
        }
        Pending=null;
    }

    // Only the framework thread updates the cache. HTTP never waits on a
    // game frame, and an expired lookup leaves unresolved pieces protected.
    internal bool Tick(MarketSearch search,ulong owner,uint home,DateTimeOffset now)
    {
        if(Pending is not {} check)return false;
        if(owner!=check.Owner || home!=check.World){Cancel();return true;}
        if(now>=check.Until){Finish(false);return true;}
        if(request is {IsCompleted:false})return false;
        if(request!=null){
            if(!request.IsCompletedSuccessfully){
                Next=now.AddMinutes(1);
                Finish(false);return true;
            }
            var result=request.GetAwaiter().GetResult();
            request=null;
            cancel?.Dispose();cancel=null;
            Next=now+result.Delay;
            foreach(var price in result.Prices){
                if(!batch.Contains(price.Item))continue;
                prices[(home,price.Item)]=price;
                retry.Remove((home,price.Item));
                check.Received.Add(price.Item);
            }
            check.Offset+=batch.Length;
        }
        if(check.Offset>=check.Items.Length || Next>=check.Until){
            check.Done=true;Pending=null;return true;
        }
        if(now<Next)return false;
        batch=check.Items.Skip(check.Offset).Take(40).ToArray();
        cancel=new CancellationTokenSource(check.Until-now);
        request=search.ReadLootPrices([home.ToString(System.Globalization.CultureInfo.InvariantCulture)],
            batch,cancel.Token,verifyHomeWorld:true);
        return false;
    }
}
