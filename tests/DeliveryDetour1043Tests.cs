using System.Runtime.CompilerServices;
using EquinoxCompanion;

internal static class DeliveryDetour1043Tests
{
    [ModuleInitializer] internal static void Run()
    {
        int checks=0;
        void Check(bool ok,string why){
            if(!ok)throw new InvalidOperationException("Delivery detour · "+why);
            checks++;
        }
        const string rejected="This World is experiencing congestion. Character movement is limited at this time.";
        Check(DeliveryDetour.Rejected(NativeTravelStage.WorldConfirm,false,false,rejected),"Balmung pre-confirm rejection");
        Check(DeliveryDetour.Rejected(NativeTravelStage.WorldList,true,false,rejected),"synchronous rejection");
        Check(!DeliveryDetour.Rejected(NativeTravelStage.WorldList,false,false,rejected),"unrelated menu");
        Check(!DeliveryDetour.Rejected(NativeTravelStage.Login,false,false,"The server is currently congested. Players in queue: 21."),"login queue");
        Check(!DeliveryDetour.Rejected(NativeTravelStage.WorldConfirm,false,false,"The server is currently congested. Players in queue: 5."),"ordinary queue");
        Check(!DeliveryDetour.Rejected(NativeTravelStage.WorldConfirm,false,true,rejected),"committed");
        Check(!DeliveryDetour.Rejected(NativeTravelStage.WorldQueue,false,false,rejected),"World Visit queue");
        Check(!DeliveryDetour.Rejected(NativeTravelStage.TransferWait,false,false,rejected),"DC trip");
        var first=new DeliveryDetour("leg-2",0,["Balmung"],"Kraken","Gridania",false);
        Check(first.Matches("leg-2",0) && !first.Matches("leg-3",0) && !first.Matches("leg-2",1),"scoped to stop and attempt");
        Check(first.ValidChoice(["Kraken"],["Gridania"]),"carrier fallback");
        Check(!first.ValidChoice(["Seraph"],["Gridania"]),"unavailable world");
        Check(!first.ValidChoice(["Kraken"],["Bentbranch Meadows"]),"locked teleport");
        Check(!(first with{World="Balmung"}).ValidChoice(["Balmung"],["Gridania"]),"no cycle");
        Check(!(first with{Exhausted=true}).ValidChoice(["Kraken"],["Gridania"]),"no destination");
        var next=first with{Blocked=["Balmung","Kraken"],World="Seraph",Stop="Bentbranch Meadows"};
        Check(next.ValidChoice(["Seraph"],["Bentbranch Meadows"]),"third World");
        var order=new[]{("Coeurl","Crystal",2u),("Seraph","Dynamis",2u),("Kraken","Dynamis",2u),("Sophia","Materia",4u)};
        Check(order.OrderBy(x=>DeliveryDetour.Priority(x.Item1,x.Item2,x.Item3,"Kraken","Dynamis",2))
                    .Select(x=>x.Item1).SequenceEqual(["Kraken","Seraph","Coeurl","Sophia"]),"prioritize carrier DC");
        Check(DeliveryDetour.PublicStop(2,"")=="Gridania" && DeliveryDetour.PublicStop(0,"Bentbranch Meadows")==null &&
              DeliveryDetour.PublicStop(999,"Your estate")==null,"public places only");
        Console.WriteLine($"1043 · {checks} delivery detour checks passed");
    }
}
