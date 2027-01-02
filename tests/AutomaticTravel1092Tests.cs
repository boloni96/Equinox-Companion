using System.Runtime.CompilerServices;
using EquinoxCompanion;

internal static class AutomaticTravel1092Tests
{
    [ModuleInitializer] internal static void Run()
    {
        int count=0;
        void Check(bool ok,string why){
            if(!ok)throw new InvalidOperationException("Automatic travel · "+why);
            count++;
        }
        const string toast="This World is experiencing congestion. Character movement is limited at this time.";
        Check(NativeTravelPolicy.VisitRefused(NativeTravelStage.WorldList,true,false,toast),"immediate refusal");
        Check(NativeTravelPolicy.VisitRefused(NativeTravelStage.WorldConfirm,false,false,toast),"confirmation refused");
        Check(!NativeTravelPolicy.VisitRefused(NativeTravelStage.WorldList,false,false,toast),"unrelated list");
        Check(!NativeTravelPolicy.VisitRefused(NativeTravelStage.WorldConfirm,false,true,toast),"committed");
        Check(!NativeTravelPolicy.VisitRefused(NativeTravelStage.WorldQueue,false,false,toast),"queue");
        Check(!NativeTravelPolicy.VisitRefused(NativeTravelStage.Login,false,false,toast),"login");
        Check(!NativeTravelPolicy.VisitRefused(NativeTravelStage.WorldConfirm,false,false,"The server is currently congested."),"other message");
        bool Retry(string owner="housing",bool refused=true,bool retried=false,bool committed=false,uint world=409,
            ulong character=123,int slot=1)=> NativeTravelPolicy.RetryFixedVisit(owner,refused,retried,committed,409,world,123,character,1,slot);
        foreach(var owner in new[]{"shopping","house-entries","gc-requests","workshop-resume","event","housing","estate","delivery","bring","follow"})
            Check(Retry(owner),owner);
        Check(NativeTravelPolicy.VisitingAnotherWorld(409,91),"Kraken carrier visits Balmung");
        Check(!NativeTravelPolicy.VisitingAnotherWorld(91,91),"Balmung home return");
        Check(!NativeTravelPolicy.VisitingAnotherWorld(0,91),"unknown home");
        Check(NativeTravelPolicy.RetryFixedVisit("delivery-round",true,false,false,409,409,123,123,1,1,true),
            "home storage cannot move to a shared venue");
        Check(!Retry("command"),"manual");
        Check(!Retry("delivery-round"),"negotiate a shared world");
        Check(!Retry("other"),"unknown owner");
        Check(!Retry(refused:false),"no refusal");
        Check(!Retry(retried:true),"bounded");
        Check(!Retry(committed:true),"no second transfer");
        Check(!Retry(world:91),"moved");
        Check(!Retry(character:234),"switched");
        Check(!Retry(slot:0),"account change");
        Check(!Retry(slot:-1),"unverified");
        Check(DeliveryDetour.StillBlocked("Balmung",null,true,null),"pending during donor load");
        Check(!DeliveryDetour.StillBlocked("Balmung",null,true,"Siren"),"donor relocated");
        Check(DeliveryDetour.StillBlocked("Balmung",null,false,"Siren"),"fixed destination");
        Check(!DeliveryDetour.StillBlocked("Balmung","Kraken",false,null),"new agreement");
        Check(DeliveryDetour.StillBlocked("Kraken","Kraken",true,"Balmung"),"secondary rejection");
        bool Change(bool ready=true,bool verified=true,bool paused=false,bool started=false,
            int armed=0,int baselines=0,int receipts=0,bool busy=false)=>
            DeliveryDetour.MayChangeVenue(ready,verified,paused,started,armed,baselines,receipts,busy);
        Check(Change(),"checked meeting");
        Check(!Change(ready:false),"unready");
        Check(!Change(verified:false),"before checking");
        Check(!Change(paused:true),"paused");
        Check(!Change(started:true),"started");
        Check(!Change(armed:1),"armed");
        Check(!Change(baselines:1),"baseline");
        Check(!Change(receipts:1),"receipt");
        Check(!Change(busy:true),"trade window open");
        Console.WriteLine($"Automatic travel · {count} checks passed");
    }
}
