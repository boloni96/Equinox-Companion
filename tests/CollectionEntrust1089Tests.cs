using System.Runtime.CompilerServices;
using EquinoxCompanion;

internal static class CollectionEntrust1089Tests
{
    [ModuleInitializer]
    internal static void Run()
    {
        static void Check(string name,bool ok)
        {
            if(!ok)throw new Exception("Collection entrust: "+name);
            Console.WriteLine("PASS Collection entrust "+name);
        }
        static ChestStack Bag(int qty,bool hq=false)=>new(0,0,100,qty,hq,99);
        static ChestStack Stored(int qty,bool hq=false)=>new(10000,0,100,qty,hq,99);
        static ChestStack Spare()=>new(10000,1,0,0,false,0);

        RetainerAssignment[] homes=[new(1,[58],[]),new(2,[58],[])];
        var route=new CollectionEntrustRoute(new(){[1]=[Spare()],[2]=[Stored(70)],[3]=[Stored(1)]});
        (ulong Owner,ChestMove? Move) Pick(ulong active=0,ChestStack[]? live=null,int amount=20,int held=25,
            bool hq=false,RetainerAssignment[]? assignments=null,RetrievalPreset[]? plans=null)=>
            route.Next([1,2,3],[Bag(held,hq)],[new(100,hq,amount)],assignments??homes,_=>58,plans??[],active,live);

        var pick=Pick();
        Check("later assigned partial directs visit without authorizing cached slot",pick.Owner==2 && pick.Move==null);
        pick=Pick(2,[Stored(71) with{Slot=4}]);
        Check("live slot and amount cap replace recorded stock",
            pick.Owner==2 && pick.Move is {Quantity:20,Source.Quantity:25,Destination.Quantity:71,Destination.Slot:4});
        Check("no second deposit after receipt",Pick(2,[Stored(91)],0,5).Owner==0);
        Check("specific item overrides category",Pick(assignments:[new(1,[],[100]),homes[1]]).Owner==1);
        Check("saved plan overrides category",Pick(assignments:[new(1,[],[],["p"]),homes[1]],
            plans:[new("Plan",[new(100,"Ore",1)],PlanId:"p")]).Owner==1);
        Check("unavailable specific home blocks broad fallback",Pick(assignments:[new(4,[],[100]),homes[1]]).Owner==0);
        Check("no assignments means no deposit",Pick(assignments:[]).Owner==0);

        route=new(new(){[1]=[Stored(50),Spare()],[2]=[Stored(60)]});
        Check("assignment order breaks ties",Pick().Owner==1);
        pick=Pick(1,[Stored(99),Spare()]);
        Check("stale partial redirects before taking empty slot",pick.Owner==2 && pick.Move==null);
        Check("live second holder receives item",Pick(2,[Stored(60)]).Move?.Destination.Quantity==60);

        route=new(new(){[1]=[Stored(99),Spare()],[2]=[Stored(90),Spare()]});
        pick=Pick(2,[Stored(90),Spare()]);
        Check("partial takes only its remaining room",pick.Move is {Quantity:9,Destination.Quantity:90});
        route.Confirmed(2,pick.Move!);
        pick=Pick(2,[Stored(99),Spare()],11,16);
        Check("confirmed overflow stays with holder and respects Keep",
            pick.Owner==2 && pick.Move is {Quantity:11,Source.Quantity:16,Destination.Item:0});

        route=new(new(){[1]=[Stored(92),Spare()],[2]=[Stored(89),Spare()]});
        pick=Pick(2,[Stored(89),Spare()],15);
        Check("largest partial first",pick.Move?.Quantity==10);
        route.Confirmed(2,pick.Move!);
        pick=Pick(2,[Stored(99),Spare()],5,15);
        Check("another partial before overflow",pick.Owner==1 && pick.Move==null);
        Check("split reuses only remaining allowance",Pick(1,[Stored(92),Spare()],5,15).Move is {Quantity:5,Source.Quantity:15});

        route=new(new(){[1]=[Stored(1),Spare()],[2]=[Stored(50,true)]});
        Check("HQ held apart from NQ",Pick(hq:true).Owner==2);
        Check("blocked target cannot merge",Pick(2,[Stored(50,true) with{CanDeposit=false}],hq:true).Owner==1);
        Check("protected bag slots excluded",route.Next([1,2],[Bag(25) with{CanDeposit=false}],
            [new(100,false,20)],homes,_=>58,[]).Owner==0);

        route=new(new(){[1]=[Spare()]});
        Check("unknown home inspected before new stack",Pick().Owner==2);
        Check("unknown live partial receives item",Pick(2,[Stored(30)]).Move?.Quantity==20);
        route=new(new(){[1]=[Stored(99)],[2]=[Stored(99)]});
        Check("recorded full homes rechecked",Pick().Owner==1 && Pick(1,[Stored(99)]).Owner==2);
        Check("all full ends without cycling",Pick(2,[Stored(99)]).Owner==0);
        route=new(new(){[1]=[Stored(99)],[2]=[Stored(99)]});
        Check("newly freed space usable",Pick(1,[Spare()]).Move?.Quantity==20);

        ChestStack crystal=new(2001,0,2,50,false,9999);
        var crystalSlot=crystal with{Container=12001,Quantity=0};
        var crystalStack=crystalSlot with{Quantity=30};
        route=new(new(){[1]=[crystalSlot],[2]=[crystalStack]});
        pick=route.Next([1,2],[crystal],[new(2,false,12)],homes,_=>58,[],2,[crystalStack]);
        Check("dedicated crystal merge",pick.Owner==2 && pick.Move is {Quantity:12,Destination.Container:12001,Destination.Quantity:30});
    }
}
