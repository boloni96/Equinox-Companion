using System.Runtime.CompilerServices;
using System.Text.Json;
using EquinoxCompanion;

internal static class WorkshopSplitPause1071Tests
{
    [ModuleInitializer] internal static void Run()
    {
        int checks=0;
        void Check(bool ok,string cause)
        {
            if(!ok)throw new InvalidOperationException("Stopped split load · "+cause);
            checks++;
        }
        const string first="Kits 1–10",last="Kits 11–20";
        var q=new WorkshopQueueSave{
            Character=123,SplitThroughGroup=last,QuickSynthesisAll=true,
            Items=[new(21794,"Hull",10){WorkshopGroup=first},new(21795,"Stern",10){WorkshopGroup=last}]};
        var saved=WorkshopSplitPause.Capture(q,410,8,first,true,1,4);
        q.SplitPause=saved;
        saved.Stage="Gathering";saved.StopAfter=true;saved.Gathering=true;
        saved.Waves=2;saved.WaveLimit=300;saved.TurnLimit=5;
        bool Valid()=>saved.Matches(q,123,410,8);
        Check(Valid() && q.Completed==0 && q.BatchCheckpoint==null && saved.Load==3,"pre-collection stop");
        Check(!saved.Matches(q,456,410,8) && !saved.Matches(q,123,401,8) &&
            !saved.Matches(q,123,410,9),"identity changes");
        q.SplitThroughGroup="";
        Check(!Valid(),"never silently widen the range");
        q.SplitThroughGroup=last;
        q.PendingDeposit=21794;
        Check(!Valid(),"deposit takes priority");
        q.PendingDeposit=0;
        q.Completed++;
        Check(!Valid(),"stale completion count");
        q.Completed--;
        var parts=q.Items;
        q.Items=parts.Reverse().ToArray();
        Check(!Valid(),"changed project order");
        q.Items=parts;
        saved.Ahead=true;saved.AheadLoads=4;
        saved.PendingList="Workshop old";saved.OtherOrders[7]=100;
        Check(Valid() && saved.Load==4,"gather-ahead load number");
        var restored=JsonSerializer.Deserialize<WorkshopQueueSave>(JsonSerializer.Serialize(q))!;
        Check(restored.SplitPause is {StopAfter:true,WaveLimit:300,TurnLimit:5,Quality:1,Reserve:4} p &&
            p.PendingList=="Workshop old" && p.OtherOrders[7]==100 && p.Matches(restored,123,410,8),
            "restart keeps the original scope, list guard and settings");
        var manual=WorkshopSplitPause.Capture(q,410,8,first,false,0,2);
        Check(manual.Matches(q,123,410,8) && !manual.Automatic,"manual gathering stays manual");
        manual.StopAfter=true;
        Check(!manual.Matches(q,123,410,8),"manual is never promoted");
        var batch=WorkshopBatchCheckpoint.Capture(q,410,8,0,5,1,4,"Review",parts);
        batch.SplitRun=true;
        q.BatchCheckpoint=batch;
        Check(!Valid(),"existing batch wins over early pause");
        saved.Deferred=true;
        Check(Valid(),"an idle deferred order may gather");
        batch.ListId=14;
        Check(!Valid(),"never replace a live list");
        batch.ListId=0;batch.VerifyFrames=true;
        Check(!Valid(),"never bypass a frame receipt");
        q.BatchCheckpoint=null;saved.Deferred=false;

        const uint ore=5119,crystal=8;
        ChestStack[] Bags(int normal,int high,int shards)=>[
            new(0,0,ore,normal,false,999),new(1,5,ore,high,true,999),
            new(2001,6,crystal,shards,false,9999)];
        var bags=Bags(85,8,9999);
        var gained=WorkshopSplitDeposit.Capture([new(ore,55,3),new(crystal,9500,0)],bags,
            new Dictionary<uint,int>{{ore,32},{crystal,300}},new HashSet<uint>());
        saved.SaveGains(gained);
        var carry=saved.RestoreGains(bags,null);
        Check(carry.Limits[ore]==32 && carry.Limits[crystal]==300,"preserve only bounded gains");
        Check(carry.Floors.Single(x=>x.Item==ore)==new WorkshopMaterialFloor(ore,55,6) &&
            carry.Floors.Single(x=>x.Item==crystal).Nq==9699,"preserve excess and quality");
        Check(saved.RestoreGains(Bags(70,8,9999),null).Limits.Count==1,"already stored copies stay credited");
        Check(saved.RestoreGains(Bags(86,8,9999),null).Limits.Count==1,"new purchases are not old gains");
        Check(!saved.RestoreGains(bags,new Dictionary<uint,uint>{{ore,1}}).Limits.ContainsKey(ore),
            "exclude shared GBR orders");
        var list=new {Name="Workshop old",Enabled=true};
        var other=new {Name="Other",Enabled=true};
        var desired=new Dictionary<uint,uint>{{7,100}};
        var orders=new[]{(new {ItemId=7u},100u)};
        Check(!GatherListStart.PreviousOrdersRestored(new {Lists=new[]{list,other},ActiveItems=orders},
            "Workshop old",desired),"pending generated list");
        Check(GatherListStart.PreviousOrdersRestored(new {Lists=new[]{other},ActiveItems=orders},
            "Workshop old",desired),"other orders preserved");
        Check(!GatherListStart.PreviousOrdersRestored(new {Lists=new[]{other},ActiveItems=orders},
            "Workshop old",new(){{7,101}}),"changed other orders");
        WorkshopPolicy.Clear(q,0,"");
        Check(q.SplitPause==null,"cleared queue cannot resume an old load");
        Console.WriteLine($"PASS workshop stopped split 1071 · {checks} checks");
    }
}
