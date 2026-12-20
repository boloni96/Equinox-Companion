using EquinoxCompanion;
using System.Net;
using System.Text.Json;
internal static class VentureTests
{
    [System.Runtime.CompilerServices.ModuleInitializer]
    internal static void Run()
    {
        void Verify(bool condition,string label){if(!condition)throw new Exception("Venture: "+label);}
        var book=VenturePolicy.Import("""{"SavedPlans":[{"Name":"Seeds","List":[{"ID":41,"Num":5},{"ID":42,"Num":1}],"PlanCompleteBehavior":0},{"Name":"Broken","List":[{"ID":0,"Num":0}] }]}""");
        var plan=book.Single().Value;
        Verify(plan.Length==6 && plan.Next(4)==41 && plan.Next(5)==42 && plan.Next(6)==41,"transition and restart");
        Verify((plan with{End=VentureEnd.Stop}).Next(6)==0 && (plan with{End=VentureEnd.Quick}).Next(6)==395 && (plan with{End=VentureEnd.RepeatLast}).Next(6)==42,"end modes");
        var order=new VentureOrder(true,VentureMode.Plan,"Seeds");
        VentureProgress? progress=null;
        for(int i=0;i<6;i++)progress=VenturePolicy.Advance(plan,order,progress,i==5?42u:41u,2000+i);
        Verify(progress!.Assigned==6 && VenturePolicy.Index(plan,order with{Reset="reset"},progress)==0,"reset only own progress");
        Verify(VenturePolicy.Advance(plan,order,progress,41,5000).Assigned==1,"next cycle");
        bool refused=false;
        try{VenturePolicy.Advance(plan,order,progress,41,2005);}catch(InvalidOperationException){refused=true;}
        Verify(refused,"duplicate completion");
        Verify(!VenturePolicy.Ready([100,100,100,400,580],400)&&VenturePolicy.Ready([100,100,100,400,580],580),"wait for fifth");
        Verify(VenturePolicy.Ready([100,900,950],700) && !VenturePolicy.Ready([100,900,950],699),"ten minute absolute cap");
        Verify(VenturePolicy.Ready([100],100)&&!VenturePolicy.Ready([],100),"one enabled");
        Verify(VenturePolicy.Category(16)!=VenturePolicy.Category(17),"miners and botanists");
        Verify(!VenturePolicy.CanPack(1,false,false,2,1,0,1)&&!VenturePolicy.CanPack(999,true,false,3,2,0,3)
            && !VenturePolicy.CanPack(999,false,true,3,2,0,3)&&!VenturePolicy.CanPack(999,false,false,3,2,2,3)
            && !VenturePolicy.CanPack(999,false,false,3,2,1,1)&&VenturePolicy.CanPack(999,false,false,3,2,1,2),"packing safeguards");
        Console.WriteLine("PASS Ventures import, transitions, timers and inventory");
        CheckSync(Verify);
    }

