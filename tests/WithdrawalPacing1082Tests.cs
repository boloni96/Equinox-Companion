using EquinoxCompanion;
using System.Runtime.CompilerServices;

internal static class WithdrawalPacing1082Tests
{
    [ModuleInitializer]
    internal static void Run()
    {
        int n=0;
        void Check(bool ok,string name)
        {
            if(!ok)throw new InvalidOperationException("Withdrawal timing · "+name);
            n++;
        }
        var start=DateTimeOffset.UnixEpoch;
        DateTimeOffset At(int ms)=>start.AddMilliseconds(ms);
        var slot=new ChestStack(20000,0,65,20,false,999);
        var neighbour=slot with { Slot=1,Item=87 };
        var bag=new ChestStack(1,4,0,0,false,0);
        var move=new ChestMove(slot,bag,20);
        var empty=slot with { Item=0,Quantity=0,Limit=0,CanDeposit=false };
        ChestStack[] after=[empty,neighbour];
        ChestSnapshotGate Prime(ChestMove m)
        {
            var g=new ChestSnapshotGate();
            ChestStack[] rows=[m.Source,neighbour with { Container=m.Source.Container }];
            if(g.Observe(1,2,3,m.Source.Container,rows,At(0)) || g.Observe(1,2,3,m.Source.Container,rows,At(749)) ||
               !g.Observe(1,2,3,m.Source.Container,rows,At(750)))
                throw new InvalidOperationException("Initial page settling changed.");
            g.AfterWithdrawal(m);
            return g;
        }
        var fast=Prime(move);
        Check(!fast.Observe(1,2,3,20000,after,At(1000)) &&
            !fast.Observe(1,2,3,20000,after,At(1199)) &&
            fast.Observe(1,2,3,20000,after,At(1200)),"fresh matching chest observations");
        var partial=Prime(move with {Quantity=7});
        ChestStack[] rest=[slot with {Quantity=13},neighbour];
        Check(!partial.Observe(1,2,3,20000,rest,At(1000)) && partial.Observe(1,2,3,20000,rest,At(1200)),
            "exact split-stack remainder");
        void Slow(ChestStack[] slots,string name,ulong player=1,ulong company=2,uint world=3,uint page=20000)
        {
            var g=Prime(move);
            Check(!g.Observe(player,company,world,page,slots,At(1000)) &&
                !g.Observe(player,company,world,page,slots,At(1749)) &&
                g.Observe(player,company,world,page,slots,At(1750)),name);
        }
        Slow(after,"character",player:4);
        Slow(after,"company",company:4);
        Slow(after,"world",world:4);
        Slow(after,"tab",page:20001);
        Slow([empty,neighbour with { Quantity=1 }],"neighbour changed");
        Slow([slot,neighbour],"stale first sample");
        Slow([empty with {Quantity=1},neighbour],"invalid empty slot");
        Slow([empty],"page size");
        var reset=Prime(move);
        reset.Reset();
        Check(!reset.Observe(1,2,3,20000,after,At(1100)) && !reset.Observe(1,2,3,20000,after,At(1300)),
            "pending operation invalidates receipt");
        var changed=Prime(move);
        changed.Observe(1,2,3,20000,after,At(1000));
        changed.Observe(1,2,3,20000,rest,At(1190));
        Check(!changed.Observe(1,2,3,20000,rest,At(1400)) && changed.Observe(1,2,3,20000,rest,At(1940)),
            "intervening inventory change restarts full wait");
        foreach(uint type in new uint[]{4000,4001,4100,4101})
        {
            var saddle=move with { Source=slot with { Container=type } };
            var gate=Prime(saddle);
            ChestStack[] cleared=[empty with {Container=type},neighbour with {Container=type}];
            Check(!gate.Observe(1,2,3,type,cleared,At(1300)) && gate.Observe(1,2,3,type,cleared,At(1500)),
                "saddlebag page "+type);
            Check(CollectionStoragePolicy.ConfirmedSaddleStep(saddle,saddle,1,20) &&
                !CollectionStoragePolicy.ConfirmedSaddleStep(saddle,saddle,1,19) &&
                !CollectionStoragePolicy.ConfirmedSaddleStep(saddle,saddle,2,20) &&
                !CollectionStoragePolicy.ConfirmedSaddleStep(null,saddle,1,20) &&
                !CollectionStoragePolicy.ConfirmedSaddleStep(move,saddle,1,20),"exact one-shot saddle receipt");
        }
        Check(!CollectionStoragePolicy.ConfirmedSaddleStep(move,move,1,20),"non-saddle never ends early");
        var receipt=new SaddlebagDepositReceipt(40,10,20);
        Check(receipt.ObserveRemoval(20,30,At(350),start)==SaddlebagDepositReceipt.Result.Waiting &&
            receipt.ObserveRemoval(20,30,At(600),start)==SaddlebagDepositReceipt.Result.Settled,"full removal across two samples");
        var slow=new SaddlebagDepositReceipt(40,10,20);
        Check(slow.ObserveRemoval(30,20,At(350),start)==SaddlebagDepositReceipt.Result.Waiting &&
            slow.ObserveRemoval(30,20,At(600),start)==SaddlebagDepositReceipt.Result.Waiting &&
            slow.ObserveRemoval(20,30,At(850),start)==SaddlebagDepositReceipt.Result.Waiting &&
            slow.ObserveRemoval(20,30,At(1100),start)==SaddlebagDepositReceipt.Result.Settled,"no early partial");
        var revert=new SaddlebagDepositReceipt(40,10,20);
        revert.ObserveRemoval(20,30,At(350),start);
        Check(revert.ObserveRemoval(40,10,At(600),start)==SaddlebagDepositReceipt.Result.Reverted,"reversion stops removal");
        Console.WriteLine($"Withdrawal timing · {n} checks passed");
    }
}
