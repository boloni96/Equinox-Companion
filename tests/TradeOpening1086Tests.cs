using System.Numerics;
using System.Runtime.CompilerServices;
using EquinoxCompanion;

internal static class TradeOpening1086Tests
{
    [ModuleInitializer]
    internal static void Run()
    {
        int checks=0;
        void Check(bool ok,string reason)
        {
            if(!ok)throw new InvalidOperationException("Trade opening · "+reason);
            checks++;
        }

        var t=DateTimeOffset.UnixEpoch.AddDays(20000);
        var idle=new GilTradeFrame(11,true,true,22,2_000_000,false,0,false,0,0,1,1,false,false,false,TradeReady:false);
        var open=idle with{TradeOpen=true,TradeReady=true,TradePartner=22,LocalState=3,RemoteState=3};
        var bags=Enumerable.Range(0,6).Select(i=>new TradeBagSlot(0,i,(uint)(100+i),false,1,99,true)).ToArray();
        var wanted=bags.Select(b=>new TradeItemAmount(b.Item,b.Hq,1)).ToArray();
        var start=new ItemTradeFrame(idle,bags,[],[],true,new DeliveryTradePosition(Vector3.Zero,Vector3.UnitX,true));
        var key=new DeliveryTradeKey("run","1:0");

        foreach(var busy in new[]{idle with{SyncPending=true},idle with{InventoryBusy=true},idle with{LocalState=2},
            idle with{RemoteState=5},idle with{LocalState=6},idle with{RemoteState=6},idle with{Confirmation=true},
            idle with{CompletionObserved=true}})
        {
            var items=new ItemTradeRun();
            var gil=new GilTradeRun();
            Check(items.Start(true,wanted,start,t) && gil.Start(true,1,idle,t),"manual start");
            Check(items.Step(start with{Context=busy},t)==ItemTradeAction.None &&
                  gil.Step(busy,t)==GilTradeAction.None,"busy frame cannot request");
            Check(items.Step(start,t.AddMilliseconds(100))==ItemTradeAction.Request &&
                  gil.Step(idle,t.AddMilliseconds(100))==GilTradeAction.Request,"first idle frame requests");
            Check(items.Step(start,t.AddMilliseconds(200))==ItemTradeAction.None &&
                  gil.Step(idle,t.AddMilliseconds(200))==GilTradeAction.None,"no repeated request");
        }

        foreach(bool delivery in new[]{false,true})
        {
            var items=new ItemTradeRun();
            Check(items.Start(true,wanted,start,t,owner:delivery?key:null),"six items start");
            if(delivery){
                Check(items.Step(start,t)==ItemTradeAction.None &&
                      items.Step(start,t.AddMilliseconds(299))==ItemTradeAction.None,"stationary sample required");
            }
            var request=delivery?t.AddMilliseconds(300):t;
            Check(items.Step(start,request)==ItemTradeAction.Request &&
                (!delivery || items.VerifyDispatch(start.Position,request)),"first request as soon as ready");
            var offer=start with{Context=open};
            for(int i=0;i<5;i++)
                Check(items.Step(offer with{Local=wanted.Take(i).ToArray()},request.AddMilliseconds(100+i*100))==
                    ItemTradeAction.AddItem,"stage one stack at a time");
            offer=offer with{Local=wanted.Take(5).ToArray()};
            Check(items.Step(offer,request.AddMilliseconds(1299))==ItemTradeAction.None &&
                  items.Step(offer,request.AddMilliseconds(1300))==ItemTradeAction.LockOffer,"offer timer unchanged");
            Check(items.Step(offer with{Context=open with{LocalState=4,RemoteState=4,Confirmation=true}},
                request.AddMilliseconds(1500))==ItemTradeAction.Confirm,"confirmed five-stack offer");
            var remaining=start with{Bags=bags.Skip(5).ToArray()};
            items.Step(remaining,request.AddSeconds(2));
            Check(items.Trades==0 && items.Stage==ItemTradeStage.Settling,"delta alone never unlocks next request");
            var settled=request.AddSeconds(3);
            items.Step(remaining with{Context=idle with{CompletionObserved=true}},settled);
            Check(items.Trades==1 && items.Done==5,"first receipt counted exactly once");
            Check(items.Step(remaining,settled.AddMilliseconds(150))==ItemTradeAction.None &&
                  items.Step(remaining,settled.AddMilliseconds(499))==ItemTradeAction.None,"previous window cooldown");
            Check(items.Step(remaining,settled.AddMilliseconds(500))==ItemTradeAction.Request &&
                  items.Offer.Single()==wanted[5],"only remaining stack requested without a second position wait");
        }

        var sender=new GilTradeRun();
        Check(sender.Start(true,1_000_001,idle,t) && sender.Step(idle,t)==GilTradeAction.Request,"gil starts immediately");
        Check(sender.Step(open,t.AddMilliseconds(100))==GilTradeAction.SetGil,"gil amount entered");
        var money=open with{LocalGil=1_000_000};
        Check(sender.Step(money,t.AddSeconds(1))==GilTradeAction.LockOffer,"lock first million");
        Check(sender.Step(money with{LocalState=4,RemoteState=4,Confirmation=true},t.AddSeconds(1.1))==
            GilTradeAction.Confirm,"gil confirmation");
        var paid=idle with{Wallet=1_000_000};
        sender.Step(paid with{CompletionObserved=true},t.AddSeconds(2));
        Check(sender.Trades==1 && sender.Step(paid,t.AddMilliseconds(2499))==GilTradeAction.None,"gil cooldown");
        Check(sender.Step(paid with{InventoryBusy=true},t.AddMilliseconds(2500))==GilTradeAction.None &&
              sender.Step(paid,t.AddMilliseconds(2600))==GilTradeAction.Request && sender.ThisTrade==1,
              "gil waits for inventory idle before requesting remainder");

        var resume=new ItemTradeRun();
        Check(resume.Start(true,wanted,start,t) && resume.ResumeUnsent(start,t) &&
              resume.Step(start,t.AddMilliseconds(1999))==ItemTradeAction.None &&
              resume.Step(start,t.AddSeconds(2))==ItemTradeAction.Request,"reconnect keeps the longer wait");
        var poll=new DeliveryReadyPoll();
        Check(poll.WhileWaiting(key,t,t.AddMilliseconds(100))==t.AddMilliseconds(100),"never postpone an earlier read");
        for(int i=0;i<3;i++){
            var now=t.AddSeconds(i);
            Check(poll.WhileWaiting(key,now,now.AddSeconds(2))==now.AddMilliseconds(i<2?400:2000),
                "only two earlier Journal reads per attempt");
        }
        Check(poll.WhileWaiting(key with{Attempt="1:1"},t,t.AddSeconds(2))==t.AddMilliseconds(400),
            "new attempt gets a fresh limit");
        Console.WriteLine($"PASS · {checks} trade opening checks");
    }
}
