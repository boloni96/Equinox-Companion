using System.IO.Compression;
using System.Text.Json;
using EquinoxCompanion;

internal static class VentureReceiptTests
{
    private static void Check(bool ok,string why)
    {
        if(!ok)throw new InvalidOperationException("Venture receipts · "+why);
    }

    [System.Runtime.CompilerServices.ModuleInitializer]
    internal static void Run()
    {
        var s=new VentureSupplies();
        var c=new SharedCharacter("c","Example","World","DC","Region","MAIN",[],ContentId:"7");
        s.BeginReview("c","Vendor",true);
        s.PendingPurchases["c"]=new("7",123,650,1650,1,100,true);
        s.GearBills["c"]=new(0,90);
        var copy=s.Copy();
        Check(s.SplitPreparation([c],_=>false,_=>true).Ready.Single()==c &&
            s.SplitPreparation([c],_=>false,_=>false).Held.Single()==c,"check only recoverable holds before filtering");
        bool Confirm(string owner,long gil,int count)=>VentureReceiptPolicy.Confirm(s,"c",owner,110,gil,count);
        Check(!Confirm("8",1000,2) && !Confirm("7",1001,2) && !Confirm("7",1000,1) &&
            !Confirm("7",1000,3) && !Confirm("7",1000,-1),"owner, wallet, count and incomplete stock");
        s.PendingFits["c"]="other move";
        Check(!Confirm("7",1000,2),"unverified fit stays blocked");
        s.PendingFits.Clear();
        Check(Confirm("7",1000,2) && !Confirm("7",1000,2) && !s.Review.Contains("c") &&
            !s.PendingPurchases.ContainsKey("c") && s.GearBills["c"].Spent==740,"same-day bill charged once");
        copy.GearBills["c"]=new(1,50);
        Check(VentureReceiptPolicy.Confirm(copy,"c","7",87000,1000,2) && copy.GearBills["c"].Spent==50,
            "old purchase does not count against today's gil");
        s.BeginReview("c","Other transaction");
        Check(!VentureReceiptPolicy.Legacy(s,"c") && !Confirm("7",1000,2),"unrelated review cannot clear");
        s.EndReview("c");
        s.Review.Add("c");
        Check(VentureReceiptPolicy.Legacy(s,"c"),"legacy holds require separate proof");

        // Synthetic export with one accepted prompt and one storage addition.
        var click=new DateTimeOffset(2026,1,1,10,0,0,TimeSpan.Zero);
        var failed=click.ToUnixTimeSeconds()+35;
        object View(int delta,bool added)=>new{kind="storage.observed",at=click.AddSeconds(delta),
            actor=new{contentId="7",name="Example"},
            storage=new{key="bag:3201",items=added?new[]{101,123}:new[]{101},
                stacks=new[]{new{itemId=123,quantity=1,hq=false,bound=false,positions=new[]{new{slot=7}}}}}};
        string Report(int choice,bool added)=>JsonSerializer.Serialize(new{
            pluginVersion="0.5.1.840",
            autoVentures=new{history=new[]{new{at=failed,character="Example",message=VentureReceiptPolicy.Timeout}}},
            travelPrompts=new{records=new[]{new{kind="Menu callback",at=click,
                detail=new{addon="SelectYesno",values=new[]{new{value=choice}},
                    menu=new{values=new[]{new{text="Purchase 1 plain cap for 650 gil?"}}}}}}},
            observedDetails=new[]{View(-720,false),View(6,added)}});
        PriorGearPurchase? Read(int choice,bool added,string owner="7")
        {
            using var doc=JsonDocument.Parse(Report(choice,added));
            return VentureReceiptPolicy.Read(doc.RootElement,owner,"Example",failed);
        }
        Check(Read(1,true)==null && Read(0,false)==null && Read(0,true,"8")==null,"cancelled, no addition or wrong owner");
        string path=Directory.CreateTempSubdirectory("venture-receipt-").FullName;
        try
        {
            string stem="equinox-test-20260101-100044Z-v0.5.1.840-example";
            using(var zip=ZipFile.Open(Path.Combine(path,stem+".zip"),ZipArchiveMode.Create))
            using(var output=new StreamWriter(zip.CreateEntry(stem+".json").Open()))output.Write(Report(0,true));
            var prior=VentureReceiptPolicy.Find(path,"7","Example",failed);
            Check(prior?.Item==123 && prior.Bag==3201 && prior.Slot==6 && VentureGearPolicy.Prompt(prior.Prompt,"Plain Cap",650) &&
                !VentureGearPolicy.Prompt(prior.Prompt,"Plain Cap",651) &&
                !VentureGearPolicy.Prompt(prior.Prompt,"Heavy Cap",650),"matched prior report, exact item and price");
            Check(VentureReceiptPolicy.Find(path,"7","Example",failed+1)==null,"unrelated timeout");
        }
        finally{Directory.Delete(path,true);}

        var before=new Dictionary<(int Bag,int Slot),uint>{[(0,12)]=0,[(3203,4)]=0,[(3203,2)]=44};
        var after=new Dictionary<(int Bag,int Slot),uint>(before){[(3203,4)]=123};
        Check(VentureReceiptPolicy.NewReward(before,after,123,out var dest) && dest==(3203,4),"last free armoury slot");
        after[(0,12)]=123;
        Check(!VentureReceiptPolicy.NewReward(before,after,123,out _),"duplicate across locations");
        after[(3203,4)]=0;
        Check(VentureReceiptPolicy.NewReward(before,after,123,out dest) && dest==(0,12),"ordinary inventory");
        before[(3203,4)]=123;
        Check(!VentureReceiptPolicy.NewReward(before,after,123,out _),"moving a copy is not new loot");
        var bags=new SupplySettings(BagGear:true);
        var chest=bags with{ArmouryRewards=true};
        Check(!VentureReceiptPolicy.EligibleSource(bags,3201,true) && !VentureReceiptPolicy.EligibleSource(chest,3201,false) &&
            VentureReceiptPolicy.EligibleSource(chest,3201,true) && VentureReceiptPolicy.EligibleSource(bags,0,false) &&
            !VentureReceiptPolicy.EligibleSource(chest,1000,true),"separate armoury permission and verified receipts only");
        var manualArmoury=new SupplySettings{ManualArmoury=true};
        Check(VentureReceiptPolicy.EligibleSource(manualArmoury,3201,false) &&
            !VentureReceiptPolicy.EligibleSource(manualArmoury,3201,true) &&
            !VentureReceiptPolicy.EligibleSource(manualArmoury,0,false) &&
            !VentureReceiptPolicy.EligibleSource(manualArmoury,1000,false),"manual Armoury permission isolated from venture rewards and bags");
        Check(VentureReceiptPolicy.FilterIndex(["Chest","Sets","All"],"Sets")==1 &&
            VentureReceiptPolicy.FilterIndex(["All","Chest","Sets"],"Sets")==2 &&
            VentureReceiptPolicy.FilterIndex(["All","Chest","Unknown"],"Sets")==-1 &&
            VentureReceiptPolicy.FilterIndex(["All","Sets","Sets"],"Sets")==-1,"gear set filter follows labels and rejects ambiguity");
        StorageDetails Tab(bool added,int position=7,bool bound=false)
        {
            var stacks=new List<StorageStack>{new(10,1,false,"Existing",[new(1,1,false)],false)};
            if(added)stacks.Add(new(123,1,false,"Example piece",[new(position,1,bound)],bound));
            return new("bag:3208","Armoury",stacks.Select(x=>x.ItemId).ToArray(),stacks.ToArray());
        }
        var at=click.ToUnixTimeSeconds();
        SyncEvent Snapshot(int seconds,StorageDetails storage,string owner="7")=>new("event","storage.observed",
            click.AddSeconds(seconds),new(owner,"Example",1,1),null,Storage:storage);
        var first=Snapshot(-650,Tab(false));
        var added=Snapshot(3,Tab(true));
        var later=Snapshot(500,Tab(true));
        var receipt=new VentureLog(at,"Example","Helper · 1 × Example piece",123,1);
        var sent=new VentureLog(at-3700,"Example","Helper · sent for Quick Exploration · Returns in 1h");
        var inventory=new Dictionary<(int Bag,int Slot),uint>{[(3208,6)]=123};
        SupplyStamp[] Recover(SyncEvent[] events,long through=0,long elapsed=42000)=>
            VentureReceiptPolicy.RecoverRewards("7","Example",[new("id","Helper",1,100,0,0)],
                [receipt,sent],events,inventory,through,at+elapsed,"Quick Exploration");
        Check(Recover([first,added,later]).Single()==new SupplyStamp(123,3208,6,at,true,"Helper"),
            "late reward from matching history keeps original time and converts one-based slot");
        var tracked=new SupplyStamp(123,3208,6,at,true,"Helper");
        var approved=new SupplyPiece(123,3208,6,"",tracked,false);
        Check(approved.Automatic && approved.Approves(approved with{Index=2,Seals=100}) &&
              !approved.Approves(approved with{Receipt=tracked with{At=at+1}}) &&
              !approved.Approves(approved with{Receipt=null}) &&
              !approved.Approves(approved with{Block="Expert Delivery exclusion"}),"approval binds to the original reward");
        var manual=new SupplyPiece(123,0,1,"",null,false);
        Check(!manual.Automatic && manual.Approves(manual) && !manual.Approves(approved) &&
            !(approved with{Block="Excluded"}).Automatic && !(approved with{Slot=5}).Automatic,
            "manual permission cannot add outside gear to an automatic trip");

        // Once selected, the row renderer disappears. A fresh inventory preview
        // has no row index or officer quote. Only the original drop may pass.
        var trousers=new SupplyPiece(17400,3205,3,"",new(17400,3205,3,at,true),false);
        var row=trousers with{Index=2,Seals=1240};
        string? Block(SupplyPiece current,int balance=36,int cap=80000,bool filtered=true)=>
            VentureReceiptPolicy.DeliveryBlock(row,filtered,[trousers],true,[current],36,balance,cap);
        const string name="Filibuster's Trousers of Striking";
        Check(Block(trousers)==null && VentureReceiptPolicy.DeliveryName(name,["Expert Delivery"," "+name+" ","1240"]),
            "verified selection survives a hidden list");
        Check(!VentureReceiptPolicy.DeliveryName(name,["Filibuster's Trousers of Aiming","1240"]) &&
            !VentureReceiptPolicy.DeliveryName("",[""]) && !VentureReceiptPolicy.DeliveryName(name,[]),
            "reject a different or unreadable reward");
        const string rapier="Vanguard Rapier "; // English item sheet, 42389
        Check(VentureReceiptPolicy.DeliveryName(rapier,["Vanguard Rapier"]) &&
            VentureReceiptPolicy.DeliveryName(rapier,["Vanguard Rapier "],"Vanguard Rapier") &&
            VentureReceiptPolicy.DeliveryName(rapier,["Vanguard\nRapier"],rapier),
            "Vanguard Rapier matches the officer row and reward dialog despite sheet padding");
        Check(!VentureReceiptPolicy.DeliveryName(rapier,["Vanguard Rapier"],"Vanguard Blade") &&
            !VentureReceiptPolicy.DeliveryName(rapier,["Vanguard  Rapier"],rapier) &&
            !VentureReceiptPolicy.DeliveryName(rapier,["Vanguard rapier"],rapier) &&
            !VentureReceiptPolicy.DeliveryName(rapier,["Vanguard Rapier Replica"],rapier) &&
            !VentureReceiptPolicy.DeliveryName(" ",[" "]," "),
            "sheet padding never permits a partial, different or blank item name");
        const string coat="Augmented Lost Allagan Coat of Striking";
        const string label="Augmented Lost Allagan Coat of \r\nStriking";
        Check(VentureReceiptPolicy.DeliveryName(coat,["Reward",label,"Expert Delivery"],coat) &&
            VentureReceiptPolicy.DeliveryName(coat,[coat.Replace(" Coat ","\nCoat\n")]) &&
            VentureReceiptPolicy.DeliveryName(coat,[coat.Replace(" of ","\r of ")],coat),
            "wrapped officer reward label matches the full item name");
        Check(!VentureReceiptPolicy.DeliveryName(coat,[label],coat.Replace("Striking","Aiming")) &&
            !VentureReceiptPolicy.DeliveryName(coat,["Augmented Lost Allagan Coat of","Striking"],coat) &&
            !VentureReceiptPolicy.DeliveryName(coat,[label.Replace("Striking","Strik\ning")],coat) &&
            !VentureReceiptPolicy.DeliveryName(coat,[label+" Replica"],coat) &&
            !VentureReceiptPolicy.DeliveryName(coat,[label.Replace("Coat","Coats")],coat) &&
            !VentureReceiptPolicy.DeliveryName(coat,[label.Replace("Striking","Aiming")],coat) &&
            !VentureReceiptPolicy.DeliveryName(coat,[],coat) &&
            !VentureReceiptPolicy.DeliveryName(coat,[label],""),
            "reject conflicting, unreadable, split and different rewards even with a matching raw name");
        Console.WriteLine("PASS 936 Expert Delivery · wrapped reward label, exact full name and conflicting item guards");
        Check(Block(trousers,filtered:false)!=null && Block(trousers,balance:37)!=null &&
            Block(trousers,cap:1800)!=null && Block(trousers with{Slot=5})!=null &&
            Block(trousers with{Block="Protected"})!=null && Block(trousers with{Receipt=null})!=null &&
            Block(trousers with{Receipt=trousers.Receipt! with{At=at+1}})!=null &&
            VentureReceiptPolicy.DeliveryBlock(row,true,[trousers],true,[],36,36,80000)!=null &&
            VentureReceiptPolicy.DeliveryBlock(row,true,[trousers],true,[trousers,trousers],36,36,80000)!=null &&
            VentureReceiptPolicy.DeliveryBlock(row,true,[manual],true,[trousers],36,36,80000)!=null,
            "filter, balance, cap, slot, exclusions, receipt, gear sets, duplicates and original approval");
        var bagRow=manual with{Index=0,Seals=100};
        Check(VentureReceiptPolicy.DeliveryBlock(bagRow,true,[manual],true,[manual],36,36,80000)!=null &&
            VentureReceiptPolicy.DeliveryBlock(bagRow,true,[manual],false,[manual],36,36,80000)==null,
            "other bag gear stays manual at confirmation");
        var removed=new Dictionary<(int Bag,int Slot),uint>{[(3205,3)]=0};
        Check(!VentureReceiptPolicy.DeliveryReceived(row,36,1276,true,removed) &&
            !VentureReceiptPolicy.DeliveryReceived(row,36,36,false,removed) &&
            !VentureReceiptPolicy.DeliveryReceived(row,36,1276,false,null) &&
            !VentureReceiptPolicy.DeliveryReceived(row,36,1276,false,new(){[(3205,3)]=17400}) &&
            !VentureReceiptPolicy.DeliveryReceived(row,36,1276,false,new(){[(3205,3)]=0,[(0,5)]=17400}) &&
            VentureReceiptPolicy.DeliveryReceived(row,36,1276,false,removed),
            "wait for dialog closure, item removal and credited seals together");
        Console.WriteLine("PASS Expert Delivery confirmation with hidden list, live protections and seal receipt");
        var legacy=JsonSerializer.Deserialize<SupplyStamp>("""{"Item":123,"Bag":3208,"Slot":6,"At":12,"Quick":true}""")!;
        Check(!legacy.Retired && VentureReceiptPolicy.RewardRetainer(legacy with{At=at},"Example",[receipt])=="Helper" &&
            VentureReceiptPolicy.RewardRetainer(legacy with{At=at},"Other",[receipt])=="","restore labels only for matching history");
        CheckLongLivedRewards(tracked,approved,inventory);
        var trackedList=new List<SupplyStamp>{tracked};
        Check(!VentureReceiptPolicy.Reconcile(trackedList,inventory,at+1),"unchanged reward stays valid");
        Check(VentureReceiptPolicy.Reconcile(trackedList,[],at+2) && trackedList.Single().Retired &&
            !VentureReceiptPolicy.Reconcile(trackedList,inventory,at+3) && trackedList.Single().Retired,
            "an observed empty slot cannot pass a receipt on to another copy");
        trackedList[0]=tracked;
        Check(VentureReceiptPolicy.Reconcile(trackedList,new(){[(0,1)]=123,[(3208,6)]=123},at+4) &&
            trackedList.Single().Retired && !(approved with{Receipt=trackedList[0]}).Automatic,
            "a duplicate from another source retires the old receipt");
        Check(VentureReceiptPolicy.Reconcile(trackedList,inventory,at+86401) && trackedList.Count==0,
            "retired markers can be pruned once history reconstruction closes");
        Console.WriteLine("PASS venture source isolation, retainer labels, invalidated receipts and hand-in rechecks");
        Check(Recover([first,added,later],at).Length==0 && Recover([first,added,later],0,86401).Length==0,
            "only recent unverified returns may be reconstructed from logs");
        Check(Recover([first,Snapshot(15,Tab(true))]).Length==0 && Recover([added,later]).Length==0 &&
            Recover([first,Snapshot(4,Tab(true),"8")]).Length==0 && Recover([first,Snapshot(3,Tab(true,7,true))]).Length==0,
            "reject late item, missing before image, wrong owner and bound item");
        Check(Recover([first,added,Snapshot(15,Tab(true,9)),later]).Length==0 &&
            Recover([first,added,Snapshot(5,Tab(true) with{Key="bag:0"})]).Length==0,"moves or conflicting copies stay protected");
        inventory[(0,1)]=123;
        Check(Recover([first,added]).Length==0,"duplicate copy today stays protected");
        inventory.Remove((0,1));
        Check(VentureReceiptPolicy.HistoricalPurchase([(at-700,Tab(false)),(at+5,Tab(true)),(at+400,Tab(true))],failed)
            is {Item:123,Bag:3208,Slot:6,FromHistory:true},"vendor timeout corroborated in later stock");
        Check(VentureReceiptPolicy.HistoricalPurchase([(at-700,Tab(false)),(at+5,Tab(true))],failed)==null &&
            VentureReceiptPolicy.HistoricalPurchase([(at-700,Tab(false)),(at+5,Tab(true)),(at+6,Tab(true)),(at+400,Tab(true))],failed)==null,
            "no fallback on incomplete or conflicting vendor history");
        var dir=Directory.CreateTempSubdirectory("venture-retry-").FullName;
        try
        {
            var stem="equinox-test-20260101-110000Z-v0.5.1.842-example";
            var evidence=JsonSerializer.Serialize(new{pluginVersion="0.5.1.842",autoVentures=new{
                history=new[]{new{character="Example",at=failed,message=VentureReceiptPolicy.Timeout}}},
                observedDetails=new[]{first,added,later}},JsonSerializerOptions.Web);
            using(var zip=ZipFile.Open(Path.Combine(dir,stem+".zip"),ZipArchiveMode.Create))
            using(var stream=new StreamWriter(zip.CreateEntry(stem+".json").Open()))stream.Write(evidence);
            Check(VentureReceiptPolicy.Find(dir,"7","Example",failed) is {Slot:6,FromHistory:true} &&
                VentureReceiptPolicy.Find(dir,"8","Example",failed)==null,"later reports require matching timeout and owner");
        }
        finally{Directory.Delete(dir,true);}
        Console.WriteLine("PASS verified Armoury history, stale reward exclusions and retry from a later vendor report");
        CheckCancellation();
        Console.WriteLine("PASS automatic vendor receipts, protected Armoury rewards and Expert Delivery filter");
    }

