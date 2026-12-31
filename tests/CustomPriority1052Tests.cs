using System.Runtime.CompilerServices;
using A=EquinoxCompanion.SubmarineJobOptimizer;
using B=EquinoxCompanion.SubmarineBuildSearch;

internal static class CustomPriority1052Tests
{
    [ModuleInitializer] internal static void Run()
    {
        int checks=0;
        void Check(bool ok,string reason)
        {
            if(!ok)throw new InvalidOperationException("Saved voyage priority · "+reason);
            checks++;
        }

        // Synthetic hulls. The fastest misses the chosen T3 pool by one point.
        // The others isolate normal retrieval, favor and the higher retrieval gate.
        var parts=new B.Part[41];
        for(ushort id=1;id<=4;id++)parts[id]=new(id,1,5,0,0,0,0,0,1);
        parts[7] =new(7,15,9,120,0,49,70,50,2);
        parts[11]=new(11,25,12,100,0,50,49,50,3);
        parts[15]=new(15,35,14,90,0,50,70,49,4);
        parts[19]=new(19,45,16,80,0,50,50,50,5);
        parts[31]=new(31,50,20,50,0,50,70,50,6);
        var chart=new A.Chart(parts,[
            new(0,1,default,0,0,0,0),new(1,1,default,10,600,1,1000,1)],[]);
        static int[] Copies(params int[] ids)
        {
            var counts=new int[41];
            foreach(int id in ids)counts[id]++;
            return counts;
        }
        static A.Stock Stock(int carried,int stored)
        {
            var stock=new A.Stock(new int[41],new int[41],8,true);
            stock.Bags[31]=carried;
            stock.Chest[31]=stored;
            return stock;
        }
        static A.Vessel Boat(int slot,ushort hull=3)=>
            new(slot,new(slot==3?55:100,80,100,100,50,30,30),[hull,4,1,2]);
        A.Request Custom(int slot,A.Stock stock,ushort hull=3)
        {
            var boat=Boat(slot,hull);
            return new(chart,boat,boat,stock,false,false){
                SoloOrder="Plan · 1",Custom=[new([50,100,80,100,80],[3])]};
        }
        const int home=1<<3;
        A.Request Level(A.Stock stock,bool unlock=false)
        {
            var boat=Boat(3);
            return new(chart,boat,boat,stock,false,unlock){
                Home=home,SoloOrder=unlock?"Level up + unlock":"Level up",
                Partners=[Custom(0,stock),Custom(1,stock),Custom(2,stock)]};
        }
        static (A.Result Result,int WaitSlot) Depart(A.Request q)=>A.SavedDeparture(q,q.Partners,home);

        foreach(var (fast,better,why) in new[]{
            (7,11,"the selected T3 pool comes before speed"),
            (11,19,"normal retrieval comes before speed"),
            (15,19,"the second haul comes before bonus retrieval and speed"),
            (19,31,"bonus retrieval breaks a tie before speed")})
        {
            var stock=Stock(0,0) with{Bags=Copies(fast),Chest=Copies(better)};
            var job=Custom(0,stock);
            var winner=A.SavedDeparture(job,[],1);
            Check(winner.WaitSlot<0 && winner.Result.Pick is {Linked:false} fit &&
                fit.Level.Parts[0]==better && fit.Withdraw.Length==1 && fit.Withdraw[0]==better,why);
            Check(A.Shopping([job],1,stock).SequenceEqual(new[]{(ushort)better}),"pickup agrees with loot scoring");
        }

        // Only slot four has returned. Its peers are active saved jobs at sea.
        // Every hull is useful for EXP, but each job needs its own physical copy.
        foreach(bool unlock in new[]{false,true})
        {
            foreach(var (bags,chest) in new[]{(0,1),(1,1),(2,1),(3,0),(0,3)})
            {
                var stock=Stock(bags,chest);
                var level=Level(stock,unlock);
                Check(A.Live(level with{Partners=[]}).Pick?.Level.Parts[0]==31,
                    "without custom jobs the hull improves EXP");
                var held=Depart(level);
                Check(held.WaitSlot<0 && held.Result.PartnerSlot<0 && held.Result.Pick==null,
                    "the early leveler leaves the saved upgrades alone without waiting");
                Check(A.Shopping([level],home,stock).Length==0,"no reserved hull on the EXP shopping list");
                Check(stock.Bags[31]==bags && stock.Chest[31]==chest && level.Level.Parts[0]==3,
                    "a comparison leaves the observed stock and fit untouched");
            }

            foreach(bool stored in new[]{false,true})
            {
                var stock=stored?Stock(0,4):Stock(4,0);
                var level=Level(stock,unlock);
                var extra=Depart(level);
                Check(extra.WaitSlot<0 && extra.Result.PartnerSlot<0 && extra.Result.Pick is {Linked:false} fit &&
                    fit.Moves.Length==1 && fit.Moves[0].Slot==3 && fit.Level.Parts[0]==31 &&
                    fit.Level.Daily>extra.Result.Level.Daily && fit.Level.Goal==(unlock?1u:0u),
                    "a fourth copy can improve EXP without changing the unlock objective");
                var pickups=A.Shopping([level],home,stock);
                Check(stored?pickups is [31]:pickups.Length==0,"withdraw only a genuine surplus chest copy");
            }
        }

        var carried=Level(Stock(1,0));
        var survey=Stock(1,3);
        Check(A.SavedDeparture(carried,carried.Partners,home,survey).Result.Pick==null,
            "a cached chest cannot release a reserved bag part");
        Check(A.SavedDeparture(carried,carried.Partners,home,survey,true).Result.Pick is {Withdraw.Length:0},
            "three confirmed chest copies cover all three claims");
        Check(A.SavedDeparture(carried,carried.Partners,home,Stock(1,2),true).Result.Pick==null,
            "two remaining copies put the bag part back on hold");
        var demand=new A.PickupDemand();
        Check(A.Shopping([carried],home,survey,demand).Length==0 && demand.VerifyReservedCopy,
            "a bag upgrade backed by chest duplicates needs a live visit");
        var mixed=Stock(0,3);
        mixed.Chest[7]=1;
        var fourth=Level(mixed);
        Check(Depart(fourth).Result.Pick?.Level.Parts[0]==7 && A.Shopping([fourth],home,mixed) is [7],
            "a fast hull missing T3 remains useful for the leveler");
        var empty=Stock(0,0) with{Bags=Copies(3)};
        var fitted=Level(empty) with{Partners=[Custom(0,empty,31),Custom(1,empty,31),Custom(2,empty,31)]};
        foreach(int mask in new[]{home,15})
        {
            var idle=A.SavedDeparture(fitted with{Home=mask},fitted.Partners,mask);
            Check(idle.WaitSlot<0 && idle.Result.PartnerSlot<0 && idle.Result.Pick==null,
                "solo EXP never requests a fitted hull, even with all four boats home");
        }
        Console.WriteLine($"PASS 1052 · {checks} saved voyage priority checks");
    }
}
