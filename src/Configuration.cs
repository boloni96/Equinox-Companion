using Dalamud.Configuration;
namespace EquinoxCompanion;
public sealed record DeliveryRoundDraft(string Account,string[] Recipients,string Group,string Owner,string Search,
    string RegularItems,string FloaterItems,string OtherItems,bool TopUp,bool CheckEstate,
    string SecondCarrier="",string[]? ReturnRecipients=null);

public sealed record DeliveryHandoffDraft(string Source,string Recipient,string Intermediary,
    string PreferredHouse,string MateriaHouse,string Items);

public sealed record NamedDeliveryPlan(string Name,DeliveryRoundDraft? Round,DeliveryHandoffDraft? Handoff)
{
    public Dictionary<string,DeliveryOrganizerChoice>? Organizer {get;init;}
}

[Serializable]
public sealed class Configuration : IPluginConfiguration
{
    public Dictionary<string,VentureBook> VentureBooks { get; set; } = [];
    public ulong FleetGatherResumeCharacter { get; set; }
    public Dictionary<ulong,GatherStorageSettings> GatherStorage {get;set;}=[];
    public bool KeepEnabledGatherLists {get;set;}
    public Dictionary<string,HouseRouteBook> HouseRouteBooks { get; set; } = new();
    public bool DeliveryFriendRequests { get; set; }
    public DeliveryOrganizerGuard[] DeliveryOrganizerGuards {get;set;}=[];
    public NamedDeliveryPlan[] DeliveryPlans { get; set; } = [];
    public void SaveDeliveryPlan(NamedDeliveryPlan plan) => DeliveryPlans=[..DeliveryPlans.Where(p=>
        (p.Round!=null)!=(plan.Round!=null) || !string.Equals(p.Name,plan.Name,StringComparison.OrdinalIgnoreCase)),plan];
    public HashSet<string> ExcludedTravelScopes { get; set; } = new();
    public Dictionary<string,FcAccessSnapshot> SavedFcAccess { get; set; } = new();
    public bool EmoteBarVisible { get; set; }
    public float? EmoteBarX { get; set; }
    public float? EmoteBarY { get; set; }
    public bool EmoteBarCollapsed { get; set; }
    public string EmoteBarSection { get; set; } = "RP";
    public int EmoteIconSize { get; set; } = 24;
    public int EmotesPerPage { get; set; } = 6;
    public bool WorkIndicatorEnabled { get; set; } = true;
    public Dictionary<string,VisitSample[]> VisitTimings { get; set; } = new();
    public bool WorkIndicatorLocked { get; set; }
    public int WindowSizeLock { get; set; }
    public int WorkIndicatorStyle { get; set; }
    public float WorkIndicatorSize { get; set; } = 130;
    public float WorkIndicatorX { get; set; } = -1;
    public float WorkIndicatorY { get; set; } = -1;
    public int QuestLevelingTarget { get; set; }
    public Dictionary<string,QuestCheckpoint> QuestCheckpoints { get; set; } = [];
    public bool QuestLeveling { get; set; }
    public bool QuestLevelingIncludeMsq { get; set; } = true;
    public Dictionary<string,AccountEventEvidence> EventCelebrationEvidence { get; set; } = [];
    public HashSet<string> AccountCompletionMessagesShown { get; set; } = [];
    public HashSet<string> AccountCelebrationsShown { get; set; } = [];
    public Dictionary<ulong,OrganizerDresserSnapshot> OrganizerDresserSnapshots { get; set; } = [];
    public bool ProtectOrganizerGearSets { get; set; } = true;
    public bool StorageGearSkipDyed { get; set; } = true;
    public int StorageGearReserve { get; set; } = 2;
    public bool ShowStorageTransfersInChat { get; set; }
    public Dictionary<ulong,List<AssignmentSetup>> RetainerAssignmentSetups { get; set; } = [];
    public Dictionary<ulong,HashSet<uint>> ArmoireExcludedItems { get; set; } = [];
    public bool SortItemsAfterOrganizing { get; set; }
    public int StorageKeepInBags { get; set; }
    public HashSet<uint> DuplicateDepositExclusions { get; set; } = [];
    public bool ChestDuplicatesIncludeCrystals { get; set; }
    public bool OrganizerShowAllStorage { get; set; } = true;
    public bool WithdrawUntradableOnly { get; set; }
    public int OrganizerBindingFilter { get; set; }
    public bool WithdrawTradableOnly { get; set; }
    public bool EnableRetriever { get; set; }
    public bool EnableWorkshop { get; set; }
    public bool WorkshopDepositParts { get; set; }
    public bool WorkshopEntrustLeftovers { get; set; } = true;
    public bool WorkshopBatchTracked { get; set; }
    public bool WorkshopRetainerOverflow { get; set; } = true;
    public int WorkshopChestTab { get; set; } = 2;
    public bool WorkshopWithdrawAndDeliver { get; set; }
    public bool WorkshopManualDelivery { get; set; }
    public bool CraftingColors { get; set; } = true;
    // One selected queue per character. Existing runs and delivery lookups
    // must never pick up projects from the other saved queues.
    public List<WorkshopQueueSave> WorkshopQueues { get; set; } = [];
    public List<WorkshopQueueSave> SavedWorkshopQueues { get; set; } = [];
    public Dictionary<ulong,List<RetainerAssignment>> RetainerAssignments { get; set; } = [];
    public HashSet<ulong> UseRetainerAssignments { get; set; } = [];
    public List<RetainerInventoryRecord> OrganizerInventories { get; set; } = [];
    public Dictionary<string,PlanPublisher> PlanPublishers { get; set; } = [];
    public List<RetrievalPreset> RetrievalPresets { get; set; } = [];
    public bool EnableGilTrader { get; set; }
    public bool EnableTradeItemShortcut { get; set; }
    public SellerSettings Seller { get; set; } = new();
    public RetainerMarketOutbox MarketJournal { get; set; } = new();
    public AppearancePreference Appearance { get; set; } = new();
    public string CompanionSection { get; set; } = "housing";
    public bool CompanionMenuCollapsed { get; set; }
    public Dictionary<string, TestingLocal> TestingByPairing { get; set; } = [];
    public Dictionary<string, string> TestingDrafts { get; set; } = [];
    public Dictionary<string,string> TestingDraftBases { get; set; } = [];
    public string TestingTesterId { get; set; } = "";
    public string TestingTesterName { get; set; } = "";
    public bool? EnableCameraTools { get; set; }
    public bool RememberCameraHeight { get; set; }
    public Shortcut CameraShortcut { get; set; } = new();
    public float PreferredCameraHeight { get; set; }
    public Configuration Snapshot()
    {
        // Published observation/roster records are immutable. Copy their mutable list
        // containers, but do not serialize the large history on the game's thread.
        var small=(Configuration)MemberwiseClone();
        small.VisitTimings=[];
        small.VoyageHauls=[];small.VoyageStock=[];
        small.FleetWear=new();
        small.VentureBooks=[];small.SavedFcAccess=[];small.TestingByPairing=[];small.MarketJournal=new();small.OrganizerInventories=[];
        small.AdventureRounds=[];small.CachedAdventures=[];small.SharedRoster=null;small.Discoveries=[];small.Houses=[];
        small.Planting=[];small.Tending=[];small.SentEvents=[];small.RetrievalPresets=[];
        var copy=System.Text.Json.JsonSerializer.Deserialize<Configuration>(System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(small))!;
        copy.VisitTimings=new(VisitTimings??[]);
        copy.FleetWear=FleetWear.Snapshot();
        copy.VoyageHauls=[..VoyageHauls];
        copy.VoyageStock=VoyageStock.ToDictionary(e=>e.Key,e=>new Dictionary<uint,VoyageBagReward>(e.Value));
        copy.OrganizerInventories=OrganizerInventories.Select(r=>r with {Slots=r.Slots.ToArray()}).ToList();
        copy.RetrievalPresets=RetrievalPresets.Select(p=>p with {Items=p.Items.ToArray(),RecipeChoices=p.RecipeChoices is null?null:new(p.RecipeChoices),SendCategories=p.SendCategories?.ToArray(),Entrust=p.Entrust is {} e?new(new(e.Keep),new(e.CategoryKeep),e.Protected.ToArray()):null}).ToList();
        copy.VentureBooks=VentureBooks.ToDictionary(e=>e.Key,e=>e.Value.Snapshot());
        copy.SavedFcAccess=new(SavedFcAccess);
        copy.TestingByPairing=new(TestingByPairing);copy.MarketJournal=MarketJournal.Snapshot();
        copy.AdventureRounds=new(AdventureRounds);copy.CachedAdventures=CachedAdventures;copy.SharedRoster=SharedRoster;copy.Discoveries=[..Discoveries];copy.Houses=[..Houses];
        copy.Planting=[..Planting];copy.Tending=[..Tending];copy.SentEvents=[..SentEvents];
        return copy;
    }
    public AdventureBoard[] CachedAdventures { get; set; } = [];
    public string AdventurePairingHash { get; set; } = "";
    public Dictionary<string,AdventureChecklistRound> AdventureRounds { get; set; } = [];
    public string AdventureRoundsPairing { get; set; } = "";
    public string SelectedAdventure { get; set; } = "";
    public List<MarketShoppingRequest> MarketShoppingItems { get; set; } = []; // Legacy single list.
    public List<MarketShoppingList> MarketShoppingLists { get; set; } = [];
    public Dictionary<string, MarketShoppingState> ShoppingByPairing { get; set; } = [];
    public int MarketRefreshSeconds { get; set; } = 30;
    public int VoyageTankGil { get; set; }
    public int VoyageKitGil { get; set; } = -1;
    public int VoyageRepairInterval { get; set; } = 3;
    public int VoyageSaleFee { get; set; } = 5;
    public int VoyageMarketShare { get; set; } = 100;
    public List<VoyageLootReport> VoyageLootReports { get; set; } = [];
    public DateTimeOffset VoyageTrackingStart { get; set; }
    public List<VoyageHaul> VoyageHauls { get; set; } = [];
    public Dictionary<string,Dictionary<uint,VoyageBagReward>> VoyageStock { get; set; } = [];
    public Dictionary<string,List<VoyageLoan>> VoyageSpareLoans { get; set; } = [];
    public Dictionary<string,uint[]> LocalVoyageSpares { get; set; } = [];
    public Dictionary<ulong,Dictionary<string,uint[]>> OutboundVoyageSpares { get; set; } = [];
    public Dictionary<string,ushort[]> MissingVoyageSpares { get; set; } = [];
    public Dictionary<string,VoyageExchange> PendingVoyageExchanges { get; set; } = [];
    public List<string> VoyageHistory { get; set; } = [];
    public string VoyageSyncScope { get; set; } = "";
    public Dictionary<string,string> VoyageSyncBase { get; set; } = [];
    public Dictionary<string,Dictionary<string,string>> VoyageScopeCopies { get; set; } = [];
    public Dictionary<string,string> VoyageOrders { get; set; } = new();
    public Dictionary<string,Dictionary<uint,uint>> VoyagePlanLootTargets { get; set; } = [];
    public Dictionary<string,uint[]> VoyagePlans { get; set; } = new();
    public bool DepositVoyageRewardsWhenFull { get; set; } = true;
    public Dictionary<string,Dictionary<uint,VoyageBagReward>> VoyageBagRewards { get; set; } = new();
    public bool RestockSubmarinesFromChest { get; set; } = true;
    public bool AutoFitSubmarineUpgrades { get; set; } = true;
    // Per-FC, local to this client. An empty set gives new and existing
    // automatic 2+2 fleets gil priority without rewriting their paired orders.
    public HashSet<string> BalancedWeeklyRefits { get; set; } = [];
    public bool EntrustReplacedSubmarineParts { get; set; } = true;
    public bool AutoRegisterSubmarines { get; set; }
    public Dictionary<string,DateTimeOffset> FirstSubmarineOffers { get; set; } = [];
    public bool AutoUpgradeSharkBridge { get; set; } = true;
    public int SubmarineFuelReserve { get; set; } = 50;
    public int SubmarineRepairReserve { get; set; } = 10;
    public int SubmarineSpaceReserve { get; set; } = 20;
    public Dictionary<string,int> ObservedServiceAccountIndices { get; set; } = [];
    public Dictionary<string,int> ObservedCharacterServiceAccounts { get; set; } = [];
    public Dictionary<string,string> ObservedCharacterAccountKeys { get; set; } = [];
    public bool GardenAdventureInspect { get; set; } = true;
    public bool GardenAdventureTend { get; set; } = true;
    public bool GardenAdventurePlant { get; set; }
    public bool GardenAdventureHarvest { get; set; }
    public bool RetainerAdventureApplyPrices { get; set; } = true;
    public bool RetainerAdventurePrivate { get; set; }
    public bool RetainerAdventureSwitch { get; set; }
    public bool GardenAdventureSwitch { get; set; }
    public bool GardenCareWalk { get; set; }
    public HashSet<string> GardenResyncBatches { get; set; } = [];
    public bool EnableCofferMarkers { get; set; }
    public bool CofferMinimap { get; set; } = true;
    public bool AutoOpenCoffers { get; set; }
    public int CofferStyle { get; set; }
    public bool CofferMainMap { get; set; } = true;
    public bool FollowAntiAfk { get; set; }
    public bool EnableKeyboundBrawler { get; set; }
    public bool KeyboundAutoRepeat { get; set; }
    public bool KeyboundUseRoutines { get; set; }
    public bool KeyboundStopAtRewardGoal { get; set; } = true;
    public bool KeyboundGoalDefaultsApplied { get; set; }
    public Dictionary<string,HashSet<uint>> EventRewardWishes { get; set; }=[];
    public HashSet<string> EventRewardReceipts { get; set; }=[];
    public bool KeyboundUseJournalWishlist { get; set; } = true;
    public Dictionary<ulong,Dictionary<string,int>> KeyboundShopping { get; set; } = [];
    public Dictionary<ulong,List<uint>> KeyboundRoundEarnings { get; set; } = [];
    public bool KeyboundRunInBackground { get; set; } = true;
    public int KeyboundMinDelayMs { get; set; } = KeyboundPolicy.SoftMinMs;
    public int KeyboundMaxDelayMs { get; set; } = KeyboundPolicy.SoftMaxMs;
    public int KeyboundSubmitDelayMs { get; set; } = KeyboundPolicy.SoftSubmitMs;
    public bool EnableFollowThem { get; set; }
    public FollowThemSettings FollowThem { get; set; } = new();
    public QuickLootSettings QuickLoot { get; set; } = new();
    public bool EnableQuickLoot { get; set; }
    public Dictionary<string, bool> SharedAccountExpanded { get; set; } = [];
    public Dictionary<string, bool> PlantingAccountExpanded { get; set; } = [];
    public Dictionary<string, FloatingLauncherOptions> FloatingLaunchers { get; set; } = [];
    public int TabOrderVersion { get; set; }
    public List<string> TabOrder { get; set; } = [];
    public bool HouseCharactersFirst { get; set; } = true;
    public Dictionary<string, List<string>> HiddenCharacters { get; set; } = [];
    public Dictionary<string, List<string>> CharacterOrders { get; set; } = [];
    public Shortcut EquinoxShortcut { get; set; } = new();
    public Shortcut PlantingShortcut { get; set; } = new();
    public Shortcut FashionShortcut { get; set; } = new();
    public bool NotifyGardenTending { get; set; } = true;
    public bool NotifyGardenRisk { get; set; } = true;
    public bool NotifyGardenHarvest { get; set; } = true;
    public bool NotifyGardenDead { get; set; } = true;
    public bool NotifyGardenMaturity { get; set; } = true;
    public bool NotifyGardenUnknownCare { get; set; } = true;
    public bool NotifyHousingLottery { get; set; } = true;
    public bool NotifyMaintenance { get; set; } = true;
    public bool NotifyFashionLink { get; set; } = true;
    public bool NotifyPlantingUnavailable { get; set; } = true;
    public bool NotifyBrowserErrors { get; set; } = true;
    public Dictionary<string,FleetAccess> FleetAccessRecords { get; set; } = new();
    public Dictionary<string,FleetChestPage> FleetChestPages { get; set; } = new();
    public Dictionary<string,byte[]> FleetUnlockedSectors { get; set; } = new();
    internal sealed record RankReading(uint Registration,int Rank,long Return,long Experience,long Needed);
    [System.Text.Json.Serialization.JsonInclude]
    internal Dictionary<string,RankReading> FleetRankReadings { get; set; } = [];
    public SubmarineWear FleetWear { get; set; } = new();
    public bool NotifySubmarines { get; set; } = true;
    public bool NotifyGardenCare { get; set; } = true;
    public bool NotifyHouseEntries { get; set; }
    public bool RefreshSharedInBackground { get; set; } = true;
    public bool NotifyHousingWarnings { get; set; } = true;
    public Dictionary<string, DateTimeOffset> HousingWarnings { get; set; } = [];
    public SharedRoster? SharedRoster { get; set; }
    public string WelcomeVersion { get; set; } = "";
    public List<BidFavorite> BidFavorites { get; set; } = [];
    public Dictionary<string,List<BidFavorite>> SavedPlotRecoveryCopies { get; set; } = [];
    public bool SavedPlotsMigrated { get; set; }
    public string SavedPlotsPairingHash { get; set; } = "";
    public bool MapAethernetTravel { get; set; } = false;
    public bool NearbyTravelMenu { get; set; } = false;
    public int NearbyTravelMenuPosition { get; set; } = 0;
    public bool TravelCommandSuggestions { get; set; } = false;
    public int TravelCity { get; set; } = 2;
    public int ShoppingCity { get; set; }
    public int ShoppingArrival { get; set; }
    public int Version { get; set; } = 4;
    public bool SyncEnabled { get; set; }
    public string HousingUpgradePairingHash { get; set; } = "";
    public List<string> HousingUpgradeNotified { get; set; } = [];
    public string PairingKey { get; set; } = "";
    public string InstallationId { get; set; } = "";
    public List<SquareEnixLoginGroup> SquareEnixLoginGroups { get; set; } = [];
    public List<LoginAccountGroup> LoginAccountGroups { get; set; } = [];
    public List<string> SentEvents { get; set; } = [];
    public List<PlantingRecord> Planting { get; set; } = [];
    public List<SyncEvent> Discoveries { get; set; } = [];
    public bool SyncCharacterDetails { get; set; } = true;
    public bool SyncHouseDetails { get; set; } = true;
    public bool SyncCollections { get; set; } = true;
    public bool SyncAutoRetainer { get; set; } = true;
    public bool SyncActivities { get; set; } = true;
    public bool TrackGardens { get; set; }
    public List<TendingRecord> Tending { get; set; } = [];
    public List<HouseObservation> Houses { get; set; } = [];
}






