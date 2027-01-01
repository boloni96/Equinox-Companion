using EquinoxCompanion;
using System.Runtime.CompilerServices;

internal static class RoutineReconnect1069Tests
{
    [ModuleInitializer] internal static void Run()
    {
        int count=0;
        void Check(bool ok,string why)
        {
            if(!ok)throw new Exception("Reconnect · "+why);
            count++;
        }
        const string lost="Connection with the server was lost.";
        bool Match(string[] nodes,string label="OK",bool single=true)=>RoutineReconnectPolicy.Lost(nodes,label,single);
        Check(Match(["90002",lost]),"reported two-node error");
        Check(Match([lost,"90001"]) && Match(["90002","Connection with the\nserver was lost."]),"alternate order and wrapping");
        Check(!Match([]) && !Match(["90002"]) && !Match([lost]),"wait for body and code");
        Check(!Match(["90002",lost],"Cancel") && !Match(["90002",lost],"OK",false),"queue or another option");
        Check(!Match(["90002",lost,"Continue?"]) && !Match(["90002","Delete this character?"]) && !Match(["12345",lost]),"exact error only");
        Check(RoutineReconnectPolicy.CanPin(7,"7",1,1) && RoutineReconnectPolicy.CanPin(7,"7",1,-1),"verified live slot");
        Check(!RoutineReconnectPolicy.CanPin(7,"7",-1,-1) && !RoutineReconnectPolicy.CanPin(7,"7",16,16) &&
            !RoutineReconnectPolicy.CanPin(7,"7",1,0),"missing or conflicting slot");
        Check(!RoutineReconnectPolicy.CanPin(7,"8",1,1) && !RoutineReconnectPolicy.CanPin(0,"0",1,1),"wrong or missing character");
        bool Ready(int mask,int seconds=1)=>RoutineReconnectPolicy.CanReconnect((mask&1)!=0,(mask&2)!=0,(mask&4)!=0,
            (mask&8)!=0,(mask&16)!=0,(mask&32)!=0,TimeSpan.FromSeconds(seconds));
        for(int i=0;i<64;i++)Check(Ready(i)==(i==63),"run, pairing, identity, login, unloaded, error "+i);
        Check(!Ready(63,61) && !Ready(63,-1),"expired owner");
        var now=DateTimeOffset.UnixEpoch;
        var retry=new LoginNetworkRecovery();
        retry.Acknowledged(now);
        LoginRecoveryAction Step(int second,LoginSurface screen)=>retry.Observe(now.AddSeconds(second),false,screen);
        Check(Step(1,LoginSurface.NetworkOk)==LoginRecoveryAction.Wait && retry.Attempts==1,"no repeated OK");
        Check(Step(2,LoginSurface.None)==LoginRecoveryAction.Wait && Step(3,LoginSurface.Title)==LoginRecoveryAction.Wait &&
            Step(4,LoginSurface.Title)==LoginRecoveryAction.Wait && Step(5,LoginSurface.Title)==LoginRecoveryAction.Retry,"fresh title after error");
        Check(Step(6,LoginSurface.Queue)==LoginRecoveryAction.Wait && retry.Attempts==1,"queue");
        Check(Step(7,LoginSurface.NetworkOk)==LoginRecoveryAction.PressOk,"next distinct failure");
        retry.Acknowledged(now.AddSeconds(7));
        Check(retry.RetryAt==now.AddSeconds(22),"15s second delay");
        Check(RoutineReconnectPolicy.Resumed(7,7,true,true,true) && !RoutineReconnectPolicy.Resumed(7,0,true,true,true) &&
            !RoutineReconnectPolicy.Resumed(7,8,true,true,true) && !RoutineReconnectPolicy.Resumed(7,7,false,true,true) &&
            !RoutineReconnectPolicy.Resumed(7,7,true,false,true) && !RoutineReconnectPolicy.Resumed(7,7,true,true,false),"resume only verified landing");
        Check(RoutineReconnectPolicy.Assigned(45,100,45,201,200) && !RoutineReconnectPolicy.Assigned(45,201,45,201,200) &&
            !RoutineReconnectPolicy.Assigned(45,100,46,201,200) && !RoutineReconnectPolicy.Assigned(45,100,45,200,200) &&
            !RoutineReconnectPolicy.Assigned(0,100,0,201,200),"fresh matching timer");
        Console.WriteLine($"PASS reconnect 1069 · {count} checks");
    }
}
