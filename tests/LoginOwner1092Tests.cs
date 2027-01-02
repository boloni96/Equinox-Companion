using System.Runtime.CompilerServices;
using EquinoxCompanion;

internal static class LoginOwner1092Tests
{
    private sealed record Route(string Id);
    [ModuleInitializer]
    internal static void Run()
    {
        int checks=0;
        void Check(bool ok,string reason)
        {
            if(!ok)throw new InvalidOperationException("Login owner · "+reason);
            checks++;
        }
        var now=DateTimeOffset.UnixEpoch.AddDays(20000);
        var route=new Route("same");
        var network=new LoginNetworkRecovery{AdventureOwner=route};
        Check(network.OwnsAdventure(route),"original route");
        Check(!network.OwnsAdventure(new Route("same")),"replacement route with same ID");
        Check(!network.OwnsAdventure(null) && !new LoginNetworkRecovery().OwnsAdventure(null),"no unowned renewal");
        var action=network.Observe(now,true,LoginSurface.Queue);
        Check(action==LoginRecoveryAction.Wait && network.RenewWindow(now,now.AddMinutes(3),true,action),
            "verified queue extends the matching switch");
        Check(!network.RenewWindow(now,now.AddMinutes(3),false,action),"unconfirmed queue");
        action=network.Observe(now,true,LoginSurface.Blocked);
        Check(!network.RenewWindow(now,now.AddSeconds(15),true,action),"unknown prompt");
        Check(network.Attempts==0 && network.OwnsAdventure(route),"no replay");
        Check(LoginNetworkRecovery.OwnsDeliverySwitch("job","job","key","key",true,"to","to"),"active delivery");
        Check(!LoginNetworkRecovery.OwnsDeliverySwitch("job","next","key","key",true,"to","to"),"replaced delivery");
        Check(!LoginNetworkRecovery.OwnsDeliverySwitch("","","key","key",true,"to","to"),"no owner");
        Check(!LoginNetworkRecovery.OwnsDeliverySwitch("job","job","key","other",true,"to","to"),"changed pairing");
        Check(!LoginNetworkRecovery.OwnsDeliverySwitch("job","job","key","key",false,"to","to"),"not switching");
        Check(!LoginNetworkRecovery.OwnsDeliverySwitch("job","job","key","key",true,"to","from"),"changed target");
        Check(!LoginNetworkRecovery.OwnsDeliverySwitch("job","job","key","key",true,"to",null),"unassigned account");
        Console.WriteLine($"Login ownership 1092: {checks} checks passed.");
    }
}
