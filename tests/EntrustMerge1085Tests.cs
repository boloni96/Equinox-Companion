using System.Runtime.CompilerServices;
using EquinoxCompanion;

internal static class EntrustMerge1085Tests
{
    [ModuleInitializer]
    internal static void Run()
    {
        static void Check(string name, bool ok)
        {
            if (!ok) throw new Exception("Entrust merge: " + name);
            Console.WriteLine("PASS Entrust merge " + name);
        }
        static ChestStack Bag(int qty, bool hq=false) => new(0,0,100,qty,hq,99);
        static ChestStack Stored(int qty, bool hq=false) => new(10000,0,100,qty,hq,99);
        static ChestStack Spare() => new(10000,1,0,0,false,0);

        const ulong all = StorageAutoRouting.AllRetainers;
        StorageRoute request = new(0,all,[],[100]);
        RetainerAssignment[] homes = [new(1,[58],[]),new(2,[58],[])];
        // The third retainer has plenty of room but no assignment for this item.
        var stock = new Dictionary<ulong,ChestStack[]> {
            [0]=[Bag(20)], [1]=[Stored(99),Spare()], [2]=[Stored(75),Spare()], [3]=[Stored(1)]
        };
        RoutingResult Route(StorageRoute rule, RetainerAssignment[]? assignments=null, int keep=0,
                            RetrievalPreset[]? plans=null)
        {
            StorageRoute[] rules = assignments == null ? [rule]
                : StorageAssignments.Apply([rule],assignments,stock,_=>58,plans);
            return StorageRouting.Build(new("Entrust",1,rules,KeepInBags:keep),stock,_=>58,bagsOnly:true);
        }

        var run = Route(request,homes);
        Check("later assigned partial beats an empty slot beside a full stack",
            run.Remaining==0 && run.Moves.Single().Retainer==2 && run.Moves[0].Move.Destination.Quantity==75);
        Check("named destination stays fixed",Route(request with {To=1},homes).Moves.Single().Retainer==1);
        Check("specific assignment outranks category",
            Route(request,[new(1,[],[100]),homes[1]]).Moves.Single().Retainer==1);
        Check("saved plan assignment outranks category",
            Route(request,[new(1,[],[],["materials"]),homes[1]],plans:[new("Plan",[new(100,"Ore",1)],PlanId:"materials")])
                .Moves.Single().Retainer==1);
        Check("unassigned item stays in bags",Route(request,[new(1,[59],[])]).Moves.Length==0);

        stock[1]=[Stored(85),Spare()];
        stock[2]=[Stored(90),Spare()];
        run=Route(request,homes);
        Check("two partial stacks before any new slot",
            run.Remaining==0 && run.Moves.Length==2 && run.Moves[0].Move.Quantity==14 &&
            run.Moves[1].Move.Quantity==6 && run.Moves.All(m=>m.Retainer!=3 && m.Move.Destination.Quantity>0));
        var preferred=StorageAutoRouting.BatchEntrust(run.Moves,stock[0],2);
        Check("open retainer can go first without reusing bag quantities",
            preferred[0].Retainer==2 && preferred[0].Move.Source.Quantity==20 && preferred[1].Move.Source.Quantity==14);
        Check("assignments off allow a single merge on another retainer",Route(request).Moves.Single().Retainer==3);
        run=Route(request with {Amounts=new(){[100]=18}},homes,keep:5);
        Check("reserves survive a split",run.Moves.Sum(m=>m.Move.Quantity)==15 && run.Remaining==0);
        stock[0]=[Bag(30)];
        run=Route(request,homes);
        Check("only exact overflow starts a new stack on a visited holder",
            run.Remaining==0 && run.Moves.Sum(m=>m.Move.Quantity)==30 &&
            run.Moves.Single(m=>m.Move.Destination.Item==0) is {Retainer:2, Move.Quantity:7});
        stock[1]=[Stored(99),Spare()];
        run=Route(request,homes);
        Check("overflow stays on the holder with the merge",
            run.Moves.Length==2 && run.Moves.All(m=>m.Retainer==2) && run.Moves[0].Move.Quantity==9);
        stock[1]=[Stored(30),Spare()];
        stock[2]=[Stored(30),Spare()];
        Check("assignment order breaks ties",Route(request,[homes[1],homes[0]]).Moves.Single().Retainer==2);
        stock[0]=[Bag(10,true)];
        stock[2]=[Stored(60,true)];
        run=Route(request,homes);
        Check("matching HQ beats an NQ holder",run.Moves.Single().Retainer==2 && run.Moves[0].Move.Destination.Hq);
        stock[2]=[Stored(60,true) with {CanDeposit=false}];
        Check("blocked slots cannot receive a merge",Route(request,homes).Moves.Single().Move.Destination.Item==0);

        // A recorded partial may have filled or moved before the bell opens.
        stock[0]=[Bag(10)];
        stock[1]=[Stored(70),Spare()];
        stock[2]=[Stored(75)];
        var cached=Route(request,homes).Moves;
        var rebound=StorageVisit.Bind(cached,stock[0],[Stored(72) with {Slot=5},Spare()],requirePlannedMerges:true);
        Check("moved partial remains usable",rebound.Single().Move.Destination.Slot==5);
        stock[1]=[Stored(98),Spare()];
        bool refresh=false;
        try { StorageVisit.Bind(cached,stock[0],stock[1],requirePlannedMerges:true); }
        catch (InvalidOperationException) { refresh=true; }
        Check("lost capacity replans before opening a new stack",refresh && Route(request,homes).Moves.Single().Retainer==2);
        Check("named visit can still split locally",StorageVisit.Bind(cached,stock[0],stock[1]).Length==2);
    }
}
