using System.Runtime.CompilerServices;
using EquinoxCompanion;
using Supply=EquinoxCompanion.WorkshopUpgradeSupply;

internal static class UpgradeSupply1054Tests
{
    [ModuleInitializer] internal static void Run()
    {
        int checks=0;
        void Check(bool ok,string reason)
        {
            if(!ok)throw new InvalidOperationException("1054 workshop supply · "+reason);
            checks++;
        }
        static int[] Stock(params ushort[] ids)
        {
            var quantities=new int[41];
            foreach(var id in ids)quantities[id]++;
            return quantities;
        }
        static bool Same(ushort[] a,ushort[] b)=>a.Order().SequenceEqual(b.Order());
        static WorkshopFitSelection Fit(string fc,int slot,ushort[] fitted,ushort[] target)=>
            new(fc,"Sub "+slot,slot,(uint)(100+slot),fitted,target.ToArray());

        // The 41-project batch. Each FC reuses its own fitted parts before
        // checking deliveries. Slot and registration numbers are synthetic.
        ushort[] gil=[31,24,25,34],level=[15,4,5,6];
        WorkshopFitSelection[] sneaky=[
            Fit("Sneaky",0,[39,32,21,26],gil),Fit("Sneaky",1,[39,32,21,26],gil),
            Fit("Sneaky",2,[3,8,1,6],[15,4,5,26]),Fit("Sneaky",3,[3,8,1,6],[15,4,5,26])];
        WorkshopFitSelection[] emerald=[
            Fit("Emerald",0,[7,8,5,6],gil),Fit("Emerald",1,[3,8,5,6],gil),
            Fit("Emerald",2,[3,4,1,6],level),Fit("Emerald",3,[3,4,1,2],level)];
        WorkshopFitSelection[] heaven=[
            Fit("Heaven",0,[7,8,5,6],gil),Fit("Heaven",1,[3,8,5,6],gil),
            Fit("Heaven",2,[3,4,1,2],level),Fit("Heaven",3,[3,4,1,2],level)];
        WorkshopFitSelection[] bank=[
            Fit("Bayberry",0,[23,24,5,34],gil),Fit("Bayberry",1,[23,24,37,34],gil),
            Fit("Bayberry",2,[23,24,37,34],[23,24,5,6]),Fit("Bayberry",3,[15,4,1,2],level)];
        ushort[] ten=[15,15,24,24,25,25,31,31,34,34];
        var original=new List<ushort>();
        void Delivered(WorkshopFitSelection[] fits,ushort[] bags,ushort[] chest)
        {
            var result=Supply.Evaluate(fits,true,Stock(bags),Stock(chest));
            Check(result.Covered && result.Missing.Length==0 && Same(result.Needed,[..bags,..chest]) &&
                Same(result.FromBags,bags) && Same(result.FromChest,chest),fits[0].Fc+" delivery");
            original.AddRange(result.Needed);
        }
        Delivered(sneaky,[],[4,4,5,5,..ten]);
        Delivered(emerald,ten,[]);
        Delivered(heaven,ten,[]);
        Delivered(bank,[5,6,6,25,25,31,31],[]); // Historical mixed plan only.
        Check(original.Count==41 && Stock(original.ToArray()).SequenceEqual(
            Stock(4,4,5,5,5,6,6,15,15,15,15,15,15,24,24,24,24,24,24,
                25,25,25,25,25,25,25,25,31,31,31,31,31,31,31,31,34,34,34,34,34,34)),
            "all 41 projects match the original component quantities");

        // Honesty took a full gil kit. The two modified Unkiu bridges stay
        // aboard the other boats until the leveling builds can be fitted.
        var afterHonesty=sneaky.ToArray();
        afterHonesty[2]=afterHonesty[2] with{Fitted=gil.ToArray()};
        ushort[] remaining=[4,4,5,5,15,15,24,25,31,34];
        var local=Supply.Evaluate(afterHonesty,true,Stock(),Stock([6,..remaining]));
        Check(local.Covered && Same(local.Needed,remaining) && Same(local.FromChest,remaining),
            "one kit fitted on a different slot leaves ten upgrades in the FC chest");
        var shortStern=Supply.Evaluate(afterHonesty,true,Stock(),Stock(4,5,5,15,15,24,25,31,34,34));
        Check(!shortStern.Covered && shortStern.Missing is [4] && shortStern.FromChest.Length==9,
            "a surplus bridge cannot replace a missing second Shark stern");

        // Perseverance took C/S+/U+. Its old Shark stern was put in the FC chest.
        var afterPerseverance=emerald.ToArray();
        afterPerseverance[3]=afterPerseverance[3] with{Fitted=[15,24,25,2]};
        ushort[] seven=[15,24,25,31,31,34,34];
        var remote=Supply.Evaluate(afterPerseverance,true,Stock(seven),Stock(3,4,1));
        Check(remote.Covered && Same(remote.Needed,[4,..seven]) && Same(remote.FromBags,seven) &&
            remote.FromChest is [4],"seven in bags plus the one returned stern cover Emerald");
        var unconfirmed=Supply.Evaluate(afterPerseverance,true,Stock(seven),Stock());
        Check(!unconfirmed.Covered && unconfirmed.Missing is [4],"the returned stern requires stock evidence");
        var split=Supply.Evaluate(heaven,true,Stock(15,24,25,31,34),Stock(15,24,25,31));
        Check(!split.Covered && split.Missing is [34] && Same(split.FromBags,[15,24,25,31,34]) &&
            Same(split.FromChest,[15,24,25,31]),"two holders can supply separate copies of the same item");

        var swapped=heaven.Select((f,i)=>f with{Fitted=(i<2?level:gil).ToArray()}).Reverse().ToArray();
        var rotated=Supply.Evaluate(swapped,true,Stock(),Stock());
        Check(rotated.Covered && rotated.Needed.Length==0 && rotated.Missing.Length==0 &&
            rotated.FromChest.Length+rotated.FromBags.Length==0,"weekly rotation needs no new parts");
        var single=Supply.Evaluate([swapped[3]],false,Stock(31,31,24),Stock(34));
        Check(!single.Covered && Same(single.Needed,gil) && Same(single.FromBags,[31,24]) &&
            single.FromChest is [34] && single.Missing is [25],"a single target needs its own exact parts");
        var fitted=Supply.Evaluate([afterHonesty[2] with{Target=gil.ToArray()}],false,Stock(31),Stock(24));
        Check(fitted.Covered && fitted.Needed.Length==0 && fitted.FromBags.Length+fitted.FromChest.Length==0,
            "already equipped individual targets consume no loose copies");

        var bags=Stock(15,24,25,31,34);
        var chest=Stock(15,24,25,31,34);
        var before=heaven.Select(f=>f with{Fitted=f.Fitted.ToArray(),Target=f.Target.ToArray()}).ToArray();
        var first=Supply.Evaluate(heaven,true,bags,chest);
        var second=Supply.Evaluate(heaven,true,bags,chest);
        Check(first.Covered && second.Covered && Same(first.Needed,ten) && Same(second.Needed,ten) &&
            bags.SequenceEqual(Stock(15,24,25,31,34)) && chest.SequenceEqual(Stock(15,24,25,31,34)) &&
            heaven.Zip(before).All(p=>p.First.Slot==p.Second.Slot && p.First.Fitted.SequenceEqual(p.Second.Fitted) &&
                p.First.Target.SequenceEqual(p.Second.Target)),"repeated previews leave all inputs unchanged");

        // Fixed builds compete for the same inventory. Only fully covered
        // slots can be removed from the workshop selection.
        var oneKit=Stock(gil);
        var once=Supply.Supplied(heaven[..2],oneKit,Stock());
        Check(once.Count==1 && Same(once.Values.Single().FromBags,gil) && oneKit.SequenceEqual(Stock(gil)),
            "a single gil kit covers exactly one of two identical requests");
        var free=Supply.Remaining(oneKit,Stock(),Stock(25,31),once.Values);
        Check(Same(Supply.Evaluate([heaven[1]],false,free.Bags,free.Chest).Missing,gil) &&
            free.Reserved.SequenceEqual(Stock(24,34)) && free.Members.Sum()==0,
            "the next ship still needs a full kit and only crafter copies reduce the common budget");
        var both=Supply.Supplied(heaven[..2],Stock(31,31,25,25),Stock(24,24,34,34));
        Check(both.Count==2 && both.Values.All(r=>Same(r.FromBags,[31,25]) && Same(r.FromChest,[24,34])),
            "two full kits split between bags and chest cover two slots");
        var almost=heaven[1] with{Fitted=[31,24,25,2]};
        var priority=Supply.Supplied([heaven[0],almost],Stock(31,24,25),Stock(34));
        Check(priority.Count==1 && priority.TryGetValue(1,out var ready) && ready.FromChest is [34],
            "the closer fit takes the only bridge before a full rebuild");
        WorkshopFitSelection[] partial=[
            heaven[0] with{Fitted=[31,24,1,2]},heaven[1] with{Fitted=[3,24,1,34]}];
        var complete=Supply.Supplied(partial,Stock(25),Stock(31));
        Check(complete.Count==1 && complete.TryGetValue(1,out var available) &&
            available.FromBags is [25] && available.FromChest is [31],
            "an incomplete first slot leaves its bow available to a complete second slot");
        Check(Supply.Supplied(partial,Stock(25),Stock()).Count==0,
            "partial sets keep all affected slots selectable");
        CheckStorage(Check);
        Console.WriteLine($"PASS 1054 · {checks} workshop supply checks");
    }