public sealed record VoyageBagReward(int Floor,int Quantity)
{
    public int Available(int held)=>Math.Clamp(held-Floor,0,Quantity);
}
public sealed record VoyageLootStop(uint Sector,Dictionary<uint,int> Items);
public sealed record VoyageLootReport(string Receipt,VoyageLootStop[] Stops);
public sealed record VoyageHaul(string Receipt,DateTimeOffset At,string Owner,Dictionary<uint,int> Items,bool Historical=false);

public sealed record HouseStep(float X,float Y,float Z,float Heading,bool Jump=false,int Push=0)
{
    public System.Numerics.Vector3 Position()=>new(X,Y,Z);
}
public sealed record HouseTrail(string Key,long Revision,HouseStep[] Points);
public sealed partial class HouseRouteBook
{
    public long Cursor {get;set;}
    public Dictionary<string,HouseTrail> Cloud {get;set;}=new();
    public Dictionary<string,HouseTrail> Queue {get;set;}=new();
    public Dictionary<string,HouseTrail> Conflicts {get;set;}=new();
    public static bool UsesLeg(int mode,bool indoor)=>indoor?mode==3:mode is 2 or 3;
    // Match the nearest point along a recorded segment, including sparse samples.
    // Earlier segments win ties at crossings so we never shortcut an entire loop.
    internal static int JoinIndex(HouseStep[] path,System.Numerics.Vector3 pos,
        Func<System.Numerics.Vector3,System.Numerics.Vector3,bool> clear)
    {
        if(!Valid(path) || path.Length<2)return -1;
        float best=float.PositiveInfinity;
        int index=-1;
        for(int i=0;i<path.Length-1;i++){
            var a=path[i].Position();
            var segment=path[i+1].Position()-a;
            var t=Math.Clamp(System.Numerics.Vector3.Dot(pos-a,segment)/Math.Max(.00001f,segment.LengthSquared()),0f,1f);
            var join=a+t*segment;
            float d=System.Numerics.Vector3.DistanceSquared(pos,join);
            if(!float.IsFinite(d) || d>.85f*.85f || Math.Abs(pos.Y-join.Y)>.55f || d>=best)continue;
            if(!clear(pos,join))continue;
            // Preserve a jump or timed push when resuming at its launch point.
            index=t<=.001f || ((path[i].Jump || path[i].Push>0) && t*segment.Length()<.32f) ? i : i+1;
            best=d;
        }
        return index;
    }
    // Called after the nearby door and any matching saved route have been checked.
    public static bool ResetAtLanding(int mode,bool clickable)=>UsesLeg(mode,false) && !clickable;

