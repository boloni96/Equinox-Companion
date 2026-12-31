using EquinoxCompanion;
using System.Runtime.CompilerServices;

internal static class WorkshopRecovery1049Tests
{
    [ModuleInitializer]
    internal static void Run()
    {
        int checks=0;
        void Check(bool ok,string reason)
        {
            if(!ok)throw new InvalidOperationException("Workshop recovery · "+reason);
            checks++;
        }

        var now=DateTimeOffset.UnixEpoch.AddDays(1);
        RetrievalEntry[] lines=[new(5119,"Darksteel Ore",18),new(8,"Fire Crystal",18),
            new(14,"Fire Cluster",3),new(5530,"Coke",27),new(77,"Mythril Rivets",2)];
        var goals=lines.ToDictionary(x=>x.ItemId,x=>x.Quantity+10);
        Dictionary<uint,int> bags=lines.ToDictionary(x=>x.ItemId,x=>10+x.Quantity);
        bags[5119]-=4;bags[5530]-=27;bags[8]+=5;
        RetrievalEntry[] Missing()=>WorkshopReceiptRecovery.Missing(lines,goals,id=>bags[id]);
        var missing=Missing();
        Check(missing.Length==2 && missing[0].Quantity==4 && missing[1].Quantity==27,"five-item short receipt");
        var gate=new WorkshopReceiptRecovery();
        Check(gate.Check(now,false,missing,"Ready")==WorkshopReceiptStep.Wait,"inventory busy");
        Check(gate.Check(now.AddSeconds(1),true,missing,"Ready")==WorkshopReceiptStep.Wait,"settle");
        bags[5530]+=25;
        Check(gate.Check(now.AddSeconds(4),true,Missing(),"Ready")==WorkshopReceiptStep.Wait,"late receipt restarts timer");
        Check(gate.Check(now.AddSeconds(6),true,Missing(),"Ready")==WorkshopReceiptStep.TopUp &&
            Missing()[1].Quantity==2,"only the rest");
        bags[5119]+=4;bags[5530]+=2;
        Check(gate.Check(now.AddSeconds(7),true,Missing(),"Complete · received")==WorkshopReceiptStep.Complete,"verified");
        foreach(var status in new[]{"Stopped by you.","Stopped: Confirm was not confirmed.","Stopped by command.",
                    "Unexpected menu","Transfer cancelled."})
            Check(new WorkshopReceiptRecovery().Check(now,true,missing,status)==WorkshopReceiptStep.Review,status);
        Check(new WorkshopReceiptRecovery().Check(now,true,missing,"Stopped: transfer was not confirmed.",true)==
            WorkshopReceiptStep.Review,"never repeat unconfirmed chest transfer");
        foreach(bool chest in new[]{false,true}){
            gate=new();
            string status=chest?"1 transfers confirmed · 2 items remain":"Finished checking retainers · some requested items are still missing.";
            for(int i=0;i<3;i++){
                Check(gate.Check(now,true,missing,status,chest)==WorkshopReceiptStep.Wait,"resample");
                Check(gate.Check(now.AddSeconds(3),true,missing,status,chest)==
                    (i<2?WorkshopReceiptStep.TopUp:WorkshopReceiptStep.Review),"retry limit");
                now=now.AddSeconds(5);
            }
        }
        gate=new();
        gate.Check(now,false,missing,"Ready");
        Check(gate.Check(now.AddMinutes(1),false,missing,"Ready")==WorkshopReceiptStep.Review,"bounded inventory wait");

        var q=new WorkshopQueueSave{Character=8,World=410,Name="Main",House="FC",Items=[new(23,"Bridge",41)],Completed=36};
        q.BatchCheckpoint=WorkshopBatchCheckpoint.Capture(q,410,9,36,41,0,2,"TurnIn",[new(23,"Bridge",5)]);
        var guard=new WorkshopHomeGuard(q,410,9);
        Check(guard.Matches(q,8,410,9),"original owner and FC");
        Check(!guard.Matches(q,7,410,9) && !guard.Matches(q,8,410,0) &&
            !guard.Matches(q,8,410,10) && !guard.Matches(q,8,411,9),"wrong character, FC or world");
        q.DepositInFlight=1;
        Check(!guard.Matches(q,8,410,9),"pending deposit");
        q.DepositInFlight=0;
        q.BatchCheckpoint.VerifyFrames=true;
        Check(!guard.Matches(q,8,410,9),"frames need review");
        q.BatchCheckpoint.VerifyFrames=false;
        q.Items[0]=q.Items[0] with{Quantity=42};
        Check(!guard.Matches(q,8,410,9),"changed projects");
        q.Items[0]=q.Items[0] with{Quantity=41};
        q.BatchCheckpoint=null;
        Check(!guard.Matches(q,8,410,9),"forgotten batch");
        bool Owns(string n)=>n=="Emerald'";
        var labels=new Dictionary<string,string>();
        Check(VentureBellPolicy.MatchesVisit(8,8,425,425,1,true,false) &&
            RetainerMenuPolicy.OpeningCompletion(true,null,"Emerald' has completed a venture!",labels,Owns) &&
            RetainerMenuPolicy.OpeningCompletion(true,null,"To claim the fruits of your retainer's labor, select view venture report from the retainer menu.",labels,Owns),
            "workshop opening notice and follow-up");
        Check(!VentureBellPolicy.MatchesVisit(8,8,425,426,1,true,false) &&
            !VentureBellPolicy.MatchesVisit(8,8,425,425,0,true,false) &&
            !RetainerMenuPolicy.OpeningCompletion(true,null,"Other has completed a venture!",labels,Owns),
            "foreign or manual bell");
        WorkshopBulkStock[] observed=[new(5530,13,false,false),new(5530,8,false,true),
            new(5530,3,true,true),new(5530,9,true,false),new(5119,4,true,false)];
        var totals=new WorkshopBatchPolicy.StockTotals(observed);
        Check(totals.ByQuality[(5530,false)]==21 && totals.ByQuality[(5530,true)]==12 &&
            totals.All[5530]==33 && totals.All[5119]==4,"quality and location totals");
        var recipes=new Dictionary<uint,RetrievalRecipe[]>();
        for(int n=1;n<=6;n++){
            WorkshopSupply[] supplies=[new(5530,"Coke",3,n)];
            var probe=WorkshopBatchPolicy.PrepareIndexed(supplies,1,[],[],totals,recipes,true);
            Check(probe.Nq.Single().Quantity==3*n && probe.Hq.Length==0 && totals.All[5530]==33,
                "independent NQ probes");
        }
        observed[0]=observed[0] with{Quantity=1};
        Check(new WorkshopBatchPolicy.StockTotals(observed).All[5530]==21 && totals.All[5530]==33,
            "a new storage read rebuilds the index");
        Console.WriteLine($"Workshop recovery 1049 · {checks} checks passed");
    }
}
