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
        void Reject(Action attempt,string message)
        {
            try{attempt();}
            catch(InvalidOperationException){checks++;return;}
            throw new InvalidOperationException("Split storage accepted "+message);
        }
        var q=new WorkshopQueueSave{Character=51,Items=[new RetrievalEntry(412,"Stern",1){WorkshopGroup="Kits 1–10"}]};
        var saved=WorkshopBatchCheckpoint.Capture(q,10,22,0,1,0,4,"Review",q.Items);
        saved.SplitPreparation=saved.SplitReturning=saved.SplitRun=true;
        saved.MaterialFloors=floors;
        saved.Outputs=load.Outputs;
        saved.SplitReturnStock=Return.Snapshot(floors,received);
        Check(Return.ResumeDeposits(saved,received).Count==0,"before the first deposit every output remains owed");
        var normal=Return.Amounts(floors,received,false,excluded);
        var first=new Dictionary<uint,int>{{bar,2}};
        saved.SplitDeposited=Return.Receipts([],false,normal,first);
        Check(saved.SplitDeposited.SequenceEqual(Return.Receipts([],false,normal,first)),
            "polling the same receipt twice is idempotent");
        Reject(()=>Return.Receipts([],false,normal,moved),"a receipt above the pass limit");
        Reject(()=>Return.Receipts([],false,normal,new Dictionary<uint,int>{{999,1}}),"an unrelated deposit");
        ChestStack[] partial=[Bars(3),Bars(3,true)];
        var restored=System.Text.Json.JsonSerializer.Deserialize<WorkshopBatchCheckpoint>(
            System.Text.Json.JsonSerializer.Serialize(saved))!;
        Check(restored.Matches(q,51,10,22) && !restored.Matches(q,51,10,33),
            "an interrupted return stays bound to the original group and FC before the first collection");
        restored.Stage="Crafting";
        Check(!restored.Matches(q,51,10,22),"a split return cannot become a crafting checkpoint");
        restored.Stage="Review";
        Check(Return.ResumeDeposits(restored,partial)[bar]==2,"restore a partially confirmed NQ pass after reload");
        Reject(()=>Return.ResumeDeposits(restored,[Bars(2),Bars(3,true)]),"a bag loss with no matching receipt");
        Reject(()=>Return.ResumeDeposits(restored,[Bars(2),Bars(4,true)]),"an equal total with the wrong quality");
        Reject(()=>Return.ResumeDeposits(restored,received),"stale pre-deposit bags");
        var remaining=Return.Amounts(restored.MaterialFloors,partial,false,excluded);
        Check(remaining[bar]==2,"resume only the remaining NQ quantity");
        restored.SplitDeposited=Return.Receipts(restored.SplitDeposited,false,remaining,remaining);
        ChestStack[] afterNq=[Bars(1),Bars(3,true)];
        Check(Return.ResumeDeposits(restored,afterNq)[bar]==4 &&
            Return.Amounts(floors,afterNq,false,excluded).Count==0,"do not repeat a finished quality pass");
        var high=Return.Amounts(floors,afterNq,true,excluded);
        restored.SplitDeposited=Return.Receipts(restored.SplitDeposited,true,high,high);
        ChestStack[] final=[Bars(1),Bars(1,true)];
        Check(Return.OutputsStored(floors,load.Outputs,final,Return.ResumeDeposits(restored,final)) &&
            Return.Amounts(floors,final,true,excluded).Count==0,"resume after the final receipt without new deposits");
        restored.SplitDeposited=[new(bar,5,2)];
        Reject(()=>Return.ResumeDeposits(restored,[Bars(1,true)]),"a receipt that spent protected NQ stock");
        restored.SplitReturnStock=[];
        Reject(()=>Return.ResumeDeposits(restored,final),"a missing original stock snapshot");
        Console.WriteLine($"PASS · {checks} split storage checks");
    }
}
