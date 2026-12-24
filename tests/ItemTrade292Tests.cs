using EquinoxCompanion;
using System.Numerics;
using System.Runtime.CompilerServices;
internal static class ItemTrade292Tests
{
 [ModuleInitializer] internal static void Run(){
  void Check(string label,bool ok){if(!ok)throw new Exception("Items: "+label);Console.WriteLine("PASS items292 "+label);}
  var t=DateTimeOffset.Parse("2026-10-29T03:00:00Z");
  var context=new GilTradeFrame(11,true,true,22,100,false,0,false,0,0,1,1,false,false,false);
  var bags=Enumerable.Range(0,6).Select(i=>new TradeBagSlot(0,i,(uint)(100+i),false,20,99,true)).Append(new(0,6,100,true,15,99,true)).Append(new(0,7,200,false,1,1,false)).ToArray();
  var initial=new ItemTradeFrame(context,bags,[],[],true);
  var wants=Enumerable.Range(100,6).Select(i=>new TradeItemAmount((uint)i,false,5)).ToArray();
  var key=new DeliveryTradeKey("round","round:3:0");
  ItemTradeFrame At(float distance,float height=0,bool visible=true)=>initial with{
    Position=new DeliveryTradePosition(Vector3.Zero,new Vector3(distance,height,0),visible),
    Context=context with{PartnerNearby=distance<=5}};
  var beside=At(1.8f);
  // Receiver is visiting the carrier's world. The receiver's home FC
  // address may be unavailable, but both clients can see the same pair.
  var carrierPoint=new Vector3(42,18,-16);
  foreach(float gapYalms in new[]{0f,1.8f,2f,3.2f,5f}){
    var receiverPoint=carrierPoint+new Vector3(gapYalms,0,0);
    Check("both clients meet locally at the carrier estate at "+gapYalms,
      DeliveryTradePosition.Meeting(carrierPoint,receiverPoint,true,true)==DeliveryMeetingRoute.Nearby &&
      DeliveryTradePosition.Meeting(receiverPoint,carrierPoint,true,true)==DeliveryMeetingRoute.Nearby);
  }
  Check("delivery still waits for the assigned login on either client",
    DeliveryTradePosition.Meeting(carrierPoint,carrierPoint,false,true)==DeliveryMeetingRoute.VerifyPair &&
    DeliveryTradePosition.Meeting(carrierPoint,carrierPoint,true,false)==DeliveryMeetingRoute.VerifyPair);
  Check("retain planned estate routing without a nearby verified player",
    DeliveryTradePosition.Meeting(carrierPoint,null,true,true)==DeliveryMeetingRoute.Planned &&
    DeliveryTradePosition.Meeting(null,carrierPoint,true,true)==DeliveryMeetingRoute.Planned &&
    DeliveryTradePosition.Meeting(carrierPoint,carrierPoint+new Vector3(5.01f,0,0),true,true)==DeliveryMeetingRoute.Planned &&
    DeliveryTradePosition.Meeting(carrierPoint,carrierPoint+new Vector3(4,4,0),true,true)==DeliveryMeetingRoute.Planned &&
    DeliveryTradePosition.Meeting(carrierPoint,new Vector3(float.NaN),true,true)==DeliveryMeetingRoute.Planned);
  var automated=new ItemTradeRun();
  Check("delivery sender works with both panels closed",automated.Start(true,wants,initial,t,owner:key)&&
    automated.DeliveryOwned&&automated.CanContinue(true,false,key)&&automated.Step(initial,t)==ItemTradeAction.None);
  Check("walk past both previous cutoffs and follow a visible moving recipient",
    automated.Step(At(5),t)==ItemTradeAction.Approach && automated.Step(At(3.2f),t)==ItemTradeAction.Approach &&
    automated.Step(At(6),t)==ItemTradeAction.Approach && automated.Step(At(2.01f),t)==ItemTradeAction.Approach);
  Check("height and walls count",automated.Step(At(1,2),t)==ItemTradeAction.Approach &&
    automated.Step(At(1,visible:false),t)==ItemTradeAction.Approach);
  Check("both players must stop before requesting",automated.Step(At(1.5f),t)==ItemTradeAction.None &&
    automated.Step(beside,t.AddSeconds(1))==ItemTradeAction.None &&
    automated.Step(beside,t.AddMilliseconds(1599))==ItemTradeAction.None &&
    automated.Step(beside,t.AddMilliseconds(1600))==ItemTradeAction.Request);
  Check("last moment movement cancels dispatch",!automated.VerifyDispatch(At(3).Position,t.AddMilliseconds(1600)) &&
    automated.Step(At(3),t.AddSeconds(2))==ItemTradeAction.Approach);
  Check("request once after a fresh stop",automated.Step(beside,t.AddSeconds(3))==ItemTradeAction.None &&
    automated.Step(beside,t.AddSeconds(4))==ItemTradeAction.Request && automated.VerifyDispatch(beside.Position,t.AddSeconds(4)));
  automated.ObserveRangeError("Too far away.",t.AddSeconds(4.2));
  automated.ObserveRangeError("Too far away.",t.AddSeconds(4.3));
  Check("one rejection waits for pending native request and approaches closer",
    automated.Step(beside,t.AddSeconds(4.5))==ItemTradeAction.None &&
    automated.Step(beside with{Context=context with{LocalState=2}},t.AddSeconds(5))==ItemTradeAction.None &&
    automated.Step(beside,t.AddSeconds(5.2))==ItemTradeAction.Approach && automated.DeliveryReach==1.35f);
  Check("retry preserves manifest and waits again",automated.Step(At(1.2f),t.AddSeconds(6))==ItemTradeAction.None &&
    automated.Step(At(1.2f),t.AddSeconds(7))==ItemTradeAction.Request &&
    automated.Done==0 && automated.Trades==0 && ItemTradePlan.Same(wants,automated.Remaining));
  automated.ObserveRangeError("Too far away.",t.AddSeconds(7.1));
  Check("second rejection steps closer again",automated.Step(At(1.2f),t.AddSeconds(8))==ItemTradeAction.Approach &&
    automated.Step(At(.9f),t.AddSeconds(9))==ItemTradeAction.None && automated.Step(At(.9f),t.AddSeconds(10))==ItemTradeAction.Request);
  Check("delivery stops on disable, session change or retry even with panel open",
    !automated.CanContinue(false,true,key)&&!automated.CanContinue(true,true,key with{Run="other"})&&
    !automated.CanContinue(true,true,key with{Attempt="round:3:1"})&&!automated.CanContinue(true,false,default));
  automated.ObserveRangeError("Too far away.",t.AddSeconds(10.1));
  Check("persistent range errors stop after two retries",automated.Step(At(.9f),t.AddSeconds(11))==ItemTradeAction.None &&
    !automated.Running && automated.Done==0);
  Check("manual trade cannot inherit delivery permissions",!automated.DeliveryOwned&&
    automated.Start(true,wants,initial,t)&&!automated.CanContinue(true,false,key)&&automated.CanContinue(true,true,key));
  automated.Step(initial,t);
  automated.ObserveRangeError("Too far away.",t.AddSeconds(.2));
  Check("manual trader never walks or retries",automated.Step(At(4),t.AddSeconds(2))==ItemTradeAction.None &&
    automated.Stage==ItemTradeStage.Opening);
  automated.Stop("close");
  Check("background receiver requires manifest",!automated.Start(false,[],initial,t,owner:key));
  Check("receiver works with panels closed",automated.Start(false,wants,initial,t,owner:key)&&automated.CanContinue(true,false,key));
  Check("receiver holds position when carrier moves",automated.Step(At(6),t)==ItemTradeAction.None && automated.Running);
  var unexpected=initial with{Context=context with{TradeOpen=true,TradePartner=22,LocalState=3,RemoteState=4},Remote=[new(100,false,6)]};
  automated.Step(unexpected,t);automated.Step(unexpected,t.AddSeconds(1));
  Check("background receiver rejects unexpected quantity",!automated.Running);
  ItemTradeRun Requesting(){
    var sender=new ItemTradeRun();sender.Start(true,wants,beside,t,owner:key);
    sender.Step(beside,t);sender.Step(beside,t.AddSeconds(1));return sender;
  }
  var pending=Requesting();
  pending.ObserveRangeError("Invalid target.",t.AddSeconds(1.1));
  pending.ObserveRangeError("Too far away.",t.AddSeconds(7));
  Check("unrelated or stale error never resends",pending.Step(beside,t.AddSeconds(8))==ItemTradeAction.None &&
    pending.Stage==ItemTradeStage.Opening);
  pending=Requesting();
  pending.ObserveRangeError("Too far away.",t.AddSeconds(1.1));
  var loading=beside with{Context=context with{TradeOpen=true,TradePartner=22,TradeReady=false}};
  pending.Step(loading,t.AddSeconds(1.3));
  Check("even a partially opened trade blocks recovery",pending.Step(beside,t.AddSeconds(3))==ItemTradeAction.None && !pending.Running);
  foreach(var unsafeFrame in new[]{beside with{Context=context with{PartnerEntity=24}},
      beside with{Context=context with{Wallet=99}},beside with{Bags=bags.Skip(1).ToArray()}}){
    pending=Requesting();
    pending.ObserveRangeError("Too far away.",t.AddSeconds(1.1));
    Check("range recovery requires same partner, gil and bags",pending.Step(unsafeFrame,t.AddSeconds(3))==ItemTradeAction.None && !pending.Running);
  }
  var batch=ItemTradePlan.Next(wants,bags);Check("batch max five source stacks",batch.Length==5&&batch.All(x=>x.Quantity==5));
  Check("HQ is separate",ItemTradePlan.Next([new(100,true,5)],bags).Single().Source.Hq);
  var rejected=false;try{ItemTradePlan.Next([new(200,false,1)],bags);}catch(InvalidOperationException){rejected=true;}Check("untradable copies excluded",rejected);
  rejected=false;try{ItemTradePlan.Next([new(100,true,16)],bags);}catch(InvalidOperationException){rejected=true;}Check("insufficient quality never substitutes",rejected);
  Check("receiver can fill partial stack",ItemTradePlan.CanReceive([new(100,false,79)],bags,_=>99));
  Check("receiver cannot overflow with full bags",!ItemTradePlan.CanReceive([new(100,false,80)],bags,_=>99));
  Check("HQ needs its own space",!ItemTradePlan.CanReceive([new(101,true,1)],bags,_=>99));
  Check("crystals use dedicated capacity",ItemTradePlan.CanReceive([new(2,false,9)],[new(2001,0,2,false,9990,9999,true)],_=>9999));
  Check("crystals cannot overflow into bags",!ItemTradePlan.CanReceive([new(2,false,10)],[new(2001,0,2,false,9990,9999,true),new(0,0,0,false,0,0,false)],_=>9999));
  var r=new ItemTradeRun();Check("empty sender rejected",!r.Start(true,[],initial,t));Check("wrong partner rejected at start",!r.Start(true,wants,initial with{Context=context with{PartnerNearby=false}},t));
  foreach(var delivery in new[]{false,true}){
  r=new();
  Check("sender starts",r.Start(true,wants,initial,t,owner:delivery?key:null));
  var current=bags;
  for(var round=0;round<2;round++){
   var idle=beside with{Bags=current};
   if(delivery){
    Check("each batch rechecks range",r.Step(At(4) with{Bags=current},t)==ItemTradeAction.Approach);
    Check("each batch settles",r.Step(idle,t)==ItemTradeAction.None);
    t=t.AddSeconds(1);
   }
   Check("one request",r.Step(idle,t)==ItemTradeAction.Request);Check("no duplicate request",r.Step(idle,t.AddMilliseconds(10))==ItemTradeAction.None);
   if(delivery && round==1){
    r.ObserveRangeError("Too far away.",t.AddSeconds(.2));
    Check("second batch reapproaches without replaying the first",r.Step(idle,t.AddSeconds(1))==ItemTradeAction.Approach &&
      r.Done==25 && r.Remaining.Single().Item==105);
    idle=At(1) with{Bags=current};
    Check("retry only remaining items",r.Step(idle,t.AddSeconds(2))==ItemTradeAction.None &&
      r.Step(idle,t.AddSeconds(3))==ItemTradeAction.Request && r.Offer.Single().Item==105);
    t=t.AddSeconds(3);
   }
   var trade=idle with{Context=context with{TradeOpen=true,TradePartner=22,LocalState=3,RemoteState=3}};
   var expected=ItemTradePlan.Next(r.Remaining,current);var offered=new List<TradeItemAmount>();
   for(var i=0;i<expected.Length;i++){
    Check("offer next stack once",r.Step(trade with{Local=offered.ToArray()},t.AddMilliseconds(200+i*300))==ItemTradeAction.AddItem&&r.NextItem==expected[i]);
    Check("await native offer",r.Step(trade with{Local=offered.ToArray()},t.AddMilliseconds(250+i*300))==ItemTradeAction.None);
    offered.Add(new(expected[i].Source.Item,expected[i].Source.Hq,expected[i].Quantity));
   }
   trade=trade with{Local=offered.ToArray()};Check("lock exact batch",r.Step(trade,t.AddSeconds(4))==ItemTradeAction.LockOffer);
   trade=trade with{Context=trade.Context with{LocalState=4,RemoteState=4,Confirmation=true}};
   Check("confirm exact batch",r.Step(trade,t.AddSeconds(4.2))==ItemTradeAction.Confirm);
   current=current.Select(s=>s with{Quantity=s.Quantity-offered.Where(x=>x.Key==s.Key).Sum(x=>x.Quantity)}).ToArray();
   var closed=idle with{Bags=current,Context=context with{CompletionObserved=false}};
   r.Step(closed,t.AddSeconds(4.5));Check("inventory delta alone cannot complete",r.Trades==round);
   r.Step(closed with{Context=context with{CompletionObserved=true}},t.AddSeconds(4.7));Check("receipt and exact inventory delta complete",r.Trades==round+1);
   if(round==0){var resume=new ItemTradeRun();Check("restart from remaining quantities",resume.Start(true,r.Remaining,initial with{Bags=current},t.AddSeconds(5)));Check("restart excludes confirmed batch",resume.Remaining.Length==1&&resume.Remaining[0].Item==105&&resume.Remaining[0].Quantity==5);}
   t=t.AddSeconds(7);
  }
  Check("all quantities sent across batches",r.Stage==ItemTradeStage.Complete&&r.Done==30&&r.Trades==2);
  }
  var selected=new Dictionary<TradeItemKey,int>{{new(100,false),10},{new(100,true),8},{new(999,false),1},{new(200,false),1}};
  ItemTradePlan.RefreshSelection(selected,[new(0,0,100,false,3,99,true),new(0,1,100,true,20,99,true),new(0,2,200,false,1,99,false),new(0,3,300,false,4,99,true)]);
  Check("refresh removes missing and untradable selections without adding items",selected.Count==2&&!selected.ContainsKey(new(300,false)));
  Check("refresh clamps quantity and preserves quality and smaller requests",selected[new(100,false)]==3&&selected[new(100,true)]==8);
  ItemTradeRun Started(){var run=new ItemTradeRun();run.Start(true,[new(100,false,5)],initial,t);run.Step(initial,t);return run;}
  var open=initial with{Context=context with{TradeOpen=true,TradePartner=22,LocalState=3,RemoteState=3}};
  r=Started();r.Step(open with{Context=open.Context with{TradePartner=23}},t);Check("partner swap stops",!r.Running);
  r=Started();r.Step(open with{Remote=[new(100,false,1)]},t);Check("wrong-side item stops",!r.Running);
  r=Started();r.Step(open with{Context=open.Context with{LocalGil=1}},t);Check("mixed gil stops",!r.Running);
  r=Started();r.Step(open,t);r.Step(open with{Local=[new(100,false,6)]},t.AddSeconds(1));Check("wrong quantity stops",!r.Running);
  r=Started();r.Step(open,t);r.Step(initial,t.AddSeconds(1));Check("cancel does not count",!r.Running&&r.Done==0);
  r=new();Check("receiver starts",r.Start(false,[],initial,t));var receive=open with{Remote=[new(100,false,5)],Context=open.Context with{RemoteState=4}};
  r.Step(receive,t);Check("receiver locks stable offer",r.Step(receive,t.AddSeconds(1))==ItemTradeAction.LockOffer);
  r.Step(receive with{Remote=[new(100,false,6)]},t.AddSeconds(1.1));Check("changed locked receive offer stops",!r.Running);
  r=new();r.Start(false,[],initial,t);r.Step(receive with{CanReceive=false},t);Check("insufficient receiving space stops",!r.Running);
  r=new();r.Start(false,[],initial,t);r.Step(receive,t);r.Step(receive,t.AddSeconds(1));
  Check("receiver confirms",r.Step(receive with{Context=receive.Context with{LocalState=4,Confirmation=true}},t.AddSeconds(1.2))==ItemTradeAction.Confirm);
  r.Step(initial with{Bags=bags.Select(s=>s.Item==100&&!s.Hq?s with{Quantity=25}:s).ToArray(),Context=context with{CompletionObserved=true}},t.AddSeconds(2));
  Check("receiver records exact inventory gain",r.Done==5&&r.Trades==1);
 }
}

