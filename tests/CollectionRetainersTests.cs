using System.Runtime.CompilerServices;
using EquinoxCompanion;

internal static class CollectionRetainersTests
{
    private static void Check(bool ok,string message)
    {
        if(!ok)throw new Exception("Retainer collection · "+message);
    }

    [ModuleInitializer] internal static void Run()
    {
        var source=new ChestStack(10000,0,500,40,false,99);
        var hq=source with {Slot=1,Hq=true};
        var bag=new ChestStack(0,0,500,94,false,99);
        var empty=new ChestStack(1,1,0,0,false,0);
        var first=CollectionRetainersPolicy.Next([hq,source],[empty,bag],[new(500,false,30)],null,out var full);
        Check(first==new ChestMove(source,bag,5) && !full,"Fill the existing NQ stack first.");
        var after=source with {Quantity=35};
        var filled=bag with {Quantity=99};
        Check(OrganizerTransferRecovery.Check(first!,after,bag,TimeSpan.FromSeconds(9))==OrganizerTransferState.Changed,
            "A source delta alone cannot earn cargo credit.");
        Check(OrganizerTransferRecovery.Check(first!,after,filled,TimeSpan.Zero)==OrganizerTransferState.Confirmed,
            "Confirm both sides before crediting the transfer.");
        var second=CollectionRetainersPolicy.Next([after,hq],[filled,empty],[new(500,false,25)],null,out full);
        Check(second==new ChestMove(after,empty,25) && !full,"Never exceed the remaining allowance after Keep and earlier moves.");
        Check(CollectionRetainersPolicy.Next([hq],[filled],[new(500,true,7)],null,out full)==null && full,
            "No room for HQ means hand off and resume.");
        Check(CollectionRetainersPolicy.Next([hq,source with {CanDeposit=false}],[empty],[new(500,false,12)],null,out full)==null && !full,
            "Bound stock and the wrong quality cannot trigger a withdrawal.");
        var shard=new ChestStack(12001,1,3,200,false,9999);
        var pouch=new ChestStack(2001,1,3,9990,false,9999);
        Check(CollectionRetainersPolicy.Next([shard],[empty,pouch],[new(3,false,100)],null,out full)==new ChestMove(shard,pouch,9) && !full,
            "Crystals use only dedicated capacity.");
        Check(CollectionRetainersPolicy.Next([shard],[empty,pouch with {Quantity=9999}],[new(3,false,100)],null,out full)==null && full,
            "Empty bag slots cannot absorb full crystals.");

        var plans=new RetrievalPreset[]{new("Materials",[new(500,"Item",1)],PlanId:"plan")};
        RetainerAssignment[] assignments=[new(7,[42],[]),new(8,[],[],["plan"]),new(9,[],[501])];
        ChestStack[] stock=[bag,bag with {Slot=1,Item=501},bag with {Slot=2,Item=502},bag with {Slot=3,Item=503}];
        DeliveryItem[] requested=[new(500,false,3),new(501,false,20),new(502,false,4)];
        var homes=CollectionRetainersPolicy.Homes(stock,requested,[7,8],assignments,_=>42,plans);
        Check(homes.Count==2 && homes[7].SetEquals([502u]) && homes[8].SetEquals([500u]),
            "Plan wins over category. An unavailable explicit retainer and unrelated items stay excluded.");
        var retainerSlot=empty with {Container=10001};
        Check(CollectionRetainersPolicy.Next(stock,[retainerSlot],requested,homes[8],out full)==new ChestMove(bag,retainerSlot,3),
            "Deposit only the credited quantity at the assigned home.");
        Check(CollectionRetainersPolicy.Next(stock,[retainerSlot],requested,new HashSet<uint>(),out full)==null && !full,
            "No assignment must never fall back to any retainer.");
    }
}
