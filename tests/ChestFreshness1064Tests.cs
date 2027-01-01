using System.Runtime.CompilerServices;
using EquinoxCompanion;

internal static class ChestFreshness1064Tests
{
    [ModuleInitializer] internal static void Run()
    {
        int checks=0;
        void Check(bool ok,string why)
        {
            if(!ok)throw new InvalidOperationException("Chest freshness · "+why);
            checks++;
        }

        var now=new DateTimeOffset(2026,12,31,23,34,15,TimeSpan.Zero);
        var old=now.AddDays(-16);
        const string first="fc:42:20000",fourth="fc:42:20003";
        var actor=new Actor("11","Crafter",410,410);
        var unchanged=new StorageDetails(fourth,"Inventory 4",[5530],[new(5530,42,false,"Coke")],31);
        SyncEvent Record(StorageDetails details,DateTimeOffset when)=>
            new(Guid.NewGuid().ToString("N"),"storage.observed",when,actor,null,Storage:details);
        List<SyncEvent> history=[Record(unchanged,old),Record(unchanged with{Key=first},now.AddSeconds(-4))];
        var index=new DiscoveryReadIndex();
        index.Refresh(history);
        DateTimeOffset? Last(string key)=>index.Last("storage.observed",actor.ContentId,storage:key)?.At;
        Check(Last(first)!=Last(fourth) && Last(fourth)==old,"a fresh sibling cannot stand in for tab four");

        var gate=new ChestSnapshotGate();
        ChestStack[] slots=[new(20003,0,5530,42,false,999)];
        bool Read(uint page,int ms)=>gate.Observe(11,42,410,page,slots,now.AddMilliseconds(ms));
        Check(!Read(20003,-750) && !Read(20003,-1) && Read(20003,0),"wait for settled tab");
        Check(gate.BeginRecord(true,false,false,now),"first stable observation");
        Check(!gate.BeginRecord(true,true,false,now.AddMilliseconds(250)),"invalid actor throttled");
        now=now.AddSeconds(1);
        Check(gate.BeginRecord(true,true,false,now),"same slots retry once actor becomes available");
        Check(gate.ForceRecord(fourth,Last(fourth),false,now),"unchanged secondary tab renews without an access change");
        history.Add(Record(unchanged,now));
        index.Refresh(history);
        Check(Last(fourth)==now,"local page time advanced");
        Check(!gate.BeginRecord(true,true,false,now.AddMilliseconds(250)),"no per-frame writes");
        Check(gate.BeginRecord(true,false,false,now.AddSeconds(1)),"changed items accepted immediately");
        Check(!gate.ForceRecord(fourth,Last(fourth),false,now.AddSeconds(1)),"recent pages retain normal deduplication");
        Check(!gate.BeginRecord(true,true,false,now.AddMinutes(29)) &&
            gate.BeginRecord(true,true,false,now.AddMinutes(30)),"renewal measured from the last saved observation");
        Check(gate.BeginRecord(true,true,true,now.AddMinutes(31)) &&
            gate.ForceRecord(fourth,now.AddMinutes(30),true,now.AddMinutes(31)),"changed permissions are not delayed");
        Check(!gate.BeginRecord(false,false,true,now.AddMinutes(32)),"sync preference overrides access report");
        Check(gate.BeginRecord(true,true,false,now.AddMinutes(32)),"resume sync with unchanged tab");
        gate.Reset();
        Check(!Read(20003,0) && !Read(20000,700) && !Read(20003,800),"brief tab changes cannot refresh stock");
        Check(Read(20003,1550),"stable tab verified again");

        // Reload with no live overlay. Older shared observations must never
        // replace a more recent local reading, even when the tab is empty.
        var reloaded=new DiscoveryReadIndex();
        reloaded.Refresh(history.ToArray());
        SharedItemLocation[] shared=[new("42","FC",fourth,"Inventory 4",old,unchanged.Items,unchanged.Stacks)];
        var cache=new WeeklySparePlan.RecordedPages();
        var latest=cache.Read(shared,reloaded).Latest(fourth);
        Check(latest.At==now && latest.Stacks is [{Quantity:42}] && WeeklySparePlan.Fresh(latest.At,now.AddHours(3)),
            "new local observation survives reload before sync");
        var empty=unchanged with{Items=[],Stacks=[]};
        history.Add(Record(empty,now.AddSeconds(2)));
        reloaded.Refresh(history);
        latest=cache.Read(shared,reloaded).Latest(fourth);
        Check(latest.At==now.AddSeconds(2) && latest.Stacks is {Length:0},"empty tab replaces obsolete quantities");
        Check(gate.ForceRecord(fourth,latest.At,false,now.AddDays(1)),"identical empty tab renews next day");
        Check(gate.ForceRecord(fourth,null,false,now.AddDays(2)),"missing local observation gets recorded");
        Console.WriteLine($"PASS Chest freshness · {checks} checks");
    }
}
