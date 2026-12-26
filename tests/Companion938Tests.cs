using System.Runtime.CompilerServices;
using EquinoxCompanion;
using Policy=EquinoxCompanion.VentureRewardPolicy;

internal static class Companion938Tests
{
    [ModuleInitializer] internal static void Run()
    {
        int count=0;
        void Check(bool value,string label)
        {
            if(!value)throw new InvalidOperationException("Companion 938 · "+label);
            count++;
        }
        var now=DateTimeOffset.UnixEpoch.AddDays(10);
        var chat=new ChatFocusPolicy();
        bool Ready(int ms,bool empty=true,ulong owner=1,uint zone=2,int field=3,ChatWait step=ChatWait.Walk)=>
            chat.Ready(now.AddMilliseconds(ms),step,owner,zone,field,empty);
        Check(ChatFocusPolicy.Empty(1,1,0,0) && !ChatFocusPolicy.Empty(0,0,0,0) &&
            !ChatFocusPolicy.Empty(2,1,0,0) && !ChatFocusPolicy.Empty(1,3,0,0) &&
            !ChatFocusPolicy.Empty(1,1,1,0) && !ChatFocusPolicy.Empty(1,1,0,1),"draft or completion blocks focus release");
        Check(!Ready(0) && !Ready(900) && !Ready(1400,false) && !Ready(1500) && !Ready(2400) &&
            Ready(3000) && !Ready(3800) && !Ready(4600) && !Ready(5500) && Ready(6000) &&
            !Ready(7000) && !Ready(8000) && !Ready(9000),"continuous wait, typing resets, bounded retry");
        Check(!Ready(11000) && !Ready(11900) && !Ready(12600,owner:2) && !Ready(13200,zone:4) &&
            !Ready(13900,field:9) && !Ready(14400,step:ChatWait.Flight) && !Ready(15000,field:0),
            "different chat context cannot inherit a wait");

        var vest=new SupplyPiece(101,0,8,"Rarity · no Expert Delivery",null,false)
            {OtherStorage=GearStorageDestination.Armoire};
        var ring=new SupplyPiece(102,3300,7,"Insufficient home market data",null,true)
            {OtherStorage=GearStorageDestination.Dresser};
        var candidate=ring with{Receipt=new(102,3300,7,now.ToUnixTimeSeconds(),true),PriceCandidate=true};
        Check(Policy.OtherStorageMatch(vest,[vest]) && Policy.OtherStorageMatch(ring with{Block="Above market ceiling"},[ring]) &&
            !Policy.InRun(vest,[vest]) && !vest.Automatic && !ring.Automatic,"manual storage does not grant delivery or sale rights");
        Check(!Policy.OtherStorageMatch(vest,null) && !Policy.OtherStorageMatch(vest,[ring]) &&
            !Policy.OtherStorageMatch(vest with{Slot=9},[vest]) && !Policy.OtherStorageMatch(vest with{Bag=1000},[vest]) &&
            !Policy.OtherStorageMatch(vest with{OtherStorage=GearStorageDestination.Skip},[vest]) &&
            !Policy.OtherStorageMatch(ring with{OtherStorage=GearStorageDestination.Armoire},[ring]) &&
            !Policy.OtherStorageMatch(candidate,[ring]) && !Policy.OtherStorageMatch(candidate,[candidate]),
            "changed identity, protections, route and receipt prevent manual storage");
        var quote=new VentureMarket.Check(5,6,[ring,ring with{Slot=8}],now.AddSeconds(15));
        Check(quote.Items.SequenceEqual(new uint[]{102}) && !quote.Includes(5,6,ring) &&
            VentureMarket.Candidates([ring],25000,null).Length==0,"one display price per ID, no automatic authority");

        var sent=candidate with{Bag=0,Slot=14,Receipt=candidate.Receipt! with{Bag=0,Slot=14}};
        var item=new MarketStock(2,102,"Reward",false,1,39600,now,Materia:"");
        var prior=item with{Slot=0,ItemId=99};
        var stock=new[]{prior,item};
        var bags=new Dictionary<(int,int),uint>{[(0,14)]=0,[(3300,7)]=0};
        bool Confirm(MarketStock[]? observed,MarketStock[] reopened)=>
            Policy.ListingConfirmed([prior],observed,reopened,sent,39600,bags);
        Check(!Confirm(null,stock) && !Confirm(stock,[prior]) && !Confirm(stock,[prior,item with{Price=39000}]) &&
            !Confirm(stock,[prior,item with{Slot=5}]) && Confirm(stock,[item,prior]),
            "a matching re-opened list is required, sorting alone is harmless");
        bags[(3300,7)]=102;
        Check(!Confirm(stock,stock),"Armoury rollback after an apparent sale");
        bags[(3300,7)]=0;
        bags[(0,14)]=102;
        Check(!Confirm(stock,stock),"bag rollback after an apparent sale");
        Console.WriteLine($"PASS 938 · {count} chat, storage and listing checks");
    }
}
