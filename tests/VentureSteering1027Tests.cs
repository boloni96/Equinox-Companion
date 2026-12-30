using System.Runtime.CompilerServices;
using EquinoxCompanion;
using static EquinoxCompanion.Plugin;

internal static class VentureSteering1027Tests
{
    [ModuleInitializer] internal static void Run()
    {
        int checks=0;
        void Check(bool ok,string reason)
        {
            if(!ok)throw new InvalidOperationException("Venture steering · "+reason);
            checks++;
        }
        static bool Guide(VStage stage=VStage.Supplies,SupplyAction action=SupplyAction.Normal,
            SupplyPhase? phase=SupplyPhase.Reach,bool shard=false,bool walking=true,bool paused=false)=>
            CanGuideVentureLeg(stage,action,phase,shard,walking,paused);

        // Gridania. The approximate destination was being searched, then the
        // exact NPC became targetable and the new walk used a saved path.
        var pause=new QuestMovementPause();
        var start=DateTimeOffset.UnixEpoch;
        Check(Guide() && OwnsVentureLeg("search","search",17,17) && pause.Observe(start,true),
            "accept guidance during a normal restock without gear cleanup");
        Check(!OwnsVentureLeg("search","saved",17,17),"do not adopt another route to the same area");
        Check(OwnsVentureLeg("saved","saved",17,17) && pause.Observe(start.AddMilliseconds(300),true),
            "newly started saved walk honors held movement");
        Check(Guide(walking:false,paused:true) && pause.Observe(start.AddMilliseconds(799),false),
            "retain the current stop while navigation is released");
        Check(Guide(walking:false,paused:true) && !pause.Observe(start.AddMilliseconds(800),false),
            "allow resuming after half a second without further input");
        Check(!Guide(walking:false),"waiting for teleport or for the first walk");
        Check(!OwnsVentureLeg(null,"saved",17,17) && !OwnsVentureLeg("saved","saved",17,18) &&
            !OwnsVentureLeg("saved","saved",0,0),"missing route or wrong character");

        Check(Guide(VStage.Walk,phase:null) && Guide(VStage.Walk,phase:null,walking:false,paused:true),
            "Auto Ventures walk to the bell");
        Check(!Guide(VStage.Walk,SupplyAction.Prepare) && !Guide(VStage.Walk,SupplyAction.Scan),
            "unrelated bell routines retain existing behavior");
        foreach(var action in new[]{SupplyAction.Normal,SupplyAction.Restock,SupplyAction.Delivery})
        {
            Check(Guide(action:action) && Guide(action:action,walking:false,paused:true),action+" officer walk");
            Check(!Guide(action:action,shard:true) && !Guide(action:action,phase:null),action+" shard or absent visit");
            Check(Enum.GetValues<SupplyPhase>().Where(p=>p!=SupplyPhase.Reach).All(p=>
                !Guide(action:action,phase:p) && !Guide(action:action,phase:p,walking:false,paused:true)),
                action+" never extend interaction, purchase, delivery or confirmation");
        }
        Check(!Guide(action:SupplyAction.GcRequests) && !Guide(action:SupplyAction.Shop),
            "daily requests and starter gear are independent");
        Check(Enum.GetValues<VStage>().Where(s=>s is not (VStage.Walk or VStage.Supplies)).All(s=>
            !Guide(s) && !Guide(s,walking:false,paused:true)),"leave all other stages alone");
        Console.WriteLine($"PASS Companion 1027 · {checks} Venture steering checks");
    }
}
