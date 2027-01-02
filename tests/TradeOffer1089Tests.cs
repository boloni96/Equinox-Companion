using System.Numerics;
using System.Runtime.CompilerServices;
using EquinoxCompanion;
using Decision=EquinoxCompanion.ItemOfferQuantityDecision;

internal static class TradeOffer1089Tests
{
    [ModuleInitializer] internal static void Run()
    {
        int checks=0;
        void Check(bool ok,string why)
        {
            if(!ok)throw new InvalidOperationException("Trade offer · "+why);
            checks++;
        }
        var t=DateTimeOffset.UnixEpoch.AddDays(20000);
        var idle=new GilTradeFrame(11,true,true,22,800,false,0,false,0,0,1,1,false,false,false);
        var open=idle with{TradeOpen=true,TradePartner=22,LocalState=3,RemoteState=3};
        TradeBagSlot[] bags=[new(0,9,12531,false,67,999,true),new(0,13,5113,false,20,999,true)];
        TradeItemAmount[] wanted=[new(12531,false,67),new(5113,false,20)];
        var start=new ItemTradeFrame(idle,bags,[],[],true,new DeliveryTradePosition(Vector3.Zero,Vector3.UnitX,true));
        var frame=start with{Context=open};
        var run=new ItemTradeRun();
        Check(run.Start(true,wanted,start,t,owner:new DeliveryTradeKey("round","3:0")) &&
            run.Step(start,t)==ItemTradeAction.None &&
            run.Step(start,t.AddMilliseconds(300))==ItemTradeAction.Request &&
            run.Step(frame,t.AddMilliseconds(500))==ItemTradeAction.AddItem,"first slot requested");
        var slot=run.NextItem!;
        Check(slot.Source==bags[0] && slot.Quantity==67 && run.MatchesPending(frame,slot,false),"exact unselected stack");
        Check(!run.MatchesPending(frame,slot,true),"empty offer cannot be a receipt");
        foreach(var changed in new[]{
            open with{Character=12},open with{Ready=false},open with{PartnerNearby=false},open with{PartnerEntity=19},
            open with{TradePartner=19},open with{TradeOpen=false},open with{TradeReady=false},open with{InventoryBusy=true},
            open with{SyncPending=true},open with{Wallet=801},open with{LocalGil=1},open with{RemoteGil=1},
            open with{LocalState=4},open with{RemoteState=4},open with{Confirmation=true},open with{OtherDialog=true},
            open with{CompletionObserved=true}})
            Check(!run.MatchesPending(frame with{Context=changed},slot,false),"changed context");
        Check(!run.MatchesPending(frame with{Bags=[bags[0] with{Slot=10},bags[1]]},slot,false),"source moved");
        Check(!run.MatchesPending(frame with{Bags=[bags[0],bags[1] with{Quantity=19}]},slot,false),"other stack changed");
        Check(!run.MatchesPending(frame with{Local=[wanted[0] with{Quantity=1}]},slot,false),"provisional amount");
        Check(!run.MatchesPending(frame with{Remote=[wanted[0]]},slot,false),"unexpected remote offer");
        Check(!run.MatchesPending(frame,slot with{Quantity=66},false),"changed request");

        var menu=new ItemOfferProgress();
        bool Reopen(int ms,bool missing=true,bool intact=true)=>menu.TryReopen(t,t.AddMilliseconds(ms),missing,intact);
        Check(!Reopen(400) && !Reopen(600),"no retry without verified setup");
        menu.Captured();
        Check(!Reopen(173) && !Reopen(280) && Reopen(360),"menu missing before selection for two samples");
        menu.Captured();
        Check(!Reopen(700) && !Reopen(900),"one retry maximum");
        Check(run.Done==0 && run.Trades==0 && run.NextItem==slot && ItemTradePlan.Same(run.Remaining,wanted),
            "reopening does not advance the manifest");
        menu=new();menu.Captured();menu.Dispatched();
        Check(!Reopen(400) && !Reopen(600),"never replay selected menu");
        menu=new();menu.Captured();
        Check(!Reopen(400) && !Reopen(600,false) && !Reopen(800) && !Reopen(1000,true,false) && !Reopen(1200),
            "menu reappears or prefix changes");
        menu.Interrupt();
        Check(!Reopen(1400) && !Reopen(7200) && !Reopen(8100),"sync resets samples and deadline is bounded");

        var exact=frame with{Local=[wanted[0]]};
        Check(run.MatchesPending(exact,slot,true) && !run.MatchesPending(exact,slot,false),"67 offered once");
        Check(!menu.StableReceipt(t,true),"selection required");
        menu.Dispatched();
        Check(!menu.StableReceipt(t,true) && !menu.StableReceipt(t.AddMilliseconds(99),true),"one sample is insufficient");
        menu.Interrupt();
        Check(!menu.StableReceipt(t.AddMilliseconds(200),true) && !menu.StableReceipt(t.AddMilliseconds(300),false)
            && !menu.StableReceipt(t.AddMilliseconds(400),true) && menu.StableReceipt(t.AddMilliseconds(500),true),
            "two consecutive exact observations after sync or changed quantity");
        static Decision See(int offered=67,int asked=67,int available=67,bool popup=false,bool sent=true,bool stable=true)
            =>ItemOfferQuantityPolicy.Decide(0,offered,asked,available,true,popup,sent,300,stable);
        Check(See()==Decision.Complete && See(stable:false)==Decision.Wait,"verified exact receipt advances early");
        Check(See(1,1,1,sent:false)==Decision.Complete && See(1,1,67,sent:false)==Decision.Wait,"single versus provisional one");
        Check(See(popup:true)==Decision.Wait && See(popup:true,sent:false)==Decision.EnterQuantity,
            "visible editor is never complete");
        Check(See(1)==Decision.Wait && See(66)==Decision.Wait && See(68)==Decision.Reject && See(sent:false)==Decision.Wait,
            "missing callback, oversized or wrong quantity cannot advance early");
        Check(See(5,5)==Decision.Complete,"verified partial");
        Check(run.Step(exact,t.AddMilliseconds(1100))==ItemTradeAction.AddItem && run.NextItem!.Source==bags[1],
            "next slot once");
        var second=run.NextItem!;
        Check(run.MatchesPending(exact,second,false) && !run.MatchesPending(frame,second,false) &&
            !run.MatchesPending(frame with{Local=[wanted[0] with{Hq=true}]},second,false),
            "preserve every earlier quantity and quality");
        var full=frame with{Local=wanted};
        Check(run.MatchesPending(full,second,true) && run.Step(full,t.AddMilliseconds(1899))==ItemTradeAction.None &&
            run.Step(full,t.AddMilliseconds(1900))==ItemTradeAction.LockOffer && !run.MatchesPending(full,second,true),
            "final lock has its original delay and no retry after lock");
        var order=new DeliveryReceiptWait();
        var key=new DeliveryTradeKey("round","3:0");
        Check(!order.Wait(key,false,0,t) && !order.Wait(key,true,1,t),"receiver or second receipt goes immediately");
        Check(order.Wait(key,true,0,t) && order.Wait(key,true,0,t.AddMilliseconds(1599)) &&
            !order.Wait(key,true,0,t.AddMilliseconds(1600)),"bounded wait for opposing receipt");
        Check(order.Wait(key with{Attempt="3:1"},true,0,t.AddSeconds(3)),"new attempt has its own window");
        Console.WriteLine($"PASS · {checks} trade offer checks · dismissed menu, unchanged prefix, exact quantities");
    }
}