    private static void CheckSync(Action<bool,string> verify)
    {
        var now=DateTimeOffset.FromUnixTimeSeconds(1700000000);
        var row=new VentureRetainer("321","Example",16,100,395,1700001000);
        var roster=new VentureRoster(85,67,now.ToUnixTimeSeconds(),[row],1);
        var previous=JsonSerializer.Serialize(roster);
        var fresh=JsonSerializer.Serialize(roster with{Free=66});
        var bad=roster with{Rows=[row,row]};
        verify(VentureSyncPolicy.ValidRoster(roster) && !VentureSyncPolicy.ValidRoster(bad),"duplicate bell slots");
        verify(!VentureSyncPolicy.ValidRoster(roster with{Rows=[row with{Task=65536}]}) &&
            !VentureSyncPolicy.ValidRoster(roster with{Rows=[row with{Id="0"}]}) &&
            !VentureSyncPolicy.ValidRoster(roster with{Free=141}),"Journal roster limits");
        const string id="c/char-1",order="o/char-1/321",progress="r/char-1/321";
        var choice=JsonSerializer.Serialize(new VentureOrder(true,VentureMode.Quick));
        var timer=JsonSerializer.Serialize(new VentureProgress("",0,row.Task,row.Return));
        var book=new VentureBook();
        book.Baseline[id]=previous;
        book.Local[id]=book.Local["c/char-2"]=JsonSerializer.Serialize(bad);
        book.Local["c/char-3"]=JsonSerializer.Serialize(roster with{Rows=[row with{Gear=700,Gathering=-2}]});
        book.Local[order]=choice;
        book.Local[progress]=timer;
        verify(VentureSyncPolicy.RepairRosters(book)==3 && book.Local[id]==previous && !book.Local.ContainsKey("c/char-2")
            && JsonSerializer.Deserialize<VentureRoster>(book.Local["c/char-3"])!.Rows.Single()==(row with{Gear=700})
            && book.Local[order]==choice && book.Local[progress]==timer,"repair only the replaceable observation");
        verify(VentureSyncPolicy.RepairRosters(book)==0,"recovery is idempotent");

        var sync=new VentureSyncPolicy();
        book.Local.Remove("c/char-3");
        book.Local[id]=fresh;
        JsonElement[] Batch(DateTimeOffset at)=>JsonSerializer.Deserialize<JsonElement[]>(sync.Prepare(book,at))!;
        var all=Batch(now);
        verify(all.Length==3 && all[^1].GetProperty("id").GetString()==id &&
            all[^1].GetProperty("previous").GetString()==previous && all[^1].GetProperty("value").GetString()==fresh,"web JSON");
        verify(!sync.RetrySettingsOnly(HttpStatusCode.Unauthorized,now) && !sync.RetrySettingsOnly(null,now)
            && !sync.RetrySettingsOnly(HttpStatusCode.Conflict,now),"no fallback on authentication, network or conflict errors");
        verify(sync.RetrySettingsOnly(HttpStatusCode.BadRequest,now),"retry rejected roster batch");
        var retry=Batch(now);
        verify(retry.Length==2 && retry.All(x=>x.GetProperty("id").GetString()!=id) &&
            !sync.RetrySettingsOnly(HttpStatusCode.BadRequest,now),"second rejection blocks start");
        var reply=new Dictionary<string,string>{{id,previous},{order,choice}};
        verify(!sync.CompleteReply(reply),"missing progress blocks start");
        reply[progress]=timer;
        verify(sync.CompleteReply(reply) && !sync.Merge(book,reply).Conflict && !sync.Pending(book,now)
            && sync.RostersWaiting(book,now) && book.Local[id]==fresh && book.Baseline[id]==previous,"confirm settings only");
        verify(sync.Pending(book,now.AddMinutes(1)) && Batch(now.AddMinutes(1)).Single().GetProperty("id").GetString()==id,
            "rejected roster remains queued");
        reply[id]=fresh;
        sync.Merge(book,reply);
        verify(!sync.Pending(book,now.AddMinutes(1)),"roster eventually acknowledged");

        var paired=JsonSerializer.Serialize(new VentureOrder(false,VentureMode.Level));
        var edited=JsonSerializer.Serialize(new VentureOrder(true,VentureMode.Level));
        book.Local[order]=edited;
        Batch(now);
        reply[order]=paired;
        verify(sync.Merge(book,reply).Conflict && book.Local[order]==paired,"newer paired choice stops start");
        book.Local[order]=choice;
        Batch(now);
        book.Local[order]=edited;
        reply[order]=choice;
        sync.Merge(book,reply);
        verify(book.Local[order]==edited && book.Baseline[order]==choice && sync.Pending(book,now),"in-flight changes stay pending");
        book=new VentureBook();
        for(int i=0;i<85;i++)book.Local["o/char-"+i+"/321"]=choice;
        book.Local["p/Test"]=JsonSerializer.Serialize(new VenturePlan([new(395,1)],VentureEnd.Stop,"v1"));
        var first=Batch(now);
        verify(first.Length==80 && first[0].GetProperty("id").GetString()=="p/Test","bounded batches and plan first");
        sync.Merge(book,first.ToDictionary(x=>x.GetProperty("id").GetString()!,x=>x.GetProperty("value").GetString()!));
        verify(sync.Pending(book,now) && Batch(now).Length==6,"unsubmitted orders cannot be acknowledged");

        sync=new();
        book=new VentureBook();
        book.Local[id]=fresh;
        book.Baseline[id]=previous;
        var other=JsonSerializer.Serialize(roster with{Free=60});
        verify(Batch(now).Length==1 && sync.RetrySettingsOnly(HttpStatusCode.BadRequest,now) &&
            Batch(now).Length==0,"roster-only failure still requires a Journal read");
        sync.Merge(book,new(){{id,other},{order,paired}});
        verify(book.Local[order]==paired && book.Local[id]==fresh && book.Baseline[id]==previous &&
            Batch(now.AddMinutes(1)).Single().GetProperty("previous").GetString()==previous,
            "paired orders refresh during deferral without overwriting newer remote roster");
        Console.WriteLine("PASS Venture sync validation, roster recovery, retry, conflicts and batching");
    }
}
