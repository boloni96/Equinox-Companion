using System.Runtime.CompilerServices;
using EquinoxCompanion;
using W=EquinoxCompanion.WeeklySparePlan;
using P=EquinoxCompanion.SubmarineProgression;

internal static class WorkshopRemaining957Tests
{
    [ModuleInitializer] internal static void Run()
    {
        int checks=0;
        void Check(bool ok,string why)
        {
            if(!ok)throw new InvalidOperationException("Remaining submarines · "+why);
            checks++;
        }
        const string fc="Bayberry Bank";
        var gil=P.GilKit();
        var normal=SubmarineLevelKits.Balanced();
        ushort[] old=[23,24,37,34];
        WorkshopFitSelection Fit(int slot)=>new(fc,"Sub "+slot,slot,(uint)slot+1,old,slot<2?gil:normal);
        var four=Enumerable.Range(0,4).Select(Fit).ToArray();
        var mixed=new WorkshopUpgradeBatch(DateTimeOffset.UtcNow,four,[],[],[],[]);
        var queue=new WorkshopQueueSave{UpgradeBatches=[mixed]};
        var plans=new W.UpgradeIndex(queue.UpgradeBatches);
        P.Boat Boat(WorkshopFitSelection f,int rank=128)=>new(f.Slot,f.Registration,rank,P.Best,true);
        Check(four.All(f=>!plans.SelectGilKit(fc,Boat(f),f.Fitted,false)),
            "queue mixed first, then skip both farmers and both levelers in the R77+ pass");
        Check(four.All(f=>plans.SelectGilKit(fc,Boat(f),f.Fitted,true)),
            "an explicit override can replan saved slots");
        var next=Fit(2) with{Fc="Other",Target=gil};
        Check(plans.SelectGilKit(next.Fc,Boat(next,77),old,false) &&
            !plans.SelectGilKit(next.Fc,Boat(next,76),old,false) &&
            !plans.SelectGilKit(next.Fc,Boat(next),gil,false),
            "other FCs remain selectable, respecting rank and already fitted builds");
        Check(plans.SelectGilKit(fc,Boat(next) with{Registration=99},old,false) &&
            plans.Find(fc,2,0)==null,"a reused slot or missing registration does not inherit the old plan");
        var second=mixed with{Fits=[next]};
        queue.UpgradeBatches=[mixed,second];
        var delivery=W.Latest(queue.UpgradeBatches);
        Check(delivery.Length==5 && four.All(f=>delivery.Contains(f)) &&
            delivery.Count(f=>f.Fc==fc && f.Target.SequenceEqual(normal))==2,
            "combined delivery preserves the original 2+2 assignments");
        var replacement=Fit(2) with{Registration=99,Target=gil};
        var changed=new W.UpgradeIndex([mixed,second,mixed with{Fits=[replacement]}]);
        Check(changed.Find(fc,2,99)==replacement && changed.Find(fc,2,3)==null && changed.Find("Other",2,3)==next,
            "newest plan wins in the correct FC only");
        WorkshopPolicy.Clear(queue,0,"");
        Check(new W.UpgradeIndex(queue.UpgradeBatches).SelectGilKit(fc,Boat(four[0]),old,false),
            "clearing a queue releases its selections");
        Console.WriteLine($"PASS 957 Workshop · {checks} mixed queue and remaining R77+ selection checks");
    }
}
