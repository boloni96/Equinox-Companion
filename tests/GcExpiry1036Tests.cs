using System.Runtime.CompilerServices;
using System.Text.Json;
using EquinoxCompanion;

internal static class GcExpiry1036Tests
{
    [ModuleInitializer] internal static void Run()
    {
        int checks=0;
        void Check(bool ok,string why)
        {
            if(!ok)throw new InvalidOperationException("GC expiry · "+why);
            checks++;
        }
        const long reset=72000;
        const string key="c/main";
        var clock=DateTimeOffset.FromUnixTimeSeconds(reset);
        var roster=new VentureRoster(42,50,reset-90,[new("123","Bell",1,10,2,90000,25)],1);
        var daily=new GcDailyList(reset-1,reset,true,[new(8,101,1,true,false,0,0),new(16,202,10,false,true,0,0)]);
        var offer=new GcDeliveryOffer("visit","carrier",reset,true,"account",new(){["123"]="16/202/10"});
        var today=daily with{Reset=reset+86400,Captured=reset,Officer=false};
        var nextOffer=offer with{Reset=today.Reset};
        string Raw(GcDailyList? list=null,GcDeliveryOffer? handoff=null)=>
            JsonSerializer.Serialize(roster with{GcRequests=list,GcAfterDelivery=handoff});
        string old=Raw(daily,offer),clean=Raw(),fresh=Raw(today);
        VentureBook Book(string raw)=>new(){Local=new(){[key]=raw},Baseline=new(){[key]=raw}};
        var book=Book(old);
        var link=new VentureSyncPolicy();
        Check(!link.ExpireGcLists(book,reset-1) && book.Local[key]==old && !link.Pending(book,clock),
            "19:59:59 UTC keeps completion evidence and pending rows");
        Check(link.ExpireGcLists(book,reset) && book.Local[key]==clean && book.Baseline[key]==old,
            "20:00 UTC removes both daily fields without changing the last bell reading or Journal comparison");
        Check(!link.ExpireGcLists(book,reset+1) && link.Pending(book,clock),"cleanup remains pending until acknowledged");
        using(var edits=JsonDocument.Parse(link.Prepare(book,clock)))
        {
            var edit=edits.RootElement.EnumerateArray().Single();
            Check(edit.GetProperty("previous").GetString()==old && edit.GetProperty("value").GetString()==clean,
                "Journal receives only a conditional roster replacement");
        }
        Check(!link.Merge(book,new(){[key]=clean},reset).Conflict && !link.Pending(book,clock),"acknowledge once");

        var mixed=Book(Raw(daily,nextOffer));
        mixed.Local["c/partner"]=Raw(today,offer);
        mixed.Local["c/current"]=Raw(today,nextOffer);
        mixed.Local["c/extra"]=old[..^1]+",\"Extra\":{\"Item\":42}}";
        mixed.Local["c/broken"]="{\"GcRequests\":";
        mixed.Local["p/plan"]=mixed.Local["r/progress"]=mixed.Local["o/order"]=old;
        var later=new VentureSyncPolicy();
        Check(later.ExpireGcLists(mixed,reset+3600) && mixed.Local[key]==Raw(null,nextOffer) &&
            mixed.Local["c/partner"]==fresh && mixed.Local["c/current"]==Raw(today,nextOffer),
            "catch up after logout with independent carrier and character dates");
        Check(mixed.Local["c/extra"]==clean[..^1]+",\"Extra\":{\"Item\":42}}" &&
            mixed.Local["c/broken"]=="{\"GcRequests\":" && mixed.Local["p/plan"]==old &&
            mixed.Local["r/progress"]==old && mixed.Local["o/order"]==old,"preserve other fields and unrelated settings");
        Check(later.ExpireGcLists(mixed,today.Reset) && mixed.Local["c/partner"]==clean &&
            mixed.Local["c/current"]==clean,"sweep again at the next reset");

        var saved=Book(old[..^1]+",\"Extra\":42}");
        new VentureSyncPolicy().ExpireGcLists(saved,reset);
        var restarted=new VentureSyncPolicy();
        Check(VentureSyncPolicy.RepairRosters(saved,reset+1)==0 && saved.Local[key]==clean[..^1]+",\"Extra\":42}",
            "restarting with a pending cleanup keeps unknown fields");
        restarted.Prepare(saved,clock);
        Check(!restarted.Merge(saved,new(){[key]=fresh},reset+1).Conflict && saved.Local[key]==fresh,
            "the restarted client accepts today's scan");

        var crossing=Book(clean);
        var writer=new VentureSyncPolicy();
        crossing.Local[key]=old;
        writer.Prepare(crossing,clock.AddSeconds(-1));
        writer.ExpireGcLists(crossing,reset);
        Check(!writer.Merge(crossing,new(){[key]=fresh},reset).Conflict && crossing.Local[key]==fresh &&
            !writer.Pending(crossing,clock),"yesterday's in-flight save must not delay a new scan");

        var late=new VentureBook();
        var receiver=new VentureSyncPolicy();
        receiver.Prepare(late,clock.AddSeconds(-1));
        receiver.ExpireGcLists(late,reset);
        Check(!receiver.Merge(late,new(){[key]=old},reset).Conflict && late.Local[key]==clean &&
            late.Baseline[key]==old && receiver.Pending(late,clock),"stale Journal response after reset is cleaned on arrival");
        receiver.Prepare(late,clock);
        Check(!receiver.Merge(late,new(){[key]=fresh},reset).Conflict && late.Local[key]==fresh &&
            !receiver.Pending(late,clock),"a new scan wins over my in-flight cleanup");

        var active=Book(old);
        var scanner=new VentureSyncPolicy();
        scanner.ExpireGcLists(active,reset);
        active.Local[key]=fresh;
        scanner.Prepare(active,clock);
        Check(!scanner.Merge(active,new(){[key]=clean},reset).Conflict && active.Local[key]==fresh &&
            active.Baseline[key]==clean && scanner.Pending(active,clock),"a peer cleaned first, retry my fresh list");
        scanner.Prepare(active,clock);
        Check(!scanner.Merge(active,new(){[key]=fresh},reset).Conflict && !scanner.Pending(active,clock),
            "the retried scan is confirmed");
        active.Local[key]=Raw(today,nextOffer);
        scanner.Prepare(active,clock);
        string other=JsonSerializer.Serialize(roster with{Tokens=75,GcRequests=today});
        Check(scanner.Merge(active,new(){[key]=other},reset).Conflict && active.Local[key]==other,
            "real competing roster edits still use normal conflict handling");

        // More than one Journal batch. The last character is freshly scanned
        // by the other client while our deletion is still waiting to be sent.
        var server=Enumerable.Range(1,105).ToDictionary(n=>"c/"+n,_=>old);
        var many=new VentureBook{Local=new(server),Baseline=new(server)};
        var bulk=new VentureSyncPolicy();
        bulk.ExpireGcLists(many,reset);
        server["c/105"]=fresh;
        int rounds=0;
        while(bulk.Pending(many,clock) && ++rounds<=10)
        {
            using var batch=JsonDocument.Parse(bulk.Prepare(many,clock));
            foreach(var edit in batch.RootElement.EnumerateArray())
            {
                string id=edit.GetProperty("id").GetString()!;
                if(server[id]==edit.GetProperty("previous").GetString())server[id]=edit.GetProperty("value").GetString()!;
            }
            if(!bulk.CompleteReply(server) || bulk.Merge(many,server,reset).Conflict)
                throw new InvalidOperationException("GC bulk expiry failed");
        }
        Check(rounds>1 && rounds<=10 && server["c/105"]==fresh && many.Local["c/105"]==fresh &&
            server.Values.Count(x=>x==clean)==104 && !bulk.Pending(many,clock),"all paired characters converge across batches");
        Console.WriteLine($"GC expiry 1036 · {checks} checks passed");
    }
}
