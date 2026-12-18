using EquinoxCompanion;
using System.Runtime.CompilerServices;

internal static class SubmarineVoyageTests
{
    [ModuleInitializer]
    internal static void CheckDispatch()
    {
        if(SubmarineVoyagePolicy.PendingReport(0,100,false) || SubmarineVoyagePolicy.PendingReport(101,100,false)
            || !SubmarineVoyagePolicy.PendingReport(100,100,false) || SubmarineVoyagePolicy.PendingReport(90,100,true))
            throw new Exception("Only uncollected returns should delay the fleet chest visit.");
        if(SubmarineVoyagePolicy.SupplyVisit(0,true)!=SubmarineVoyagePolicy.ChestVisit.NoRestock ||
           SubmarineVoyagePolicy.SupplyVisit(0,false)!=SubmarineVoyagePolicy.ChestVisit.NoRestock ||
           SubmarineVoyagePolicy.SupplyVisit(1,true)!=SubmarineVoyagePolicy.ChestVisit.AfterReports ||
           SubmarineVoyagePolicy.SupplyVisit(2,false)!=SubmarineVoyagePolicy.ChestVisit.Now)
            throw new Exception("Only a shortage warrants an early chest visit. Collect outstanding reports first.");
        var tagged = "date · Sir · Hope · Skipped · Missing tanks" + SubmarineVoyagePolicy.AlwaysOnMarker;
        if (!SubmarineVoyagePolicy.IsAlwaysOnEntry(tagged) || !SubmarineVoyagePolicy.IsActivityError(tagged)
            || SubmarineVoyagePolicy.IsAlwaysOnEntry("date · Sir · Hope · Dispatched")
            || SubmarineVoyagePolicy.IsActivityError("date · Sir · Waiting for the next voyage" + SubmarineVoyagePolicy.AlwaysOnMarker))
            throw new Exception("Always ON and error filters must combine and preserve untagged history.");
        var watchNow = DateTimeOffset.FromUnixTimeSeconds(100);
        if(!SubmarineVoyagePolicy.InterruptedApproach("plot entry · Navigation stopped by your movement.") ||
           !SubmarineVoyagePolicy.InterruptedApproach("Saved route stopped by your movement.") ||
           SubmarineVoyagePolicy.InterruptedApproach("Stopped by user") ||
           SubmarineVoyagePolicy.InterruptedApproach("Saved route stopped · pairing or estate changed."))
            throw new Exception("Only interrupted movement should automatically retry the same workshop.");
        var warning=new FleetStartWarning();
        if(warning.Remaining(watchNow)!=0 || !warning.Begin(1,watchNow) || warning.Remaining(watchNow)!=15 ||
            warning.Begin(1,watchNow.AddSeconds(5)) || warning.Remaining(watchNow.AddMilliseconds(14999))!=1 ||
            warning.Remaining(watchNow.AddSeconds(15))!=0 || !warning.Begin(2,watchNow.AddSeconds(15)) ||
            warning.Remaining(watchNow.AddSeconds(15))!=15)
            throw new Exception("Warn once per handoff and give a new character the full countdown.");
        warning.Reset();
        if(warning.Remaining(watchNow)!=0 || !warning.Begin(2,watchNow))
            throw new Exception("Interrupted and later fleet runs need a fresh warning.");
        if (!SubmarineVoyagePolicy.WatchReturnDue(95,watchNow,default) ||
            !SubmarineVoyagePolicy.WatchReturnDue(100,watchNow,watchNow) ||
            SubmarineVoyagePolicy.WatchReturnDue(0,watchNow,default) ||
            SubmarineVoyagePolicy.WatchReturnDue(101,watchNow,default) ||
            SubmarineVoyagePolicy.WatchReturnDue(95,watchNow,watchNow.AddMinutes(10)))
            throw new Exception("Always ON must pick up existing and newly due voyages and respect a delayed retry.");
        var returnTimes = new long[]{0,99,100,105,110,111};
        if (!returnTimes.Where(t=>SubmarineVoyagePolicy.ReturnedDuringRound(100,110,t)).SequenceEqual(new long[]{100,105,110}))
            throw new Exception("Include both round boundaries and ignore idle, old, and future voyages.");
        var defaults=System.Text.Json.JsonSerializer.Deserialize<Configuration>("{}")!;
        var optedOut=System.Text.Json.JsonSerializer.Deserialize<Configuration>("""{"RestockSubmarinesFromChest":false}""")!;
        if(!new Configuration().RestockSubmarinesFromChest || !defaults.RestockSubmarinesFromChest || optedOut.RestockSubmarinesFromChest)
            throw new Exception("FC chest restocking defaults on and preserves saved opt-outs.");
        if(WorkflowLogoutGate.ExitChoice(["Tend Crop","Quit."])!=1 ||
            WorkflowLogoutGate.ExitChoice(["Yes","No"])!=-1 ||
            WorkflowLogoutGate.ExitChoice(["Cancel","Quit"])!=-1 ||
            WorkflowLogoutGate.ExitChoice(["Cancel delivery","Accept"])!=-1)
            throw new Exception("Transition cleanup needs one unambiguous menu exit.");
        var logoutGate=new WorkflowLogoutGate();
        var logoutAt=DateTimeOffset.UnixEpoch;
        logoutGate.Sent(logoutAt);
        logoutGate.Observe(logoutAt,"Unable to execute command while occupied.");
        if(!WorkflowLogoutGate.ManagementMenu(["Airship Management","Submersible Management","Cancel"]) ||
            WorkflowLogoutGate.ManagementMenu(["Cancel"]) ||
            logoutGate.Retry(logoutAt.AddSeconds(1),false) || logoutGate.Retry(logoutAt.AddSeconds(4),true) ||
            logoutGate.Retry(logoutAt.AddSeconds(5),false) || !logoutGate.Retry(logoutAt.AddSeconds(7),false) ||
            logoutGate.Retry(logoutAt.AddSeconds(9),false) || logoutGate.Retry(logoutAt.AddSeconds(15),false))
            throw new Exception("Wait out the late workshop menu and retry only a rejected logout.");
        var confirmedGate=new WorkflowLogoutGate();
        confirmedGate.Sent(logoutAt);
        confirmedGate.Confirming(logoutAt.AddSeconds(8));
        confirmedGate.Observe(logoutAt.AddSeconds(9),"Unable to execute command while occupied.");
        if(!confirmedGate.Rejected || confirmedGate.Retry(logoutAt.AddSeconds(17),true) ||
            confirmedGate.Retry(logoutAt.AddSeconds(20),false) || !confirmedGate.Retry(logoutAt.AddSeconds(23),false) ||
            confirmedGate.Rejected)
            throw new Exception("A rejected logout confirmation must wait for idle menus and retry.");
        if (!SubmarineVoyagePolicy.IsVesselEntry("Choice (voyage complete)", "Choice")
            || SubmarineVoyagePolicy.IsVesselEntry("Choices", "Choice")
            || SubmarineVoyagePolicy.IsVesselEntry("Submersible Management", "Choice"))
            throw new Exception("Match a vessel entry on the workshop list.");

        if(SubmarineVoyagePolicy.RoundSupplyGoals([(25,[6,6,7,7]),(34,[5,5,5,5])],30,10)!=(59,46)
            || SubmarineVoyagePolicy.RoundSupplyGoals([(9,[2,2,2,2])],30,10)!=(30,10)
            || SubmarineVoyagePolicy.RoundSupplyGoals(Enumerable.Repeat((12,new[]{3,4,5,6}),4),10,10)!=(48,72))
            throw new Exception("Budget the full round, with bag reserves as minimums.");
        if(SubmarineVoyagePolicy.EntrustableReward(10155,50,50,false)!=0
            || SubmarineVoyagePolicy.EntrustableReward(10373,25,25,false)!=0
            || SubmarineVoyagePolicy.EntrustableReward(21794,1,1,true)!=0
            || SubmarineVoyagePolicy.EntrustableReward(22500,8,0,false)!=8
            || SubmarineVoyagePolicy.EntrustableReward(1234,12,3,false)!=3
            || SubmarineVoyagePolicy.EntrustableReward(1234,12,0,false)!=0)
            throw new Exception("Protect supplies, parts and unrelated bag items during loot sweeps.");
        (int Fuel,int Repair)[] fleetCosts = [(9, 6), (2, 4)];
        if (VoyageBudget.Count(fleetCosts, 22, 10, 2) != 4
            || VoyageBudget.Count(fleetCosts, 22, 10, 1) != 2
            || VoyageBudget.Count(fleetCosts, 20, 100, 1) != 3
            || VoyageBudget.Count(fleetCosts, 100, 0, 1) != 0)
            throw new Exception("Budget individual launches against shared fuel and per-vessel repair intervals.");
        var starter=SubmarineVoyagePolicy.ForecastSectors([],[]);
        if(!starter.SequenceEqual(new byte[]{1,2}) ||
            !SubmarineVoyagePolicy.ForecastSectors([2,3],[0,4,4,256]).SequenceEqual(new byte[]{1,2,3,4}) ||
            SubmarineVoyagePolicy.CurrentUnlockTargets(1,1,starter.Contains,_=>4).Any() ||
            !SubmarineVoyagePolicy.CurrentUnlockTargets(1,4,starter.Contains,_=>4).SequenceEqual(new uint[]{3}))
            throw new Exception("Estimate from starter and observed sectors; pursue a new destination when its rank becomes usable.");
        var known = new HashSet<byte> { 1, 2, 5 };
        int Rank(uint id) => id switch { 10 => 20, 15 => 30, 20 => 40, _ => 1 };
        byte Stop(byte sector, uint rank) => SubmarineVoyagePolicy.SlotProgressStop(sector, rank, known.Contains, Rank);
        if (Stop(0, 90) != 0 || Stop(10, 19) != 0 || Stop(10, 20) != 5 || Stop(15, 29) != 0 || Stop(20, 39) != 0)
            throw new Exception("Only prioritize the slot path once the submarine meets its milestone rank.");
        known.UnionWith([10, 14, 15, 19]);
        if (Stop(10, 20) != 10 || Stop(15, 30) != 15 || Stop(20, 40) != 19)
            throw new Exception("Survey the milestone itself or advance from the closest available prerequisite.");
        var floater = new SharedCharacter("f","Floater","Golem","","","MAIN",[],FcMember:true,FcId:"1");
        var regular = floater with { Id="r", Name="Regular", Account="ALT", FcMaster=true };
        if (new[] { floater, regular }.OrderBy(SubmarineVoyagePolicy.RoleOrder).First().Id != regular.Id)
            throw new Exception("Visit a regular on another account before a floater in the same FC.");
        var bags = new SubmarineSupplyView(0, 0, 139, 140, DateTimeOffset.UtcNow, true);
        var denied=new ChestWithdrawal("1",0,bags.At);
        if(new FleetAccess(ChestMask:31).ForDisplay("1",denied).ChestMask!=0||
            new FleetAccess(ChestMask:0).ForDisplay("1",null).ChestMask!=null||
            new FleetAccess().ForDisplay("2",denied).ChestMask!=null||
            new FleetAccess(ChestMask:3,ChestAt:bags.At.AddMinutes(2)).ForDisplay("1",denied).ChestMask!=3)
            throw new Exception("Withdrawal readings must match FC and use the newest timestamp.");
        var chestPage = new FleetChestPage(bags.At, 100, 50);
        var chest = default(FleetChestStockView).Add(chestPage, 0, null);
        var restricted = default(FleetChestStockView).Add(chestPage, 0, 2);
        if (SubmarineAttention.Evaluate([101], [false], bags, null, 100, chest: chest).Level != 1
            || SubmarineAttention.Evaluate([101], [false], bags, null, 100, chest: restricted).Level != 3
            || SubmarineAttention.Evaluate([101], [true], bags, null, 100, chest: chest).Level != 3
            || !chest.Hover.Contains("C.T (FC): 100 · R.K (FC): 50"))
            throw new Exception("Use available chest reserves for fleet reminders and show stored quantities on hover.");
        var underway = SubmarineAttention.Evaluate([101], [false], null, null, 100);
        var returned = SubmarineAttention.Evaluate([101], [false], null, null, 101);
        var mixed = SubmarineAttention.Evaluate([99, 102], [false, false], null, null, 100);
        if (underway.VoyageComplete || !returned.VoyageComplete || !mixed.VoyageComplete)
            throw new Exception("Show completed voyage colors beginning at the return time.");

        var fleet = new SubmarineDisplayIndex(new(), new(), new());
        fleet.Direct["fc"] = new("fc", "FC", DateTimeOffset.UtcNow, [
            new(0, "Hope", 10, 200, 1, [], []), new(1, "Trust", 10, 100, 1, [], []),
            new(2, "Idle", 10, 0, 1, [], [])]);
        var totals=fleet.Summary(["fc","fc","unknown"],100);
        if(totals!=new SubmarineDisplayIndex.Totals(1,3,1,1,1,0,0,200) ||
            fleet.Summary(["fc"],200).Returned!=2 || fleet.Summary([],100).Subs!=0)
            throw new Exception("Fleet totals must deduplicate shared FCs, split idle and returned subs and update on arrival.");
        if (fleet.NextEnabledReturn("fc", n => n == "Hope", 100) != 200
            || fleet.NextEnabledReturn("fc", n => n != "Idle", 100) != 100
            || fleet.NextEnabledReturn("fc", _ => true, 100) != 0
            || fleet.NextEnabledReturn("fc", _ => false, 100) != null
            || fleet.NextEnabledReturn("unknown", _ => true, 100) != null)
            throw new Exception("Tour travel requires a recorded ready or returned enabled vessel in the target FC.");
        if (fleet.NextRegistrationCost("fc") != null || fleet.NextRegistrationCost("unknown") != null)
            throw new Exception("Unknown capacity must not trigger a registration trip.");
        fleet.Direct["fc"] = fleet.Direct["fc"] with { Slots = 4 };
        if (fleet.NextRegistrationCost("fc") != 7
            || !SubmarineVoyagePolicy.RegistrationOffer("Outfit and register a submersible. (Dive credits required: 3)", 1)
            || SubmarineVoyagePolicy.RegistrationOffer("Outfit and register a submersible. (Dive credits required: 5)", 1)
            || SubmarineVoyagePolicy.RegistrationOffer("Outfit and register a submersible. (Dive credits required: 9)", 4))
            throw new Exception("Only register when the workshop offer matches the next open slot and credit cost.");
        var reserves = new Dictionary<uint, int> { [10155] = 50, [10373] = 10 };
        ChestStack[] stock = [new(20000, 0, 22317, 20, false, 999), new(20000, 1, 10155, 300, false, 999),
            new(20000, 2, 10373, 80, false, 999)];
        ChestStack[] carried = [new(0, 0, 10155, 48, false, 999), new(0, 1, 10373, 10, false, 999)];
        var refill = ChestTransferPlanner.Withdraw(stock, carried, reserves, RetrievalQuality.Any);
        if (refill?.Source.Item != 10155 || refill.Quantity != 2 ||
            ChestTransferPlanner.Withdraw(stock, [carried[0] with { Quantity = 50 }, carried[1]], reserves, RetrievalQuality.Any) != null)
            throw new Exception("Fleet restocking takes only the supply shortfall and leaves other FC stock alone.");
        uint[] panels = [2005274, 2005275, 2005276, 2007820, 2011587];
        if (!panels.All(SubmarineVoyagePolicy.IsPanelId) || SubmarineVoyagePolicy.IsPanelId(2007821)
            || !SubmarineVoyagePolicy.IsPanelName("Voyage Control Panel", "voyage control panel")
            || SubmarineVoyagePolicy.IsPanelName("Fabrication Station", "voyage control panel")
            || SubmarineVoyagePolicy.IsPanelName("", ""))
            throw new Exception("Detect every known voyage panel and exclude other workshop objects.");

        if (!SubmarineVoyagePolicy.IsActivityError("date · Sir · Hope · Skipped · No ceruleum tanks in bags")
            || !SubmarineVoyagePolicy.IsActivityError("date · Sir · Timed out · Waiting for workshop")
            || !SubmarineVoyagePolicy.IsActivityError("date · Sir · Skipped character @ world · FC membership changed")
            || SubmarineVoyagePolicy.IsActivityError("date · Sir · Hope · Dispatched · Level up")
            || SubmarineVoyagePolicy.IsActivityError("date · Sir · Stopped."))
            throw new Exception("Group historical fleet failures and skips separately from normal activity.");
        const string hopeHull = "Modified Syldra-class Pressure Hull";
        const string hopePrompt = "Use 6 of your 4092 sets of magitek repair materials to repair your vessel's modified Syldra-\nclass pressure hull?";
        if (!SubmarineVoyagePolicy.MatchesEnglishRepair(hopePrompt, hopeHull, 6)
            || !SubmarineVoyagePolicy.MatchesEnglishRepair(hopePrompt.Replace("4092", "4,092"), hopeHull, 6)
            || SubmarineVoyagePolicy.MatchesEnglishRepair(hopePrompt, hopeHull, 5)
            || SubmarineVoyagePolicy.MatchesEnglishRepair(hopePrompt.Replace("4092", "4"), hopeHull, 6)
            || SubmarineVoyagePolicy.MatchesEnglishRepair(hopePrompt, "Modified Syldra-class Bridge", 6))
            throw new Exception("Validate Hope’s hull, six-kit cost and the available stock on its repair dialog.");
        const string shown = "Use 1 of your 18 sets of magitek repair materials\nto repair your vessel's shark-class pressure hull?";
        if (!SubmarineVoyagePolicy.MatchesRepairPrompt(shown, SubmarineVoyagePolicy.EnglishRepairPrompt("Shark-class Pressure Hull", 1, 18))
            || SubmarineVoyagePolicy.MatchesRepairPrompt(shown, SubmarineVoyagePolicy.EnglishRepairPrompt("Shark-class Bridge", 1, 18))
            || SubmarineVoyagePolicy.MatchesRepairPrompt(shown, SubmarineVoyagePolicy.EnglishRepairPrompt("Shark-class Pressure Hull", 2, 18)))
            throw new Exception("Match the displayed repair question to the component and exact kit cost.");
        const string repair = "Use your last repair kit to repair your vessel’s hull?";
        if (!SubmarineVoyagePolicy.MatchesRepairPrompt("  " + repair, repair)
            || SubmarineVoyagePolicy.MatchesRepairPrompt(repair.Replace("hull", "stern"), repair)
            || SubmarineVoyagePolicy.MatchesRepairPrompt("Leave the workshop?", repair)
            || SubmarineVoyagePolicy.MatchesRepairPrompt("", ""))
            throw new Exception("Confirm only the exact pending component repair.");

        if (SubmarineVoyagePolicy.RepairFunding(2, 1) != RepairBudget.Insufficient
            || SubmarineVoyagePolicy.RepairFunding(2, 2) != RepairBudget.Funded
            || SubmarineVoyagePolicy.RepairFunding(0, 5) != RepairBudget.Unknown)
            throw new Exception("Check the selected part's repair cost before spending the kits.");

        int[] costPerPart = [1, 2, 1, 2];
        var damaged = SubmarineVoyagePolicy.BrokenPartCost([0, 7500, 1, 0], costPerPart);
        if (damaged != 3 ||
            SubmarineVoyagePolicy.VesselRepairFunding(damaged, 0) != RepairBudget.Insufficient ||
            SubmarineVoyagePolicy.VesselRepairFunding(damaged, 2) != RepairBudget.Insufficient ||
            SubmarineVoyagePolicy.VesselRepairFunding(damaged, 3) != RepairBudget.Funded ||
            SubmarineVoyagePolicy.BrokenPartCost([1, 100, 500, 9500], costPerPart) != 0 ||
            SubmarineVoyagePolicy.BrokenPartCost([0, 0, 0, 0], [6, 6, 6, 6]) != 24)
            throw new Exception("Check all broken parts before opening Repair. The bag reserve is not a repair cost.");
        if (SubmarineVoyagePolicy.BrokenPartCost([], costPerPart) != null ||
            SubmarineVoyagePolicy.BrokenPartCost([1, 0, 2, 0], [1, 0, 1, 2]) != null ||
            SubmarineVoyagePolicy.VesselRepairFunding(null, 0) != RepairBudget.Insufficient ||
            SubmarineVoyagePolicy.VesselRepairFunding(null, 2) != RepairBudget.Unknown)
            throw new Exception("Unknown parts must not authorize Repair or leave a known empty bag waiting.");
        const string shortage = "Unable to repair vessel. Insufficient sets of magitek repair materials.";
        if (!SubmarineVoyagePolicy.RepairMaterialsRejected(shortage) ||
            !SubmarineVoyagePolicy.RepairMaterialsRejected(shortage.Replace("sets", "\uE0BBsets")) ||
            SubmarineVoyagePolicy.RepairMaterialsRejected("Unable to repair vessel. Insufficient permissions.") ||
            SubmarineVoyagePolicy.RepairMaterialsRejected(hopePrompt))
            throw new Exception("Identify the repair shortage in both chat and error toasts without matching a confirmation.");
        Console.WriteLine("PASS submarine repair costs, empty and partial stock, and material rejection");

        uint[] saved = [3, 1, 2];
        var order = SubmarineVoyagePolicy.FastestOrder(saved, 0, 3,
            (a,b) => { int distance = Math.Abs((int)a - (int)b); return (distance * 10, distance); });
        if (!order.SequenceEqual(new uint[] {1,2,3}) || saved[0] != 3)
            throw new Exception("Sequence from port should fit range and preserve the saved sectors.");
        var limited = SubmarineVoyagePolicy.FastestOrder([1,2], 0, 2,
            (a,b) => a == 0 && b == 1 ? (1, 2) : (2,1));
        if (!limited.SequenceEqual(new uint[] {2,1}) ||
            SubmarineVoyagePolicy.FastestOrder([1],0,0,(a,b) => (1,1)).Length != 0)
            throw new Exception("Choose the fastest feasible voyage when the quickest order exceeds range.");

        var indigo = new Dictionary<uint,(System.Numerics.Vector3 Position,int Survey)>
        {
            [0]=(new(934,60,0),0), [123]=(new(286,364,0),54), [125]=(new(85,93,500),54),
            [133]=(new(196,810,900),56), [130]=(new(895,919,1000),55), [134]=(new(520,926,1000),56)
        };
        (int Seconds,int Range) IndigoLeg(uint a,uint b)
        {
            var length=System.Numerics.Vector3.Distance(indigo[a].Position,indigo[b].Position);
            return ((int)(length*60),(int)(length*.035f)+indigo[b].Survey);
        }
        uint[] targets=[125,123,133,130,134];
        if(SubmarineVoyagePolicy.FastestOrder(targets,0,345,IndigoLeg).Length!=0 ||
            !SubmarineVoyagePolicy.FastestOrder(targets,0,374,IndigoLeg).SequenceEqual(new uint[]{123,125,133,134,130}) ||
            !SubmarineVoyagePolicy.FastestOrder([125,123,133,134],0,306,IndigoLeg).SequenceEqual(new uint[]{123,125,133,134}))
            throw new Exception("South Indigo Deep loot draft needs 374 range, or 306 with Alzadaal’s Treasure Rug removed.");

        (uint Id,long XP,int Fuel)[] sectors = [(0,0,0),(11,100,2),(22,160,4)];
        var legs = new (int Seconds,int Range)[3,3];
        legs[0,1] = (1000,3);
        legs[0,2] = (2000,4);
        legs[1,2] = (900,4);
        legs[2,1] = (800,2);
        uint[] Search(uint[] required,int range,int time,int tanks) =>
            SubmarineVoyagePolicy.FindPlannerRoute(sectors,legs,required,range,time,tanks);
        if (!Search([],7,50000,6).SequenceEqual(new uint[]{11,22}) ||
            !Search([11,22],6,50000,6).SequenceEqual(new uint[]{22,11}) ||
            !Search([],7,50000,4).SequenceEqual(new uint[]{22}) ||
            !Search([],7,44500,6).SequenceEqual(new uint[]{11}) ||
            Search([22],7,44500,6).Length != 0 || Search([99],7,50000,6).Length != 0)
            throw new Exception("Best EXP must respect departure time, fuel, range, stop order and required sectors.");

        var bagReward = new VoyageBagReward(10,4);
        if (bagReward.Available(12)!=2 || bagReward.Available(20)!=4 || bagReward.Available(9)!=0)
            throw new Exception("Voyage deposits preserve preexisting stock and never exceed the confirmed award.");

        VoyageLootStop[] samples = [new(1,new(){[10]=2}),new(1,new(){[20]=1}),new(2,new(){[10]=3})];
        var recorded = samples.ToLookup(s=>s.Sector);
        var estimate = SubmarineVoyagePolicy.EstimateLoot([1,2],recorded,id=>id==10?100:10,id=>id==20?1000:0);
        if (estimate is not {Vendor:405,Mixed:900} || SubmarineVoyagePolicy.EstimateLoot([1,3],recorded,_=>1,_=>0)!=null)
            throw new Exception("Average each sector’s collected quantities before adding route values, and require coverage for every stop.");
        var frontier = SubmarineVoyagePolicy.DiscoveryParents(id => id is 1 or 2 or 3);
        if (!frontier.SetEquals(new uint[] { 2, 3 }) || SubmarineVoyagePolicy.DiscoveryParents(_ => true).Count != 0)
            throw new Exception("Discovery routes must target accessible parents of still-locked sectors.");

        if (SubmarineVoyagePolicy.Ready(0, 0, 100) || SubmarineVoyagePolicy.Ready(1, 101, 100)
            || !SubmarineVoyagePolicy.Ready(1, 100, 100) || !SubmarineVoyagePolicy.Ready(1, 0, 100))
            throw new Exception("Voyage readiness must require a registered, available vessel.");

        if (!SubmarineVoyagePolicy.Fits(" 3 / 3 ") || SubmarineVoyagePolicy.Fits("4/3")
            || SubmarineVoyagePolicy.Fits("0/3") || SubmarineVoyagePolicy.Fits("Loading…"))
            throw new Exception("Departure requires positive, readable fuel and range within budget.");
    }
}