    private static void CheckLongLivedRewards(SupplyStamp stamp,SupplyPiece gear,
        Dictionary<(int Bag,int Slot),uint> inventory)
    {
        var bag=new SupplyStamp(789,0,2,stamp.At-5,false,"Miner");
        var original=new VentureSupplies();
        original.Loot["owner"]=[stamp,bag];
        var state=JsonSerializer.Deserialize<VentureSupplies>(JsonSerializer.Serialize(original.Copy()))!;
        var pending=state.Loot["owner"];
        var slots=new Dictionary<(int Bag,int Slot),uint>(inventory){[(0,2)]=789};
        long later=stamp.At+90*86400;
        foreach(long time in new[]{stamp.At+86400,stamp.At+86401,stamp.At+7*86400,later})
        {
            Check(!VentureReceiptPolicy.Reconcile(pending,slots,time) &&
                VentureReceiptPolicy.Matches(pending.Single(x=>x.Item==123),123,3208,6,time) &&
                VentureReceiptPolicy.Matches(pending.Single(x=>x.Item==789),789,0,2,time),
                "loaded bag and Armoury receipts survive idle days without reward history");
        }
        var old=gear with{Receipt=pending.Single(x=>x.Item==123)};
        var protectedGear=old with{Block="Keep first copy",StoreReward=true};
        var sale=old with{Market=true,PriceCandidate=true,Block="Above market ceiling"};
        var settings=new SupplySettings(ArmouryRewards:true,SaleLimit:25000);
        Check(!protectedGear.Automatic && VentureRewardPolicy.InRun(protectedGear,[gear]) &&
            !VentureRewardPolicy.Candidate(protectedGear,settings) && VentureRewardPolicy.Candidate(sale,settings) &&
            old.Automatic && gear.Approves(old),"a long wait preserves the drop and still requires live safety checks");
        Check(!VentureReceiptPolicy.Matches(stamp,123,3208,7,later) &&
            !VentureReceiptPolicy.Matches(stamp,123,0,6,later) &&
            !VentureReceiptPolicy.Matches(stamp,123,3208,6,stamp.At-1) &&
            !VentureReceiptPolicy.Matches(stamp with{At=0},123,3208,6,later),
            "invalid times and foreign slots never qualify");
        Check(!VentureReceiptPolicy.Retire(pending,old with{Receipt=stamp with{At=later}}) &&
            VentureReceiptPolicy.Retire(pending,protectedGear) && !VentureReceiptPolicy.Retire(pending,protectedGear) &&
            !VentureReceiptPolicy.Matches(pending[0],123,3208,6,later) && original.Loot["owner"][0]==stamp,
            "only the selected storage receipt can be consumed, once");
        Check(VentureReceiptPolicy.Reconcile(pending,slots,later) && pending.Single()==bag,
            "a replacement cannot inherit a processed receipt");
        foreach(var change in new Dictionary<(int Bag,int Slot),uint>[]{
            new(),new(){[(0,3)]=789},new(){[(0,2)]=456},new(){[(0,2)]=789,[(1,4)]=789}})
        {
            var check=new List<SupplyStamp>{bag};
            Check(VentureReceiptPolicy.Reconcile(check,change,later) &&
                !check.Any(r=>!r.Retired),"old missing, moved, replaced or duplicated gear loses approval");
            VentureReceiptPolicy.Reconcile(check,slots,later+1);
            Check(!check.Any(r=>!r.Retired),"no approval from a reused slot");
        }
        Console.WriteLine("PASS persistent venture rewards, storage receipts and old gear protection");
    }

