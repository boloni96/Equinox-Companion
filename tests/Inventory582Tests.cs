using System.Net;
using System.Text.Json;
using System.Runtime.CompilerServices;
using EquinoxCompanion;
internal static class Inventory582Tests
{
    [ModuleInitializer] internal static void Run()=>Network().GetAwaiter().GetResult();
    private static async Task Network()
    {
        void Check(string name,bool ok){if(!ok)throw new Exception(name);Console.WriteLine("PASS inventory582: "+name);}
        var now=DateTimeOffset.Parse("2026-11-17T18:00:00Z");
        SharedItemLocation Row(string key,int minutes)=>new("owner","Owner",key,key,now.AddMinutes(minutes),[]);
        var saved=new SharedRoster(12,now,[],ItemLocations:[Row("unread",0),Row("newer-local",5),Row("updated",0)],ItemStoragePaging:1);
        var attempts=0;
        using var sync=new CompanionSync(new Handler(request=>{
            if(request.RequestUri!.Query.Contains("inventoryPage=0")){
                attempts++;
                var row=attempts switch{1=>Row("updated",2),2=>Row("newer-local",1),_=>Row("discovered",3)};
                return Json(new{snapshot="s"+attempts,total=2,locations=new[]{row},next=1});
            }
            return new(HttpStatusCode.Conflict);
        }));
        var result=await sync.ReadInventory("test",saved);
        Check("conflicts retain independently read locations",!result.Complete&&result.Locations?.Length==3&&result.Error==null&&result.Notice?.Contains("full refresh will retry")==true&&attempts==3);
        var merged=result.ApplyTo(saved);
        Check("unread storage is never erased",merged.ItemLocations!.Any(l=>l.Key=="unread"));
        Check("fresh records replace stale quantities",merged.ItemLocations!.Single(l=>l.Key=="updated").At==now.AddMinutes(2));
        Check("older partial records cannot overwrite newer data",merged.ItemLocations!.Single(l=>l.Key=="newer-local").At==now.AddMinutes(5));
        Check("newly seen storage added once",merged.ItemLocations!.Length==4&&result.ApplyTo(merged).ItemLocations!.Length==4);
        Check("partial coverage stays explicit and profiles survive",merged.ItemLocationsTruncated&&merged.Revision==12);
        var complete=new InventoryReadResult([Row("only remaining",7)],null).ApplyTo(merged);
        Check("complete snapshot can remove deleted locations",!complete.ItemLocationsTruncated&&complete.ItemLocations!.Length==1);
        using var wide=new CompanionSync(new Handler(r=>{
            Check("wide pages negotiated",r.RequestUri!.Query.Contains("wide=1"));
            return Json(new{snapshot="wide",total=500,locations=Enumerable.Range(0,500).Select(i=>Row("item"+i,0)),next=(int?)null});
        }));
        var big=await wide.ReadInventory("test",saved with{ItemStoragePaging=2});
        Check("500 locations in one extended page",big.Locations?.Length==500&&big.Snapshot=="wide");
        using var bad=new CompanionSync(new Handler(_=>Json(new{snapshot="s",total=2,locations=new[]{Row("invalid",0)},next=0})));
        var invalid=await bad.ReadInventory("test",saved);
        Check("invalid continuation never applies partial data",invalid.Error!=null&&ReferenceEquals(invalid.ApplyTo(saved),saved));

        // Reproduce a second client's upload after the first 2,500 of 3,488 rows.
        var paged=saved with{ItemStoragePaging=2};
        int Offset(HttpRequestMessage request)=>int.Parse(request.RequestUri!.Query.Split("inventoryPage=")[1].Split('&')[0]);
        HttpResponseMessage Page(string snapshot,int offset,int total,int limit=500){
            var end=Math.Min(offset+limit,total);
            var locations=Enumerable.Range(offset,end-offset).Select(i=>Row(snapshot+"-"+i,0));
            return Json(new{snapshot,total,locations,next=end<total?(int?)end:null});
        }
        var reads=new List<int>();var generation=0;
        using var changing=new CompanionSync(new Handler(request=>{
            var offset=Offset(request);
            if(offset==0){generation++;reads.Clear();}
            reads.Add(offset);
            var snapshot="v"+generation;
            if(offset!=0&&!request.RequestUri!.Query.Contains("snapshot="+snapshot))throw new Exception("Unpinned page");
            if(generation==1&&offset==2500)return new(HttpStatusCode.Conflict);
            return Page(snapshot,offset,3488);
        }));
        var recovered=await changing.ReadInventory("test",paged);
        Check("retry prioritizes the interrupted page without requesting it twice",
            generation==2&&reads.Count==7&&reads.IndexOf(2500) is >0 and <=3);
        Check("only one complete ordered generation replaces stock",recovered.Complete&&recovered.Snapshot=="v2"&&
            recovered.Locations!.Select(r=>r.Key).SequenceEqual(Enumerable.Range(0,3488).Select(i=>"v2-"+i)));

        using var churn=new CompanionSync(new Handler(request=>{
            var offset=Offset(request);
            return offset==500?new(HttpStatusCode.Conflict):Page("busy",offset,1400);
        }));
        var partial=await churn.ReadInventory("test",paged);
        var kept=partial.ApplyTo(paged);
        Check("successful siblings survive repeated conflicts but never remove saved locations",
            !partial.Complete&&kept.ItemLocationsTruncated&&kept.ItemLocations!.Any(r=>r.Key=="busy-1399")&&
            kept.ItemLocations!.Any(r=>r.Key=="unread"));

        using var shortened=new CompanionSync(new Handler(request=>{
            var offset=Offset(request);
            return Page("short",offset,1610,offset==500?300:500);
        }));
        var shortPage=await shortened.ReadInventory("test",paged);
        Check("byte-limited pages use actual continuation without duplicates",shortPage.Complete&&
            shortPage.Locations!.Select(r=>r.Key).SequenceEqual(Enumerable.Range(0,1610).Select(i=>"short-"+i)));
        using var mixed=new CompanionSync(new Handler(request=>{
            var offset=Offset(request);
            return Page(offset==1000?"wrong":"expected",offset,1200);
        }));
        var rejected=await mixed.ReadInventory("test",paged);
        Check("unannounced generation change never replaces stock",rejected.Error!=null&&ReferenceEquals(rejected.ApplyTo(paged),paged));
        var older=new InventoryReadResult([Row("newer-local",1)],null);
        var refreshed=older.ApplyTo(saved);
        Check("complete read preserves a newer observation without mutating either input",
            refreshed.ItemLocations!.Single().At==now.AddMinutes(5)&&older.Locations![0].At==now.AddMinutes(1)&&saved.ItemLocations!.Length==3);
    }
    private static HttpResponseMessage Json(object value)=>new(HttpStatusCode.OK){Content=new StringContent(JsonSerializer.Serialize(value))};
    private sealed class Handler(Func<HttpRequestMessage,HttpResponseMessage> respond):HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken cancellationToken)=>Task.FromResult(respond(request));
    }
}
