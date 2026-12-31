using System.Runtime.CompilerServices;
using EquinoxCompanion;
using Return=EquinoxCompanion.WorkshopMaterialReturn;

internal static class WorkshopSplitReturnTests
{
    [ModuleInitializer] internal static void Run()
    {
        int checks=0;
        void Check(bool result,string message)
        {
            if(!result)throw new InvalidOperationException("Split storage · "+message);
            checks++;
        }
        const uint bar=102;
        static ChestStack Bars(int count,bool hq=false,bool eligible=true)=>
            new(0,0,102,count,hq,999){CanDeposit=eligible};
        // A pure split output has no external ingredient demand for itself.
        // Two existing bars in bags must survive the NQ and HQ passes.
        var output=new PreparationRow(bar,"Bar",0,0,0,6,0,true,[],PreparationCoverage.Craftable)
            {RequestedQuantity=6};
        var load=new WorkshopAmounts(new([output],[],[],[]),[new(bar,"Bar",8)],[],[],[],[]);
        var floors=Return.Reserve([],[Bars(1),Bars(1,true)],load,false);
        Check(floors is [{Item:bar,Nq:1,Hq:1}],"capture a floor even with zero external demand");
        ChestStack[] received=[Bars(5),Bars(3,true)];
        Check(Return.Reserve(floors,received,load,false).SequenceEqual(floors),
            "a second review cannot turn the new output into protected stock");
        var excluded=new HashSet<uint>();
        Check(Return.Amounts(floors,received,false,excluded)[bar]==4 &&
            Return.Amounts(floors,received,true,excluded)[bar]==2,"only new quantities enter storage");
        var moved=new Dictionary<uint,int>{{bar,6}};
        Check(Return.OutputsStored(floors,load.Outputs,[Bars(1),Bars(1,true)],moved),
            "confirmed NQ and HQ transfers leave the original bars");
        Check(!Return.OutputsStored(floors,load.Outputs,[Bars(1),Bars(1,true)],new Dictionary<uint,int>{{bar,5}}),
            "a bag decline alone does not prove a deposit");
        Check(!Return.OutputsStored(floors,load.Outputs,[Bars(2)],moved),
            "a leftover NQ bar cannot hide behind an empty HQ stack");
        ChestStack[] skipped=[Bars(7,eligible:false),Bars(1,true)];
        Check(Return.Amounts(floors,skipped,false,excluded).Count==0 &&
            !Return.OutputsStored(floors,load.Outputs,skipped,new Dictionary<uint,int>()),
            "a skipped ineligible stack cannot advance a split group");
        Check(!Return.OutputsStored([],load.Outputs,[],moved) && !Return.OutputsStored(floors,[],[],moved),
            "missing floor or output evidence blocks completion");
        Console.WriteLine($"PASS · {checks} split storage checks");
    }
}
