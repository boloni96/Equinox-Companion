using System.Runtime.CompilerServices;
using EquinoxCompanion;
using Policy=EquinoxCompanion.RetainerCrystalTransferPolicy;

internal static class RetainerCrystalReceipt1101Tests
{
    private sealed class Port:IRetrievalPort,IWithdrawalObserver
    {
        internal readonly Dictionary<ulong,int> Stock=new(){{44,1},{45,6000}};
        internal int HeldCount,Commands,Responses,Receipts,Other;
        internal bool Loaded=true;
        internal ulong Id=44;
        internal Policy.Prompt? Prompt;
        internal uint? Maximum;
        public bool ContextMatches{get;set;}=true;
        public bool Prepare()=>true;
        public bool Select(ulong id){Id=id;return true;}
        public bool OpenInventory(ulong id)=>id==Id;
        public RetrievalSlot[] Read(ulong id)=>Stock[id]==0?[]:[new(2,Math.Min(Stock[id],9999-HeldCount),12001,0)];
        public int Held(uint item)=>HeldCount;
        public WithdrawalObservation? ObserveWithdrawal(ulong id,RetrievalSlot slot)=>
            Loaded?new(Id,new(Stock[Id]==0?0u:2u,Stock[Id],12001,0),HeldCount,Other):null;
        public bool Withdraw(ulong id,RetrievalSlot slot,int amount){
            var move=new ChestMove(new(12001,0,2,Stock[id],false,9999),new(2001,0,2,HeldCount,false,9999),amount);
            Policy.Command(move);
            Prompt=new(id,move);
            Commands++;
            return true;
        }
        public void CheckCrystalWithdrawal(WithdrawalObservation start,int amount,bool unchanged){
            if(Prompt!=null && Prompt.Answer(start.Retainer,Prompt.Move,unchanged,Maximum))Responses++;
        }
        public void Confirmed(ulong retainer,RetrievalSlot slot,int quantity)=>Receipts++;
        public bool Close(ulong id)=>true;
        public void Release(){}
    }