    private static void CheckStorage(Action<bool,string> check)
    {
        var now=new DateTimeOffset(2026,12,31,12,0,0,TimeSpan.Zero);
        var at=now.AddMinutes(-10);
        var ids=Enumerable.Range(1,40).ToDictionary(i=>(uint)(1000+i),i=>(ushort)i);
        const uint hull=1031,stern=1024;
        StorageStack[] pair=[new(hull,2,false,"Hull")];
        var tab=new FleetChestPage(at,0,0){Parts=[stern,stern]};
        check(Supply.Tab(tab,at,pair,now,ids) is [stern,stern],
            "two observers at the same time supply a single tab snapshot");
        check(Supply.Tab(tab,at.AddSeconds(1),pair,now,ids) is [hull,hull],
            "newer shared stack counts each physical copy once");
        check(Supply.Tab(tab,at.AddSeconds(1),[],now,ids).Length==0 &&
            Supply.Tab(tab with{Parts=[]},at.AddSeconds(-1),pair,now,ids).Length==0,
            "a newer empty tab clears old evidence from either source");
        var pending=tab with{PartsPending=at.AddSeconds(2)};
        check(Supply.Tab(pending,at,pair,now,ids).Length==0 &&
            Supply.Tab(pending,at.AddSeconds(2),pair,now,ids).Length==0,
            "an outstanding move invalidates all observations through its timestamp");
        check(Supply.Tab(pending,at.AddSeconds(3),pair,now,ids) is [hull,hull],
            "a newer shared scan settles pending stock");
        check(Supply.Tab(null,now.AddDays(-7),pair,now,ids).Length==2 &&
            Supply.Tab(null,now.AddDays(-7).AddSeconds(-1),pair,now,ids).Length==0 &&
            Supply.Tab(null,now.AddMinutes(5).AddSeconds(1),pair,now,ids).Length==0,
            "ignore stale and future-dated tab evidence outside the survey window");
        check(Supply.Tab(tab with{At=now.AddDays(-8)},default,null,now,ids).Length==0 &&
            Supply.Tab(tab with{Parts=[stern,9999]},at.AddSeconds(-1),pair,now,ids).Length==0,
            "stale or corrupt local records cannot lock a selection");

        var records=new DeliveryBagIndex();
        records.Observe("owner","bag:2",at,[hull],pair);
        records.Observe("owner","bag:2",at,[hull],pair);
        records.Observe("owner","bag:2",at.AddSeconds(-1),[],[]);
        records.Observe("other","bag:0",at,[hull],pair);
        records.Observe("owner","bag:2001",at,[hull],pair);
        check(records.RecentBagItems("owner",now).Sum(s=>s.Quantity)==2 &&
            records.PartBags("owner").Oldest==null && records.Count("owner",new(stern,false))==null,
            "one recent page proves ownership without proving absence or counting another holder");
        records.Observe("owner","bag:0",now.AddDays(-8),[hull],pair);
        records.Observe("owner","bag:1",now.AddMinutes(6),[hull],pair);
        records.Observe("owner","bag:3",at,[stern],[new(stern,1,true,"HQ")]);
        check(records.RecentBagItems("owner",now).Sum(s=>s.Quantity)==2,
            "stale, future and HQ entries leave recent ordinary bag copies intact");
        records.Observe("owner","bag:2",at.AddSeconds(1),[hull,stern],pair);
        check(!records.RecentBagItems("owner",now).Any(),
            "a newer incomplete page cannot inherit stale counts");
        records.Observe("owner","bag:2",at.AddSeconds(2),[hull],pair);
        records.Observe("owner","bag:2",at.AddSeconds(3),[],[]);
        check(!records.RecentBagItems("owner",now).Any(),"a fresh empty bag clears earlier copies");
    }
}
