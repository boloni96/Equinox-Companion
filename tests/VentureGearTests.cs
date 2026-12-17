using EquinoxCompanion;

internal static class VentureGearTests
{
    [System.Runtime.CompilerServices.ModuleInitializer]
    internal static void Run()
    {
        static void Check(bool ok,string name){if(!ok)throw new Exception("Gear · "+name);}
        var off=new VentureGearRules();
        var rules=new VentureGearRules(true,true,5000,100);
        Check(VentureGearPolicy.Shortfall(off,20,0,100,0)<0,"never spend by default");
        Check(VentureGearPolicy.Shortfall(rules,3000,80,4000,0)==0 &&
            VentureGearPolicy.Shortfall(rules,3000,80,2000,0)==1180 &&
            VentureGearPolicy.Shortfall(rules,3000,80,4000,2001)<0,"live wallet, travel, reserve and daily cap");
        (ulong Id,uint Gil)[] sources=[(1,260),(2,1000),(3,50)];
        Check(VentureGearPolicy.Funding(sources,0).Length==0 &&
            VentureGearPolicy.Funding(sources,1180).SequenceEqual([(2UL,1000U),(1UL,180U)]) &&
            VentureGearPolicy.Funding(sources,2000).Length==0 &&
            VentureGearPolicy.Funding([(2,50),(2,50)],100).Length==0,"single funding pass and no partial withdrawal");
        var first=new GearOffer(12,2,10,20,8,3,200,1,2,0);
        var high=first with{Item=13,Level=31,Ilvl=50};
        GearWorn[] worn=[new(0,99,40,0,0),new(2,0,0,0,0),new(3,0,0,0,0)];
        var need=new GearNeed(20,0,0,false);
        Dictionary<uint,int> stock=new(){[12]=1};
        var a=VentureGearPolicy.Plan(need,worn,[first,high],30,stock);
        var b=VentureGearPolicy.Plan(need,worn,[first,high],30,stock);
        Check(a is [{Buy:false}] && b is [{Buy:true}] && b[0].Offer.Item==12 &&
            a.Concat(b).Where(x=>x.Buy).Sum(x=>x.Offer.Price)==200,"one copy can only cover one retainer");
        Check(VentureGearPolicy.Plan(need,worn,[high],30,stock).Length==0 &&
            VentureGearPolicy.Plan(need,[worn[1] with{Protected=true}],[first],30,stock).Length==0,"level and protection");
        stock[12]=1;
        Check(VentureGearPolicy.Plan(new(0,10,0,false),worn,[first],30,stock).Length==0 && stock[12]==1,
            "no unattainable set and no reservation leak");
        Check(VentureGearPolicy.Plan(new(0,8,3,false),worn,[first],30,stock).Length==1 &&
            VentureGearPolicy.Plan(new(0,0,3,false),[new(2,9,1,10,0)],[first],30,stock).Length==0,"gathering and perception must not regress");
        Check(VentureGearPolicy.Plan(new(0,0,0,true),[new(0,0,0,0,0),new(1,44,10,0,0)],
            [first with{Slot=0,TwoHand=true}],30,stock).Length==0,"never displace off-hand gear");
        Check(VentureGearPolicy.Prompt("Purchase a Bronze Hat for 1,200 gil?","Bronze Hat",1200) &&
            !VentureGearPolicy.Prompt("Purchase a Bronze Hat for 1,200 gil?","Bronze Hat",200) &&
            !VentureGearPolicy.Prompt("Purchase a Bronze Hat for 1,200 gil?","Hat",1200) &&
            !VentureGearPolicy.Prompt("Purchase a Bronze Hat for 4 seals?","Bronze Hat",4),"exact accessory, price and gil only");
        Check(VentureGearPolicy.Receipt(500,300,200,0,1) && !VentureGearPolicy.Receipt(500,300,200,1,1) &&
            !VentureGearPolicy.Receipt(500,301,200,0,1) && !VentureGearPolicy.Receipt(500,300,200,0,2),
            "inventory and gil receipt required");
        string[] categories=["Purchase Disciple of War Gear","Purchase Disciple of Magic Gear",
            "Purchase Disciple of the Hand/Land Gear","Nothing"];
        string[] levels=["Purchase Gear (Lv. 1-9)","Purchase Gear (Lv. 10-19)","Purchase Gear (Lv. 20-29)",
            "Purchase Gear (Lv. 30-39)","Purchase Gear (Lv. 40-49)","Cancel"];
        var clock=DateTimeOffset.UnixEpoch;
        for(int i=0;i<3;i++)
        {
            var menu=new GearVendorMenu();
            Check(menu.Select(categories,categories[i],levels[3],clock)==i &&
                menu.Select(categories,categories[i],levels[3],clock.AddMilliseconds(500))<0 &&
                menu.Select(levels,categories[i],levels[3],clock.AddSeconds(1))==3 &&
                menu.Select(categories,categories[i],levels[3],clock.AddSeconds(5))<0,
                "category, level band and no backward click");
        }
        var retry=new GearVendorMenu();
        Check(Enumerable.Range(0,5).Select(i=>retry.Select(categories,categories[0],levels[3],clock.AddSeconds(3*i)))
            .SequenceEqual([0,0,0,-1,-1]),"ignored menu clicks are bounded");
        Check(new GearVendorMenu().Select([categories[1],categories[1],"Nothing"],categories[1],levels[3],clock)<0 &&
            new GearVendorMenu().Select(categories,"Purchase Disciple of War Arms",levels[3],clock)<0 &&
            new GearVendorMenu().Select(["Nothing"],categories[1],levels[3],clock)<0,"reject ambiguous and unrelated options");
        Check(VentureGearPolicy.Prompt("Purchase 1 steel sallet for 2,523 gil?","Steel Sallet",2523) &&
            VentureGearPolicy.Receipt(10000,7477,2523,2,3) &&
            !VentureGearPolicy.Receipt(10000,10000,2523,2,3) &&
            !VentureGearPolicy.Receipt(10000,7477,2523,2,2),"one new piece and exact gil even with pre-existing copies");
        Console.WriteLine("PASS vendor category, level band, navigation retry and Steel Sallet receipt");
        var sallet=first with{Item=2753,Price=2523,Level=30,Ilvl=30};
        var body=first with{Item=1111,Slot=3,Price=2400,Ilvl=35};
        Check(VentureGearPolicy.Ready(52,10,null,TimeSpan.Zero)==GearReadiness.Wait &&
            VentureGearPolicy.Ready(52,10,null,TimeSpan.FromSeconds(14))==GearReadiness.Wait &&
            VentureGearPolicy.Ready(52,10,false,TimeSpan.FromSeconds(1))==GearReadiness.Ready &&
            VentureGearPolicy.Ready(52,10,true,TimeSpan.Zero)==GearReadiness.Submarines &&
            VentureGearPolicy.Ready(52,10,null,TimeSpan.FromSeconds(15))==GearReadiness.TimersUnavailable &&
            VentureGearPolicy.Ready(11,10,false,TimeSpan.Zero)==GearReadiness.NoSpace &&
            VentureGearPolicy.Ready(12,10,false,TimeSpan.Zero)==GearReadiness.Ready,
            "a refreshing fleet index waits without discarding a 10-piece quote or guessing bag capacity");
        var mixed=VentureGearPolicy.Plan(new(60,0,0,false),worn,[sallet,body],30,new(){{2753,1}});
        var early=VentureGearPolicy.Fitting(mixed,true);
        var later=mixed.Where(c=>c.Buy).ToArray();
        Check(early is [{Buy:false,Offer.Item:2753}] && later is [{Buy:true,Offer.Item:1111}] &&
            VentureGearPolicy.FitBeforeShopping(0,0,mixed) && !VentureGearPolicy.FitBeforeShopping(51,0,mixed) &&
            !VentureGearPolicy.FitBeforeShopping(0,5,early) && !VentureGearPolicy.FitBeforeShopping(0,0,later) &&
            VentureGearPolicy.Fitting(later,false).SequenceEqual(later),
            "fit the owned sallet once before buying, keeping away retainers and starter reservations separate");
        var expected=new Dictionary<uint,int>{{2753,1},{1111,0},{1889,2}};
        VentureGearPolicy.AccountForSwap(expected,early[0]);
        Check(expected[2753]==0 && expected[1111]==0 && expected[1889]==2,
            "the two starter copies and the missing upgrade survive the verified swap");
        bool rejected=false;
        try{VentureGearPolicy.AccountForSwap(expected,early[0]);}catch(InvalidOperationException){rejected=true;}
        Check(rejected,"cannot use the same sallet twice");
        expected[2753]=1;
        VentureGearPolicy.AccountForSwap(expected,early[0] with{Old=worn[1] with{Item=1111}});
        Check(expected[1111]==1 && expected[2753]==0,"a tracked old piece returns to stock");
        Console.WriteLine("PASS gear preparation waits for submarine timers and fits owned upgrades before shopping");
        var owned=new Dictionary<uint,int>{{2753,1}};
        var fromBags=VentureGearPolicy.Plan(new(60,0,0,false),worn,[sallet,body],30,owned,ownedOnly:true);
        Check(fromBags is [{Buy:false,Offer.Item:2753}] && owned[2753]==0 &&
            VentureGearPolicy.Plan(need,worn,[sallet],30,owned,ownedOnly:true).Length==0,
            "one owned sallet covers only one retainer without purchasing the rest of a set");
        owned[2753]=1;
        Check(VentureGearPolicy.Plan(need,[worn[1] with{Protected=true}],[sallet],30,owned,true).Length==0 &&
            VentureGearPolicy.Plan(need,worn,[sallet],29,owned,true).Length==0 && owned[2753]==1,
            "owned gear still checks protection and level");
        var away=new VentureRetainer("1","Test",5,30,51,200);
        Check(!VentureGearPolicy.MayInspect(away,false,100) && !VentureGearPolicy.MayInspect(away,true,200) &&
            VentureGearPolicy.MayInspect(away,false,200) && !VentureGearPolicy.CanEquip(away.Task,away.Task) &&
            !VentureGearPolicy.CanEquip(0,away.Task) && !VentureGearPolicy.CanEquip(away.Task,0) &&
            VentureGearPolicy.CanEquip(0,0),"wait until collection and verify live venture before equipping");
        var holds=new VentureSupplies();
        holds.Review.Add("pair");
        Check(!holds.CanFitOwned("pair"),"old receipt does not enable automatic gear");
        holds.GearRules["pair"]=rules;
        SharedCharacter[] pair=[new("pair","Character","World","DC","Region","ALT",[])];
        Check(holds.CanFitOwned("pair") && holds.SplitPreparation(pair,c=>false).Ready.Length==0 &&
            holds.SplitPreparation(pair,c=>true).Ready.Length==1,"a held character needs a real idle gear target for preparation");
        holds.BeginOwnedFit("pair","Equip");
        var interrupted=holds.Copy();
        holds.PendingFits.Remove("pair");
        Check(!interrupted.CanFitOwned("pair") && holds.CanFitOwned("pair") && holds.Review.Contains("pair"),
            "a missing move receipt prevents retries and a confirmed move keeps the purchase hold");
        holds.EndReview("pair");
        holds.BeginReview("pair","Withdraw");
        Check(!holds.CanFitOwned("pair"),"do not bypass pending transfers");
        holds.EndReview("pair");
        holds.BeginReview("pair","Vendor",vendor:true);
        Check(holds.Copy().CanFitOwned("pair"),"only vendor and legacy holds permit owned equipment");
        Console.WriteLine("PASS owned gear, retained purchase holds and waiting for idle retainers");
        var local=new VentureSupplies();local.GearRules["first"]=rules;
        var copy=local.Copy();copy.GearRules.Clear();
        Check(local.GearRules.Count==1 && !local.GearRules.ContainsKey("second"),"character permissions do not leak");
        const string warning="You cannot currently equip this item.\r\nProceed with the transaction?";
        const string checkbox="Purchase despite being unable to equip.";
        Check(VentureVendorPrompt.Warning(warning,checkbox,"OK","Cancel") &&
            !VentureVendorPrompt.Warning(warning,"Discard this item.","OK","Cancel") &&
            !VentureVendorPrompt.Warning(warning+" Continue?",checkbox,"OK","Cancel") &&
            !VentureVendorPrompt.Warning(warning,checkbox,"Yes","No") &&
            !VentureGearPolicy.Prompt(warning,"Weathered Pickaxe",71),"only the exact equipment warning and controls");
        Check(VentureVendorPrompt.Selection(0,0,1,0,1) && VentureVendorPrompt.Selection(2,2,1,2,1) &&
            !VentureVendorPrompt.Selection(0,2,1,0,1) && !VentureVendorPrompt.Selection(2,2,2,2,1) &&
            !VentureVendorPrompt.Selection(2,2,1,3,1) && !VentureVendorPrompt.Selection(2,2,1,2,2) &&
            !VentureVendorPrompt.Selection(-1,-1,1,-1,1),"only one matching single-unit shop row");
        foreach(bool priceFirst in new[]{true,false})
        {
            if(priceFirst)Check(VentureVendorPrompt.Next(false,true,false,true,false,false,false)==VendorPromptStep.Price,
                "price first");
            Check(VentureVendorPrompt.Next(true,false,false,false,false,false,priceFirst)==VendorPromptStep.Check &&
                VentureVendorPrompt.Next(true,false,false,false,true,false,priceFirst)==VendorPromptStep.Wait &&
                VentureVendorPrompt.Next(true,false,true,false,true,false,priceFirst)==VendorPromptStep.Wait &&
                VentureVendorPrompt.Next(true,false,true,true,true,false,priceFirst)==VendorPromptStep.Equipment &&
                VentureVendorPrompt.Next(true,false,true,true,true,true,priceFirst)==VendorPromptStep.Wait,
                "wait for checkbox and enabled OK, never send either event twice");
            Check(VentureVendorPrompt.Next(false,true,false,true,true,true,priceFirst)==
                (priceFirst?VendorPromptStep.Wait:VendorPromptStep.Price),"price confirmation exactly once");
        }
        Check(VentureVendorPrompt.Next(false,false,false,true,false,false,false)==VendorPromptStep.Unknown &&
            VentureVendorPrompt.Next(true,true,true,true,false,false,false)==VendorPromptStep.Unknown &&
            VentureVendorPrompt.Next(false,true,false,false,false,false,false)==VendorPromptStep.Wait &&
            !VentureGearPolicy.Receipt(932441,932441,71,1,2) && !VentureGearPolicy.Receipt(932441,932370,71,1,1) &&
            VentureGearPolicy.Receipt(932441,932370,71,1,2),"require both inventory and gil receipt");
        Console.WriteLine("PASS vendor warning, selection, disabled buttons, both prompt orders and partial receipts");
        foreach(var row in new[]{0,2,0,2})
        {
            var order=new VentureGilOrder(row);
            Check(order.Issue(0,row,1,100),"submit one piece");
            order.Callback(true,0,row,1);
            Check(!order.Warning(44,row,1,true,true,row,1),"no pre-existing warning");
            order.Open(44,120);
            Check(order.Warning(44,row,1,true,false,-1,0) &&
                order.Warning(44,row,1,true,true,0,0) &&
                order.Warning(44,row,1,true,true,row,0) &&
                order.Warning(44,row,1,true,true,row,1),"one gil order with blank or populated exchange fields");
            Check(!order.Warning(45,row,1,true,false,-1,0) &&
                !order.Warning(44,row+1,1,true,false,-1,0) &&
                !order.Warning(44,row,2,true,false,-1,0) &&
                !order.Warning(44,row,1,false,false,-1,0) &&
                !order.Warning(44,row,1,true,true,row,2) &&
                !order.Warning(44,row,1,true,true,row+1,1),
                "stale, moved, ambiguous, stackable or conflicting order");
            order.Confirmed(600);
            Check(!order.Matches(44),"old window is no longer authorized");
            order.Open(45,690);
            Check(order.Matches(45),"the second prompt has a separate lifetime");
            order.Callback(false,0,row,1);
            Check(!order.Matches(45),"even an identical intervening order invalidates the dialog");
        }
        var late=new VentureGilOrder(2);
        late.Issue(0,2,1,0);late.Open(4,5100);
        var replaced=new VentureGilOrder(2);
        replaced.Issue(0,2,1,0);replaced.Open(4,10);replaced.Open(5,20);
        var conflict=new VentureGilOrder(2);
        conflict.Issue(0,2,1,0);conflict.Callback(true,0,3,1);conflict.Open(4,10);
        Check(!late.Matches(4) && !replaced.Matches(5) && !conflict.Matches(4) &&
            !new VentureGilOrder(0).Issue(0,0,2,100) && !new VentureGilOrder(0).Issue(1,0,1,100),
            "reject late, unsolicited, conflicting, multi-unit and non-buy callbacks");
        Console.WriteLine("PASS gil shop checkbox · four single-piece orders, empty exchange fields and intervening dialogs");
        var bow=new VentureGilOrder(15);
        Check(bow.Issue(0,15,1,100),"reserve one bow");
        bow.Observe(true,true,3,0,15,1);
        bow.Observe(true,true,3,0,15,1);
        bow.Open(120,400);
        Check(bow.Matches(120) && !bow.NeedsItemName,"same submission observed twice");
        bow.Observe(true,false,1,2,null,null);
        Check(bow.Matches(120) && bow.NeedsItemName && !bow.Warning(120,15,1,true,false,0,0) &&
            VentureGearPolicy.Prompt("Purchase 1 weathered shortbow for 89 gil?","Weathered Shortbow",89) &&
            !VentureGearPolicy.Prompt("Purchase 1 weathered shortbow for 89 gil?","Weathered Shortbow",90) &&
            !VentureGearPolicy.Prompt("Purchase 2 weathered shortbow for 89 gil?","Weathered Shortbow",89),
            "shop notification requires an exact named single-item price");
        bow.Observe(true,false,3,0,15,1);
        Check(!bow.Matches(120),"second purchase blocks even a matching question");
        foreach(var request in new[]{(false,false,3u,0,15,1),(true,false,3u,0,16,1),
            (true,true,3u,0,15,2),(true,false,2u,0,15,0),(true,false,1u,-1,0,0)})
        {
            var guard=new VentureGilOrder(15);
            guard.Issue(0,15,1,100);
            guard.Observe(request.Item1,request.Item2,request.Item3,request.Item4,request.Item5,request.Item6);
            guard.Open(120,400);
            Check(!guard.Matches(120),"different vendor, conflicting, malformed or cancelled order");
        }
        Console.WriteLine("PASS named gil price after same-shop notifications and rejected intervening orders");
        EquipmentReceipt Equip(uint worn=1889,uint source=0,int held=2,bool reselected=true,bool busy=false,
            bool stable=true,bool hasArm=true)=>VentureEquipmentPolicy.Receipt(reselected,busy,stable,hasArm,0,1889,0,3,worn,source,held);
        Check(Equip(reselected:false)==EquipmentReceipt.Wait && Equip(busy:true)==EquipmentReceipt.Wait &&
            Equip(stable:false)==EquipmentReceipt.Wait && Equip()==EquipmentReceipt.Verified &&
            Equip(hasArm:false)==EquipmentReceipt.Conflict && Equip(0,1889,3,hasArm:false)==EquipmentReceipt.Unchanged &&
            Equip(0,1889,2,hasArm:false)==EquipmentReceipt.Conflict && Equip(held:3)==EquipmentReceipt.Conflict &&
            Equip(1889,1889)==EquipmentReceipt.Conflict && Equip(2010)==EquipmentReceipt.Conflict,
            "reselect before credit, menu must agree with hand, original slot and count");
        Check(VentureEquipmentPolicy.Receipt(true,false,true,true,3,205,201,1,205,201,0)==EquipmentReceipt.Verified &&
            VentureEquipmentPolicy.Receipt(true,false,true,true,3,205,201,1,205,0,0)==EquipmentReceipt.Conflict,
            "upgrade also requires the old item in the source slot");
        const string equipLabel="Equip to Retainer";
        Check(VentureEquipmentPolicy.EquipIndex(["Equip",equipLabel,"Discard"],equipLabel,0,0)==1 &&
            VentureEquipmentPolicy.EquipIndex(["Equip"],equipLabel,0,0)<0 &&
            VentureEquipmentPolicy.EquipIndex([equipLabel,equipLabel],equipLabel,0,0)<0 &&
            VentureEquipmentPolicy.EquipIndex([equipLabel],equipLabel,1,0)<0 &&
            VentureEquipmentPolicy.EquipIndex([equipLabel],equipLabel,0,1)<0,
            "only an exact unique enabled retainer gear command can be selected");
        Console.WriteLine("PASS retainer gear command and receipts after closing, reselection and rollback");
        Console.WriteLine("PASS batched retainer gear, eligibility, gil limits, shortfall funding and exact purchase receipts");
    }
}
