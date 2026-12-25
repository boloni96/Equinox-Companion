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
        internal bool Done;
        internal bool Includes(ulong character,uint home,SupplyPiece live)=>
            Done && Owner==character && World==home && Received.Contains(live.Id) && pieces.Any(p=>p.SameDrop(live));
    }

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

    internal bool Above(uint world,uint item,int limit,DateTimeOffset now)=>
        limit>0 && Get(world,item) is {} q && q.Checked<=now && now-q.Checked<=TimeSpan.FromMinutes(15)
        && (q.Median>limit || q.Asking>limit);

    internal string Block(uint world,uint item,int limit,DateTimeOffset now)
    {
        if(limit<=0)return "Marketable · protected";
        if(Get(world,item) is not {} quote || quote.Checked>now || now-quote.Checked>TimeSpan.FromMinutes(15))
            return "Home market price unverified";
        if(VentureSupplyPolicy.PriceAllowed(limit,quote.Median,quote.Asking,quote.Sales,now-quote.Checked))return "";
        return Above(world,item,limit,now)?"Above market ceiling":"Insufficient home market data";
    }

    internal static SupplyPiece[] Candidates(IEnumerable<SupplyPiece> pieces,int limit,SupplyPiece[]? selected)=>
        limit<=0?[]:pieces.Where(p=>p.Id>0 && p.Market && p.PriceCandidate &&
            (selected==null?p.Verified:selected.Any(s=>s.Block=="" && s.SameDrop(p)))).ToArray();

    // Rebuild the approved list from live inventory. A manual selection can
    // shrink after pricing, but can never expand to other rewards.
    internal static SupplyPiece[] Approve(IEnumerable<SupplyPiece> live,SupplyPiece[]? selected,
        Check? check,ulong owner,uint home)=>live.Where(p=>
            (selected==null?p.Automatic:selected.Any(s=>s.Approves(p))) &&
            (!p.Market || check?.Includes(owner,home,p)==true)).ToArray();

    internal Check? Begin(ulong owner,uint home,SupplyPiece[] pieces,DateTimeOffset now)
    {
        if(owner==0 || home==0 || pieces.Length==0)return null;
        Cancel();
        var check=new Check(owner,home,pieces,now.AddSeconds(15));
        foreach(uint id in check.Items){
            prices.Remove((home,id));
            retry[(home,id)]=now.AddMinutes(1);
        }
        Pending=check;
        return check;
    }

    internal void Cancel(bool clear=false)
    {
        cancel?.Cancel();
        cancel?.Dispose();
        cancel=null;
        if(request?.IsFaulted==true)_=request.Exception;
        request=null;
        if(Pending is {} check){
            check.Received.Clear();
            check.Done=true;
        }
        Pending=null;
        if(clear){prices.Clear();retry.Clear();}
    }

    // Only the framework thread updates the cache. HTTP never waits on a
    // game frame, and an expired lookup leaves unresolved pieces protected.
    internal bool Tick(MarketSearch search,ulong owner,uint home,DateTimeOffset now)
    {
        if(Pending is not {} check)return false;
        if(owner!=check.Owner || home!=check.World){Cancel();return true;}
        if(now>=check.Until){Cancel();return true;}
        if(request is {IsCompleted:false})return false;
        if(request!=null){
            if(!request.IsCompletedSuccessfully){
                Next=now.AddMinutes(1);
                Cancel();return true;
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
