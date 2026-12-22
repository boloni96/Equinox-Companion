using EquinoxCompanion;
using System.Runtime.CompilerServices;
internal static class ItemDelivery312Tests
{
 [ModuleInitializer] internal static void Run(){
  void Check(bool ok,string why){if(!ok)throw new Exception("Delivery: "+why);}
  var now=DateTimeOffset.Parse("2026-10-30T00:00:00Z");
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