    [ModuleInitializer] internal static void Run()
    {
        int count=0;
        void Check(bool ok,string why){
            if(!ok)throw new InvalidOperationException("Retainer crystals · "+why);
            count++;
        }
        var time=DateTimeOffset.UnixEpoch;
        RetrievalRun Sent(Port p,int target=5508){
            var run=new RetrievalRun(p);
            run.Start([44,45],[new(2,"Fire Shard",target)],true,time);
            for(int i=0;i<5;i++)run.Tick(time);
            Check(p.Commands==1 && run.State==RetrievalRun.Phase.Confirm,"first native command starts verification");
            return run;
        }
        // Last shard moves without a numeric dialog on holder one. The next
        // holder supplies the shortfall against the original absolute goal.
        foreach(bool debitFirst in new[]{true,false}){
            var p=new Port();
            var run=Sent(p);
            if(debitFirst)p.Stock[44]=0;else p.HeldCount=1;
            p.Maximum=1;
            run.Tick(time.AddMilliseconds(200));
            Check(p.Receipts==0 && p.Responses==0 && run.State==RetrievalRun.Phase.Confirm,"partial receipt never sends a quantity");
            p.Loaded=false;
            run.Tick(time.AddSeconds(1));
            p.Loaded=true;p.Stock[44]=0;p.HeldCount=1;
            run.Tick(time.AddSeconds(2));
            Check(p.Receipts==1 && p.Commands==1 && p.Responses==0,"late second half confirmed once");
            p.Maximum=null;
            for(int i=0;i<6;i++)run.Tick(time.AddSeconds(3));
            Check(p.Id==45 && p.Prompt?.Move.Quantity==5507 && p.Commands==2,"next holder supplies only the outstanding 5,507");
            run.Tick(time.AddSeconds(4));
            Check(p.Responses==0,"waiting for the dialog");
            p.Maximum=6000;
            for(int i=0;i<3;i++)run.Tick(time.AddSeconds(5));
            Check(p.Responses==1 && p.Commands==2,"one quantity response even when the dialog lingers");
            p.Stock[45]=493;p.HeldCount=5508;
            for(int i=0;i<3;i++)run.Tick(time.AddSeconds(6));
            Check(!run.Running && run.Status.StartsWith("Complete") && p.Receipts==2 && p.Commands==2,"verified through completion");
        }
        {
            var p=new Port();
            var run=Sent(p,1);
            p.HeldCount=1;p.Stock[44]=0;
            run.Tick(time);
            Check(run.State==RetrievalRun.Phase.Read && p.Receipts==1 && p.Responses==0,"both deltas in first frame");
        }
        {
            var p=new Port{Maximum=1};
            var run=Sent(p,1);
            run.Tick(time);run.Tick(time);
            p.HeldCount=1;p.Stock[44]=0;
            run.Tick(time);
            Check(p.Responses==1 && p.Receipts==1,"a one-shard prompt still works");
        }
        {
            var p=new Port{Maximum=2};p.Stock[44]=2;
            var run=Sent(p,1);
            run.Tick(time);run.Tick(time);
            Check(p.Commands==1 && p.Responses==1 && p.Receipts==0 && p.Prompt?.Move.Quantity==1,
                "one out of two answers the prompt once, with one");
            p.Stock[44]=1;p.HeldCount=1;
            run.Tick(time);
            Check(p.Receipts==1 && p.Responses==1 && p.Commands==1,"one remains on the retainer");
        }
        {
            var p=new Port{HeldCount=9998,Maximum=1};p.Stock[44]=30;
            var run=Sent(p,9999);
            run.Tick(time);
            p.HeldCount=9999;p.Stock[44]=29;
            run.Tick(time);
            Check(p.Receipts==1 && p.Responses==1,"one slot left at crystal cap, raw source checked");
        }
        foreach(var change in new Action<Port>[]{
            p=>p.Id=45,p=>p.HeldCount=3,p=>p.Other=1,p=>p.ContextMatches=false,p=>p.Maximum=0}){
            var p=new Port{Maximum=1};
            var run=Sent(p);change(p);run.Tick(time);
            Check(!run.Running && p.Commands==1 && p.Responses==0 && p.Receipts==0,"reject context and unrelated deltas");
        }
        {
            var p=new Port();
            var run=Sent(p);p.Stock[44]=0;
            run.Tick(time.AddSeconds(1));run.Tick(time.AddSeconds(21));
            Check(!run.Running && p.Receipts==0 && p.Commands==1 && p.Responses==0,"one-sided timeout never resends");
        }
        {
            var p=new Port();
            var run=Sent(p);
            Check(run.ResumeRetrieval(time),"reopen same holder");
            p.Maximum=1;
            for(int i=0;i<4;i++)run.Tick(time);
            p.HeldCount=1;p.Stock[44]=0;
            run.Tick(time);
            Check(p.Commands==1 && p.Responses==0 && p.Receipts==1,"verify only after reconnect");
        }
        var entrust=new ChestMove(new(2001,0,2,1,false,9999),new(12001,0,2,120,false,9999),1);
        var direct=new Policy.Prompt(44,entrust);
        Check(!direct.Answer(44,entrust,false,1) && !direct.Answer(44,entrust,true,1),"entrust direct receipt disarms any late prompt");
        var normal=new Policy.Prompt(44,entrust);
        Check(!normal.Answer(44,entrust,true,null) && normal.Answer(44,entrust,true,1) &&
            !normal.Answer(44,entrust,true,1),"entrust numeric response exactly once");
        foreach(var wrong in new[]{true,false}){
            var guard=new Policy.Prompt(44,entrust);
            bool threw=false;
            try{guard.Answer(wrong?45ul:44ul,wrong?entrust:entrust with{Quantity=2},true,2);}
            catch(InvalidOperationException){threw=true;}
            Check(threw,"reject mismatched retainer or move");
        }
        Console.WriteLine($"PASS retainer crystal receipts · {count} checks");
    }
}
