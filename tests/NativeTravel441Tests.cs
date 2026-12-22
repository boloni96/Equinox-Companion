using System.Runtime.CompilerServices;
using EquinoxCompanion;
internal static class NativeTravel441Tests
{
    [ModuleInitializer] internal static void Run(){
        if(NativeTravelPolicy.Arrival(42,43,100,100,false)||NativeTravelPolicy.Arrival(42,42,100,99,false)||NativeTravelPolicy.Arrival(42,42,100,100,true)||!NativeTravelPolicy.Arrival(42,42,100,100,false))throw new Exception("Travel completion must verify identity, destination and loading.");
        if(!NativeTravelPolicy.ReturnFirst(2,1,10,20)||NativeTravelPolicy.ReturnFirst(1,1,10,20)||NativeTravelPolicy.ReturnFirst(2,1,10,10))throw new Exception("Cross-DC routes return visiting characters home first; same-DC visits do not.");
        if(!NativeTravelPolicy.ContinueDcFromHome(true,403,403,400,7,6)||NativeTravelPolicy.ContinueDcFromHome(true,403,403,56,7,7)||NativeTravelPolicy.ContinueDcFromHome(true,403,403,403,7,7)||NativeTravelPolicy.ContinueDcFromHome(false,403,403,400,7,6)||NativeTravelPolicy.ContinueDcFromHome(true,66,403,400,7,6))throw new Exception("Returning home must continue cross-DC travel at character selection; only final/home-DC legs need login.");
        if(!NativeTravelPolicy.SameDataCenter(7,7)||NativeTravelPolicy.SameDataCenter(7,6)||NativeTravelPolicy.SameDataCenter(0,0)||NativeTravelPolicy.SameDataCenter(7,0))throw new Exception("Phoenix to home Raiden uses Light World Visit; different or unknown DCs must not use that route.");
        var prompt="Leonis Verelle Rafflesia will now be transported to Coeurl in the Crystal data center.";
        if(!NativeTravelPolicy.TransferPrompt(prompt,"Leonis Verelle","Coeurl","Crystal")||NativeTravelPolicy.TransferPrompt(prompt,"Other Character","Coeurl","Crystal")||NativeTravelPolicy.TransferPrompt(prompt,"Leonis Verelle","Sophia","Materia")||NativeTravelPolicy.TransferPrompt(prompt,"","Coeurl","Crystal"))throw new Exception("DC confirmation must name the expected character, world and DC.");
        if(!NativeTravelPolicy.WorldPrompt("Travel to Maduin?","Maduin")||NativeTravelPolicy.WorldPrompt("Travel to Golem?","Maduin")||NativeTravelPolicy.WorldPrompt("Cancel travel to Maduin?","Maduin"))throw new Exception("World travel confirmation must match the exact requested action.");
        foreach(var stage in Enum.GetValues<NativeTravelStage>())if(!NativeTravelPolicy.Progress(stage).Contains('/'))throw new Exception("Every travel stage needs indicator progress.");
        var gate=new ShoppingTravelGate();var now=DateTimeOffset.UtcNow;
        var online=new WorldAvailability(now.AddMinutes(-4),new(){{"Phoenix",true}});
        var offline=new WorldAvailability(now,new(){{"Phoenix",false}});
        var deadline=now.AddMinutes(25);
        if(WorldAvailability.ForLogin(null,online,now,deadline)!=null ||
           WorldAvailability.ForLogin(online,online,now,deadline)!=online ||
           WorldAvailability.ForLogin(online,null,now,deadline)!=online ||
           WorldAvailability.ForLogin(online,offline,now,deadline)!=offline ||
           WorldAvailability.ForLogin(online,online,deadline,deadline)!=null)
            throw new Exception("A live trip survives a refresh gap, but respects offline updates and the original deadline.");
        foreach(var (world,dc) in new[]{("Sephirot","Materia"),("Phoenix","Light")}){
            var receipt=$"Example PlayerKraken has arrived safely on \r\n{world} in the {dc} data center!";
            bool Match(string text,NativeTravelStage stage=NativeTravelStage.TransferWait,bool committed=true)=>
                NativeTravelPolicy.DcArrivalReceipt(stage,committed,text,"Example Player","Kraken",world,dc);
            if(!Match(receipt)||Match(receipt,NativeTravelStage.Login)||Match(receipt,committed:false)||
               Match(receipt.Replace("Player","Other"))||Match(receipt.Replace(world,"Unknown"))||
               Match(receipt.Replace(dc,"Unknown"))||Match("Cancel login queue?"))
                throw new Exception("Only an exact committed transfer receipt may be acknowledged.");
        }
        if(gate.Ready(now,true)||gate.Ready(now.AddSeconds(1),true)||!gate.Ready(now.AddSeconds(2),true))throw new Exception("Shopping must wait for stable arrival before city teleport.");
        if(!gate.MayRequest(now)||gate.MayRequest(now.AddMilliseconds(500))||!gate.MayRequest(now.AddSeconds(2)))throw new Exception("Refused city teleports must remain retryable without spamming the game.");
        gate.Ready(now.AddSeconds(3),false);
        if(gate.Ready(now.AddSeconds(4),true)||!gate.Ready(now.AddSeconds(6),true))throw new Exception("Loading resets shopping readiness.");
        Console.WriteLine("Native world travel identity, destination and return routing passed.");
    }
}
