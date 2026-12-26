using System.Runtime.CompilerServices;
using EquinoxCompanion;

internal static class FrameWork941Tests
{
    [ModuleInitializer] internal static void Run()
    {
        int checks=0;
        void Check(bool ok,string label)
        {
            if(!ok)throw new InvalidOperationException("Performance · "+label);
            checks++;
        }
        var recent=new RollingPerformance();
        foreach(var ms in new[]{7.9,8,16,33,50,105})recent.Record("One",ms,1);
        recent.Record("Other",120,1);
        var one=recent.Snapshot(1).Single(x=>x.Stage=="One");
        Check(one.RecentSamples==6&&one.RecentOver8Ms==5&&one.RecentOver16Ms==4&&
            one.RecentOver33Ms==3&&one.RecentOver50Ms==2&&one.LifetimeOver16Ms==4,"per-stage thresholds");
        recent.Record("One",2,61);
        var later=recent.Snapshot(61).Single(x=>x.Stage=="One");
        Check(later.RecentSamples==1&&later.RecentOver8Ms==0&&later.RecentOver16Ms==0&&
            later.RecentOver33Ms==0&&later.RecentOver50Ms==0&&later.LifetimeOver16Ms==4,"slot rollover");
        recent.Clear();Check(recent.Snapshot(62).Length==0,"reset");

        var now=DateTimeOffset.UtcNow;
        var window=new MarketRecordWindow<DateTimeOffset>(x=>x);
        var source=new object();var scope=new object();int builds=0;
        DateTimeOffset[] Data(){builds++;return [now.AddDays(1),now,now.AddHours(8)];}
        var first=window.Get(source,scope,"all",now.AddHours(-1),Data);
        for(int i=0;i<5000;i++)window.Get(source,scope,"all",now.AddSeconds(i-5000),Data);
        Check(ReferenceEquals(first,window.Get(source,scope,"all",now,Data))&&builds==1,"steady 5,000 market draws and inclusive boundary");
        DateTimeOffset[] Shorter(){builds++;return [now.AddDays(1),now.AddHours(8)];}
        Check(window.Get(source,scope,"all",now.AddTicks(1),Shorter).Length==2&&builds==2,"oldest result expires");
        window.Get(source,scope,"all",now,Data);
        window.Get(source,scope,"item",now,Data);
        window.Get(source,new object(),"item",now,Data);
        Check(builds==5,"clock reversal, search and scope");
        window.Get(source,scope,"all",now,()=>[]);
        Check(window.Get(source,scope,"all",now.AddDays(3),Data).Length==0&&builds==5,"empty result stays cached");
        Check(window.Get(new object(),scope,"all",now.AddDays(3),()=>[now.AddDays(4)]).Length==1,"new input is visible immediately");

        var index=new DiscoveryReadIndex();
        SyncEvent Page(string cid,int delta)=>new(Guid.NewGuid().ToString("N"),"storage.observed",now.AddSeconds(delta),
            new Actor(cid,"Player",53,53),null,Storage:new StorageDetails("retainer:5:10000","Test",[],[]));
        List<SyncEvent> events=[Page("42",1)];index.Refresh(events);
        long initial=index.StorageRevision("42");
        events.Add(Page("43",2));events.Add(Page("42",-1));index.Refresh(events);
        Check(initial==index.StorageRevision("42"),"other owner and obsolete page");
        events.Add(Page("42",3));index.Refresh(events);
        long changed=index.StorageRevision("42");
        Check(changed>initial&&index.StorageFor("42").Single().At==now.AddSeconds(3),"newer storage page");
        index.Refresh(new List<SyncEvent>());
        Check(index.StorageRevision("42")>changed&&!index.StorageFor("42").Any(),"pruning clears active display");

        var targets=Enumerable.Range(1,150).Select(id=>new GatherEstimateReader.Target(new object(),(uint)id,200,id%2==0)).ToArray();
        var batch=new GatherEstimateReader.CountBatch(targets);
        int reads=0;
        long Read(GatherEstimateReader.Target target){reads++;return target.Id;}
        Check(!batch.Advance(Read,0)&&reads==1,"slow item yields before a second read");
        bool rejected=false;
        try{batch.Finish();}catch(InvalidOperationException){rejected=true;}
        Check(rejected,"no partial sample");
        int steps=1;
        for(bool done=false;!done;){
            int before=reads;done=batch.Advance(Read);steps++;
            if(reads<=before||reads-before>12)throw new InvalidOperationException("Batch size");
        }
        Check(steps>=13&&reads==150&&batch.Finish()==GatherEstimateReader.Measure(targets,t=>t.Id),"bounded reads with identical totals");
        Check(batch.Matches(targets.ToArray())&&!batch.Matches(targets.Skip(1).ToArray()),"list size");
        var newer=targets.ToArray();newer[3]=newer[3] with {Goal=300};
        Check(!batch.Matches(newer),"list edit");
        newer[3]=targets[3] with {Count=!targets[3].Count};
        Check(!batch.Matches(newer),"retainer option change");
        Console.WriteLine($"PASS 941 · {checks} performance checks, {builds} market builds including changes, {reads} gathering targets over {steps} slices");
    }
}
