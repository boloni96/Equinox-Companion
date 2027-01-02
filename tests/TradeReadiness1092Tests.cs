using System.Numerics;
using System.Runtime.CompilerServices;
using EquinoxCompanion;

internal static class TradeReadiness1092Tests
{
    [ModuleInitializer]
    internal static void Run()
    {
        int checks=0;
        void Check(bool ok,string reason)
        {
            if(!ok)throw new InvalidOperationException("Delivery opening · "+reason);
            checks++;
        }
        var t=DateTimeOffset.UnixEpoch.AddDays(20000);
        var idle=new GilTradeFrame(11,true,true,22,800,false,0,false,0,0,1,1,false,false,false);
        var open=idle with{TradeOpen=true,TradePartner=22,LocalState=3,RemoteState=3};
        TradeBagSlot[] bags=[new(0,9,12531,false,67,999,true)];
        TradeItemAmount[] wanted=[new(12531,false,67)];
        var start=new ItemTradeFrame(idle,bags,[],[],true,new DeliveryTradePosition(Vector3.Zero,Vector3.UnitX,true));
        var ready=start with{Context=open};
        ItemTradeRun Begin(bool sending)
        {
            var run=new ItemTradeRun();
            if(!run.Start(sending,wanted,start,t,owner:new DeliveryTradeKey("round","3:0")) ||
                sending && (run.Step(start,t)!=ItemTradeAction.None ||
                    run.Step(start,t.AddMilliseconds(300))!=ItemTradeAction.Request ||
                    !run.VerifyDispatch(start.Position,t.AddMilliseconds(300))))
                throw new InvalidOperationException("Failed to prepare delivery.");
            return run;
        }
        foreach(var sending in new[]{false,true})
        {
            var run=Begin(sending);
            var ms=400;
            foreach(var loading in new[]{open with{TradeReady=false},open with{SyncPending=true},
                open with{LocalState=1},open with{LocalState=2},open with{RemoteState=1},
                open with{RemoteState=2},open with{InventoryBusy=true}})
                Check(run.Step(ready with{Context=loading},t.AddMilliseconds(ms+=100))==ItemTradeAction.None &&
                    run.Running && run.NextItem==null,"wait with no request or menu");
            Check(run.Step(ready,t.AddSeconds(2))==(sending?ItemTradeAction.AddItem:ItemTradeAction.None) &&
                run.Stage==ItemTradeStage.Filling,"resume in original window");
            Check(run.Step(ready,t.AddSeconds(2.2))==ItemTradeAction.None && run.Running,"no duplicate");
            foreach(var loading in new[]{open with{TradeReady=false},open with{LocalState=2}})
            {
                run=Begin(sending);
                run.Step(ready with{Context=loading},t.AddSeconds(1));
                Check(run.Step(start,t.AddSeconds(2))==ItemTradeAction.None && !run.Running,"closed while opening");
            }
            foreach(var invalid in new[]{open with{LocalState=4},open with{RemoteState=4},open with{Confirmation=true},
                open with{CompletionObserved=true},open with{TradePartner=33},open with{LocalGil=1},
                open with{RemoteGil=1},open with{Character=33},open with{Wallet=4},open with{RemoteState=0}})
            {
                run=Begin(sending);
                Check(run.Step(ready with{Context=invalid with{InventoryBusy=true}},t.AddSeconds(1))==ItemTradeAction.None &&
                    !run.Running,"invalid trade cannot resume");
            }
            run=Begin(sending);
            var waiting=ready with{Context=open with{LocalState=2}};
            run.Step(waiting,t.AddSeconds(59));
            Check(run.Running && run.Step(ready,t.AddSeconds(61))==ItemTradeAction.None &&
                !run.Running,"original deadline");
            run=Begin(sending);
            Check(run.Step(waiting with{Bags=[]},t.AddSeconds(1))==ItemTradeAction.None && !run.Running,"bags changed");
        }
        var receiver=Begin(false);
        var received=ready with{Remote=wanted,Context=open with{RemoteState=4,ItemsPresent=true}};
        Check(receiver.Step(received,t.AddSeconds(1))==ItemTradeAction.None &&
            receiver.Step(received,t.AddSeconds(2))==ItemTradeAction.LockOffer,"first readable frame has verified offer");
        receiver=Begin(false);
        Check(receiver.Step(received with{CanReceive=false},t.AddSeconds(1))==ItemTradeAction.None &&
            !receiver.Running,"no space");
        receiver=Begin(false);
        Check(receiver.Step(received with{Remote=[new(12531,false,68)]},t.AddSeconds(1))==ItemTradeAction.None &&
            !receiver.Running,"unchecked quantity");
        Console.WriteLine($"Trade readiness 1092: {checks} checks passed.");
    }
}
