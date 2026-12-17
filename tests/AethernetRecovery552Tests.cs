using System.Runtime.CompilerServices;
using EquinoxCompanion;
internal static class AethernetRecovery552Tests
{
    [ModuleInitializer] internal static void Run(){
        if(AethernetRecoveryPolicy.AtSourceDestination(2,26,132,133,true) ||
            AethernetRecoveryPolicy.AtSourceDestination(26,26,132,133,true) ||
            AethernetRecoveryPolicy.AtSourceDestination(26,26,133,133,false) ||
            !AethernetRecoveryPolicy.AtSourceDestination(26,26,133,133,true))
            throw new Exception("A prior destination on the menu is not an arrival at the current crystal.");
        bool Shard(uint entry=26,bool locked=false,bool disabled=false,bool source=true,bool unlocked=true)=>
            AethernetRecoveryPolicy.CanSelect(2,26,entry,locked,disabled,true,source,unlocked);
        if(!Shard() || Shard(29) || Shard(locked:true) || Shard(disabled:true) || Shard(source:false) || Shard(unlocked:false) ||
            AethernetRecoveryPolicy.CanSelect(26,26,26,false,false,false,true,true))
            throw new Exception("Require a verified different source and exact available shard before overriding a conflicting flag.");
        if(!AethernetRecoveryPolicy.Arrival(133,133,4,true,3) || !AethernetRecoveryPolicy.Arrival(133,133,4,false,40) ||
            AethernetRecoveryPolicy.Arrival(132,133,4,true,40) || AethernetRecoveryPolicy.Arrival(133,133,55,true,40) ||
            AethernetRecoveryPolicy.Arrival(133,133,4,false,0))
            throw new Exception("Verify real movement into range of the destination crystal.");
        Console.WriteLine("PASS Gridania aethernet source, stale current flag, locked shards and verified arrival");
        const string failure="No connected walkable route found.";
        if(!AethernetRecoveryPolicy.ReturnToMain(false,0,failure))throw new Exception("Reported nearby shard failure must retain destination and fall back");
        if(AethernetRecoveryPolicy.ReturnToMain(true,0,failure))throw new Exception("Main crystal fallback must not repeat");
        if(AethernetRecoveryPolicy.ReturnToMain(false,2,failure))throw new Exception("Menu failure must not start unrelated teleport");
        if(AethernetRecoveryPolicy.ReturnToMain(false,0,"Stopped")||AethernetRecoveryPolicy.ReturnToMain(false,0,"Game ground-movement checks are unavailable for this version."))throw new Exception("Cancellation or unsupported native state must not trigger travel");
    }
}
