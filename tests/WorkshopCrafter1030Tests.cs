using System.Runtime.CompilerServices;
using EquinoxCompanion;
using static EquinoxCompanion.WorkshopCrafterPolicy;
using static EquinoxCompanion.WorkshopGearStep;

internal static class WorkshopCrafter1030Tests
{
    [ModuleInitializer] internal static void Run()
    {
        int checks=0;
        void Check(bool ok,string reason)
        {
            if(!ok)throw new InvalidOperationException("Workshop crafter · "+reason);
            checks++;
        }

        const uint bard=23,carpenter=8,blacksmith=9;
        Check(Enumerable.Range(8,8).All(job=>Crafting((uint)job)),"eight crafting classes");
        Check(!Crafting(0) && !Crafting(7) && !Crafting(16) && !Crafting(bard),"unloaded, combat and gathering jobs");
        var saw=new WorkshopGear(3,carpenter,100,720,true);
        var hammer=new WorkshopGear(1,blacksmith,100,750,true);
        WorkshopGear[] unusable=[new(0,bard,100,800,true),new(1,16,100,799,true),
            saw with{HasTool=false},saw with{Slot=-1},saw with{Level=0}];
        Check(Choose([])==null && Choose(unusable)==null,"no usable crafting set");
        Check(Choose([..unusable,hammer])==hammer,"ignore invalid sets even when a Carpenter entry exists");
        Check(Choose([hammer,saw])==saw,"prefer Carpenter among highest-level classes");
        Check(Choose([saw with{Level=99},hammer])==hammer,"prioritize job level");
        Check(Choose([hammer with{ItemLevel=745},hammer])==hammer,"prefer higher item level within a class");
        Check(Choose([hammer,hammer with{Slot=0}])?.Slot==0,"deterministic zero-based slot");

        WorkshopGearStep Receipt(uint actor,uint state,int ms)=>Verify(carpenter,actor,state,TimeSpan.FromMilliseconds(ms));
        Check(Receipt(bard,bard,900)==Wait,"an equip request does not confirm a job switch");
        Check(Receipt(carpenter,bard,900)==Wait && Receipt(bard,carpenter,900)==Wait,"both live job readings must agree");
        Check(Receipt(blacksmith,blacksmith,900)==Wait && Receipt(0,0,900)==Wait,"wrong or unloaded job");
        Check(Receipt(carpenter,carpenter,749)==Wait && Receipt(carpenter,carpenter,750)==Ready,"settling boundary");
        Check(Receipt(bard,bard,7999)==Wait && Receipt(bard,bard,8000)==Stop,"bounded failure");
        Check(Receipt(carpenter,carpenter,-1)==Stop && Verify(bard,bard,bard,TimeSpan.FromSeconds(1))==Stop,
            "invalid time and non-crafting request");

        // Leonis had already delivered the last two Garlond Steel sets. The
        // game refused only the phase transition on project 17 of 41.
        const uint zone=653,hull=23905;
        const string name="Coelacanth-class Pressure Hull";
        const string advance="Advance to the next phase of production. (Quality: 90/100)";
        const string complete="Complete the construction of the Coelacanth-class Pressure Hull. (Quality: 100/100)";
        const string refusal="Unable to execute command. You must be a Disciple of the Hand.";
        Check(UniqueOption(["View company crafting log.",advance,"Discontinue project.","Nothing."],advance)==1,
            "find the same action again even if its index changed");
        Check(UniqueOption([complete,"Nothing."],advance)==-1 && UniqueOption([advance,advance],advance)==-1 &&
            UniqueOption(["Contribute materials.","Nothing."],advance)==-1,"no stale index or ambiguous click");
        Check(UniqueOption([advance,"Discontinue project.","Nothing."],"Nothing.")==2 &&
            UniqueOption([advance,"Discontinue project."],"Nothing.")==-1,"never substitute Discontinue for leaving");
        var now=new DateTimeOffset(2026,12,31,0,42,34,TimeSpan.Zero);
        WorkshopQueueSave Queue()=>new(){Character=31,World=410,House="FC",Completed=16,
            Items=[new(24358,"Modified Whale-class Pressure Hull",16),new(hull,name,6),new(23901,"Other part",19)]};
        var q=Queue();
        var steel=new WorkshopSupply(12913,"Garlond Steel",3,3,3);
        var first=new WorkshopPhase(hull,0,3,[steel]);
        var last=first with{Phase=2};
        WorkshopProductionScene? Arm(WorkshopPhase phase,string option)=>WorkshopProductionScene.Arm(q,phase,zone,option,now);
        var scene=Arm(first,advance)??throw new InvalidOperationException("Missing workshop transition");
        Check(scene.Choice==advance && !scene.Retried && !scene.JobRejected &&
            scene.Identity(q,first,zone,now)=="production 23905 phase 1 project 17","first attempt snapshot");
        Check(Arm(first with{Rows=[steel with{SetsDelivered=2}]},advance)==null,"never replay an incomplete phase");
        Check(Arm(first,"Contribute materials. (Quality: 90/100)")==null && Arm(first,complete)==null &&
            Arm(last,advance)==null && Arm(last,complete.Replace("Coelacanth","Shark"))==null,"exact production command");
        Check(!scene.Matches(Queue(),first,zone) && !scene.Matches(q,first with{},zone) &&
            !scene.Matches(q,first,zone+1),"queue and phase object identity and territory");
        q.Character++;
        Check(!scene.Matches(q,first,zone),"character changed");
        q.Character--;
        q.World++;
        Check(!scene.Matches(q,first,zone),"world changed");
        q.World--;
        q.House="Other";
        Check(!scene.Matches(q,first,zone),"house changed");
        q.House="FC";
        q.Completed++;
        Check(!scene.Matches(q,first,zone),"next project is another copy of the same hull");
        q.Completed--;
        var saved=q.Items;
        q.Items=[new(24358,"Modified Whale-class Pressure Hull",41)];
        Check(!scene.Matches(q,first,zone),"next item replaced");
        q.Items=saved;
        Check(scene.Matches(q,first,zone) && scene.Identity(q,first,zone,now.AddSeconds(11))=="",
            "matching queue cannot extend scene detection");
        foreach(var other in new[]{"Unable to use as instant portrait. Portrait does not fulfill the necessary requirements.",
            "“Carpenter” equipped, but glamours could not be restored.",
            "Unable to execute command while project is being progressed.",refusal+" Extra"})
            Check(!scene.ObserveJobError(other,now) && !scene.JobRejected,"unrelated message");
        Check(!scene.ObserveJobError(refusal,now.AddMilliseconds(-1)) &&
            !scene.ObserveJobError(refusal,now.AddMilliseconds(5001)) && !scene.JobRejected,"stale or delayed event");
        Check(scene.ObserveJobError(refusal,now.AddMilliseconds(493)) && scene.JobRejected,"confirmed phase refusal");
        Check(!scene.ObserveJobError(refusal,now.AddMilliseconds(500)),"chat and toast cannot schedule two retries");
        var retry=WorkshopProductionScene.Arm(q,first,zone,scene.Choice,now.AddSeconds(26),retried:true);
        Check(retry is {Retried:true,JobRejected:false} && retry.Matches(q,first,zone),"retry retains phase and marker");
        Check(retry!.ObserveJobError(refusal,now.AddSeconds(27)) && retry.Retried && retry.JobRejected,
            "another rejection leaves the retry marker set for the stop guard");
        var final=Arm(last,complete)??throw new InvalidOperationException("Missing final construction command");
        Check(final.Identity(q,last,zone,now)=="production 23905 phase 3 project 17" &&
            final.ObserveJobError(" "+refusal+" ",now.AddSeconds(5)),"final construction and exact time boundary");
        Check(q.Completed==16 && q.Items.Sum(x=>x.Quantity)==41 && q.PendingCollection==0 &&
            q.PendingDeposit==0 && first.Rows[0].RemainingSets==0,"no collection, deposit or material replay");
        Console.WriteLine($"Workshop crafter 1030 · {checks} checks passed");
    }
}
