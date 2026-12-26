using System.Runtime.CompilerServices;
using System.Text.Json;
using EquinoxCompanion;
using A = EquinoxCompanion.SubmarineJobOptimizer;
using B = EquinoxCompanion.SubmarineBuildSearch;
using P = EquinoxCompanion.SubmarineProgression;
using S = EquinoxCompanion.SubmarineJobSpares;
using X = EquinoxCompanion.SubmarineExchange;

internal static class SubmarineJobSpares946Tests
{
    [ModuleInitializer] internal static void Run()
    {
        static void Check(bool ok, string label)
        {
            if (!ok) throw new InvalidOperationException("Local spare · " + label);
        }
        static int[] Counts(params ushort[] parts)
        {
            var result = new int[41];
            foreach (var part in parts) result[part]++;
            return result;
        }

        // Test sectors put a higher-return destination just outside SSSS range.
        // The Unkiu stern adds reach at the cost of speed.
        var parts = new B.Part[41];
        foreach (var part in new B.Part[]{
            new(1,1,5,10,-20,50,40,15,1), new(2,1,5,20,20,20,20,20,1),
            new(3,1,5,20,40,-10,30,20,1), new(4,1,5,60,30,-30,20,15,1),
            new(8,15,9,30,40,15,0,25,2), new(12,25,13,40,30,10,20,30,3),
            new(24,50,20,70,35,-25,25,25,6)}) parts[part.Id] = part;
        A.Site[] sites = [new(0,1,default,0,0,0,0), new(1,1,default,15,60,1,100),
            new(2,1,default,78,60,1,450)];
        var chart = new A.Chart(parts,sites,[
            new(new("OJ",1200,10000),[1],[0,0,0,0,0]),new(new("JORZ",1200,30000),[2],[0,0,0,0,0])]);
        var boat = new A.Vessel(3, new(43,40,0,0,0,0,0),[3,4,1,2]);
        var stock = S.Inventory(Counts(8), Counts(), S.Flag(8), true);
        var q = new A.Request(chart,boat,boat,stock,true,false) { SoloOrder = "Level up", Home = 8 };
        var pick = A.Live(q).Pick ?? throw new InvalidOperationException("Missing local spare refit");
        Check(pick.Level.Daily > pick.BeforeLevel.Daily * 1.01 && pick.Moves.Length == 1 &&
            pick.Moves[0] == new VoyageFit(3,1,4,8) && pick.Replacements?[8] == 4, "rank 43 stern, EXP/day");
        var chest = stock with { Bags=Counts(),Chest=Counts(8),Room=1 };
        Check(A.Shopping([q],8,chest).SequenceEqual(new ushort[]{8}) &&
            A.Shopping([q],8,chest with {Room=0}).Length==0 &&
            A.Shopping([q],1,chest).Length==0, "chest withdrawal needs room and the right sub home");
        var farmer = boat with { Slot=0, Rank=boat.Rank with { Rank=128 } };
        var gil = q with { Gil=farmer, Level=farmer, SoloOrder=P.Best, Home=1 };
        var profit = A.Live(gil).Pick;
        Check(profit?.Gil.Route=="JORZ" && profit.Replacements?[8]==4 && profit.Gil.Daily>profit.BeforeGil.Daily,"BEST gil/day");
        var pair = gil with { Level=boat with {Fixed=true}, SoloOrder=null, Home=9 };
        Check(A.Live(pair).Pick?.Replacements?[8]==4,"paired comparison");
        Check(A.Live(q with {Items=stock with {Loose=false}}).Pick==null,"disabled");
        Check(A.Live(q with {Items=stock with {Bags=Counts(8,8)}}).Pick is {Replacements:null},"duplicate remains");
        var committed = S.Inventory(Counts(8),Counts(8),S.Flag(8),true);
        Check(A.Live(q with {Items=committed}).Pick==null && committed.Temporary(8)==0,
            "an exact commitment cannot be fitted or used as a placeholder");
        Check(A.Live(q with {Items=S.Inventory(Counts(8),Counts(4),S.Flag(8),true)}).Pick==null,
            "removed Shark is owed to a registration");
        var modified = farmer with { Parts=[3,24,1,2] };
        Check(A.Live(gil with { Gil=modified,Level=modified }).Pick==null,"modified part cannot replace last normal spare");
        var large = boat with { Parts=[3,12,1,2] };
        var small = boat with { Slot=1,Rank=boat.Rank with {Rank=15} };
        var limited = q with { Gil=large,Level=large };
        Check(A.Live(limited).Pick?.Replacements?[8]==12 &&
            A.Live(limited with {Fleet=[small]}).Pick==null &&
            A.Live(limited with {Fleet=[small with {Rank=boat.Rank with {Capacity=24}}]}).Pick==null,
            "check replacement rank and capacity on other submarines");
        var passThrough = pick with { Linked=true, Moves=[new(3,1,4,8),new(0,1,24,4)], Replacements=null };
        Check(S.Protect(pair,passThrough)==null,"a component passed to the partner is not loose");
        var cycle = pick with { Linked=true, Moves=[new(3,1,4,8),new(0,1,12,4),new(3,1,8,12)],Replacements=null };
        Check(S.Protect(pair,cycle) is {Replacements:null},"temporary loan returns unchanged");
        var plan = new VoyageExchange(42,3,-1,100,0,"Fourth","",boat.Parts,[],pick.Moves,
            new(){{8,1},{4,0}},true){JobStamp="test",SpareChanges=pick.Replacements};
        plan=JsonSerializer.Deserialize<VoyageExchange>(JsonSerializer.Serialize(plan))!;
        var after=S.Inventory(Counts(4),Counts(),S.Flag(8),true);
        Check(S.CanStart(stock,plan) && !S.CanStart(committed,plan),"recheck reservations before fitting");
        static uint Item(ushort id)=>1000u+id;
        uint[] original=[1008,1003];
        int partial=X.Stage(plan,boat.Parts,[],id=>stock.Bags[id]);
        int changed=X.Stage(plan,pick.Level.Parts,[],_=>0);
        int complete=X.Stage(plan,pick.Level.Parts,[],id=>after.Bags[id]);
        Check(partial==0 && changed==-1 && complete==1 && S.Confirm(plan,partial,stock,original,Item)==null &&
            S.Confirm(plan,changed,after,original,Item)==null && S.Confirm(plan,complete,stock,original,Item)==null,
            "no reassignment before both sides are verified");
        Check(S.Confirm(plan,complete,after,original,Item)!.SequenceEqual(new uint[]{1003,1004}) &&
            original.SequenceEqual(new uint[]{1008,1003}),"recover a verified fit and preserve unrelated reserves");
        Console.WriteLine("PASS 946 · compatible local spares, rank 43 EXP, BEST gil, paired fits, chest, commitments and recovery");
    }
}