    private static void CheckCancellation()
    {
        var opened=new DateTimeOffset(2026,1,1,10,59,20,TimeSpan.Zero);
        var pending=new VenturePurchase("7",2519,71,1000,1,opened.ToUnixTimeSeconds(),true);
        var bow=pending with{Item=1889,Price=89};
        JsonElement PriceReport(int button=-1,int quantity=1,bool closed=true,bool duplicate=true,
            bool otherOrder=false,bool gap=false,bool confirm=false,string question="Purchase 1 weathered shortbow for 89 gil?")
        {
            var menu=new{truncated=false,values=new[]{new{index=0,text=question},
                new{index=1,text="OK"},new{index=2,text="Cancel"}}};
            var records=new List<object>();
            int seq=8;
            void Add(int ms,string kind,object detail)=>records.Add(new{sequence=++seq,at=opened.AddMilliseconds(ms),kind,detail});
            Add(-5000,"Travel identity changed",new{loaded=true,character=7});
            var order=new{item=1889,price=89,vendor=42,row=15,quantity};
            Add(649,"Retainer gil order",order);
            const string addon="SelectYesno";
            Add(864,"Menu opened",new{addon,menu});
            Add(949,"UI lifecycle",new{addon,eventType="PostSetup",menu});
            Add(1008,"Venture window",new{phase="Gear/Receipt",item=1889,price=89});
            if(gap)seq++;
            Add(1010,"Retainer vendor waiting",new{reason="shop selection changed"});
            Add(1645,"Menu changed",new{addon,menu});
            if(otherOrder)Add(1800,"Retainer gil order",order);
            if(confirm)Add(1900,"Verified vendor prompt",new{step="Price"});
            var callback=new{addon,menu,source="game or other input",values=new[]{new{type="Int",value=button}}};
            Add(507737,"Menu callback",callback);
            if(duplicate)Add(507737,"Menu callback",callback);
            Add(507882,"UI lifecycle",new{addon,eventType="PreFinalize"});
            if(closed)Add(508103,"Menu closed",new{addon});
            return JsonSerializer.SerializeToElement(new{pluginVersion="0.5.1.868",autoVentures=new{
                history=new[]{new{character="Example",at=bow.At+35,message=VentureReceiptPolicy.ReceiptHold+
                    "Weathered Shortbow · expected +1 for 89 gil · observed 0 item(s), 0 gil spent · shop selection changed"}}},
                travelPrompts=new{records}});
        }
        const string itemName="Weathered Shortbow";
        bool Cancelled(JsonElement report)=>VentureReceiptPolicy.CancelledPrice(report,bow,"Example",itemName);
        var escaped=PriceReport();
        Check(Cancelled(escaped) && Cancelled(PriceReport(1,duplicate:false)) &&
            !Cancelled(PriceReport(0)) && !Cancelled(PriceReport(quantity:2)) && !Cancelled(PriceReport(closed:false)) &&
            !Cancelled(PriceReport(otherOrder:true)) && !Cancelled(PriceReport(gap:true)) && !Cancelled(PriceReport(confirm:true)) &&
            !Cancelled(PriceReport(question:"Purchase 1 weathered shortbow for 90 gil?")) &&
            !Cancelled(PriceReport(question:"Purchase 2 weathered shortbow for 89 gil?")) &&
            !VentureReceiptPolicy.CancelledPrice(escaped,bow with{Owner="8"},"Example",itemName) &&
            !VentureReceiptPolicy.CancelledPrice(escaped,bow with{Item=1888},"Example",itemName) &&
            !VentureReceiptPolicy.CancelledPrice(escaped,bow,"Other",itemName) &&
            !VentureReceiptPolicy.CancelledPrice(escaped,bow,"Example","Other"),
            "match the single original price, owner, complete history and real Cancel or Escape");
        Console.WriteLine("PASS exact shortbow cancellation, duplicate Escape and conflicting purchase protection");
        JsonElement Fixture(int button,bool closed=true,bool timedOut=false,uint item=2519,int price=71)
        {
            var detail=new{addon="SelectYesno",source="game or other input",values=new[]{new{type="Int",value=button}},
                menu=new{values=new[]{
                    new{index=0,text="You cannot currently equip this item.\nProceed with the transaction?"},
                    new{index=1,text="OK"},new{index=2,text="Cancel"},
                    new{index=8,text="Purchase despite being unable to equip."}}}};
            var records=new List<object>{
                new{kind="Travel identity changed",at=opened.AddMinutes(-1),detail=new{loaded=true,character=7}},
                new{kind="Menu opened",at=opened,detail}};
            if(timedOut)records.Add(new{kind="Venture window",at=opened.AddSeconds(1),
                detail=new{phase="Gear/Receipt",addon="SelectYesno",item,price}});
            records.Add(new{kind="Menu callback",at=opened.AddSeconds(timedOut?240:36),detail});
            if(closed)records.Add(new{kind="Menu closed",at=opened.AddSeconds(timedOut?241:37),detail});
            return JsonSerializer.SerializeToElement(new{pluginVersion=timedOut?"0.5.1.862":"0.5.1.860",autoVentures=new{
                history=new[]{new{character="Example",at=pending.At+(timedOut?35:0),
                    message=timedOut?VentureReceiptPolicy.ReceiptHold+"Vendor":VentureReceiptPolicy.WarningHold}}},
                travelPrompts=new{records}});
        }
        var cancelled=Fixture(1);
        if(!VentureReceiptPolicy.CancelledWarning(cancelled,pending,"Example") ||
            VentureReceiptPolicy.CancelledWarning(cancelled,pending with{Owner="8"},"Example") ||
            VentureReceiptPolicy.CancelledWarning(cancelled,pending with{At=pending.At-6},"Example") ||
            VentureReceiptPolicy.CancelledWarning(Fixture(0),pending,"Example") ||
            VentureReceiptPolicy.CancelledWarning(Fixture(1,false),pending,"Example"))
            throw new InvalidOperationException("Only an explicit Cancel and close for the same owner and warning can clear a purchase.");
        if(!VentureReceiptPolicy.CancelledWarning(Fixture(1,timedOut:true),pending,"Example") ||
            VentureReceiptPolicy.CancelledWarning(Fixture(0,timedOut:true),pending,"Example") ||
            VentureReceiptPolicy.CancelledWarning(Fixture(1,timedOut:true,item:2545),pending,"Example") ||
            VentureReceiptPolicy.CancelledWarning(Fixture(1,timedOut:true,price:69),pending,"Example"))
            throw new InvalidOperationException("A timeout alone cannot clear a vendor hold. Check the quoted item and cancellation.");
        var directory=Directory.CreateTempSubdirectory("venture-cancel-").FullName;
        try
        {
            const string file="equinox-test-20260101-110000Z-v0.5.1.860-example.zip";
            using(var zip=ZipFile.Open(Path.Combine(directory,file),ZipArchiveMode.Create))
            using(var writer=new StreamWriter(zip.CreateEntry("report.json").Open()))writer.Write(cancelled.GetRawText());
            if(!VentureReceiptPolicy.FindCancellation(directory,pending,"Example",immediateWarning:true) ||
                VentureReceiptPolicy.FindCancellation(directory,pending,"Other",immediateWarning:true) ||
                VentureReceiptPolicy.FindCancellation(directory,bow,"Example",itemName))
                throw new InvalidOperationException("Match the cancellation in a local report only for this character.");
            using(var zip=ZipFile.Open(Path.Combine(directory,"equinox-test-20260101-110805Z-v0.5.1.868-demo.zip"),ZipArchiveMode.Create))
            using(var writer=new StreamWriter(zip.CreateEntry("report.json").Open()))writer.Write(escaped.GetRawText());
            Check(VentureReceiptPolicy.FindCancellation(directory,bow,"Example",itemName) &&
                !VentureReceiptPolicy.FindCancellation(directory,bow,"Example","Other"),"local named cancellation report");
        }
        finally{Directory.Delete(directory,true);}
        var state=new VentureSupplies();
        state.BeginReview("c","Vendor",true);
        state.PendingPurchases["c"]=pending;
        if(!VentureReceiptPolicy.NoPurchase(state,"c",pending,"7",1000,1,true) ||
            VentureReceiptPolicy.NoPurchase(state,"c",pending,"7",1000,1,false) ||
            VentureReceiptPolicy.NoPurchase(state,"c",pending,"7",929,1,true) ||
            VentureReceiptPolicy.NoPurchase(state,"c",pending,"7",1000,2,true) ||
            VentureReceiptPolicy.NoPurchase(state,"c",pending,"8",1000,1,true) ||
            VentureReceiptPolicy.NoPurchase(state,"c",pending with{Item=2545},"7",1000,1,true))
            throw new InvalidOperationException("Cancellation requires unchanged item count, balance and reservation.");
        Console.WriteLine("PASS cancelled vendor warning, closed dialog, matching local report and unchanged balances");
    }
}
