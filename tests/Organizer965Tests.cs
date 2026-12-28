using System.Runtime.CompilerServices;
using System.Text.Json;
using EquinoxCompanion;

internal static class Organizer965Tests
{
    [ModuleInitializer] internal static void Run()
    {
        int checks=0;
        void Check(bool ok,string reason){
            if(!ok)throw new InvalidOperationException("Large Organizer plan · "+reason);
            checks++;
        }
        const int count=50_000;
        var catalog=Enumerable.Range(1,count).Select(n=>new RetrievalEntry((uint)n,"Material "+n,1)).ToArray();
        var existing=catalog[..3250];
        existing[60]=existing[60] with{Quantity=77,ReadyMaterial=true,RecipeId=610};
        var added=RetainerRetrieval.Additions(existing,catalog);
        var combined=RetainerRetrieval.Combine(existing.Concat(added));
        Check(added.Length==count-3250 && combined.Length==count && combined[60]==existing[60] &&
            combined[^1]==catalog[^1],"Add all from 3,250 rows preserves existing quantities, flags and recipe");
        Check(RetainerRetrieval.Additions(combined,catalog).Length==0,"Add all twice is a no-op");
        var projects=RetainerRetrieval.Additions(existing,[catalog[1],catalog[^1],catalog[^1]]);
        Check(RetainerRetrieval.Combine(projects).Single().Quantity==2,"new workshop materials still add together");
        bool failed=false;
        try{RetainerRetrieval.Combine([catalog[0],catalog[0] with{Quantity=RetainerRetrieval.MaxQuantity}]);}
        catch(ArgumentException){failed=true;}
        Check(failed,"per-item safety limit still applies");

        var saved=new RetrievalPreset("Large list",combined,Entrust:new(new(){{61,5}},new(),[102]),PlanId:"large");
        var path=Path.Combine(Path.GetTempPath(),"organizer-"+Guid.NewGuid().ToString("N")+".json");
        try{
            var configuration=new Configuration{RetrievalPresets=[saved]};
            ConfigurationFile.Save(path,configuration.Snapshot());
            var loaded=ConfigurationFile.Load(path)!.RetrievalPresets.Single();
            Check(loaded.Items.SequenceEqual(combined) && loaded.PlanId==saved.PlanId &&
                loaded.Entrust!.Keep[61]==5 && loaded.Entrust.Protected.Single()==102,"save and reopen");
        }finally{File.Delete(path);}
        var exported=RetainerRetrieval.Export(saved);
        Check(exported.Length>2_000_000,"fixture exceeds former clipboard size");
        var imported=RetainerRetrieval.Import(exported,id=>catalog[int.Parse(id)-1]);
        Check(imported.Items.SequenceEqual(saved.Items) && imported.Entrust!.Keep[61]==5,"clipboard round trip");
        var view=new OrganizerPlanRows();
        Check(view.Search(combined,"#50000").Single()==catalog[^1],"search the last page");
        var route=PlanItemScope.Restrict([new(0,1,[],combined.Select(e=>e.ItemId).ToArray())],
            combined.Select(e=>e.ItemId),_=>throw new Exception("unused category lookup"));
        Check(route.Single().Items.Length==count,"large transfer scope");
        var inventory=new Dictionary<ulong,ChestStack[]>{{0,[new(0,1,count,1,false,99)]},{1,[]}};
        var assignment=StorageAssignments.Apply([route[0] with{To=StorageAutoRouting.AllRetainers}],
            [new(1,[],[],["large"])],inventory,_=>1,[saved]);
        Check(assignment.Single().Destinations!.Single()==1,"last entry uses the correct assignment");
        int reads=0;
        IEnumerable<(uint,int,bool)> Stock(){
            reads++;
            yield return (61,2,true);yield return (61,5,true);yield return (61,8,false);
        }
        var preview=RetainerRetrieval.Preview(combined,new Dictionary<uint,int>{{61,3}},Stock(),RetrievalQuality.HqOnly,false);
        Check(reads==1 && preview.Length==count && preview[60].Held==3 && preview[60].Need==74 &&
            preview[60].RecordedAvailable==7 && preview[60].Available==null && preview[60].Missing==null,
            "one pass over incomplete HQ stock for the whole plan");
        var known=RetainerRetrieval.Preview([combined[60]],null,Stock(),RetrievalQuality.Any,true).Single();
        Check(known.Available==15 && known.Missing==62,"complete stock across qualities");

        var rules=new[]{
            CollectionRule.Snapshot(saved,_=>1),
            CollectionRule.Snapshot(saved with{Name="Second",Entrust=new(new(){{61,2}},new(),[102,105])},_=>1),
            CollectionRule.Snapshot(saved with{Name="HQ",Quality=RetrievalQuality.HqOnly,Entrust=new(new(){{61,10}},new(),[])},_=>1)
        };
        var compact=CollectionRule.ForDelivery(rules);
        Check(compact.Sum(r=>r.Items.Length)==count+1 && compact.Sum(r=>r.Exclude.Length)==2 &&
            compact.Select(r=>r.Name).SequenceEqual(rules.Select(r=>r.Name)),"deduplicate overlapping plans");
        var policy=new CollectionPolicy(new("alt",CollectionPlan.Bags,compact));
        Check(policy.Keep(new(61,true),_=>1)==10 && policy.Keep(new(61,false),_=>1)==5 &&
              policy.Keep(new(102,false),_=>1)<0 && policy.Keep(new(105,true),_=>1)<0 &&
              policy.Keep(new(count,false),_=>1)==0 && policy.Keep(new(count+1,false),_=>1)<0,
              "strictest Keep, exclusions, quality and explicit scope");
        var payload=JsonSerializer.SerializeToUtf8Bytes(new{type="createCollection",supplyProtocol=3,
            plan=new{source="main",alt="alt",donors=new[]{"floater"},rules=compact,sources=64,mainStock=false}},
            new JsonSerializerOptions(JsonSerializerDefaults.Web));
        Check(payload.Length<800_000,"three overlapping large lists fit the Journal request");
        Console.WriteLine($"PASS 965 Organizer · {checks} checks · {combined.Length} items · {payload.Length} collection bytes");
    }
}
