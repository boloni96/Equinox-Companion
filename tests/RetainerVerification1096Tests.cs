using System.Runtime.CompilerServices;
using EquinoxCompanion;
using State=EquinoxCompanion.OrganizerTransferState;

internal static class RetainerVerification1096Tests
{
    private sealed class Port:IRetrievalPort,IWithdrawalObserver
    {
        internal int HeldCount,Other,Submitted,ConfirmedCount,Reads,Opens;
        internal ulong Owner=44;
        internal bool Loaded=true,Empty;
        internal RetrievalSlot Stock=new(102,9,10000,4,true);
        public bool ContextMatches {get;set;}=true;
        public bool CheckWithdrawal(ulong id,IReadOnlyDictionary<uint,int> targets)=>!Empty;
        public bool Prepare()=>true;
        public bool Select(ulong id)=>id==44;
        public bool OpenInventory(ulong id){Opens++;return true;}
        public RetrievalSlot[] Read(ulong id)=>Stock.Quantity>0?[Stock]:[];
        public int Held(uint item)=>HeldCount+Other;
        public bool Withdraw(ulong id,RetrievalSlot slot,int amount){Submitted++;return true;}
        public WithdrawalObservation? ObserveWithdrawal(ulong id,RetrievalSlot slot)
        {
            Reads++;
            return Loaded?new(Owner,Stock,HeldCount,Other):null;
        }
        public void Confirmed(ulong id,RetrievalSlot slot,int quantity)=>ConfirmedCount++;
        public bool Close(ulong id)=>true;
        public void Release(){}
    }

    [ModuleInitializer] internal static void Run()
    {
        int checks=0;
        void Check(bool ok,string why)
        {
            if(!ok)throw new InvalidOperationException("Retainer receipt · "+why);
            checks++;
        }
        var start=DateTimeOffset.UtcNow;
        var source=new ChestStack(0,3,102,9,true,999);
        var target=new ChestStack(10000,4,102,2,true,999);
        var move=new ChestMove(source,target,4);
        var debit=source with{Quantity=5};
        var credit=target with{Quantity=6};
        State Read(ChestStack from,ChestStack to,double seconds)=>
            OrganizerTransferRecovery.CheckLive(move,from,to,TimeSpan.FromSeconds(seconds));
        Check(Read(debit,credit,0)==State.Confirmed,"fast receipt");
        Check(Read(source,target,8)==State.Waiting,"stale at ordinary timeout");
        Check(Read(source,credit,9)==State.Waiting && Read(debit,target,11)==State.Waiting,"one-sided update");
        Check(Read(debit,credit,11.9)==State.Confirmed,"late matched update");
        Check(Read(source,target,12)==State.Unchanged && Read(debit,target,12)==State.Changed,"bounded wait");
        Check(Read(debit,credit with{Hq=false},0)==State.Changed,"different quality");
        Check(Read(debit,credit with{Slot=1},0)==State.Changed,"different destination");
        Check(Read(source with{Quantity=4},credit,0)==State.Changed,"unrelated debit");

        RetrievalRun Submitted(Port p)
        {
            var run=new RetrievalRun(p);
            run.Start([44],[new(102,"Test",4)],true,start);
            for(int i=0;i<5;i++)run.Tick(start);
            Check(run.State==RetrievalRun.Phase.Confirm && p.Submitted==1,"one submission");
            return run;
        }
        foreach(bool creditFirst in new[]{false,true})
        {
            var p=new Port();
            var run=Submitted(p);
            if(creditFirst)p.HeldCount=4;else p.Stock=p.Stock with{Quantity=5};
            run.Tick(start.AddSeconds(1));
            p.Loaded=false;
            run.Tick(start.AddSeconds(4));
            Check(run.State==RetrievalRun.Phase.Confirm && p.ConfirmedCount==0,"wait for both sides");
            p.Loaded=true;p.Stock=p.Stock with{Quantity=5};p.HeldCount=4;
            run.Tick(start.AddSeconds(10));
            Check(run.State==RetrievalRun.Phase.Read && p.Submitted==1 && p.ConfirmedCount==1,"late credit once");
        }
        foreach(var change in new Action<Port>[]{
            p=>p.Owner++,p=>p.ContextMatches=false,p=>p.Other=4,p=>p.HeldCount=5,
            p=>p.Stock=p.Stock with{Hq=false},p=>p.Stock=p.Stock with{Slot=2},
            p=>p.Stock=p.Stock with{Quantity=6}})
        {
            var p=new Port();
            var run=Submitted(p);
            change(p);
            run.Tick(start.AddSeconds(1));
            Check(!run.Running && p.ConfirmedCount==0 && p.Submitted==1,"unexpected change stops");
        }
        {
            var p=new Port();
            var run=Submitted(p);
            run.Tick(start.AddSeconds(21));
            Check(!run.Running && p.Submitted==1 && p.ConfirmedCount==0,"no repeat on timeout");
        }
        {
            var p=new Port{Stock=new(102,4,10000,4,true)};
            var run=Submitted(p);
            p.HeldCount=4;p.Empty=true;
            Check(run.ResumeRetrieval(start.AddSeconds(2)),"reopen on reconnect");
            for(int i=0;i<4;i++)run.Tick(start.AddSeconds(3));
            Check(p.Opens==2 && run.State==RetrievalRun.Phase.Confirm && p.ConfirmedCount==0,"verify emptied retainer");
            p.Stock=new(0,0,10000,4);
            run.Tick(start.AddSeconds(4));
            Check(p.ConfirmedCount==1 && p.Submitted==1,"reconnect confirms without resubmission");
        }
        var crystal=new WithdrawalObservation(44,new(2,800,12001,0),9990,0);
        Check(crystal.Matches(44,new(2,9,12001,0)) &&
            crystal.Received(new(44,new(2,791,12001,0),9999,0),9),"use uncapped source for crystals");
        Console.WriteLine($"PASS retainer verification · {checks} checks");
    }
}
