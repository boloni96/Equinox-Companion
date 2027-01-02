using System.Runtime.CompilerServices;
using EquinoxCompanion;

internal static class DeliveryOrganizer1099Tests
{
    [ModuleInitializer] internal static void Run()
    {
        int checks=0;
        void Check(bool ok,string message)
        {
            if(!ok)throw new InvalidOperationException("Delivery Organizer · "+message);
            checks++;
        }
        void Refused(Action attempt,string message)
        {
            try {attempt();}
            catch(InvalidOperationException){Check(true,message);return;}
            Check(false,message);
        }

        const uint chair=510,lamp=511,rug=512,wood=590,furniture=33,material=8;
        var nq=new TradeItemKey(chair,false);
        var hq=new TradeItemKey(chair,true);
        Dictionary<TradeItemKey,int> bags=new()
        {
            [hq]=8,[nq]=4,[new(lamp,false)]=9,[new(rug,false)]=5,[new(wood,false)]=20
        };
        uint Category(uint item)=>item==wood?material:furniture;
        (DeliveryItem[] Items,DeliveryItem[] Reserve) Build(RetrievalPreset[] plans,bool all=false,
            int garden=0,Dictionary<TradeItemKey,int>? stock=null)
        {
            var result=DeliveryOrganizerPolicy.Build(plans,all,stock??bags,Category,_=>false,_=>garden);
            return (result.Items,result.Reserve);
        }
        static int Count(DeliveryItem[] rows,uint id,bool high=false)=>
            rows.SingleOrDefault(item=>item.ItemId==id && item.Hq==high)?.Quantity??0;

        var housing=new RetrievalPreset("Housing",[new(chair,"Chair",3),new(lamp,"Lamp",2)],Multiplier:2);
        var first=Build([housing]);
        Check(first.Items.Length==3 && Count(first.Items,chair)==4 && Count(first.Items,chair,true)==2,
            "Any quality spends one multiplied quantity, NQ first even if HQ is observed first");
        Check(Count(first.Items,lamp)==4 && Count(first.Items,rug)==0 && first.Reserve.Length==0,
            "unlisted furnishings stay put");
        var normal=housing with{Quality=RetrievalQuality.NqOnly};
        var high=housing with{Quality=RetrievalQuality.HqOnly};
        Check(Count(Build([normal]).Items,chair)==4 && Count(Build([normal]).Items,chair,true)==0,
            "NQ shortage does not consume HQ");
        Check(Build([high]).Items.Single()==new DeliveryItem(chair,true,6),"HQ only and absent lamp");
        Check(Build([housing],stock:[]).Items.Length==0,"empty bags");
        var all=Build([housing],all:true);
        Check(Count(all.Items,chair)==4 && Count(all.Items,chair,true)==8 && Count(all.Items,lamp)==9,
            "all matching copies ignores plan quantities");
        var small=normal with{Name="Smaller",Items=[new(lamp,"Lamp",1)]};
        var duplicate=Build([normal,small,normal]);
        Check(Count(duplicate.Items,lamp)==4 && duplicate.Items.Length==2,"overlap uses maximum rather than sum");
        Check(Count(Build([normal,high]).Items,chair,true)==6,"separate quality requests survive a merge");
        var overlap=Build([housing,high with{Multiplier=1}]);
        Check(Count(overlap.Items,chair)==3 && Count(overlap.Items,chair,true)==3,
            "specific HQ requests contribute to the Any target");
        var protectedGear=DeliveryOrganizerPolicy.Build([housing],true,bags,Category,id=>id==chair,_=>0);
        Check(protectedGear.Items.Single().ItemId==lamp,"protected gear is never offered");

        var category=new RetrievalPreset("Housing category",[],Multiplier:2,SendCategories:[furniture],
            CategoryWithdrawQuantity:3);
        var bulk=Build([category]);
        Check(Count(bulk.Items,chair)==4 && Count(bulk.Items,chair,true)==2 && Count(bulk.Items,lamp)==6 &&
            Count(bulk.Items,rug)==5 && Count(bulk.Items,wood)==0,"category-only quantity and multiplier");
        var filtered=housing with{SendCategories=[material],FilterPlanCategories=true};
        Check(Build([filtered]).Items.Length==0,"empty category intersection never expands the list");
        Check(Build([filtered with{FilterPlanCategories=false}]).Items.Length==3,"disabled category filter");
        var limited=Build([housing with{SendCategories=[furniture],FilterPlanCategories=true}],true);
        Check(Count(limited.Items,rug)==0,"explicit plan and category cannot introduce unrelated stock");

        var keep=new RetrievalPreset("Keep three",[new(chair,"Chair",1)],Quality:RetrievalQuality.HqOnly,
            Entrust:new(new(){[chair]=3},[],[]));
        var guarded=Build([keep],garden:1);
        Check(guarded.Items.Single()==new DeliveryItem(chair,true,5),"Entrust sends surplus above Keep");
        Check(guarded.Reserve.Single()==new DeliveryItem(chair,true,2),"reserve excludes garden overlap");
        var gardenFirst=Build([keep],garden:5);
        Check(gardenFirst.Items.Single().Quantity==3 && gardenFirst.Reserve.Length==0,"higher garden reserve wins");
        Check(Build([keep],garden:8).Items.Length==0,"fully reserved stock");
        var stronger=keep with{Name="Stronger",Entrust=new(new(){[chair]=5},[],[])};
        var mixed=Build([keep,high,stronger],garden:1);
        Check(mixed.Items.Single()==new DeliveryItem(chair,true,3) &&
            mixed.Reserve.Single()==new DeliveryItem(chair,true,4),"strongest keep wins across plans");
        Check(DeliveryOrganizerPolicy.Reserves([new(guarded.Items,guarded.Reserve),new(mixed.Items,mixed.Reserve)])
            .Single()==new DeliveryItem(chair,true,4),"round supply groups do not double charge a shared reserve");
        var protect=new RetrievalPreset("Protect chair",[new(lamp,"Lamp",1)],Entrust:new([],[],[chair]));
        Check(Build([housing,protect],true).Items.All(i=>i.ItemId!=chair),"global protected IDs exclude both qualities");
        var categoryKeep=category with{Entrust=new([],new(){[furniture]=2},[]),Quality=RetrievalQuality.NqOnly};
        var surplus=Build([categoryKeep]);
        Check(Count(surplus.Items,chair)==2 && Count(surplus.Items,lamp)==7 && Count(surplus.Items,rug)==3 &&
            Count(surplus.Items,wood)==0,"category Keep on independently matched types");

        // A list refresh or an edited local plan cannot mutate an agreed manifest.
        housing.Items[0]=new(chair,"Chair",1);
        keep.Entrust!.Keep[chair]=6;
        Check(Count(first.Items,chair,true)==2 && Count(Build([housing]).Items,chair,true)==0,
            "editing a quantity affects only the next draft");
        Check(guarded.Items.Single().Quantity==5 && guarded.Reserve.Single().Quantity==2 &&
            Build([keep]).Items.Single().Quantity==2,"editing a reserve leaves the posted snapshot alone");

        // Supply rounds, including the second carrier, use a single budget.
        var manifest=guarded.Items;
        var reserve=guarded.Reserve;
        DeliveryRoundStop Stop(string name,DeliveryItem[] items)=>new(name,items,false);
        ManualDeliveryStock Stock(int amount)=>new(key=>key==hq?new DeliveryCopies(amount,amount):new DeliveryCopies(0,0),
            _=>1,(_,_)=>0);
        var individual=Stock(7).Allocate([Stop("one",manifest)],false,protectedStock:reserve);
        Check(individual.Single().Items.Single().Quantity==4 && manifest.Single().Quantity==5,
            "individual live allocation shrinks without editing the selected amount");
        var live=DeliveryAvailability.Offer(manifest,[new(0,0,chair,true,6,99,true),new(0,1,chair,true,2,99,false)],
            _=>1,reserve);
        Check(live.Single().Quantity==3,"live offer excludes non-tradable copies and both reserves");
        var route=Stock(10).Allocate([Stop("a",manifest),Stop("b",manifest),Stop("c",manifest)],false,protectedStock:reserve);
        Check(route.Length==2 && route[0].Items.Single().Quantity==5 && route[1].Items.Single().Quantity==2,
            "multiple recipients share unreserved stock and skip empty visits");
        var topup=new ManualDeliveryStock(_=>new DeliveryCopies(9,9),_=>1,(id,_)=>id=="a"?3:0)
            .Allocate([Stop("a",manifest),Stop("b",manifest)],true,protectedStock:reserve);
        Check(topup[0].Items.Single().Quantity==5 && topup[1].Items.Single().Quantity==4,
            "top-up spends only the first recipient's gap");
        var relay=Stock(10).Relay("main","alt",[Stop("away",manifest)],[Stop("home",manifest)],false,
            _=>new DeliveryCopies(0,0),sourceReserve:reserve);
        Check(relay.SourceReserve.SequenceEqual(reserve) && relay.Stops[0].Items.Single().Quantity==5 &&
            relay.Stops[^1].Recipient=="alt" && relay.Stops[^1].Items.Single().Quantity==2 &&
            relay.Returns.Single().Items.Single().Quantity==2,"relay honours source Keep after direct allocation");

        var large=new RetrievalPreset("Many",Enumerable.Range(2000,3250)
            .Select(i=>new RetrievalEntry((uint)i,"Item "+i,1)).ToArray());
        var matches=large.Items.Take(100).ToDictionary(i=>new TradeItemKey(i.ItemId,false),_=>1);
        Check(Build([large],stock:matches).Items.Length==100,"large catalog accepted when exactly 100 rows match");
        matches[new(2100,false)]=1;
        Refused(()=>Build([large],stock:matches),"101 matches cannot silently truncate");
        matches.Remove(new(2100,false));
        matches[new(2000,true)]=1;
        Refused(()=>Build([large],all:true,stock:matches),"HQ and NQ count as separate wire rows");
        var many=Enumerable.Range(1,26).Select(i=>small with{Name="List "+i}).ToArray();
        Check(Build(many[..25]).Items.Single().Quantity==2,"25 plans can overlap");
        Refused(()=>Build(many),"26 selected plans");
        Refused(()=>Build([]),"no plans");
        Refused(()=>Build([new("Empty",[])]),"empty plan cannot match everything");
        Refused(()=>Build([small with{Multiplier=int.MaxValue}]),"invalid multiplier");
        var max=new RetrievalPreset("Large amount",[new(chair,"Chair",1_000_000)]);
        Check(Build([max],stock:new(){[nq]=999_999}).Items.Single().Quantity==999_999,
            "request limited by actual stock before applying the wire cap");
        Refused(()=>Build([max],stock:new(){[nq]=1_000_000}),"million-unit wire row cannot be submitted");

        // Same-name local and shared selections follow their independent IDs.
        string owner=PlanLibrary.Hash("publisher"),viewer=PlanLibrary.Hash("reader"),scope="paired";
        string planId=Guid.NewGuid().ToString("N");
        var local=new RetrievalPreset("Housing",[new(lamp,"Lamp",1)],PlanId:planId);
        var remote=new RetrievalPreset("Housing",[new(chair,"Chair",2)]);
        var entry=new LibraryEntry(owner,"plan",planId,remote.Name,"Sir",PlanLibrary.Hash("one"),1);
        var shared=new LinkedPlanIndex();
        shared.Update([entry],viewer);
        var row=shared.Rows.Single();
        Check(shared.Needed(null,null,[],[row.Key])==row.Read,"selected delivery can load without touching collection");
        var choice=new DeliveryOrganizerChoice([new(planId,local.Name),new(row.Key,row.Label,scope)]);
        RetrievalPreset[] Resolve()=>DeliveryOrganizerPolicy.Resolve(choice,[local],shared,scope);
        Refused(()=>Resolve(),"a pending shared plan blocks a partial draft");
        Check(shared.Resolve(row.Read,remote,"") && Resolve().SequenceEqual(new[]{local,remote}),
            "same name does not cross publisher boundaries");
        Refused(()=>DeliveryOrganizerPolicy.Resolve(choice,[local],shared,"other"),"pairing changed");
        Refused(()=>DeliveryOrganizerPolicy.Resolve(choice,[local,local],shared,scope),"ambiguous local plan ID");
        Refused(()=>DeliveryOrganizerPolicy.Resolve(choice,[],shared,scope),"missing local selection");
        var pinned=Build(Resolve());
        shared.Update([entry with{Name="Furniture",Hash=PlanLibrary.Hash("two"),Updated=2}],viewer);
        Refused(()=>Resolve(),"new revision cannot reuse the old cached payload");
        Check(shared.Resolve(shared.Rows.Single().Read,remote with{Name="Furniture",Multiplier=2},"") &&
            Count(Build(Resolve()).Items,chair)==4 && Count(pinned.Items,chair)==2,
            "renaming and editing a shared plan updates the draft only");
        shared.Clear();
        Refused(()=>Resolve(),"disconnected shared plan does not fall back to local");
        var restored=System.Text.Json.JsonSerializer.Deserialize<DeliveryOrganizerChoice>(
            System.Text.Json.JsonSerializer.Serialize(choice with{AllCopies=true}));
        Check(restored is {AllCopies:true} && restored.Links.SequenceEqual(choice.Links),"delivery drafts preserve IDs and mode");
        var index=new DeliveryBagIndex();
        var stamp=DateTimeOffset.UtcNow;
        index.Observe("supplier","bag:0",stamp,[chair,lamp],[
            new StorageStack(chair,4,true,"Chair",[new(1,1,true,false),new(2,3,false,true)]),
            new StorageStack(lamp,2,false,"Lamp")]);
        Check(index.RecordedTradeStock("supplier")==null,"a partial recorded inventory is not an empty bag");
        for(int i=1;i<4;i++)index.Observe("supplier","bag:"+i,stamp,[],[]);
        Check(index.RecordedTradeStock("supplier") is {Count:1} recorded && recorded[hq]==3,
            "mixed bound and tradable HQ copies retain their actual IDs");
        Check(index.RecordedTradeStock("other")==null,"no cross-supplier fallback");
        var floor=new DeliveryKeep(chair,true,4);
        var adjusted=DeliveryOrganizerPolicy.LiveReserve([floor],null,_=>1);
        Check(adjusted.Single()==new DeliveryItem(chair,true,3),"honour saved Keep when gardening needs decline");
        Check(DeliveryOrganizerPolicy.LiveReserve([floor],null,_=>5).Length==0,"do not double reserve garden stock");
        Check(DeliveryOrganizerPolicy.LiveReserve([floor],[new(chair,true,6)],_=>0).Single().Quantity==6,
            "relay protection remains intact");
        var target=new RetrievalPreset("Ten chairs",[new(chair,"Chair",10)]);
        Dictionary<TradeItemKey,int> three=new(){[nq]=3};
        DeliveryOrganizerLoad Load(RetrievalPreset plan,Dictionary<TradeItemKey,int> available)=>
            DeliveryOrganizerPolicy.Build([plan],false,available,Category,_=>false,_=>0);
        DeliveryRoundStop Planned(string recipient,DeliveryOrganizerLoad load)=>
            new(recipient,load.Items,false){Organizer=load};
        ManualDeliveryStock Pool(Dictionary<TradeItemKey,int> available,int ownedNq=0,int ownedHq=0)=>
            new(k=>new DeliveryCopies(available.GetValueOrDefault(k),available.GetValueOrDefault(k)),
                _=>0,(_,key)=>key.Hq?ownedHq:ownedNq);
        var top=Load(target,three);
        var shortTop=Pool(three,7).Allocate([Planned("a",top)],true).Single();
        Check(shortTop.Organizer==null && shortTop.Items.Single().Quantity==10,
            "having three to add to seven reaches a target of ten");
        Check(Pool(three,6).Allocate([Planned("a",top)],true).Single().Items.Single().Quantity==9,
            "a smaller supply than the gap shrinks only the top-up");
        var mixedTop=Pool(three,1,7).Allocate([Planned("a",top)],true).Single();
        Check(Count(mixedTop.Items,chair)==3 && Count(mixedTop.Items,chair,true)==7,
            "Any deducts both qualities from the recipient gap");
        var four=Load(target with{Items=[new(chair,"Chair",4)]},bags);
        var multi=Pool(bags).Allocate([Planned("first",four),Planned("second",four)],false);
        Check(multi.Length==2 && multi[0].Items.Single()==new DeliveryItem(chair,false,4) &&
            multi[1].Items.Single()==new DeliveryItem(chair,true,4),"later recipients can use remaining HQ for Any");
        Check(!System.Text.Json.JsonSerializer.Serialize(Planned("a",four)).Contains("Organizer"),
            "wire stop cannot reveal plan details");
        var strict=Load(target with{Quality=RetrievalQuality.NqOnly},three);
        Check(Pool(three,7,12).Allocate([Planned("a",strict)],true).Single().Items.Single()==new DeliveryItem(chair,false,10),
            "NQ only ignores the recipient's HQ copies");
        Console.WriteLine($"PASS Delivery Organizer · {checks} checks");
    }
}
