using System.Runtime.CompilerServices;
using EquinoxCompanion;
using Step=EquinoxCompanion.RetainerRetrieval.CraftStep;
using Forecast=EquinoxCompanion.WorkshopLoadForecast;
using Progress=EquinoxCompanion.WorkshopSplitProgress;

internal static class WorkshopGroupTime1098Tests
{
    [ModuleInitializer] internal static void Run()
    {
        int checks=0;
        void Check(bool ok,string why)
        {
            if(!ok)throw new InvalidOperationException("Workshop group time · "+why);
            checks++;
        }

        // The first list ends partway through the second recipe. Different
        // yields affect stock, but a single synthesis takes one pace sample.
        Step ore=new(101,501,"Ingot",12,2),bar=new(102,502,"Plate",33,3),gear=new(103,503,"Gear",29,1);
        Step[] group=[ore,bar,gear],load=[ore,bar with{Crafts=3}];
        var later=Forecast.LaterCrafts(group,load);
        Check(later==59,"unequal loads count the 30 remaining plates and 29 gears");
        Check(Forecast.LaterCrafts(group,[ore])==62,"whole recipe boundary");
        Check(Forecast.LaterCrafts(group,group)==0,"final load has no later crafts");
        Check(Forecast.LaterCrafts(group,[])==null,"empty selection");
        Check(Forecast.LaterCrafts([ore],load)==null,"selection exceeds group");
        Check(Forecast.LaterCrafts(group,[ore with{Crafts=0}])==null,"zero selected crafts");
        Check(Forecast.LaterCrafts(group,[ore with{Crafts=13}])==null,"excess crafts");
        Check(Forecast.LaterCrafts(group,[ore with{RecipeId=111}])==null,"different recipe for same output");
        Check(Forecast.LaterCrafts(group,[ore with{Crafts=4},bar])==null,"partial recipe before list end");
        Check(Forecast.LaterCrafts([ore,bar with{Crafts=-1}],[ore])==null,"invalid future step");
        Check(Forecast.LaterCrafts([ore,bar with{Crafts=int.MaxValue},gear],[ore])==null,"tail overflow");
        Check(group[1].Crafts==33 && load[1].Crafts==3,"planning snapshots stay unchanged");

        const ulong owner=42;
        var start=DateTimeOffset.UnixEpoch;
        int[] counts=[12,3];
        var clock=new WorkshopEstimate(owner,"Artisan","17/15",15,start);
        Check(Progress.GroupTime(17,counts,clock,owner,later) is {Left:74,ActiveSeconds:null},"learning pace");
        clock.Sample(start.AddSeconds(10),13);
        Check(Progress.GroupTime(17,counts,clock,owner,later) is {Left:72,ActiveSeconds:null},"insufficient samples");
        clock.Sample(start.AddSeconds(20),10);
        Check(Progress.GroupTime(17,counts,clock,owner,later) is {Left:69,ActiveSeconds:276},"four seconds per remaining craft");
        Check(Progress.GroupTime(17,counts,clock,owner,0) is {Left:10,ActiveSeconds:40},"final load matches current ETA");
        Check(Progress.GroupTime(17,counts,clock,owner,null)==null,"unknown future work");
        Check(Progress.GroupTime(17,counts,clock,owner,-1)==null,"negative future work");
        Check(Progress.GroupTime(17,counts,clock,owner,int.MaxValue-14)==null,"full list plus tail overflow");
        Check(Progress.GroupTime(17,counts,null,owner,later)==null,"missing clock");
        Check(Progress.GroupTime(17,counts,clock,owner+1,later)==null,"different character");
        Check(Progress.GroupTime(18,counts,clock,owner,later)==null,"different list");
        Check(Progress.GroupTime(17,[12,0,3],clock,owner,later)==null,"invalid count with matching total");
        Check(Progress.GroupTime(17,counts,new(owner,"GBR","17/15",15,start),owner,later)==null,"wrong activity");
        Check(Progress.GroupTime(17,counts,new(owner,"Artisan","17/15",16,start),owner,later)==null,"impossible progress");
        clock.Sample(start.AddSeconds(45),10,"Submarines");
        Check(Progress.GroupTime(17,counts,clock,owner,later)==null,"paused clock");
        clock.Sample(start.AddSeconds(100),10);
        Check(Progress.GroupTime(17,counts,clock,owner,later) is {Left:69,ActiveSeconds:276},"no pause time in active pace");

        // Reconnecting restores only the ten unfinished crafts. The tail
        // remains scoped to the originally selected load, even with a new ID.
        int[] shorter=[7,3];
        Check(Progress.GroupTime(17,shorter,clock,owner,later)==null,"stale clock after shortening the list");
        var resumed=new WorkshopEstimate(owner,"Artisan","18/10",10,start.AddSeconds(100));
        Check(Progress.GroupTime(18,shorter,resumed,owner,later) is {Left:69,ActiveSeconds:null},"relearn shortened list");
        resumed.Sample(start.AddSeconds(110),8);
        resumed.Sample(start.AddSeconds(120),6);
        Check(Progress.GroupTime(18,shorter,resumed,owner,later) is {Left:65,ActiveSeconds:325},"no double counting after reconnect");
        var done=new WorkshopEstimate(owner,"Artisan","19/2",0,start);
        Check(Progress.GroupTime(19,[2],done,owner,0) is {Left:0,ActiveSeconds:0},"finished before learning pace");
        Check(Progress.GroupTime(19,[2],done,owner,later) is {Left:59,ActiveSeconds:null},"later loads still need a pace");
        Console.WriteLine($"PASS Workshop group time · {checks} checks");
    }
}
