using EquinoxCompanion;
using System.Runtime.CompilerServices;

internal static class OrganizerInventoryPerformanceTests
{
    [ModuleInitializer]
    internal static void Run()
    {
        static void Check(bool ok,string why)
        {
            if(!ok)throw new Exception("Organizer inventory · "+why);
        }
        var at=DateTimeOffset.UnixEpoch;
        SyncEvent Row(string actor,string key,int time,string name="Bag")=>
            new($"{actor}-{key}-{time}","storage.observed",at.AddSeconds(time),new(actor,"Example",1,1),null,
                Storage:new(key,name,[],[]));
        var source=new List<SyncEvent>{
            Row("7","bag:4000",1),Row("7","bag:4101",1),Row("8","bag:4001",1),
            Row("7","house:mine:27001",1,"Old"),Row("7","house:mine:25002",1,"Placed"),
            Row("8","house:mine:27001",3,"New"),Row("8","house:unrelated:27001",3),
            Row("7","house:mine:27001",0,"Stale"),Row("7","bag:1000",1)
        };
        var index=new DiscoveryReadIndex();
        index.Refresh(source);
        var revision=index.HousingRevision;
        Check(index.HousingStorage().Count()==4,"one newest page per housing key and character");
        var roster=new SharedRoster(1,at,[],ItemLocations:Enumerable.Range(1,3362)
            .Select(i=>new SharedItemLocation("other","Example","retainer:"+i+":10000","Stock",at,[])).ToArray());
        int reads=0;
        BagStorageChoice[] Read(){
            reads++;
            return BagStoragePicker.Build(index,roster,"7");
        }
        var picker=new BagStoragePicker();
        picker.SetOwner(7);
        for(int frame=0;frame<3600;frame++){
            if(frame%60==0){
                source.Add(Row("7","fc:123:20000",frame+1));
                index.Refresh(source);
            }
            Check(picker.Options(false,Read).Length==0,"closed picker should only need its caption");
        }
        Check(reads==0 && index.HousingRevision==revision,"idle drawings and FC updates must not rebuild destinations");
        var options=picker.Options(true,Read);
        Check(options.Length==3 && options.Select(o=>o.Key).ToHashSet().SetEquals(["bag:4000","bag:4101","house:mine:27001"]) &&
            options.Single(o=>o.Key=="house:mine:27001").Name=="New","exclude other characters, placed furniture and stale labels");
        for(int frame=0;frame<180;frame++)Check(ReferenceEquals(options,picker.Options(true,Read)),"stable open menu");
        picker.Select(options.Single(o=>o.Key=="bag:4000"));
        picker.Options(false,Read);
        for(int frame=0;frame<3600;frame++)picker.Options(false,Read);
        Check(reads==1 && picker.Selected?.Key=="bag:4000","no timer rebuild after selection");
        Check(picker.Recheck(7,Read)=="bag:4000" && reads==2,"fresh destination check on transfer");
        source.Add(Row("7","bag:4001",5));
        index.Refresh(source);
        Check(picker.Options(true,Read).Length==4 && reads==3,"reopening shows a newly recorded saddlebag");
        picker.Options(false,Read);
        index.Refresh([Row("7","bag:0",1)]);
        Check(!index.HousingStorage().Any() && index.HousingRevision!=revision,"replacement clears obsolete housing evidence");
        Check(picker.Recheck(7,Read)==null && picker.Selected==null,"disappeared destination cannot be reused");
        index.Refresh(source);
        picker.Select(picker.Options(true,Read).First());
        Check(picker.Selected!=null && picker.Recheck(8,Read)==null && picker.Selected==null,"switching characters clears selection");
        Console.WriteLine("PASS Organizer inventory · 7200 closed frames, zero destination scans while closed, one scan per opening and fresh transfer checks");
    }
}
