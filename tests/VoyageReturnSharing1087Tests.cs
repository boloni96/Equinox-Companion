using System.Runtime.CompilerServices;
using Share = EquinoxCompanion.VoyageReturnSharing;
using Ledger = EquinoxCompanion.SubmarineLedger;
using Sales = EquinoxCompanion.SubmarineSales;

namespace EquinoxCompanion;

internal static class VoyageReturnSharing1087Tests
{
    [ModuleInitializer]
    internal static void Run()
    {
        int checks=0;
        void Check(bool ok,string why)
        {
            if(!ok)throw new InvalidOperationException("Paired returns · "+why);
            checks++;
        }

        var now=new DateTimeOffset(2027,1,1,12,0,0,TimeSpan.Zero);
        const string fc="9234567890123456789",other="9234567890123456790",actor="12345678901234567";
        const uint ring=22500;
        var companies=new HashSet<string>{fc};
        var sailed=now.AddDays(-3);
        VoyageHaul Haul(DateTimeOffset returned,string name="Sunrise",string company=fc,uint registration=1540000000,
            bool older=false,int quantity=2) =>
            new($"{company}/{registration}/{name}/{returned.ToUnixTimeSeconds()}",
                older?returned:returned.AddMinutes(15),older?"":actor,new(){{ring,quantity}},older);

        var confirmed=Haul(sailed);
        var report=Haul(sailed,"Old name",older:true,quantity:8);
        var conflict=Haul(sailed,"Renamed",quantity:7);
        var next=Haul(sailed.AddDays(1),older:true,quantity:3);
        var peer=Haul(sailed,company:other);
        var replacement=Haul(sailed,registration:1540000001);
        var merged=Share.Merge([report,report],[confirmed,confirmed],now);
        Check(merged.Length==1 && !merged[0].Historical && merged[0].Receipt==confirmed.Receipt &&
            merged[0].At==confirmed.At && merged[0].Items[ring]==2,"a confirmed collection replaces a renamed older return once");
        Check(Share.Merge([confirmed],[report],now).Single().Items[ring]==2,"local report never downgrades shared confirmation");
        Check(Share.Merge([confirmed,conflict],[conflict],now).Single().Items[ring]==2,"first shared confirmation wins a tie");
        Check(Share.Merge([report],[report with{Items=new(){{ring,6}}}],now).Single().Items[ring]==8,
            "old reports also deduplicate without adding quantities");
        Check(Share.Merge([confirmed,peer],[replacement,next],now).Length==4,
            "FC, registration and return timestamp each distinguish a voyage");

        var pending=Share.Pending([report],[confirmed,confirmed,peer,next,next],companies,now);
        Check(pending.Length==2 && pending.Any(h=>h.Receipt==confirmed.Receipt && !h.Historical) &&
            pending.Any(h=>h.Receipt==next.Receipt && h.Historical),"publish a confirmed upgrade and a missing older report once each");
        Check(Share.Pending([confirmed,next],[report,conflict,next],companies,now).Length==0,
            "a synchronized client never echoes shared data");
        Check(Share.Pending([],[peer],companies,now).Length==0 && Share.Pending([],[confirmed],new(),now).Length==0,
            "publish only known companies in this pairing");
        Check(Share.Pending([],[report,confirmed],companies,now).Single().Historical==false,
            "a local confirmation wins before publishing");

        var cutoff=Haul(now.AddDays(-180),older:true);
        var expired=Haul(now.AddDays(-180).AddSeconds(-1),older:true);
        Check(Share.Merge([expired],[cutoff],now).Single().At==cutoff.At &&
            Share.Pending([],[cutoff,expired],companies,now).Single().At==cutoff.At,"180-day cutoff includes the boundary only");
        var late=Haul(now.AddDays(-180).AddMinutes(-10));
        Check(Share.Merge([],[late],now).Length==1,"retention uses collection time for a confirmed return");

        var twenty=confirmed with{Items=Enumerable.Range(100,20).ToDictionary(i=>(uint)i,_=>1)};
        var malformed=new[]{
            confirmed with{Receipt="unknown"},Haul(sailed,company:"0"),Haul(sailed,registration:0),
            Haul(sailed,name:""),confirmed with{Items=new()},confirmed with{Items=new(){{0,1}}},
            confirmed with{Items=new(){{ring,0}}},confirmed with{Items=new(){{ring,-2}}},
            confirmed with{Items=Enumerable.Range(100,21).ToDictionary(i=>(uint)i,_=>1)}
        };
        Check(Share.Merge(malformed,malformed,now).Length==0 && Share.Pending([],malformed,companies,now).Length==0,
            "exclude invalid receipt identities, names, quantities and item counts");
        Check(Share.Merge([],[twenty],now).Single().Items.Count==20,"accept exactly twenty distinct items");

        bool Valid(VoyageReturnPage page)=>Share.ValidPage(10,page,now);
        Check(Valid(new(1,10,false,[])) && !Valid(new(1,10,true,[])),"only a finished read can return empty without advancing");
        Check(!Valid(new(2,11,false,[confirmed])) && !Valid(new(1,9,false,[confirmed])) &&
            !Valid(new(1,10,true,[confirmed])) && !Valid(new(1,10,false,[confirmed])),
            "reject unknown versions, rollback and stalled nonempty pages");
        Check(Valid(new(1,11,true,[confirmed])) && Valid(new(1,11,false,[report])),
            "allow both intermediate and final advancing pages");
        Check(Valid(new(1,11,false,[expired])),"clock drift at the retention boundary cannot block cursor progress");
        Check(malformed.All(h=>!Valid(new(1,12,false,[next,h]))),"one corrupt row rejects the entire page");
        var pageRows=Enumerable.Range(0,201).Select(i=>Haul(sailed.AddMinutes(i))).ToArray();
        Check(Valid(new(1,210,true,pageRows[..200])) && !Valid(new(1,211,false,pageRows)),"page size limit is 200");

        const string scope="pair-A";
        var empty=new VoyageReturnCache(scope,0,[]);
        bool Cached(VoyageReturnCache? cache)=>Share.ValidCache(cache,scope,now);
        Check(Cached(empty) && !Cached(null) && !Cached(empty with{Scope="pair-B"}),
            "only a cache from this pairing can resume");
        Check(!Cached(empty with{Cursor=-1}) && !Cached(empty with{Cursor=9_007_199_254_740_992L}) &&
            !Cached(empty with{Hauls=[confirmed]}),"reject unsafe cursors and more cached records than committed writes");
        Check(malformed.All(h=>!Cached(new(scope,2,[confirmed,h]))),"reject a cache containing any invalid return");

        // Model the Journal's ordered changes. Every reply is already complete on the initializer thread.
        var journal=new List<VoyageHaul>();
        var requests=new List<VoyageReturnRequest>();
        Task<VoyageReturnPage> Send(VoyageReturnRequest request)
        {
            requests.Add(request);
            journal.AddRange(request.Hauls);
            var page=journal.Skip(checked((int)request.Cursor)).Take(200).ToArray();
            var cursor=request.Cursor+page.Length;
            return Task.FromResult(new VoyageReturnPage(1,cursor,cursor<journal.Count,page));
        }
        VoyageReturnCache Sync(VoyageReturnCache cache,VoyageHaul[] local,bool expectMore=false)
        {
            requests.Clear();
            var task=Share.Exchange(cache,local,companies,now,Send,CancellationToken.None);
            if(!task.IsCompleted)throw new InvalidOperationException("Unexpected asynchronous return exchange.");
            var result=task.GetAwaiter().GetResult();
            if(result.More!=expectMore || result.Error!="" || !Cached(result.Cache))
                throw new InvalidOperationException("Invalid return exchange result.");
            return result.Cache;
        }
        VoyageHaul[] firstLocal=[..pageRows[1..],report];
        VoyageHaul[] secondLocal=[confirmed,next,pageRows[1]];
        var first=Sync(empty,firstLocal);
        Check(first is {Cursor:201,Hauls.Length:201} && requests.All(r=>r.Version==1) &&
            requests.Select(r=>r.Hauls.Length).SequenceEqual(new[]{0,100,100,1}),
            "first client reads before uploading 201 returns in bounded batches");
        var second=Sync(empty,secondLocal);
        Check(requests.Select(r=>r.Cursor).SequenceEqual(new long[]{0,200,201}) &&
            requests.Select(r=>r.Hauls.Length).SequenceEqual(new[]{0,0,2}) &&
            second is {Cursor:203,Hauls.Length:202},"second client reads both pages before sending one new report and one upgrade");
        first=Sync(first,firstLocal);
        Check(requests.Single() is {Cursor:201,Hauls.Length:0} && first.Cursor==second.Cursor &&
            first.Hauls.Select(h=>h.Receipt).Order().SequenceEqual(second.Hauls.Select(h=>h.Receipt).Order()) &&
            first.Hauls.Single(h=>h.Receipt==confirmed.Receipt).Items[ring]==2 && first.Hauls.All(h=>h.Receipt!=report.Receipt),
            "first client receives the confirmation and both histories converge without double counting");
        second=Sync(second,secondLocal);
        Check(requests.Single() is {Cursor:203,Hauls.Length:0} && journal.Count==203,
            "a repeat sync sends no duplicate records");
        var aged=second with{Hauls=[..second.Hauls,expired]};
        Check(Cached(aged) && Sync(aged,secondLocal).Hauls.Length==202,
            "an idle sync prunes expired cache entries without losing the cursor");

        journal.Clear();
        var backfill=Enumerable.Range(0,1501).Select(i=>Haul(sailed.AddMinutes(i))).ToArray();
        var checkpoint=Sync(empty,backfill,expectMore:true);
        Check(requests.Count==16 && checkpoint is {Cursor:1500,Hauls.Length:1500},
            "long backfills checkpoint after the request budget");
        var resumed=Sync(checkpoint,backfill);
        Check(resumed is {Cursor:1501,Hauls.Length:1501} && requests.Select(r=>r.Hauls.Length).SequenceEqual(new[]{0,1}),
            "resume publishes only the last missing record");

        var config=new Configuration();
        config.VoyageHauls.Add(confirmed);
        config.VoyageStock[Ledger.Bags(actor)]=new(){{ring,new(4,1)}};
        var items=new Dictionary<uint,Sales.Item>{{ring,new(ring,"Jewelry",1500,false)}};
        var display=Share.Merge([report,next],config.VoyageHauls,now);
        var rows=Ledger.Read(display,null,[],items,DateOnly.FromDateTime(now.LocalDateTime));
        var totals=Ledger.Sum(rows);
        Check(totals is {Trips:2,Historical:1,Units:5,Npc:7500,Jewelry:7500} &&
            Ledger.Sum(rows.Where(r=>!r.Historical)).Npc==3000,"visible NPC totals and older-report filter count each voyage once");
        Check(config.VoyageHauls.Count==1 && config.VoyageHauls[0].Items[ring]==2 &&
            config.VoyageStock.Count==1 && config.VoyageStock[Ledger.Bags(actor)][ring]==new VoyageBagReward(4,1),
            "reading shared history leaves the local collection log and stock credit unchanged");
        Console.WriteLine($"PASS · {checks} paired voyage return checks");
    }
}
