using System.Runtime.CompilerServices;
using EquinoxCompanion;

internal static class SubmarinePartReturns950Tests
{
    [ModuleInitializer] internal static void Run()
    {
        static void Check(bool ok,string reason){
            if(!ok)throw new InvalidOperationException("Replaced parts · "+reason);
        }
        static uint Item(ushort id)=>1000u+id;
        var old=new ChestStack(1,5,1004,1,false,1,false);
        var extra=old with{Slot=6};
        var fresh=new ChestStack(0,3,1008,1,false,1);
        var free=new ChestStack(20001,5,0,0,false,0);
        var plan=new VoyageExchange(7,0,-1,12,0,"Sub","",[3,4,1,2],[],
            [new(0,1,4,8)],new(){{4,1},{8,1}},true);
        SubmarinePartReturns Track(){
            var t=new SubmarinePartReturns();
            t.Begin(plan,[old,fresh]);
            t.Complete(plan,[old,extra],Item);
            return t;
        }
        var none=new Dictionary<uint,int>();
        var tracked=Track();
        Check(tracked.Left==1,"one new bound item");
        Check(tracked.Next([old,extra],[],20001,none,_=>false,out bool full)==null && full &&
            tracked.Pending==null,"no transfer when full");
        Check(tracked.Next([old,extra],[free],20001,new Dictionary<uint,int>{{1004,2}},_=>false,out _)==null &&
            tracked.Next([old,extra],[free],20001,none,_=>true,out _)==null,
            "orders, pending registration or protection keep an item in bags");
        var move=tracked.Next([old,extra],[free],20001,none,_=>false,out _)!;
        Check(move.Source==extra && move.Destination==free && move.Quantity==1 &&
            tracked.Next([old,extra],[free],20001,none,_=>false,out _)==null,
            "only the new slot, no repeated transfer while pending");
        var empty=extra with{Quantity=0,Item=0};
        var placed=free with{Item=1004,Quantity=1};
        Check(!tracked.Confirm(move,extra,placed) && !tracked.Confirm(move,empty,free) &&
            !tracked.Confirm(move,empty,placed with{Container=20000}) &&
            tracked.Confirm(move,empty,placed) && tracked.Deposited==1 && tracked.Left==0 &&
            !tracked.Confirm(move,empty,placed),"two-sided confirmation exactly once");
        Check(Track().Next([old,extra with{Slot=7}],[free],20001,none,_=>false,out _)==null &&
            Track().Next([old,extra,extra with{Slot=8}],[free],20001,none,_=>false,out _)==null &&
            Track().Next([old,extra with{CanDeposit=true}],[free],20001,none,_=>false,out _)==null,
            "slot, duplicate count and binding changes invalidate receipts");
        var noneSeen=new SubmarinePartReturns();
        noneSeen.Complete(plan,[old,extra],Item);
        Check(noneSeen.Left==0,"interrupted or resumed upgrade without a verified starting inventory");
        var swap=plan with{Refit=false,Moves=[new(0,1,4,8),new(1,1,8,4)]};
        noneSeen.Begin(swap,[old,fresh]);noneSeen.Complete(swap,[old,fresh],Item);
        Check(noneSeen.Left==0,"a two-way swap contributes no parts");
        var used=Track();
        var reuse=plan with{Moves=[new(0,1,4,8)],Stock=new(){{4,2},{8,1}}};
        var another=reuse with{Moves=[new(0,1,8,4)]};
        used.Begin(another,[old,extra]);used.Complete(another,[old,fresh],Item);
        Check(used.Left==0,"part re-equipped during the run cannot be deposited");
        Console.WriteLine("PASS 950 · same-visit FC deposits, existing copies, bound parts, reservations, swaps and confirmation");
    }
}
