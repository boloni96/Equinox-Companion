using System.Numerics;
using System.Runtime.CompilerServices;
using EquinoxCompanion;

internal static class DeliveryApproach1088Tests
{
    [ModuleInitializer]
    internal static void Run()
    {
        int count=0;
        void Check(bool ok,string name)
        {
            if(!ok)throw new InvalidOperationException("Delivery approach · "+name);
            count++;
        }

        // Leonis had arrived at the Goblet on Siren and could see Argasare.
        // The path search took longer than the normal World Visit timeout.
        var self=new Vector3(-704.397f,-28.00006f,-561.6016f);
        var partner=new Vector3(-708.0022f,-27.9f,-573.9894f);
        Check(DeliveryDetour.LocalApproach("Siren","Siren",self,partner),"visible partner at 12.9 yalms");
        Check(DeliveryDetour.ShortApproach(self,partner),"nearby actors on the same level use local geometry");
        Check(!DeliveryDetour.ShortApproach(self,partner+Vector3.UnitY*5) &&
            !DeliveryDetour.ShortApproach(self,self+Vector3.UnitZ*20),"keep road guidance for separate levels or distant actors");
        Check(!DeliveryTradePosition.Nearby(self,partner) &&
            !new DeliveryTradePosition(self,partner,true).InRange(DeliveryTradePosition.Reach),
            "local approach does not authorize trade");
        Check(!DeliveryDetour.LocalApproach("Siren","Kraken",self,partner),"wrong World");
        Check(!DeliveryDetour.LocalApproach("Siren",null,self,partner) &&
            !DeliveryDetour.LocalApproach("","",self,partner),"unknown World");
        Check(!DeliveryDetour.LocalApproach("Siren","Siren",self,null),"partner absent");
        Check(!DeliveryDetour.LocalApproach("Siren","Siren",null,partner),"player absent");
        Check(!DeliveryDetour.LocalApproach("Siren","Siren",self,new Vector3(float.NaN)),
            "invalid position");
        Check(DeliveryDetour.Rejected(NativeTravelStage.WorldConfirm,false,false,
            "This World is experiencing congestion. Character movement is limited at this time."),
            "explicit congestion still permits a detour");
        Console.WriteLine($"Delivery approach · {count} checks passed");
    }
}
