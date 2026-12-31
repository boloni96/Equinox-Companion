using System.Runtime.CompilerServices;
using System.Text.Json;
using EquinoxCompanion;
using Policy=EquinoxCompanion.GcRequestPolicy;

internal static class GcManual1033Tests
{
    [ModuleInitializer] internal static void Run()
    {
        int checks=0;
        void Check(bool ok,string why)
        {
            if(!ok)throw new InvalidOperationException("GC manual sharing · "+why);
            checks++;
        }
        long now=70000,day=Policy.NextReset(now);
        var clock=DateTimeOffset.FromUnixTimeSeconds(now);
        Check(Policy.ManualRead((1,day,5),1,day,false,0),"a manual window needs no earlier copy");
        Check(!Policy.ManualRead((1,day,5),2,day,false,0) && !Policy.ManualRead((1,day,5),1,day+86400,false,0),
            "do not attribute a stale window to another character or day");
        Check(!Policy.ManualRead((1,day,5),1,day,true,0) && !Policy.ManualRead((1,day,0),1,day,false,0),
            "skip automated hand-ins and missing windows");
        Check(!Policy.ManualRead((1,day,5),1,day,false,5) && Policy.ManualRead((1,day,6),1,day,false,5),
            "publish a read once and accept a reopened list");
        var rows=Enumerable.Range(8,11).Select(i=>new GcRequest(i,(uint)(100+i),i<16?1:10,false,i==9,0,0,0,0)).ToArray();
        var gather=rows[8..];
        var jobs=new GcScanJobs();
        int dol=(1<<16)|(1<<17)|(1<<18);
        int all=rows.Aggregate(0,(mask,r)=>mask|(1<<r.Job));
        Check(!jobs.Ready(1,dol,null,clock) && jobs.Ready(1,dol,null,clock.AddSeconds(1)) &&
            Policy.CoversJobs(jobs.Expected,gather) && Policy.Sections(gather)=="Supply 0 · Provisioning 3",
            "a gathering-only character can have a complete three-row list");
        int[] recorded=new int[19];recorded[9]=100;
        Check(!jobs.Ready(2,dol,recorded,clock) && !jobs.Ready(2,dol,recorded,clock.AddSeconds(2)),
            "wait for a previously unlocked crafting job during login");
        Check(!jobs.Ready(2,all,recorded,clock.AddSeconds(3)) && jobs.Ready(2,all,recorded,clock.AddSeconds(4)),
            "both sections loaded");
        Check(!Policy.CoversJobs(jobs.Expected,gather) && !Policy.CoversJobs(jobs.Expected,rows[..8]) &&
            Policy.CoversJobs(jobs.Expected,rows) && Policy.Sections(rows)=="Supply 8 · Provisioning 3",
            "neither category may silently disappear after travel");
        Check(!jobs.Ready(3,0,null,clock) && jobs.Ready(3,0,null,clock.AddSeconds(4)) && jobs.Expected==0,
            "a new login does not inherit the previous character's jobs");

        // Exchange serialized Journal edits in both directions. No bell
        // roster is required, and the other client has its own observation.
        var server=new Dictionary<string,string>();
        void Exchange(VentureBook local,VentureSyncPolicy link)
        {
            using var changes=JsonDocument.Parse(link.Prepare(local,clock));
            foreach(var edit in changes.RootElement.EnumerateArray())
                server[edit.GetProperty("id").GetString()!]=edit.GetProperty("value").GetString()!;
            if(!link.CompleteReply(server) || link.Merge(local,server).Conflict)
                throw new InvalidOperationException("Daily list sync failed");
        }
        var main=new VentureBook();
        var partner=new VentureBook();
        var mainLink=new VentureSyncPolicy();
        var partnerLink=new VentureSyncPolicy();
        var timer=new VentureRoster(10,50,now,[]){GcRequests=Policy.Save(null,now,false,rows)};
        var officer=new VentureRoster(8,20,now,[]){GcRequests=Policy.Save(null,now,true,gather)};
        main.Local["c/home"]=JsonSerializer.Serialize(timer);
        partner.Local["c/partner"]=JsonSerializer.Serialize(officer);
        Check(!GcJournalRefresh.Confirmed(partner,"partner"),"a local save has not reached Journal yet");
        Exchange(partner,partnerLink);
        Check(GcJournalRefresh.Confirmed(partner,"partner"),"a confirmed upload survives logout");
        // The scanning client is offline. Another paired installation opens
        // the page later with no locally registered bell observations.
        var later=new VentureBook();
        var laterLink=new VentureSyncPolicy();
        Exchange(later,laterLink);
        var offline=JsonSerializer.Deserialize<VentureRoster>(later.Local["c/partner"])!.GcRequests;
        Check(GcJournalRefresh.Confirmed(later,"partner") && Policy.Today(offline,now+1200) &&
            offline!.Rows.SequenceEqual(gather) && !Policy.Today(offline,day),
            "an independent later login reads the stored list up to the daily reset");
        later.Local["c/partner"]=JsonSerializer.Serialize(timer);
        Check(!GcJournalRefresh.Confirmed(later,"partner"),"a changed list needs its own acknowledgement");
        var page=new GcJournalRefresh();
        Check(!page.Visible(clock) && page.Visit(10,clock)==(true,true) && page.Visible(clock),
            "opening the page also refreshes the character directory with background reads disabled");
        Check(page.Visit(10,clock)==(false,false) && page.Visit(11,clock.AddMilliseconds(100))==(false,false),
            "drawing the same tab does not queue more requests");
        Check(page.Visit(14,clock.AddMilliseconds(200))==(true,true),
            "a quick reopen refreshes both even inside the normal polling interval");
        for(int i=1;i<150;i++)
            if(page.Visit(14+i,clock.AddMilliseconds(200+i*100))!=(false,false))
                throw new InvalidOperationException("Extra background request");
        Check(page.Visit(164,clock.AddMilliseconds(15200))==(false,true),
            "the open page checks again after 15 seconds with no button press");
        Check(!page.Visible(clock.AddSeconds(17)),"closing the page releases the directory refresh");
        Exchange(main,mainLink);
        Exchange(partner,partnerLink);
        Check(main.Local["c/partner"]==partner.Local["c/partner"] && main.Local["c/home"]==partner.Local["c/home"],
            "both clients see both manual lists under their original character IDs");
        var shared=JsonSerializer.Deserialize<VentureRoster>(main.Local["c/partner"])!;
        Check(shared.GcRequests is {Officer:true} list && list.Rows.SequenceEqual(gather) && shared.GcAfterDelivery==null &&
            Policy.Today(list,now) && !Policy.Today(list,day),"shared officer copy cannot authorize a turn-in and expires at reset");
        Check(!partnerLink.Pending(partner,clock) && !mainLink.Pending(main,clock),"no echo between clients");
        var self=new SharedCharacter("s","Leonis","Rafflesia","","","MAIN",[],AccountId:"main");
        var alt=self with{Id="a",AccountId="alt",Account="ALT",Name="Alt"};
        var hers=self with{Id="g",Name="Goddess",World="Kraken"};
        var sir=new SharedPerson("me","Sir",[self,alt]);
        var goddess=new SharedPerson("her","Goddess",[hers]);
        var filter=new GcListFilter("me");
        Check(filter.Matches(sir,self) && filter.Matches(sir,alt) && !filter.Matches(goddess,hers),
            "mine includes both my accounts without including another person's lists");
        filter=filter with{Account="main"};
        Check(filter.Matches(sir,self) && !filter.Matches(sir,alt) && !filter.Matches(goddess,hers),
            "even identical account labels and IDs stay scoped to a person");
        Check(new GcListFilter(Search:"kRak").Matches(goddess,hers) &&
            new GcListFilter(Search:"Leo").Matches(sir,self) && !new GcListFilter(Search:"Leo").Matches(sir,alt),
            "case-insensitive character and world search");
        HashSet<string> excluded=["s","g"];
        HashSet<(string Id,int Job)> skipped=[("s",8),("g",9)];
        GcListFilter.SelectVisible(["s","a"],excluded,skipped,true);
        Check(excluded.SetEquals(["g"]) && skipped.SetEquals([("g",9)]),"select visible preserves hidden exclusions");
        GcListFilter.SelectVisible(["a"],excluded,skipped,false);
        Check(excluded.SetEquals(["g","a"]) && skipped.SetEquals([("g",9)]),"none changes only visible lists");
        Console.WriteLine($"GC manual sharing and auto refresh 1034 · {checks} checks passed");
    }
}
