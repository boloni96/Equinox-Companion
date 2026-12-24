using EquinoxCompanion;
using System.Runtime.CompilerServices;
internal static class ItemDelivery312Tests
{
 [ModuleInitializer] internal static void Run(){
  void Check(bool ok,string why){if(!ok)throw new Exception("Delivery: "+why);}
  var now=DateTimeOffset.Parse("2026-10-30T00:00:00Z");
  Check(DeliveryReconnectKey.Target("alt","alt","Sirhere","main","Esmeralda")=="Sirhere" &&
        DeliveryReconnectKey.Target("main","alt","Sirhere","main","Esmeralda")=="Esmeralda" &&
        DeliveryReconnectKey.Target("alt","main","first","alt","second")=="second" &&
        DeliveryReconnectKey.Target("other","main","first","alt","second")=="" &&
        DeliveryReconnectKey.Target("main","main","first","main","second")=="","reconnect follows the current carrier and recipient across a relay");
  var reconnect=new DeliveryReconnectKey("round",2,"leg-2",0,"alt",1,"Sirhere","100",true);
  Check(reconnect.MatchesLogin("alt",1,"Sirhere","100") &&
        !reconnect.MatchesLogin("main",1,"Sirhere","100") &&
        !reconnect.MatchesLogin("alt",0,"Sirhere","100") &&
        !reconnect.MatchesLogin("alt",1,"Esmeralda","100") &&
        !reconnect.MatchesLogin("alt",1,"Sirhere","101") &&
        reconnect!=(reconnect with{Index=1}) && reconnect!=(reconnect with{Leg="other"}) &&
        reconnect!=(reconnect with{Attempt=1}) && reconnect!=(reconnect with{Session="other"}) &&
        reconnect!=(reconnect with{Sending=false}),"a reconnect cannot follow a different assignment");
  Check(reconnect.Next(false,false,"","")==DeliveryLoginStep.Login &&
        reconnect.Next(true,true,"","")==DeliveryLoginStep.Wait &&
        reconnect.Next(true,true,"","100")==DeliveryLoginStep.Wait &&
        reconnect.Next(false,true,"","100")==DeliveryLoginStep.Verify &&
        reconnect.Next(false,false,"","100")==DeliveryLoginStep.Verify &&
        reconnect.Next(false,true,"","")==DeliveryLoginStep.Changed &&
        reconnect.Next(false,false,"","200")==DeliveryLoginStep.Changed &&
        reconnect.Next(false,false,"200","200")==DeliveryLoginStep.Login,
        "preserve queue and manual login without a second attempt or unintended logout");
  Check(!DeliveryReconnectKey.CanCancelLogin("round","") &&
        !DeliveryReconnectKey.CanCancelLogin("round","other") &&
        !DeliveryReconnectKey.CanCancelLogin("","") &&
        DeliveryReconnectKey.CanCancelLogin("round","round"),"stopping a delivery leaves other logins alone");
  Check(!DeliveryReconnectKey.NeedsReview(false,0,0) && DeliveryReconnectKey.NeedsReview(true,0,0) &&
        DeliveryReconnectKey.NeedsReview(false,1,0) && DeliveryReconnectKey.NeedsReview(false,0,1),
        "require explicit bag review for started trades, retries and receipts");
  Console.WriteLine("PASS delivery reconnect on the active leg, login isolation, queue, service slot and reconciliation");
  var route=new DeliveryCarrierRoute("round",3,0,42,410,404);
  var home=route.Arrive(42,410,410,NativeTravelStage.Login,true,true);
  var destination=home?.Arrive(42,410,404,NativeTravelStage.WorldQueue,true,false);
  Check(home!=null && !home.Matches("round",3,0,42,410,410) &&
        destination?.Matches("round",3,0,42,410,404)==true,"carrier login survives home return then World Visit");
  Check(route.Arrive(42,410,404,NativeTravelStage.Login,true,true)?.Matches("round",3,0,42,410,404)==true,
        "verified direct carrier login");
  Check(route.Arrive(42,410,404,NativeTravelStage.WorldQueue,true,false)==null &&
        route.Arrive(42,410,410,NativeTravelStage.Login,true,false)==null &&
        route.Arrive(42,410,410,NativeTravelStage.Login,false,true)==null &&
        route.Arrive(43,410,410,NativeTravelStage.Login,true,true)==null &&
        home?.Arrive(42,410,405,NativeTravelStage.WorldQueue,true,false)==null &&
        home?.Arrive(42,410,404,NativeTravelStage.WorldQueue,false,false)==null,
        "do not authorize an unverified transfer or a different character or World");
  Check(destination!=null && !destination.Matches("other",3,0,42,410,404) &&
        !destination.Matches("round",4,0,42,410,404) && !destination.Matches("round",3,1,42,410,404) &&
        !destination.Matches("round",3,0,43,410,404) && !destination.Matches("round",3,0,42,411,404) &&
        !destination.Matches("round",3,0,42,410,405),"carrier proof is bound to the round, stop, service slot, character and both Worlds");
  Console.WriteLine("PASS verified delivery carrier login across home return and World Visit");
  var proof=new DeliveryLoginProof("round",2,1,"recipient","123");
  Check(proof.Matches("round",2,1,false,"recipient","recipient","123"),"verified assigned receiver on the original service slot");
  Check(!proof.Matches("round",2,0,false,"recipient","recipient","123") &&
        !proof.Matches("round",2,1,true,"recipient","recipient","123") &&
        !proof.Matches("round",2,1,false,"other","recipient","123") &&
        !proof.Matches("round",2,1,false,"recipient","other","123") &&
        !proof.Matches("round",2,1,false,"recipient","recipient","124") &&
        !proof.Matches("round",3,1,false,"recipient","recipient","123") &&
        !proof.Matches("other",2,1,false,"recipient","recipient","123"),"switch proof cannot migrate between roles, slots, actors or handoffs");
  var index=new DeliveryBagIndex();
  var tanks=new TradeItemKey(10155,false);
  index.Observe("one","bag:0",now,[10155],[new(10155,20,false,"Tank"),new(10155,4,true,"Tank")]);
  index.Observe("one","bag:1",now,[10155],[new(10155,99,false,"Tank")]);
  index.Observe("one","bag:1",now.AddSeconds(-1),[10155],[new(10155,10,false,"Tank")]);
  index.Observe("one","bag:2",now,[],[]);
  index.Observe("two","bag:3",now,[],[]);
  index.Observe("one","bag:4000",now,[10155],[new(10155,700,false,"Tank")]);
  Check(index.Count("one",tanks)==null && index.Count("one",tanks,72,now)==72,"partial bags remain unknown unless an independent supply count exists");
  index.Observe("one","bag:3",now,[],[]);
  Check(index.Count("one",tanks)==119 && index.Count("one",new(10155,true))==4 &&
        index.Count("one",new(10373,false))==0 && index.Count("two",tanks)==null,"exact character, carried pages, quantities and quality");
  Check(index.Count("one",tanks,72,now.AddSeconds(1))==72 && index.Count("one",tanks,72,now.AddSeconds(-1))==119,"newest supply observation wins");
  Check(index.Count("one",new(2,false))==null,"crystals need their own inventory");
  index.Observe("one","bag:2001",now,[2],[new(2,91,false,"Shard")]);
  Check(index.Count("one",new(2,false))==91,"crystal quantities");
  index.Observe("one","bag:3",now.AddSeconds(1),[10155],null);
  Check(index.Count("one",tanks)==null,"ID-only storage cannot imply zero");
  Check(index.Count("one",tanks,400,now)==null,"an older reading cannot skip a newer incomplete bag scan");
  Check(index.Count("one",tanks,400,now.AddSeconds(2))==400,"newer independent supply observation can cover incomplete bag history");

  DeliveryItem[] target=[new(10155,false,300),new(10373,false,100)];
  DeliveryRoundStop[] selected=[
    new("full",target,true),new("missing-kits",target,false),new("unknown",target,true),
    new("exact",target,false),new("missing-tanks",target,false),new("additional",[..target,new(11000,true,1)],false)];
  int? OnHand(string id,TradeItemKey key)=>(id,key.Item,key.Hq) switch {
    ("unknown",10373,false)=>null,("missing-kits",10373,false)=>99,("missing-tanks",10155,false)=>299,
    ("full",10155,false)=>382,("full",10373,false)=>242,
    (_,10155,false)=>300,(_,10373,false)=>100,(_,11000,false)=>5,_=>null};
  var visits=DeliveryRoundStop.Visits(selected,true,OnHand);
  Check(visits.Select(s=>s.Recipient).SequenceEqual(["missing-kits","unknown","missing-tanks","additional"]),
    "remove stocked and exact matches before menu login, preserve stop order and unknown items");
  Check(visits[1].CheckEstate && visits[0].Items==target && target[1].Quantity==100 && selected.Length==6,
    "retain FC checks, full live targets and original saved selection");
  using(var payload=System.Text.Json.JsonSerializer.SerializeToDocument(visits,System.Text.Json.JsonSerializerOptions.Web)){
   var body=payload.RootElement;
   Check(body.GetArrayLength()==4 && body[0].GetProperty("recipient").GetString()=="missing-kits" &&
         body[1].GetProperty("checkEstate").GetBoolean() && body[0].GetProperty("items")[1].GetProperty("quantity").GetInt32()==100,
         "the shared round sends only visits and preserves the Journal stop format");
  }
  Check(DeliveryRoundStop.Visits([selected[0],selected[3]],true,OnHand).Length==0,"all stocked needs no session");
  Check(DeliveryRoundStop.Visits(selected,false,(_,_)=>throw new Exception("fixed quantity lookup"))==selected,
    "fixed-quantity deliveries visit everyone even when already stocked");
  Check(DeliveryRoundStop.Visits(selected,true,(_,_)=>0).Length==6,"reusing a saved plan re-evaluates depleted stock");
  Check(DeliveryLoginProof.PendingIdentity("old","123","new","456") &&
        DeliveryLoginProof.PendingIdentity("old","123","","") &&
        DeliveryLoginProof.PendingIdentity("new","123","new","456") &&
        !DeliveryLoginProof.PendingIdentity("new","456","new","456"),"retry stale presence across logout and account login");
  Check(DeliveryLoginProof.BetweenStops(1,"",false,false,0,0,0,0) &&
        !DeliveryLoginProof.BetweenStops(0,"",false,false,0,0,0,0) &&
        !DeliveryLoginProof.BetweenStops(1,"Manual pause",false,false,0,0,0,0) &&
        !DeliveryLoginProof.BetweenStops(1,"",true,false,0,0,0,0) &&
        !DeliveryLoginProof.BetweenStops(1,"",false,true,0,0,0,0) &&
        !DeliveryLoginProof.BetweenStops(1,"",false,false,1,0,0,0) &&
        !DeliveryLoginProof.BetweenStops(1,"",false,false,0,1,0,0) &&
        !DeliveryLoginProof.BetweenStops(1,"",false,false,0,0,1,0) &&
        !DeliveryLoginProof.BetweenStops(1,"",false,false,0,0,0,1),"automatic login recovery is limited to untouched next stops");
  Console.WriteLine("PASS delivery skip before login and between-stop recovery");
  var total=new DeliverySupplyTotal().Add(200,true,119).Add(200,true,220).Add(200,true,null).Add(12,false,20);
  Check(total.Needed==93 && total.Maximum==293 && total.Unknown==1 && total.Estimated,"unknown recipients widen the range without hiding known deficits or changing fixed amounts");
  var context=new GilTradeFrame(11,true,true,22,100,false,0,false,0,0,1,1,false,false,false);
  var bags=new TradeBagSlot[]{new(0,0,100,false,20,99,true)};
  var initial=new ItemTradeFrame(context,bags,[],[],true);
  var offer=initial with{Context=context with{TradeOpen=true,TradePartner=22,LocalState=3,RemoteState=4},Remote=[new(100,false,5)]};
  foreach(var bad in new[]{new TradeItemAmount(101,false,1),new(100,true,1),new(100,false,11)}){
   var run=new ItemTradeRun();Check(run.Start(false,[new(100,false,10)],initial,now,exactReceive:true),"receiver starts");
   run.Step(offer with{Remote=[bad]},now);Check(!run.Running&&run.Done==0,"unexpected item, quality or excess quantity stops before acceptance");
  }
  var r=new ItemTradeRun();r.Start(false,[new(100,false,10)],initial,now,exactReceive:true);
  for(var n=0;n<2;n++){
   var t=now.AddSeconds(n*5);var frame=offer with{Bags=[bags[0] with{Quantity=20+n*5}]};
   r.Step(frame,t);Check(r.Step(frame,t.AddSeconds(1))==ItemTradeAction.LockOffer,"stable partial manifest locks");
   Check(r.Step(frame with{Context=frame.Context with{LocalState=4,Confirmation=true}},t.AddSeconds(1.2))==ItemTradeAction.Confirm,"confirm restricted receive");
   r.Step(initial with{Bags=[bags[0] with{Quantity=25+n*5}],Context=context with{CompletionObserved=true}},t.AddSeconds(2));
   Check(r.Done==(n+1)*5,"receipt reduces only confirmed quantity");
   Check(n==0?r.Running&&r.Remaining.Single().Quantity==5:r.Stage==ItemTradeStage.Complete,"receiver waits for full manifest then completes");
  }
  var space=Enumerable.Range(0,7).Select(i=>new TradeBagSlot(0,i,0,false,0,99,false)).ToArray();
  var many=Enumerable.Range(100,6).Select(i=>new TradeItemAmount((uint)i,false,1)).Append(new(200,false,99)).ToArray();
  Check(ItemTradePlan.CanReceiveManifest(many,space,_=>99),"whole delivery may exceed five trade slots");
  Check(!ItemTradePlan.CanReceive(many,space,_=>99),"single trade remains limited to five slots");
  Check(ItemTradePlan.CanReceiveManifest([new(100,false,198)],space.Take(2).ToArray(),_=>99),"whole manifest spans stacks");
  Check(!ItemTradePlan.CanReceiveManifest([new(100,false,199)],space.Take(2).ToArray(),_=>99),"whole manifest cannot exceed available slots");
  Console.WriteLine("PASS delivery312 restricted receipts and whole-manifest capacity");
 }
}
