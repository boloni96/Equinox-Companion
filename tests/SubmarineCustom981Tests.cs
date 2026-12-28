using System.Runtime.CompilerServices;
using EquinoxCompanion;
using A=EquinoxCompanion.SubmarineJobOptimizer;
using B=EquinoxCompanion.SubmarineBuildSearch;
using S=EquinoxCompanion.SubmarineJobSpares;
using V=EquinoxCompanion.SubmarinePartVisits;

internal static class SubmarineCustom981Tests
{
    [ModuleInitializer]
    internal static void Run()
    {
        static void Check(bool valid,string why){
            if(!valid)throw new InvalidOperationException("Custom voyage · "+why);
        }
        static int[] Counts(params int[] ids){
            var counts=new int[41];
            foreach(int id in ids)counts[id]++;
            return counts;
        }

        // R128, Sirensong Sea. These are component row IDs, not inventory item IDs.
        var defs=new B.Part[41];
        foreach(var p in new B.Part[]{
            new(5,15,9,20,-15,60,20,10,2),new(20,45,17,35,-15,20,60,5,5),
            new(23,50,20,25,45,-5,40,35,6),new(24,50,20,70,35,-25,25,25,6),
            new(27,50,20,5,65,20,15,25,6),new(32,50,20,5,60,20,20,20,6),
            new(34,50,20,35,-10,60,20,55,6),
            new(37,50,20,-10,40,45,30,40,6),new(38,50,20,-5,30,60,20,60,6),
            new(39,50,20,30,-15,10,80,10,6),new(40,50,20,35,-10,20,60,10,6)
        })defs[p.Id]=p;
        A.Site[] sites=[
            new(73,4,new(177,927,0),0,0,0,0),new(74,4,new(201,748,200),37,1180,90,1751567),
            new(75,4,new(427,704,700),37,1180,90,1751567),new(80,4,new(66,383,900),41,1250,95,2820919)];
        var chart=new A.Chart(defs,sites,[]);
        var rank=new B.Level(128,80,83,113,93,122,87);
        var boat=new A.Vessel(0,rank,[23,24,37,34]);
        var empty=S.Inventory(Counts(),Counts(),0,true);
        static A.LootStop[] Targets(params int[] tiers)=>[
            new([205,220,260,305,210],tiers),new([205,220,260,305,210],tiers),new([210,225,265,310,215],tiers)];
        A.Request Plan(A.Vessel v,A.Stock stock)=>new(chart,v,v,stock,false,false){
            SoloOrder="Plan · houses",Custom=Targets()};

        // A → B → G needs 161 range. Changing just the stern raises 168/237/242
        // to 213/272/222, making both clay drops possible despite the longer trip.
        var held=empty with{Bags=Counts(20)};
        var q=Plan(boat,held);
        Check(A.MinimumTier(0)==0 && A.MinimumTier(1)==1 && A.MinimumTier(6)==2 && A.MinimumTier(4)==3,
            "a drop recorded at T2 and T3 needs only T2");
        var first=A.Find(q).Pick;
        Check(first is {Linked:false,Withdraw.Length:0} && first.Moves is [{Slot:0,Part:1,From:24,To:20}] &&
            first.Level.Parts is [23,20,37,34] && first.Level.Seconds==152584,
            "untagged A B G plan gains T2, normal retrieval and favor from an ordinary Syldra stern");
        Check(A.Find(q with{Custom=Targets(2)}).Pick?.Level.Parts is [23,20,37,34],
            "explicit tier 2 clay targets");
        Check(A.Find(Plan(boat,empty)).Pick==null && A.Find(Plan(boat,held with{Loose=false})).Pick==null &&
            A.Find(Plan(boat with{Fixed=true},held)).Pick==null,"no phantom stock, disabled fitting or pinned kit");
        Check(A.Find(Plan(boat with{Rank=rank with{Rank=94}},held)).Pick==null &&
            A.Find(q with{Data=chart with{Sites=[sites[0],sites[1],sites[2],sites[2]]}}).Pick==null &&
            A.Find(q with{Custom=Targets(4)}).Pick==null,"reject rank-gated, repeated or invalid targets");
        var fitted=boat with{Parts=[23,20,37,34]};
        Check(A.Find(Plan(fitted,empty with{Bags=Counts(24,40)})).Pick==null,
            "no churn for equal speed and equivalent loot eligibility");

        var now=DateTimeOffset.FromUnixTimeSeconds(1800000000);
        var ids=Enumerable.Range(1,40).ToDictionary(i=>(uint)(1000+i),i=>(ushort)i);
        var pages=new Dictionary<string,FleetChestPage>{{"fc:10:20000",new(now,0,0){Parts=[1020]}}};
        var access=new FleetAccess(true,1,now);
        var shared=new WeeklySparePlan.Pages();
        var survey=V.Read("10",access,now,pages,shared,ids)!;
        var chest=V.Available(survey,empty,1,false,0);
        Check(V.Needed([q],1,chest) && A.Find(Plan(boat,chest)).Pick?.Withdraw is [20] &&
            !V.Needed([q],1,chest with{Room=0}) && !V.Needed([q],1,chest with{Bags=Counts(20)}),
            "visit only for a useful, storable pickup");
        Check(V.Read("10",access with{ChestMask=0},now,pages,shared,ids)==null &&
            V.Read("10",access with{ChestAt=now.AddDays(4)},now.AddDays(4),pages,shared,ids)==null,
            "inaccessible or stale tabs cannot supply a kit");
        Check(A.Shopping([q],1,empty with{Room=1}).Length==0,
            "a missing stern at live scan cancels the saved pickup");
        var owed=V.Available(survey with{Counts=Counts(20,20)},S.Inventory(Counts(),Counts(20),0,true),2,false,0);
        Check(!V.Needed([q],1,owed) && A.Find(Plan(boat,held with{LocalSpares=S.Flag(20)})).Pick==null,
            "protect outstanding commitments and the last local spare");
        Check(A.Shopping([q],1,chest with{Bags=Counts(20),LocalSpares=S.Flag(20)}) is [20],
            "keep the held swap spare and collect the second stern");
        Check(!V.Needed([q],1,chest with{Chest=Counts(24,27)}) &&
            !V.Needed([q],1,chest with{Chest=Counts(20),LocalSpares=S.Flag(20)}),
            "no FC chest trip for parts that do not improve rewards or cannot be fitted");
        var twin=Plan(boat with{Slot=1},empty);
        Check(A.Shopping([q,twin],3,chest with{Room=2}) is [20] &&
            A.Shopping([q,twin],3,chest with{Room=2,Chest=Counts(20,20)}) is [20,20] &&
            A.Shopping([q,twin],4,chest).Length==0,"one physical stern per returned boat");

        var shortBow=boat with{Parts=[23,24,5,34]};
        Check(A.Find(Plan(shortBow,chest)).Pick==null,"stern alone would leave only 118 range");
        var both=A.Find(Plan(shortBow,chest with{Bags=Counts(37)})).Pick;
        Check(both is {Moves.Length:2} && both.Withdraw is [20] && both.Level.Parts is [23,20,37,34],
            "combine modified Syldra bow in bags with the FC stern");
        var higher=Plan(fitted,empty with{Bags=Counts(39,32,38)}) with{Custom=Targets(3)};
        Check(A.Find(higher).Pick?.Level.Parts is [39,32,37,38],
            "explicit tier 3 goals qualify all three stops at 228/272/217");
        Check(A.Find(higher with{Custom=Targets(2)}).Pick==null,
            "avoid a longer trip and a parts swap for an unrelated tier 3 pool");
        var tradeoff=Plan(fitted,empty with{Bags=Counts(27)});
        Check(A.Find(tradeoff).Pick==null &&
            A.Find(tradeoff with{Custom=Targets(3)}).Pick?.Level.Parts is [27,20,37,34],
            "give up normal retrieval for an explicit tier 3 item only when necessary");
        Console.WriteLine("PASS 981 · custom voyage targets, A B G, range, owned parts and shared chest stock");
    }
}