    public static bool Reached(Address plot,Address entry,bool workshop)=>
        !entry.Apartment && entry.WorldId==plot.WorldId && entry.TerritoryTypeId==plot.TerritoryTypeId &&
        entry.Ward==plot.Ward && entry.Plot==plot.Plot && entry.Workshop==workshop && (workshop||entry.Room==0);
    public static string Key(uint world,uint district,int ward,int plot,bool workshop)=>
        $"{world}/{district}/{ward}/{plot}/"+(workshop?"workshop":"door");
    public HouseStep[] Read(string key)=>Queue.GetValueOrDefault(key)?.Points??Cloud.GetValueOrDefault(key)?.Points??[];
    public void Edit(string key,HouseStep[] points)
    {
        if(points.Length>0)ClearWarning(key);
        Queue[key]=new(key,Cloud.GetValueOrDefault(key)?.Revision??0,points);
        Conflicts.Remove(key);
    }
    public static bool Valid(HouseStep[]? points)
    {
        if(points==null || points.Length==1 || points.Length>1200)return false;
        for(int i=0;i<points.Length;i++){
            var p=points[i];
            if(p==null || !(Math.Abs(p.X)<4096 && Math.Abs(p.Y)<4096 && Math.Abs(p.Z)<4096 && Math.Abs(p.Heading)<=7) ||
               p.Push is <0 or >2000 || i>0 && System.Numerics.Vector3.Distance(points[i-1].Position(),p.Position())>5)return false;
        }
        return true;
    }
    public void Apply(HouseTrail[] changes,HouseTrail? sent,HouseTrail? ack)
    {
        void Store(HouseTrail t){
            if(t.Revision<=0 || string.IsNullOrEmpty(t.Key) || !Valid(t.Points))throw new InvalidDataException("Invalid shared house route");
            if(t.Revision<=(Cloud.GetValueOrDefault(t.Key)?.Revision??0))return;
            if(t.Points.Length>0 && !Queue.ContainsKey(t.Key) && !Read(t.Key).SequenceEqual(t.Points))
                ClearWarning(t.Key);
            Cloud[t.Key]=t;
        }
        foreach(var t in changes){Store(t);Cursor=Math.Max(Cursor,t.Revision);}
        if(sent==null)return;
        if(ack==null || ack.Key!=sent.Key)throw new InvalidDataException("Missing house route receipt");
        Store(ack);
        if(!Queue.TryGetValue(sent.Key,out var local))return;
        if(!ReferenceEquals(local,sent)){
            if(ack.Points.SequenceEqual(sent.Points))Queue[sent.Key]=local with {Revision=ack.Revision};
            return;
        }
        Queue.Remove(sent.Key);
        if(!ack.Points.SequenceEqual(sent.Points))Conflicts[sent.Key]=sent;
    }
}
