using System.Runtime.CompilerServices;
using EquinoxCompanion;
using Recovery=EquinoxCompanion.WorkshopGatherRecovery;
using Decision=EquinoxCompanion.WorkshopGatherRecovery.Decision;

internal static class WorkshopRecovery1096Tests
{
    [ModuleInitializer] internal static void Run()
    {
        int checks=0;
        void Check(bool ok,string reason)
        {
            if(!ok)throw new InvalidOperationException("Workshop automatic recovery · "+reason);
            checks++;
        }
        void Reject(Action read,string reason)
        {
            try{read();}
            catch(InvalidOperationException){checks++;return;}
            throw new InvalidOperationException("Unverified workshop recovery · "+reason);
        }

        // Absolute goals include existing stock, the original buffer and
        // another enabled primary order. A retry never adds any of them again.
        GatherEstimateReader.Target[] goals=[new(new object(),501,120,true),new(new object(),502,25,false),
            new(new object(),503,35,true)];
        var other=new Dictionary<uint,uint>{{501,15},{503,35}};
        var held=new Dictionary<uint,long>{{501,80},{502,25},{503,0}};
        Recovery.Shortage[] Read()=>Recovery.Missing(goals,other,r=>held[r.Id]);
        var initial=Read();
        Check(initial.SequenceEqual([new Recovery.Shortage(501,40,true),new Recovery.Shortage(503,35,false)]),"partial counts and external order");
        Check(Recovery.Eligible(true,true,false,"Idle",initial),"owned automatic list");
        Check(!Recovery.Eligible(false,true,false,"Idle",initial),"manual gathering");
        Check(!Recovery.Eligible(true,false,false,"Idle",initial),"unowned list");
        Check(!Recovery.Eligible(true,true,true,"Idle",initial),"user stopped storage");
        foreach(var status in new[]{"Paused","Stopped by the user","Manually stopped","Cancelled","Canceled by you"})
            Check(!Recovery.Eligible(true,true,false,status,initial),"honor "+status);
        held[501]=120;
        Check(!Recovery.Eligible(true,true,false,"",Read()),"no restart for a non-workshop order alone");
        held[503]=38;
        Check(Read().Length==0,"late last node covers everything");
        Check(goals[0].Goal==120 && other[501]==15,"no new buffer or change to shared goals");
        Reject(()=>Recovery.Missing([],other,_=>0),"no goals");
        Reject(()=>Recovery.Missing(goals,other,_=>-1),"unavailable counts");
        Reject(()=>Recovery.Missing(goals,new Dictionary<uint,uint>{{501,121}},_=>0),"changed other order");
        held[501]=80;
        var recover=new Recovery();
        Decision Try(int sec)=>recover.Check(Read(),TimeSpan.FromSeconds(sec));
        Check(Try(2)==Decision.Wait && Try(4)==Decision.Wait,"settle and recheck");
        held[501]=85;
        Check(Try(5)==Decision.Wait,"changing receipt");
        Check(Try(6)==Decision.Restart && recover.Attempts==1,"restart after two matching reads");
        Check(Try(5)==Decision.Wait && Try(14)==Decision.Wait && Try(15)==Decision.Restart,"second attempt");
        Check(Try(15)==Decision.Wait && Try(29)==Decision.Wait && Try(30)==Decision.Restart,"third attempt");
        Check(Try(5)==Decision.Wait && Try(6)==Decision.Pause && recover.Attempts==3,"stop with no progress");
        held[501]=90;
        Check(Try(5)==Decision.Wait && Try(6)==Decision.Restart,"new verified progress");
        held[501]=80;
        Check(Try(5)==Decision.Wait && Try(6)==Decision.Wait,"stale count cannot reset budget");
        held[501]=90;
        Check(Try(7)==Decision.Wait && Try(8)==Decision.Wait,"repeated high water mark");
        recover.ResetSample();
        Check(Try(15)==Decision.Wait,"handoff invalidates previous sample");
        for(int i=0;i<8;i++)
        {
            held[501]++;
            Check(Try(5)==Decision.Wait && Try(6)==Decision.Restart,"progress while retrying");
        }
        held[501]++;
        Check(Try(5)==Decision.Wait && Try(6)==Decision.Pause && recover.Attempts==12,"load ceiling");

        var watch=new WorkshopReceiptRecheck();
        var then=DateTimeOffset.UnixEpoch;
        var requested=new Dictionary<uint,int>{{501,10}};
        var moved=new Dictionary<uint,int>{{501,6}};
        bool Seen(int remaining,int sec)=>watch.Ready(WorkshopMaterialReturn.Confirmed(requested,moved,
            new Dictionary<uint,int>{{501,remaining}}),then.AddSeconds(sec),"unconfirmed deposit");
        Check(Seen(4,0) && !watch.Waiting,"confirmed immediately");
        Check(!Seen(10,1) && watch.Waiting && !Seen(10,7),"delayed deposit holds next move");
        Check(Seen(4,8) && !watch.Waiting,"late totals release next move");
        Check(!Seen(9,10) && !Seen(9,17),"independent second receipt");
        Reject(()=>Seen(9,18),"deadline cannot slide");
        Check(requested[501]==10 && moved[501]==6,"no duplicate receipt");
        var deposit=new WorkshopSplitDeposit([new(501,15,7)],new(){{501,6}},new(){{501,4}});
        var bags=new ChestStack[]{new(0,1,501,15,false,99),new(0,2,501,7,true,99)};
        var pending=new WorkshopReceiptRecheck();
        Check(!pending.Ready(deposit.Matches(bags,0,moved),then,"delayed NQ"),"NQ gain still visible");
        bags[1]=bags[1] with{Quantity=1};
        Check(!pending.Ready(deposit.Matches(bags,0,moved),then.AddSeconds(1),"HQ changed"),"wrong quality");
        bags[0]=bags[0] with{Quantity=9};
        bags[1]=bags[1] with{Quantity=7};
        Check(pending.Ready(deposit.Matches(bags,0,moved),then.AddSeconds(3),"NQ"),"correct quality appears");
        var plan=new WorkshopSplitPurchases(3,5,true,[new(501,"Coke",4,6,0){Incoming=4},
            new(502,"Ore",3,4,2),new(503,"Reserve",0,9,0)]);
        string note=plan.Shortages();
        Check(note.Contains("4 × Coke") && note.Contains("check helpers") && !note.Contains("Reserve"),"helper delivery required, buffer optional");
        Check(note.Contains("3 × Ore (2 HQ)"),"HQ shown");
        Check((plan with{Lines=[new(504,"Reserve",0,10,0)]}).Shortages()=="","buffer alone is not blocking");
        Console.WriteLine($"PASS Workshop automatic recovery · {checks} checks");
    }
}
