using System.Runtime.CompilerServices;
using EquinoxCompanion;
using Gc=EquinoxCompanion.WorkshopSplitGcPolicy;

internal static class WorkshopSplitGcTests
{
    [ModuleInitializer] internal static void Run()
    {
        int count=0;
        void Check(bool ok,string reason)
        {
            if(!ok)throw new InvalidOperationException("Workshop GC visit · "+reason);
            count++;
        }
        var queue=new WorkshopQueueSave();
        Check(!Gc.Eligible(queue,true,"A","A",""),"off for existing queues");
        queue.SplitGcVisit=true;
        Check(!Gc.Eligible(queue,false,"A","A",""),"never on manual loads");
        Check(!Gc.Eligible(queue,true,"A","",""),"wait for safe storage");
        Check(Gc.Eligible(queue,true,"A","A",""),"first stored load");
        Check(!Gc.Eligible(queue,true,"A","A","A"),"no second visit after partial purchase");
        Check(!Gc.Eligible(queue,true,"B","A","A"),"previous storage does not authorize another group");
        Check(Gc.Eligible(queue,true,"B","B","A"),"next group after storage");
        const uint coke=5530,scheelite=7597;
        var line=new WorkshopSplitPurchases.Line(coke,"Coke",12,16,3){Incoming=2};
        Check(Gc.Required(line)==7,"subtract helper stock, HQ and optional buffer");
        Check(Gc.Required(line with{Hq=12})==0,"no HQ purchases");
        Check(Gc.Required(line with{Incoming=10})==0,"covered by helpers");
        Check(Gc.Required(line with{Item=99999})==0,"no market-only purchases");
        WorkshopPurchaseOrder[] orders=[new(1,coke,5),new(2,scheelite,20)];
        ChestStack[] bags=Enumerable.Range(0,6).Select(i=>new ChestStack(0,i,0,0,false,0)).ToArray();
        bool Need(int balance,int daily=2000,int spent=0,int room=5)=>
            Gc.NeedsSeals(balance,90000,10000,daily,spent,orders,_=>room,bags,_=>999);
        Check(!Need(11000),"enough seals for this group");
        Check(Need(10999),"honor protected reserve");
        Check(!Need(10800,999),"ignore daily remainder below unit price");
        Check(!Need(10000,1000,850),"remaining daily allowance cannot buy a unit");
        Check(!Need(10000,room:0),"no delivery without bag capacity");
        Check(!Need(10400,room:2),"no extra delivery beyond available slots");
        Check(!Need(10000,spent:2000),"cap reached");
        Check(!Gc.NeedsSeals(0,10150,10000,9999,0,orders,_=>5,bags,_=>999),"cannot fit a purchase above the reserve");
        WorkshopPurchaseOrder[] both=[new(1,coke,5),new(1,scheelite,2)];
        bool Shared(ChestStack[] slots)=>Gc.NeedsSeals(11000,90000,10000,9000,0,both,_=>5,slots,_=>999);
        Check(!Shared(bags),"one free slot cannot hold two different materials");
        Check(Shared([..bags,new(0,6,scheelite,2,false,999)]),"merge into an existing NQ stack");
        Check(!Shared([..bags,new(0,6,scheelite,2,true,999)]),"HQ stack offers no NQ room");
        Check(!Shared([..bags,new(0,6,scheelite,999,false,999)]),"full stack offers no room");
        Console.WriteLine($"1061 · Workshop GC visit · {count} checks");
    }
}
