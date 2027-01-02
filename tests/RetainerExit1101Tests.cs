using System.Runtime.CompilerServices;
using EquinoxCompanion;

internal static class RetainerExit1101Tests
{
    [ModuleInitializer] internal static void Run()
    {
        int checks=0;
        void Check(bool ok,string label)
        {
            if(!ok)throw new InvalidOperationException("Workshop bell exit · "+label);
            checks++;
        }
        var now=DateTimeOffset.FromUnixTimeSeconds(1800000000);
        const ulong player=10,retainer=20,other=30;
        const uint territory=653;
        var exit=new RetainerExitPolicy();
        void See(string window,ulong selected=retainer)=>exit.Observe(player,territory,retainer,selected,window,now);
        bool Arm()=>exit.ArmInventory(player,territory,true,retainer,retainer,now);
        BellExitAction Next(double seconds=1,bool pending=false,ulong selected=retainer)=>
            exit.Next(now.AddSeconds(seconds),selected,pending);
        Check(!Arm(),"no active session");
        foreach(var window in new[]{"InventoryRetainer","InventoryRetainerLarge"}){
            exit.Reset();
            See(window);
            Check(Next()==BellExitAction.Wait,"manual inventory stays open");
            Check(!exit.ArmInventory(other,territory,true,retainer,retainer,now) &&
                  !exit.ArmInventory(player,100,true,retainer,retainer,now) &&
                  !exit.ArmInventory(player,territory,false,retainer,retainer,now),"same visit required");
            Check(!exit.ArmInventory(player,territory,true,0,retainer,now) &&
                  !exit.ArmInventory(player,territory,true,retainer,other,now) &&
                  !exit.ArmInventory(player,territory,true,other,other,now),"exact inventory owner required");
            Check(Arm(),"arm interrupted automatic withdrawal");
            Check(Next(0.2)==BellExitAction.Wait && Next(1,true)==BellExitAction.Wait,
                "allow the final transaction to settle");
            Check(Next(1.1)==BellExitAction.CloseInventory && Next(1.2)==BellExitAction.Wait,
                "close only once per retry interval");
            Check(Next(3)==BellExitAction.CloseInventory,"retry a missed close on this inventory");
            See("SelectString");
            Check(Next(4)==BellExitAction.Menu,"continue the normal verified menu exit");
            See(window);
            Check(Next(6)==BellExitAction.Wait,"reopened window needs new ownership");
            Check(Arm() && Next(21)==BellExitAction.Wait,"do not reuse an old grant");
            Check(Arm(),"arm current visit");
            See(window,other);
            See(window);
            Check(Next(2)==BellExitAction.Wait,"switching away and back revokes the grant");
            Check(Arm(),"arm before changing visit");
            exit.Reset();See(window);
            Check(Next()==BellExitAction.Wait,"same retainer in a new visit");
        }
        foreach(var prompt in new[]{"InputNumeric","SelectYesno","Trade","Request","Waiting for the bell"}){
            exit.Reset();See("InventoryRetainer");
            Check(Arm(),"arm before "+prompt);
            See(prompt);
            Check(!Arm() && Next()==BellExitAction.Wait,"do not touch "+prompt);
            See("InventoryRetainer");
            Check(Next()==BellExitAction.Wait,"manual intervention revokes ownership");
        }
        Console.WriteLine($"PASS 1101 · {checks} workshop bell exit checks");
    }
}
