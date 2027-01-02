using System.Runtime.CompilerServices;
using EquinoxCompanion;

internal static class DeliveryHomeReturn1091Tests
{
    [ModuleInitializer] internal static void Run()
    {
        int count=0;
        void Check(bool ok,string why){
            if(!ok)throw new InvalidOperationException("Delivery DC return · "+why);
            count++;
        }
        const uint kraken=409, balmung=91;
        var key=new DeliveryReconnectKey("collection",20,"handoff",0,"alt",1,"carrier","123",false);
        var route=new DeliveryCarrierRoute("collection",20,1,123,kraken,balmung){Departure=key};
        var home=route.Arrive(123,kraken,kraken,NativeTravelStage.Login,true,true)!;
        DeliveryCarrierRoute? Refusal(DeliveryCarrierRoute trip,bool rejected=true,bool committed=false,
            NativeTravelStage stage=NativeTravelStage.WorldConfirm,uint source=kraken,uint destination=balmung) =>
            trip.RejectedReturn(rejected,stage,committed,source,destination);
        Check(Refusal(route)==null,"same-DC trip without a login");
        Check(route.Arrive(123,kraken,kraken,NativeTravelStage.Login,true,false)==null,"unconfirmed login");
        Check(Refusal(home,false)==null,"no refusal");
        Check(Refusal(home,committed:true)==null,"committed transfer");
        Check(Refusal(home,stage:NativeTravelStage.WorldQueue)==null,"accepted queue");
        Check(Refusal(home,source:85)==null,"not home");
        Check(Refusal(home,destination:85)==null,"wrong rejected world");
        Check(Refusal(home with {Departure=null})==null,"unknown departure");
        Check(Refusal(home with {Departure=key with {ContentId="456"}})==null,"wrong actor at departure");
        var back=Refusal(home)!;
        bool Matches(DeliveryReconnectKey? current=null,string account="alt",int slot=1,string actor="carrier",
            ulong character=123,uint origin=kraken,uint world=kraken,bool started=false,int armed=0,int baseline=0,int receipts=0) =>
            back.MatchesReturn(current??key,account,slot,actor,character,origin,world,started,armed,baseline,receipts);
        Check(Matches(),"verified Kraken login followed by rejected Balmung visit");
        Check(!back.Matches("collection",20,1,123,kraken,kraken),"home is not the requested arrival");
        Check(!Matches(key with {Session="new"}),"other run");
        Check(!Matches(key with {Index=21}),"next leg");
        Check(!Matches(key with {Leg="other"}),"replaced handoff");
        Check(!Matches(key with {Attempt=1}),"retry");
        Check(!Matches(key with {Sending=true}),"role changed");
        Check(!Matches(account:"main"),"different account");
        Check(!Matches(slot:0),"wrong slot");
        Check(!Matches(slot:-1),"unverified slot");
        Check(!Matches(actor:"donor"),"other character");
        Check(!Matches(character:456),"other content ID");
        Check(!Matches(origin:85),"home changed");
        Check(!Matches(world:balmung),"left home");
        Check(!Matches(started:true),"started");
        Check(!Matches(armed:1),"armed");
        Check(!Matches(baseline:1),"bag baseline");
        Check(!Matches(receipts:1),"receipted");
        Check(home.Arrive(123,kraken,balmung,NativeTravelStage.WorldQueue,true,false)?
            .Matches("collection",20,1,123,kraken,balmung)==true,"normal World Visit still works");
        Console.WriteLine($"Delivery home return · {count} checks passed");
    }
}
