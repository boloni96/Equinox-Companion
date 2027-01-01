using System.Runtime.CompilerServices;
using EquinoxCompanion;

internal static class TransferReconnect1070Tests
{
    private sealed class TestPort : IRetrievalPort
    {
        internal int Count=7,Sent,Receipts;
        public bool ContextMatches {get;set;}=true;
        public bool Prepare()=>true;
        public bool Select(ulong retainer)=>retainer==81;
        public bool OpenInventory(ulong retainer)=>true;
        public RetrievalSlot[] Read(ulong retainer)=>[new(200,100,10000,2)];
        public int Held(uint item)=>Count;
        public bool Withdraw(ulong retainer,RetrievalSlot slot,int quantity){Sent+=quantity;return true;}
        public bool Close(ulong retainer)=>true;
        public void Confirmed(ulong retainer,RetrievalSlot slot,int quantity)=>Receipts+=quantity;
        public void Release(){}
    }

    [ModuleInitializer] internal static void Run()
    {
        var tests=0;
        void Check(bool ok,string why)
        {
            if(!ok)throw new Exception("Transfer reconnect · "+why);
            tests++;
        }
        Check(TransferReconnectPolicy.ConfirmedGil(530,40,32,562,8),"exact wallet and retainer changes");
        Check(!TransferReconnectPolicy.ConfirmedGil(530,40,32,562,40),"wallet change alone");
        Check(!TransferReconnectPolicy.ConfirmedGil(530,40,32,530,8),"retainer change alone");
        Check(!TransferReconnectPolicy.ConfirmedGil(uint.MaxValue,1,1,0,0),"wrapped wallet");
        Check(!TransferReconnectPolicy.ConfirmedGil(53,0,0,53,0),"zero transfer");
        Check(TransferReconnectPolicy.ActiveDelivery(true,false,false,"active",false),"live reservation");
        Check(!TransferReconnectPolicy.ActiveDelivery(false,false,false,"active",false),"lost reservation");
        Check(!TransferReconnectPolicy.ActiveDelivery(true,false,true,"active",false),"paused locally");
        Check(!TransferReconnectPolicy.ActiveDelivery(true,false,false,"paused",false),"paused in Journal");
        Check(!TransferReconnectPolicy.ActiveDelivery(true,false,false,"complete",false),"completed");
        Check(TransferReconnectPolicy.ActiveDelivery(true,false,false,"complete",true),"home return");
        Check(!TransferReconnectPolicy.ReviewTrade(false,false,0,false),"clean pre-trade");
        Check(TransferReconnectPolicy.ReviewTrade(true,false,0,false),"open trade");
        Check(TransferReconnectPolicy.ReviewTrade(false,true,0,false),"started trade");
        Check(TransferReconnectPolicy.ReviewTrade(false,false,1,false),"partial receipt");
        Check(TransferReconnectPolicy.ReviewTrade(false,false,0,true),"collection pending");

        var now=DateTimeOffset.UnixEpoch;
        var later=now.AddMinutes(3);
        var f=new GilTradeFrame(11,true,true,2,30000,false,0,false,0,0,0,0,false,false,false);
        var gil=new GilTradeRun();
        Check(gil.Start(true,20000,f,now),"start gil");
        Check(!gil.ResumeUnsent(f with {Character=12},later),"different character");
        Check(!gil.ResumeUnsent(f with {PartnerEntity=5},later),"different partner");
        Check(!gil.ResumeUnsent(f with {Wallet=10000},later),"different wallet");
        Check(!gil.ResumeUnsent(f with {Confirmation=true},later),"confirmation");
        Check(!gil.ResumeUnsent(f with {LocalState=6},later),"acceptance");
        Check(!gil.ResumeUnsent(f with {CompletionObserved=true},later),"pending completion");
        Check(!gil.ResumeUnsent(f,now.AddMinutes(31)),"expired session");
        Check(gil.ResumeUnsent(f,later) && gil.Stage==GilTradeStage.Between && gil.Done==0,"unsent gil");

        var item=new ItemTradeRun();
        var bags=new ItemTradeFrame(f,[new(0,1,300,false,5,999,true)],[],[],true);
        Check(item.Start(true,[new(300,false,3)],bags,now),"start item");
        Check(!item.ResumeUnsent(bags with {Bags=[]},later),"changed items");
        Check(!item.ResumeUnsent(bags with {Context=f with {TradeOpen=true}},later),"another window");
        Check(!item.ResumeUnsent(bags with {Context=f with {RemoteState=6}},later),"other side accepted");
        Check(item.ResumeUnsent(bags,later) && item.Stage==ItemTradeStage.Between && item.Done==0,"unsent item");

        foreach(var confirmed in new[]{true,false})
        {
            var port=new TestPort();
            var run=new RetrievalRun(port);
            run.Start([81],[new(200,"test",5)],false,now);
            for(var i=0;i<5;i++)run.Tick(now.AddSeconds(i));
            Check(run.State==RetrievalRun.Phase.Confirm && port.Sent==5,"original request submitted");
            port.ContextMatches=false;
            Check(!run.ResumeRetrieval(later),"wait until original bell reopens");
            port.ContextMatches=true;
            if(confirmed)port.Count+=5;
            Check(run.ResumeRetrieval(later),"recheck withdrawal");
            for(var i=0;i<10;i++)run.Tick(later.AddSeconds(i));
            Check(port.Sent==5 && !run.Running,"never repeat the submitted action");
            Check(confirmed?port.Receipts==5 && run.Status.StartsWith("Complete"):port.Receipts==0 && run.Status.StartsWith("Stopped"),
                "grant only a verified receipt");
        }
        Console.WriteLine($"PASS transfer reconnect · {tests} checks");
    }
}
