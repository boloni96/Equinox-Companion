using System.Numerics;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Game.ClientState.Objects.Enums;
using Dalamud.Game.ClientState.Objects.Types;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.Game.Control;

namespace EquinoxCompanion;

public sealed partial class Plugin
{
    private sealed record VRequest(long Revision,string Origin,string Person,string[] Characters,bool AtBell,bool Watch,bool Joint,
        SupplyAction Action=SupplyAction.Normal,bool Unlock=false,Dictionary<string,VentureClassChoice[]>? ClassPlans=null,
        bool RescueAttacks=false,bool RainOfDeath=false,Dictionary<string,VentureStarterReview>? StarterReviews=null,
        Dictionary<string,int>? PriorStarters=null,DateTimeOffset? TimersUntil=null,SupplyPiece? PostOnly=null,SupplyPiece[]? Batch=null,int OtherLimit=0,
        GcTour? Daily=null,FleetTour? AfterFleet=null,VentureCheckpoint? Checkpoint=null);
    private sealed class VRun(VRequest request,SharedCharacter origin,SharedCharacter[] stops)
    {
        public readonly VRequest Request=request;
        public readonly RoutineEstimate? Clock=request.Action==SupplyAction.Normal?new(DateTimeOffset.UtcNow):null;
        public bool BellComplete;
        public int BellTotal,StartingSkipped;
        public string TimingHold="";
        public readonly SharedCharacter Origin=origin;
        public readonly Queue<SharedCharacter> Stops=new(stops);
        public int Count=stops.Length,HomeRetries;
        public readonly Dictionary<string,Guid> MaterialStops=[];
        public readonly Dictionary<string,SharedCharacter> Deferred=[];
        public AutoVisitHistory Visits=new();
        public long BellCheckedAt;
        public bool BellInterrupted,HomeSwitchStarted,FleetStartFailed;
        public SharedCharacter Target=>Stops.Count==0?Origin:Stops.Peek();
        public string Progress=>Returning?"":$"{Math.Min(Count,Count-Stops.Count+1)}/{Count}";
        public string Title=>Request.Unlock?"Unlock & prepare":Request.Action switch
        {
            SupplyAction.GcRequests=>Request.Daily?.Scan!=null?"GC daily scan":"GC turn-ins",
            SupplyAction.Scan=>"Retainer scan",SupplyAction.Prepare=>"Preparation",SupplyAction.Shop=>"Starter gear",
            SupplyAction.Restock=>"Venture restock",SupplyAction.Delivery=>"Expert Delivery",SupplyAction.Post=>OtherPost?"Post selected gear":"Post venture reward",SupplyAction.Cleanup=>"Venture gear cleanup",SupplyAction.StoreOther=>"Store selected gear",_=>"Auto Ventures"
        };
        public VStage Stage;
        public DateTimeOffset Next,Deadline,Started;
        public int Location,Sent,Collected,Skipped;
        public int Equipped,Starters,Posted,TurnedIn,TokensBought,Stored;
        public int MaterialUnits,MaterialSpent;
        public string MaterialIssue="";
        public string MaterialResult=>(MaterialUnits>0?$" · {MaterialUnits:N0} materials for {MaterialSpent:N0} seals":"")+
            (MaterialIssue.Length>0?" · "+MaterialIssue:"");
        public WardrobeVisit? Wardrobe;
        public bool WardrobeChecked;
        public DateTimeOffset SteeringSince;
        public DateTimeOffset CraftWaitSince;
        public RouteContext? SteeringRoute;
        public string? WalkRun;
        public bool CleanupWalk=>Stage==VStage.Wardrobe && Wardrobe is {OwnsStorage:false,Door:0,Shard:false} ||
            (Request.Action is SupplyAction.Cleanup or SupplyAction.StoreOther || CleanupDue) &&
            (Stage==VStage.Walk || Stage==VStage.Supplies && Visit is {Phase:SupplyPhase.Reach,Shard:false});
        public bool CanGuideWalk=>CleanupWalk || CanGuideVentureLeg(Stage,Request.Action,Visit?.Phase,
            Visit?.Shard==true,Walking,SteeringSince!=default);
        public readonly HashSet<SupplyStamp> SaleHolds=new(VentureReceiptPolicy.SameReward);
        public readonly Dictionary<SupplyStamp,VentureMarket.BellPrice> BellPrices=[];
        public VentureMarket.Check? CleanupQuote;
        public SupplyPiece[] CleanupApproved=[];
        public bool SupplyAfterPost;
        public bool CleanupDue,CleanupSpace,PendingDelivery;
        public VenturePosting? Posting;
        public readonly HashSet<SupplyStamp> CheckedForSale=new(VentureReceiptPolicy.SameReward);
        public string PostResult="";
        public bool OtherPost=>Request.Action==SupplyAction.Post && Request.PostOnly==null && Request.Batch is {Length:>0};
        public bool OtherPostStarted;
        public long GearSpent;
        public int InitialSkipped,CheckedCharacters,ScannedRetainers,NoneHired,HiringLocked;
        public VentureQuestVisit? UnlockVisit;
        public int Unlocked,AlreadyUnlocked,GuildsUnlocked;
        public VentureClassChoice[]? SavedChoices;
        public VentureClassChoice[] ClassPlan=>SavedChoices??Request.ClassPlans?.GetValueOrDefault(Target.Id)??[];
        public bool RecheckGear;
        public VentureFleetPause? Pause;
        public VendorSelection? Selection;
        public string PromptKey="",PromptWindow="";
        public DateTimeOffset PromptAt;
        public bool HasRetainerDialogue=>Stage is >=VStage.Select and <=VStage.Close && PromptWindow is "Talk" or "SelectOk";
        public string DialogueStatus=>$"{Row.Name} · check retainer dialogue · "+RetainerMenuPolicy.Plain(PromptKey);
        public readonly HashSet<string> TutorialPages=new(StringComparer.Ordinal);
        public bool UnlockVerified,AccessCounted;
        public List<string> ReviewHolds=[];
        public readonly List<string> UnlockNeeded=[];
        public VentureBellResult BellNotice;
        public Vector3[]? MarketApproach;
        public uint ApproachVendor;
        public int ApproachIndex;
        public Vector3 LastApproachPosition;
        public DateTimeOffset ApproachProgress;
        public string LastSkip="";
        public readonly HashSet<string> SkippedOrders=[];
        public readonly Dictionary<string,VentureRetainer[]> Verify=[];
        public GearBatch Gear=new();
        public bool Walking,SpaceTried,Returning,Reopened,OpenedSaddle,OwnStorage,Filtered,EntrustTried;
        public ulong Owner,Bell,Retainer,ExitRetainer;
        public uint Territory;
        public RetrieverPort? Port;
        public readonly HashSet<string> Done=[];
        public readonly HashSet<string> FundingHolds=[];
        public bool RetriedAfterRestock,FundingChecked,UsedReserve,AssigningFromReserve;
        public bool CheckFunding=>SupplyForecast.RecheckAfterBell(UsedReserve,FundingHolds.Count>0,FundingChecked,RetriedAfterRestock);
        public VentureRetainer Row=null!;
        public VentureOrder Order=null!;
        public VenturePlan? Plan;
        public VentureInfo? Task;
        public string InterruptedAssignment="";
        public string Id="";
        public (uint Id,int Count)[] Rewards=[];
        public ChestMove? Merge;
        public SupplyForecast? Forecast;
        public readonly HashSet<string> Helpers=[];
        public VentureInfo? Original;
        public Dictionary<(int Bag,int Slot),uint>? BeforeLoot;
        public SupplyVisit? Visit;
        public readonly HashSet<ulong> CheckedMaterialChests=[];
        public MaterialChestVisit? MaterialChest;
        public Guid ChestPlan;
        public string ChestQueue="";
        public bool GcHomeAttempted;
        public VentureMarket.Check? PriceCheck;
        public bool Supplied,PublicBell;
        public DateTimeOffset BellArrival;
        public int PrepStage,PrepJob;
        public DateTimeOffset ClassConfirmed;
        public bool RefreshStarter,StarterOnly,StarterVerified,RecheckingStarter,EndStarterVisit;
        public VentureStarterReview? ReviewPlan=>Request.StarterReviews?.GetValueOrDefault(Target.Id);
        public DateTimeOffset StarterStableSince;
        public (uint Hand,uint Source,int Held,int Bag,int Slot)? StarterSample;
        public readonly HashSet<string> RefreshedStarters=[];
        public uint Starter;
        public EquipmentVisit? Equipment;

        public void Go(VStage stage,DateTimeOffset now,int seconds=30)
        {
            PriceCheck=null;
            SteeringSince=default;SteeringRoute=null;WalkRun=null;CraftWaitSince=default;
            Stage=stage;Started=now;Deadline=now.AddSeconds(seconds);Next=now.AddMilliseconds(350);
            TutorialPages.Clear();
            if(stage is VStage.Walk or VStage.Gear or VStage.Supplies)
            {
                MarketApproach=null;ApproachVendor=0;ApproachIndex=0;ApproachProgress=default;
            }
            if(stage==VStage.Open)BellNotice=VentureBellResult.Unknown;
        }
    }
    private HashSet<string>? ventureDialoguePause;
    private VRun? ventureRun;
    private VRequest? ventureRequest;
    private string ventureWatcher="",ventureWaiting="";
    private DateTimeOffset ventureCheck,ventureTimerRecheck;
    private readonly Dictionary<string,DateTimeOffset> ventureRetry=[];
    private readonly Dictionary<string,DateTimeOffset> ventureVerifyRetry=[];
    private bool VentureBusy=>ventureRequest!=null || ventureRun!=null || recoveringBell;
    // Login keeps progressing at the title screen while venture ticks wait for a loaded player.
    private string VentureLiveStatus
    {
        get
        {
            if(ventureRun!=null && Reconnecting(ventureRun))return ventureStatus;
            if(recoveringBell || bellExit.Active && ventureRun is {Stage:VStage.Leave})return bellExitStatus;
            if(ventureRun is {PromptWindow.Length:>0} active && DateTimeOffset.UtcNow-active.PromptAt>TimeSpan.FromSeconds(2))
                return active.HasRetainerDialogue?active.DialogueStatus:ventureStatus+" · checking "+active.PromptWindow;
            if(ventureRun is not {Stage:VStage.Switch} run)return ventureStatus;
            var target=run.Target;
            return VentureBellPolicy.SwitchStatus(target.Name,target.World,run.Returning,
                assignedLogin?.Target.Id==target.Id?characterTravelStatus:null,assignedLogin==null?assignedLoginError:null);
        }
    }
    private string VentureWaitStatus=>ventureWatcher!="" && !VentureBusy?ventureWaiting:"";
    // Build the notice when polling or finishing a run, never while drawing.
    private string VentureWatchNotice(SharedPerson person,string status,DateTimeOffset now)=>
        ventureRetry.Count==0 ? status : VentureBellPolicy.WithNextRetry(status,
            person.Characters.Select(c=>(c.Name,ventureRetry.GetValueOrDefault(c.Id))),now);
    private bool VentureWithFleet=>ventureRequest?.Joint==true||ventureRun?.Request.Joint==true||
        ventureRequest?.AfterFleet!=null;
    private bool VentureDuty(bool preparing=false)=>Conditions[ConditionFlag.InCombat]||Conditions[ConditionFlag.InDutyQueue]||
        Conditions[ConditionFlag.BoundByDuty]||(Conditions[ConditionFlag.Crafting] && !(preparing && ArtisanInstalled()))||Conditions[ConditionFlag.Unconscious]||
        Conditions[ConditionFlag.TradeOpen]||HelperInCutscene();
    // A Normal round already owns the login. Only consult the fleet again
    // in ContinueBeforeHome, after all its stops and transactions have ended.
    private bool? VisitFleetPriority(VRun run,DateTimeOffset now)=>
        run.Request.Daily?.Scan==null && AutoVisitHistory.CanYieldToFleet(run.Request.Action,run.Request.AtBell,run.Request.Joint)
            ? FleetPriorityState(now,false) : false;
    private bool? FleetPriorityState(DateTimeOffset now,bool nearby)
    {
        if(fleetRun!=null||fleetTour!=null||voyageStart!=null||fleetWatch?.Preparing==true)return true;
        if(fleetWatch is not {} watch || config.SharedRoster?.People.FirstOrDefault(p=>p.Id==watch.PersonId) is not {} person)return false;
        var view=GetFleetView();
        if(view==null||submarineDisplayCache.Busy)return null;
        return WatchReturns(watch,person,view.Index,now,out var next,out _).Count>0 ||
            (nearby && next is long t && t<=now.ToUnixTimeSeconds()+300);
    }
    private VentureRetainer[] VentureChecks(VentureDirectory directory,string cid,DateTimeOffset now,bool watch) =>
        VentureSelection.VerifyAtBell(directory.For(cid),r=>VOrder(VK(cid,r)),
            r=>watch && ventureVerifyRetry.GetValueOrDefault(VK(cid,r))>now);

    private bool VentureDue(string cid,DateTimeOffset now,bool group,bool automatic,bool verify,bool joint=false,Dictionary<string,Guid>? materialStops=null,bool includeMaterials=false)
    {
        if(VS.BellResults.ContainsKey(cid) || automatic && VS.VentureQuestNeeded.Contains(cid))return false;
        if(automatic && ventureRetry.GetValueOrDefault(cid)>now)return false;
        if(verify)return true;
        if(VSnapshot(cid) is not {} data)return false;
        if(ReceiptDue(cid,now) && data.Rows.Any(r=>VOrder(VK(cid,r)).Enabled))return true;
        var times=new List<long>();
        var cfg=SupplyFor(cid);
        var forecast=cfg.Enabled?Forecast(cid,data):default;
        bool canSupply=cfg.Enabled && cfg.Buy && forecast.NeedsRestock(cfg) && !VS.Review.Contains(cid)
            && supplyRetry.GetValueOrDefault(cid)<=now && SupplyToday(cid)<cfg.Daily;
        // A workshop's joint bell visit cannot travel to the GC. Let the
        // normal route take this character with permission to restock.
        if(joint && canSupply && forecast.DispatchGap(cfg)>0)return false;
        if(canSupply && data.Tokens<=forecast.For(cfg.Reserve) && forecast.Active>0)return true;
        if(!joint && !group && cfg.Enabled && !VS.Review.Contains(cid) && Player.IsLoaded &&
            CurrentSharedCharacter()?.Id==cid && Player.HomeWorld.RowId==Player.CurrentWorld.RowId &&
            !Conditions[ConditionFlag.OccupiedSummoningBell] && data.Rows.Any(r=>VOrder(VK(cid,r)).Enabled) &&
            RewardCleanupDue(cid,cfg,forecast,now))return true;
        if(canSupply && !joint && !group && Player.IsLoaded && Player.CurrentWorld.RowId==Player.HomeWorld.RowId &&
           CurrentSharedCharacter()?.Id==cid && !Conditions[ConditionFlag.OccupiedSummoningBell])
        {
            var live=forecast with{Tokens=VentureTokens()};
            if(live.Below(cfg.Restock) && live.Recovery(cfg,VS.Recovering.Contains(cid)) && SupplyToday(cid)<cfg.Daily)
            {
                var funds=SupplyFunds();
                if(funds.Company>0 && funds.Rank>0 && funds.Max>0 &&
                    (live.Buy(cfg,funds.Balance,SupplyToday(cid))>0 ||
                     cfg.Deliver && funds.Rank>=6 && funds.Balance<funds.Max && SupplyPreview(cid).Any(p=>p.Automatic ||
                        cfg.SaleLimit>0 && p.Verified && ventureMarket.Due(Player.HomeWorld.RowId,p,now))))return true;
            }
        }
        foreach(var row in data.Rows)
        {
            string id=VK(cid,row);
            var order=VOrder(id);
            if(!order.Enabled||row.Job==0)continue;
            if(GearRetryDue(cid,row,order,now))return true;
            var task=NextVenture(id,row,order);
            if(task==null && row.Task==0)continue;
            if(row.Task==0 && task?.Block(row)!="")continue;
            if(automatic && row.Task==0 && task!=null && !canSupply &&
                (data.Tokens<task.Cost || cfg.Enabled && (forecast.Unknown>0 || !forecast.CanAssign(cfg,task.Cost,true))))continue;
            if(row.Task>0 && row.Return<=0)continue;
            times.Add(row.Task==0?0:row.Return);
        }
        long stamp=now.ToUnixTimeSeconds();
        if(group?VenturePolicy.Ready(times.ToArray(),stamp):times.Any(t=>t<=stamp))return true;
        if(!includeMaterials || joint || !SharedMaterialStop(cid,now,out var plan))return false;
        if(materialStops!=null)materialStops[cid]=plan;
        return true;
    }
    private string? VentureStartBlocker(bool atBell,bool joint,DateTimeOffset now,out bool timersBusy)
    {
        timersBusy=false;
        if(assignedLogin!=null)return "Character switch · "+characterTravelStatus;
        if(atBell && !VisibleFollowAddon("RetainerList"))return "Open the retainer list at the summoning bell";
        if(gearRouting || armoireRunning)return "Finish gear storage first";
        if(RetainerWorkBlocker() is {} busy)return busy;
        if(joint)return fleetTour==null?"The submarine tour ended":null;
        if(CurrentIndicatorWork(false,allowGatherHandoff:true) is {} work)
            return string.IsNullOrEmpty(work.Detail)?work.Label:work.Label+" · "+work.Detail;
        var priority=FleetPriorityState(now,false);
        timersBusy=priority==null;
        if(priority==true)return "Submarines have priority · "+(fleetWatch?.Status??fleetMessage);
        return null;
    }
    private void ReportVentureBlock(string reason,bool atBell,bool watch,bool joint)
    {
        if(watch){ventureWaiting=reason;ventureStatus="Always ON Ventures · "+reason;return;}
        ventureStatus="Start blocked · "+reason;
        RecordTravelPrompt("Venture start blocked",new{reason,atBell,joint,workshopRunning,workshopCombinedStage,workshopWithdrawalPending});
        if(atBell)PrintEquinox("Auto Ventures · "+ventureStatus);
    }
    private void RequestVentures(SharedPerson person,IEnumerable<SharedCharacter> members,bool atBell=false,bool watch=false,bool joint=false,SupplyAction action=SupplyAction.Normal,bool unlock=false,
        Dictionary<string,VentureClassChoice[]>? classPlans=null,bool rescueAttacks=false,bool rainOfDeath=false,SupplyPiece? postOnly=null,SupplyPiece[]? batch=null,GcTour? daily=null,FleetTour? afterFleet=null)
    {
        if(unlock && (action!=SupplyAction.Prepare || atBell || watch || joint || QuestActionBusy))
        {ventureStatus="Finish the current quest or helper before starting unlocks.";return;}
        var current=CurrentSharedCharacter();
        if(!VoyagesPaired||current==null||current.ContentId!=Player.ContentId.ToString()||!person.Characters.Any(x=>x.Id==current.Id))
        {ventureStatus="Log in on this person's verified character to start.";return;}
        if(VentureBusy)return;
        if(VentureStartBlocker(atBell,joint || afterFleet!=null,DateTimeOffset.UtcNow,out _) is {} reason)
        {ReportVentureBlock(reason,atBell,watch,joint);return;}
        var targets=members.DistinctBy(x=>x.Id).ToArray();
        if(action==SupplyAction.Delivery){
            if(supplyApproved.Length==0 || targets.Length!=1 || targets[0].Id!=current.Id)return;
            batch=supplyApproved.ToArray();
        }
        if(action==SupplyAction.Post)
        {
            if(watch || joint || targets.Length!=1 || targets[0].Id!=current.Id || VS.Review.Contains(current.Id) ||
                Player.CurrentWorld.RowId!=Player.HomeWorld.RowId)return;
            if(postOnly!=null){if(!postOnly.Verified || batch!=null)return;}
            else
            {
                if(!VentureRewardPolicy.OtherBatch(batch) || PostingBlock(SupplyFor(current.Id))!="")return;
                batch=batch!.ToArray();
            }
        }
        if(action==SupplyAction.Cleanup && (targets.Length!=1 || targets[0].Id!=current.Id || atBell || joint ||
            batch==null || batch.Any(p=>!p.Verified) || Player.CurrentWorld.RowId!=Player.HomeWorld.RowId))return;
        if(action==SupplyAction.StoreOther && (targets.Length!=1 || targets[0].Id!=current.Id || atBell || joint || watch ||
            batch is not {Length:>0} || batch.Any(p=>!p.CanStoreOther) || batch.DistinctBy(p=>p.Id).Count()!=batch.Length ||
            Player.CurrentWorld.RowId!=Player.HomeWorld.RowId || VS.Review.Contains(current.Id)))return;
        var reviews=new Dictionary<string,VentureStarterReview>();
        var priorStarters=new Dictionary<string,int>();
        if(action==SupplyAction.Prepare)
            foreach(var c in targets)
            {
                foreach(var (key,job) in PriorStarterChoices(c))priorStarters[key]=job;
                if(StarterReviewFor(c) is {} review)reviews[c.Id]=review;
            }
        ventureRequest=new(++ventureRevision,current.Id,person.Id,targets.Select(x=>x.Id).ToArray(),atBell,watch,joint,
            action,unlock,classPlans,unlock && rescueAttacks,unlock && rescueAttacks && rainOfDeath,reviews,priorStarters,PostOnly:postOnly,Batch:batch,
            OtherLimit:action==SupplyAction.Post && postOnly==null?SupplyFor(current.Id).SaleLimit:0,Daily:daily,AfterFleet:afterFleet);
        venturePoll=default;
        ventureStatus="Checking paired venture plans…";
    }
    private void BeginVentureRoute(VRequest request,DateTimeOffset now)
    {
        var current=CurrentSharedCharacter();
        var person=config.SharedRoster?.People.FirstOrDefault(x=>x.Id==request.Person);
        void Block(string why)=>ReportVentureBlock(why,request.AtBell,request.Watch,request.Joint);
        if(person==null || current==null || current.Id!=request.Origin || current.ContentId!=Player.ContentId.ToString() ||
            !person.Characters.Any(c=>c.Id==current.Id))
        {Block("The logged-in character or pairing changed");return;}
        var resume=request.Checkpoint?.Verify(person);
        if(request.Checkpoint is {} bookmark && (resume==null || bookmark!=ventureBook.Route ||
            resume.Id!=current.Id && GardenServiceAccount(resume)<0))
        {Block("Check the saved venture logins and pending receipts before resuming");return;}
        var parent=request.AfterFleet;
        if(request.Joint && (fleetTour is not {BellOperator:{} visited} tourAtBell ||
            tourAtBell.Pairing!=config.PairingKey || tourAtBell.Person!=person.Id || ventureWatcher!=person.Id ||
            !AutoVisitHistory.CanShareBell(visited,current,Player.ContentId) || !CanRevisit(tourAtBell.Visits,current.Id,now)))
        {Block("Workshop operator or venture settings changed");return;}
        if(parent!=null && (parent!=fleetTour || parent.Pairing!=config.PairingKey || parent.Person!=person.Id ||
            ventureWatcher!=person.Id || parent.Starter==null || !AutoVisitHistory.CanContinue(person,parent.Starter,current,Player.ContentId)))
        {Block("Submarine tour, character or pairing changed");return;}
        if(VentureStartBlocker(request.AtBell,request.Joint || parent!=null,now,out var timersBusy) is {} reason)
        {Block(reason);return;}
        if(VentureDuty(preparing:true))
        {Block("Finish the current combat, duty, trade, cutscene or craft first");return;}
        // Do not discard a synced Start click just because the submarine
        // display is being rebuilt. Recheck ownership and priority on retry.
        if(timersBusy){
            if(!VentureBellPolicy.WaitForTimers(request.TimersUntil,now))
            {Block("Submarine timers unavailable · refresh Submarines and try Start again");return;}
            ventureRequest=request.TimersUntil.HasValue?request:request with{TimersUntil=now.AddSeconds(15)};
            ventureTimerRecheck=now.AddMilliseconds(250);
            ventureStatus="Checking submarine timers · Auto Ventures will start when clear";
            return;
        }
        var directory=request.Action==SupplyAction.Normal?VentureProfiles():null;
        bool includeMaterials=directory!=null && !request.AtBell && !request.Joint && workshopHelp!=null && CanShopAhead();
        var planned=new List<SharedCharacter>();
        var deferred=new List<SharedCharacter>();
        var materialStops=new Dictionary<string,Guid>();
        var checks=new Dictionary<string,VentureRetainer[]>();
        int skipped=0;
        string lastSkip="";
        var candidates=person.Characters.Where(c=>request.Characters.Contains(c.Id) && (!request.AtBell || c.Id==current.Id)).ToArray();
        if(request.Action==SupplyAction.GcRequests && (request.Daily is not {} tour || request.AtBell || request.Joint ||
            candidates.Length!=tour.Lists.Count || !GcTourValid(tour,now) || candidates.Any(c=>!GcTourMember(tour,c))))
        {ventureStatus="GC requests or characters changed. Review today's lists again.";return;}
        if(request.Unlock && (QuestActionBusy || candidates.Length!=request.Characters.Length ||
            candidates.Any(c=>VS.BellResults.ContainsKey(c.Id) ||
                VSnapshot(c.Id)?.Rows is not {Length:>0} rows || request.ClassPlans?.GetValueOrDefault(c.Id) is not {} plan ||
                (VS.Review.Contains(c.Id) ? plan.Length!=0 || !CanCheckStarter(c) :
                    !VentureSupplyPolicy.ChoicesMatch(VS,c.Id,rows,plan)))))
        {ventureStatus="Unlock list changed. Review the characters in Preparation and start again.";return;}
        // A previous unverified receipt blocks preparation on its owner only. Scans and dispatch stay available.
        SharedCharacter[] held=[];
        if(request.Action==SupplyAction.Prepare)
        {
            (candidates,held)=VS.SplitPreparation(candidates,HasIdleGearTarget,CanCheckPreparation);
            foreach(var c in held)NotePreparationHold(c);
        }
        var holds=held.Select(c=>c.Name).ToList();
        foreach(var c in candidates)
        {
            if(resume!=null && (VS.Review.Contains(c.Id) || ventureRetry.GetValueOrDefault(c.Id)>now))
            {
                skipped++;
                deferred.Add(c);
                lastSkip=c.Name+" · "+(VS.Review.Contains(c.Id)?"pending receipt":
                    $"retry after {ventureRetry[c.Id].ToLocalTime():HH:mm:ss}");
                VentureNote(c.Name,"Still deferred · "+lastSkip);
                continue;
            }
            VentureRetainer[] pending=directory==null?[]:VentureChecks(directory,c.Id,now,request.Watch);
            if(parent!=null && !CanRevisit(parent.Visits,c.Id,now))continue;
            if(directory!=null && !request.AtBell && !VentureDue(c.Id,now,parent!=null && c.Id!=current.Id,
                request.Watch || c.Id!=current.Id,pending.Length>0,request.Joint,materialStops,includeMaterials))continue;
            if(c.Id!=current.Id && GardenServiceAccount(c)<0)
            {
                skipped++;
                if(resume!=null)deferred.Add(c);
                lastSkip=c.Name+" · verify the service account before switching";
                VentureNote(c.Name,"Skipped · verify the service account before switching");
                continue;
            }
            planned.Add(c);
            if(pending.Length>0)checks[c.Id]=pending;
        }
        var home=resume??parent?.Starter??current;
        var stops=AutoVisitHistory.OrderStops(planned,current.Id,home.Id);
        if(stops.Length==0 && (resume==null || resume.Id==current.Id))
        {
            if(resume!=null && skipped==0){ventureBook.Route=null;ventureDirty=true;}
            ventureStatus=held.Length>0?"Preparation"+VentureSupplyPolicy.ReviewSummary(holds)+" · verify items and balances on each character"+
                (skipped>0?$" · {skipped} skipped · "+lastSkip:""):
                skipped>0?$"{skipped} skipped · "+lastSkip:"No eligible retainers due on a verified character.";
            return;
        }
        ventureRun=new(request with {AfterFleet=null},home,stops){Owner=Player.ContentId,Skipped=skipped,InitialSkipped=skipped+held.Length,LastSkip=lastSkip,ReviewHolds=holds};
        if(parent!=null)
        {
            ventureRun.Visits=parent.Visits;
            LogVoyage("",$"Continuing directly to Auto Ventures · {stops[0].Name} · returning to {home.Name} afterwards");
            FinishTour(parent);
        }
        else if(request.Joint && fleetTour!=null)ventureRun.Visits=fleetTour.Visits;
        foreach(var c in deferred)ventureRun.Deferred[c.Id]=c;
        ventureRun.Returning=stops.Length==0;
        SaveVentureProgress(ventureRun,now);
        foreach(var (cid,pending) in checks)ventureRun.Verify[cid]=pending;
        foreach(var (cid,plan) in materialStops)ventureRun.MaterialStops[cid]=plan;
        ventureRun.Go(VStage.Prepare,now,180);
        if(request.Action==SupplyAction.Cleanup)ventureRun.Next=now;
        VentureNote(current.Name,ventureRun.Title+$" · {stops.Length} character(s)"+VentureSupplyPolicy.ReviewSummary(holds));
    }
    private void NotePreparationHold(SharedCharacter c) =>
        VentureNote(c.Name,"Preparation skipped · "+VS.ReviewMessage(c.Id));
    // Check before a supply trip and again on the first bell list, never in the
    // middle of a purchase or equipment transfer. A scan can still read the roster.
    private bool WaitForVentureAccess(VRun run,DateTimeOffset now,bool list)
    {
        if(run.Request.Action is not (SupplyAction.Prepare or SupplyAction.Normal or SupplyAction.Shop or SupplyAction.Scan))return false;
        var access=ObserveVentureAccess(run.Target,now);
        if(access==VentureAccess.Unlocked)return false;
        if(access==VentureAccess.Unknown && now-run.Started<TimeSpan.FromSeconds(22))
        {
            ventureStatus=run.Target.Name+" · checking Retainer Ventures unlock";
            return true;
        }
        if(access==VentureAccess.Locked && !run.UnlockNeeded.Contains(run.Target.Name))
            run.UnlockNeeded.Add(run.Target.Name);
        if(run.Request.Action==SupplyAction.Scan)return false;
        string reason=access==VentureAccess.Locked?"complete "+VentureBellPolicy.UnlockQuest:"could not verify the quest journal";
        run.Skipped++;
        if(access==VentureAccess.Unknown)run.LastSkip=run.Target.Name+" · "+reason;
        VentureNote(run.Target.Name,"Skipped · "+reason+" · no gear purchased or classes changed");
        ReleaseVentureWork(run);
        if(list && !run.Request.AtBell)CloseSellerAddon("RetainerList");
        run.Go(VStage.Leave,now,40);
        return true;
    }
    private bool TryJointVentures(FleetTour tour,SharedCharacter visited,DateTimeOffset now)
    {
        if(VentureBusy || tour!=fleetTour || tour.Pairing!=config.PairingKey || !Player.IsLoaded ||
            ventureWatcher.Length==0 || ventureWatcher!=tour.Person || CurrentSharedCharacter() is not {} current ||
            !AutoVisitHistory.CanShareBell(visited,current,Player.ContentId) ||
            config.SharedRoster?.People.FirstOrDefault(x=>x.Id==ventureWatcher) is not {} person ||
            !CanRevisit(tour.Visits,current.Id,now) ||
            !VentureDue(current.Id,now,false,true,VentureChecks(VentureProfiles(),current.Id,now,true).Length>0,joint:true))return false;
        RequestVentures(person,[current],watch:true,joint:true);
        if(ventureRequest?.Joint!=true)return false;
        tour.BellOperator=visited;
        tour.Deadline=now.AddSeconds(40);
        fleetMessage=current.Name+" · checking ready retainers before leaving";
        LogVoyage("",fleetMessage);
        return true;
    }
    private void ReleaseVentureWork(VRun run)
    {
        if(run.MaterialChest is {} chest)
        {
            run.MaterialChest=null;
            CancelMaterialChestVisit(chest);
        }
        if(run.Request.Daily?.Scan is {} scan)
        {
            ReleaseGcTimers(scan);
            ReleaseGcParking(scan);
        }
        if(run.Wardrobe!=null)ReleaseVentureWardrobe(run);
        if(run.Posting!=null)ReleaseVenturePosting(run);
        run.Port?.Release();run.Port=null;
        if((run.Visit?.Shard==true || run.PublicBell || run.Gear.Shard) && nativeAethernetTrip!=null)StopNativeAethernet("Supply visit stopped");
        run.Visit=null;
        if(run.Walking){StopIndependentWalk("Venture movement ended");run.Walking=false;}
        if(run.OwnStorage)
        {
            if(localStorageRunning)StopChest("Venture packing stopped.");
            if(organizeRunning)StopOrganize("Venture packing stopped.");
            run.OwnStorage=false;
        }
        if(run.OpenedSaddle){CloseSellerAddon("InventoryBuddy");CloseSellerAddon("InventoryBuddy2");run.OpenedSaddle=false;}
    }
    private static string VentureCounts(VRun run)=>
        $"Finished · {run.Collected} collected · {run.Sent} dispatched · {run.Skipped} skipped";
    private void StopVentures(string message,bool disable=false,bool recoverBell=false)
    {
        if(GcTourActive)
        {
            if(gcHandIn?.Route!=null)CancelGcRequestTurnIn();
            if(nativeWorldTrip?.Owner=="gc-requests")StopNativeWorldTravel("GC turn-ins stopped.");
            gcTourMessage=message;
            if(ventureRun?.Request.Daily is {Service.Length:>0} || ventureRequest?.Daily is {Service.Length:>0})
                deliveryNotice=message;
        }
        if(recoveringBell)EndBellExit();
        if(disable)ventureWatcher="";
        ventureRequest=null;
        if(ventureRun is {} run)
        {
            CancelRoutineReconnect(run);
            if(recoverBell)RecoverTimedOutBell(run,DateTimeOffset.UtcNow);
            if(run.PriceCheck!=null)ventureMarket.Cancel();
            StopVentureUnlock(run,message);
            if(run.Stage==VStage.Switch && assignedLogin!=null)CancelAssignedLogin(message);
            if(run.Stage==VStage.Travel && run.Location<2 && (estateTrip!=null||estateHomeReturn!=null))StopEstateTravel(message);
            ReleaseVentureWork(run);
            VentureNote(run.Target.Name,message);
        }
        SetYesAlreadyPause(ref ventureDialoguePause,"EquinoxCompanion.Ventures",false);
        ventureRun=null;
        venturePoll=default;
        ventureStatus=message;
        var now=DateTimeOffset.UtcNow;
        ventureCheck=now.AddSeconds(10);
        if(ventureWatcher!="" && config.SharedRoster?.People.FirstOrDefault(p=>p.Id==ventureWatcher) is {} person)
            ventureWaiting=VentureWatchNotice(person,"Checking timers",now);
    }
    private void SkipVentureStop(VRun run,DateTimeOffset now,string reason)
    {
        if(run.Returning)
        {
            if(AutoVentureTour(run.Request) && OwnsVentureRoute(run))RetryVentureHome(run,now,reason);
            else StopVentures("Return failed · "+reason,true);
            return;
        }
        if(run.Request.Daily!=null)VentureNote(run.Target.Name,run.Title+" skipped · "+reason);
        else
        {
            ventureRetry[run.Target.Id]=now.AddMinutes(15);
            if(AutoVentureTour(run.Request))run.Deferred[run.Target.Id]=run.Target;
            VentureNote(run.Target.Name,$"Skipped · {reason} · retry after {ventureRetry[run.Target.Id].ToLocalTime():HH:mm:ss}");
        }
        run.Skipped++;run.LastSkip=reason;
        ReleaseVentureWork(run);
        run.Go(VStage.Leave,now,40);
    }
    private void TickVentures(DateTimeOffset now)
    {
        try
        {
            if(!Player.IsLoaded || character!=Player.ContentId || Conditions[ConditionFlag.LoggingOut])
                rewardWatch.Reset();
            TickOtherPrices(now);
            bool startingDeliveryTour=ventureRequest?.Daily is {Service.Length:>0};
            using(TimeStage("Ventures: sharing"))TickVentureSharing(now);
            if(startingDeliveryTour && !GcTourActive)
                deliveryNotice=gcTourMessage="GC turn-ins could not start · "+ventureStatus;
            TickGcAfterTrade(now);
            if(ventureMarket.Pending is {} query){
                if(!VoyagesPaired || !Player.IsLoaded || ventureRun!=null && ventureRun.PriceCheck!=query){
                    ventureMarket.Cancel();previewRefresh=0;
                }
                else if(ventureMarket.Tick(marketSearch,Player.ContentId,Player.HomeWorld.RowId,now))previewRefresh=0;
            }
            if(!VoyagesPaired || recoveringBell)return;
            bool bell=Player.IsLoaded && Conditions[ConditionFlag.OccupiedSummoningBell];
            bool list=bell && VisibleFollowAddon("RetainerList");
            bool available=Player.IsLoaded && character==Player.ContentId && (now>=characterReadyAt || list);
            if(available && !Conditions[ConditionFlag.BetweenAreas] && !Conditions[ConditionFlag.LoggingOut])
                using(TimeStage("Ventures: gear verification"))CheckRecordedRewards(now);
            if(ventureObservation.Due(available?Player.ContentId:0,bell,list,now))
            {
                using var observationTiming=TimeStage("Ventures: retainer observation");
                var current=CurrentSharedCharacter();
                if(current==null || (CaptureVentures(current,now)==null &&
                   (list || !VS.BellResults.ContainsKey(current.Id))))ventureObservation.Retry(now,bell);
            }
            if(ventureRun is {} run)
            {
                if(!Reconnecting(run) && now>=run.Next)using(TimeStage("Ventures: route"))TickVentureRoute(run,now);
                return;
            }
            if(available && !bell && ventureRequest==null && now>=rewardPoll)using(TimeStage("Ventures: reward history"))CheckRewardHistory(now);
            if(available && now>=receiptPoll && VS.Review.Count>0)
            {
                receiptPoll=now.AddSeconds(2);
                if(CurrentSharedCharacter() is {} idle && receiptRetry.GetValueOrDefault(idle.Id)<=now)
                    CheckPendingPurchase(idle,now);
            }
            if(gcAfterTrade!=null || gatherStorageTrip!=null || ventureWatcher.Length==0 || ventureRequest!=null || now<ventureCheck)return;
            using var scheduleTiming=TimeStage("Ventures: Always ON");
            ventureCheck=now.AddSeconds(10);
            if(!ventureSynced){ventureWaiting="Waiting for Journal sync";return;}
            if(!Player.IsLoaded || CurrentSharedCharacter() is not {} logged ||
                config.SharedRoster?.People.FirstOrDefault(x=>x.Id==ventureWatcher && x.Characters.Any(c=>c.Id==logged.Id)) is not {} person)
            {ventureWaiting="Waiting for the selected person";return;}
            void Waiting(string status)=>ventureWaiting=VentureWatchNotice(person,status,now);
            var fleet=FleetPriorityState(now,true);
            if(fleet!=false){Waiting(fleet==true?"Submarines first":"Checking submarine timers");return;}
            if(RetainerWorkBlocker() is {} blocker){Waiting(blocker);return;}
            if(CurrentIndicatorWork(false,allowGatherHandoff:true) is {} work){Waiting("Waiting for "+work.Label);return;}
            if(VentureDuty(preparing:true)||WorkflowTravelActive()||VisibleFollowAddon("SelectYesno"))
            {Waiting(VisibleFollowAddon("SelectYesno")?"Close the open confirmation":WorkflowTravelActive()?"Waiting for travel":"Waiting for the current game activity");return;}
            var directory=VentureProfiles();
            bool includeMaterials=workshopHelp!=null && CanShopAhead();
            var ready=person.Characters.Where(x=>VentureDue(x.Id,now,x.Id!=logged.Id,true,VentureChecks(directory,x.Id,now,true).Length>0,
                    includeMaterials:includeMaterials)
                && (x.Id==logged.Id||GardenServiceAccount(x)>=0)).ToArray();
            Waiting(ready.Length==0?SupplyWaitReason(logged,now):$"{ready.Length} characters ready");
            if(ready.Length>0)RequestVentures(person,ready,watch:true);
        }
        catch(Exception ex){StopVentures("Auto Ventures paused · "+ex.Message,true);PrintEquinox(ventureStatus);}
    }
    private IGameObject? VentureBell(Vector3 pos,ulong id)
    {
        var name=DataManager.GetExcelSheet<Lumina.Excel.Sheets.EObjName>().GetRowOrDefault(2000401)?.Singular.ToString();
        return Objects.Where(o=>o.Address!=0 && (id==0||o.GameObjectId==id) &&
            o.ObjectKind is ObjectKind.EventObj or ObjectKind.HousingEventObject or ObjectKind.EventNpc &&
            ((o.ObjectKind==ObjectKind.EventObj && o.BaseId==2000401)||(!string.IsNullOrEmpty(name)&&o.Name.TextValue.Equals(name,StringComparison.OrdinalIgnoreCase))||
             o.Name.TextValue.Equals("Summoning Bell",StringComparison.OrdinalIgnoreCase)||o.Name.TextValue=="リテイナーベル"))
            .OrderByDescending(o=>o.IsTargetable).ThenBy(o=>Vector3.DistanceSquared(pos,o.Position)).FirstOrDefault();
    }
    // Only the walk can be steered. Never extend a pending door confirmation,
    // item operation or vendor dialog, or take control of a separate trip.
    private bool YieldVentureWalk(VRun run,DateTimeOffset now)
    {
        if(!run.CanGuideWalk || !Player.IsLoaded || run.Owner!=Player.ContentId)return false;
        if(!run.CleanupWalk)
        {
            // A failed route must still report its error. Never release a
            // different walk, even on the same character in the same area.
            if(run.SteeringSince==default)
            {
                if(!RouteBeingNavigated || !OwnsGuidedWalk(run) || independentTerritory!=Client.TerritoryType ||
                    independentWalkFailure.Length!=0)return false;
            }
            else if(run.SteeringRoute is not {} route || route.Run!=independentNavigationRun ||
                route.Territory!=Client.TerritoryType || route.World!=Player.CurrentWorld.RowId || RouteBeingNavigated)
            {
                StopVentures("Route changed during manual guidance.");
                return true;
            }
        }
        if(questMovementPause.Observe(now,!FollowStopTextEntryActive() && FollowMovementKeysHeld()))
        {
            if(run.SteeringSince==default)
            {
                run.SteeringSince=now;
                if(run.Walking)
                {
                    string reason="Manual guidance during "+run.Title;
                    // Release the route and its movement immediately, but let the
                    // existing recorder keep this exact destination during the pause.
                    if(RouteBeingNavigated && independentCharacter==run.Owner && independentTerritory==Client.TerritoryType)
                    {
                        stoppedRoute=run.SteeringRoute=CurrentRouteContext(reason);
                        stoppedRouteUntil=default; // Only PendingVentureWalk can keep it alive.
                    }
                    StopIndependentWalk(reason);
                    run.Walking=false;
                }
                VentureNote(run.Target.Name,$"{run.Title} · {run.Stage} paused for manual movement");
            }
            run.TimingHold="Manual movement";
            ventureStatus=run.Title+" paused for your movement · release to continue";
            return true;
        }
        if(run.SteeringSince==default)return false;
        var pause=now-run.SteeringSince;
        if(run.SteeringRoute!=null && ReferenceEquals(stoppedRoute,run.SteeringRoute))
        {
            FinishLearnedWalk();
            stoppedRoute=null;
        }
        run.SteeringRoute=null;
        run.SteeringSince=default;
        run.Deadline+=pause;
        run.Started+=pause;
        if(run.Wardrobe is {} wardrobe)wardrobe.Missing=default;
        run.MarketApproach=null;
        if(run.Visit is {} visit)visit.Approach=new();
        ventureStatus=run.Title+" · resuming from your position";
        VentureNote(run.Target.Name,$"{run.Title} · resuming {run.Stage} from your position after {pause.TotalSeconds:F1}s");
        return false;
    }

    private unsafe void TickVentureRoute(VRun run,DateTimeOffset now)
    {
        run.Next=now.AddMilliseconds(300);
        run.TimingHold="";
        if(run.MaterialChest is {} chest)
        {
            TickVentureMaterialChest(run,chest,now);
            return;
        }
        if(run.Stage==VStage.WaitFleet){TickVentureFleetPause(run,now);return;}
        // Work can start between the roster poll, sync and actual departure.
        if(DeferQueuedShopping(run,now))return;
        if(run.Request.Daily is {} daily && !run.Returning && run.Stage!=VStage.Switch && !GcTourValid(daily,now))
        {StopVentures("GC day or pairing changed. Review the new requests.");return;}
        if(run.Request.Daily!=null && run.Stage is (VStage.Prepare or VStage.ParkGc) && nativeWorldTrip?.Owner=="gc-requests")
        {
            if(run.Stage==VStage.ParkGc)run.Started=now;
            run.Deadline=now.AddSeconds(120);
            ventureStatus=run.Target.Name+" · "+nativeTravelStatus;
            return;
        }
        if(run.Stage is VStage.Prepare or VStage.Switch && Player.IsLoaded && run.Owner==Player.ContentId &&
            (ArtisanDepartureWait(now) ?? GatheringDepartureWait(now)) is {} gathering)
        {
            // Wait for the current craft or gathering interaction on the original character.
            // They must not exhaust the timer for a trip that hasn't started yet.
            run.Deadline=now.AddSeconds(run.Stage==VStage.Switch?360:180);
            run.TimingHold="Current task";
            ventureStatus=gathering;
            return;
        }
        if(run.Stage==VStage.Posting && now>run.Deadline && TryLeaveUnconfirmedListing(run,now))return;
        // The exit monitor owns the complete bell sequence, including gaps
        // between windows. Its warning and retry clock must outlive the route
        // timeout so resolving a protected prompt can resume the same queue.
        if(run.Stage==VStage.Leave && !run.Request.AtBell && AtSummoningBell &&
            run.Owner==Player.ContentId && (!run.Request.Joint || fleetTour!=null))
        {
            ventureStatus=WorkflowWait(now,true,run.ExitRetainer) ?? "Leaving summoning bell";
            run.Deadline=now.AddSeconds(40);
            return;
        }
        if(run.Stage!=VStage.Switch && Player.IsLoaded && run.Owner==Player.ContentId &&
            CheckVentureWindows(run,now))return;
        if(run.Request.Joint && fleetTour==null){StopVentures("Fleet stopped.");return;}
        // The quest runner owns its dialogs, combat handoff and per-step timeouts.
        if(run.Stage==VStage.Unlock){TickVentureUnlock(run,now);return;}
        if(YieldVentureWalk(run,now))return;
        // A list can enter Quick Synthesis between the preparation check
        // and the walk. Only hold a safe approach, never a transaction.
        if((run.Request.Action==SupplyAction.Cleanup || run.CleanupDue) &&
            (run.CleanupWalk || run.Stage==VStage.Locate) && Player.IsLoaded && run.Owner==Player.ContentId &&
            !Conditions[ConditionFlag.BetweenAreas] && !Conditions[ConditionFlag.BetweenAreas51] &&
            !Conditions[ConditionFlag.LoggingOut] && !WorkflowTravelActive())
        {
            if(ArtisanDepartureWait(now) is {} wait)
            {
                if(run.CraftWaitSince==default)
                {
                    run.CraftWaitSince=now;
                    if(run.Walking && RouteBeingNavigated && independentCharacter==run.Owner &&
                        Client.TerritoryType==independentTerritory && independentWalkFailure.Length==0)
                    {
                        StopIndependentWalk("Waiting for Artisan before gear cleanup");
                        run.Walking=false;
                        run.MarketApproach=null;
                    }
                }
                run.TimingHold="Artisan";
                ventureStatus=wait;
                return;
            }
            if(run.CraftWaitSince!=default)
            {
                var paused=now-run.CraftWaitSince;
                run.Deadline+=paused;
                run.Started+=paused;
                run.CraftWaitSince=default;
            }
        }
        if(now>run.Deadline)
        {
            if(run.Stage==VStage.ParkGc)
            {FinishGcParking(run,now,"FC arrival not confirmed before timeout");return;}
            if(run.Stage==VStage.Open && Player.IsLoaded && run.Owner==Player.ContentId &&
                run.Territory==Client.TerritoryType && VisibleFollowAddon("RetainerList"))
            {run.Go(VStage.List,now);return;}
            // A failed bell location should use the other verified estates
            // and then the public bell before deferring the character. Only
            // interrupt an estate trip this run started, never external travel.
            if(AutoVentureTour(run.Request) && run.Stage is VStage.Locate or VStage.Travel &&
                run.Location<2 && OwnsVentureRoute(run) && !VentureDuty() &&
                !AtSummoningBell && !VisibleFollowAddon("Talk") && !VisibleFollowAddon("SelectOk") &&
                !VisibleFollowAddon("SelectYesno") && WorkflowWait(now)==null)
            {
                if(run.Stage==VStage.Travel && (estateTrip!=null || estateHomeReturn!=null))
                    StopEstateTravel("Bell destination timed out");
                if(!WorkflowTravelActive())
                {
                    VentureNote(run.Target.Name,"Bell "+run.Stage+" timed out · "+ventureStatus);
                    NextBell("Bell destination timed out");
                    return;
                }
            }
            bool nextBell=run.Stage is VStage.Walk or VStage.Open && run.Location<2 && !run.Request.AtBell &&
                !AtSummoningBell && !VisibleFollowAddon("Talk") && !VisibleFollowAddon("SelectOk");
            if(!nextBell && run.Stage!=VStage.Saddle &&
                RecoverVentureTimeout(run,now,"Timeout during "+run.Stage+" · "+ventureStatus))return;
            if(run.Equipment is {} visit)
            {
                StopVentures(visit.Row.Name+" · gear check timed out during "+visit.Phase+" · "+ventureStatus,true);
                return;
            }
            if(run.Stage==VStage.Gear || run.Gear.Moving!=null){StopVentures("Gear action timed out · check the last action before retrying",true);return;}
            if(run.Stage==VStage.Wardrobe){StopVentures("Storage time limit · "+ventureStatus+" · remaining gear kept",true);return;}
            if(run.Stage==VStage.Posting)
            {
                var message=run.Posting?.Phase==PostPhase.Open?"Sale editor unavailable · no listing submitted · ":"Listing unconfirmed · ";
                StopVentures(message+ventureStatus+" · inspect Seller and your items before retrying.",true,recoverBell:true);return;
            }
            if(run.Stage==VStage.Supplies){StopVentures("Supply timeout · "+ventureStatus+" · inspect the game window before restarting.",true);return;}
            if(run.Stage==VStage.Open && Player.IsLoaded && run.Owner==Player.ContentId && run.Territory==Client.TerritoryType)
            {
                // The list may arrive on the timeout tick. A pending dialogue
                // also proves we reached the bell. Never leave for another bell
                // while waiting for a player to resolve an unfamiliar message.
                if(VisibleFollowAddon("RetainerList")){run.Go(VStage.List,now);return;}
                if(AtSummoningBell || VisibleFollowAddon("Talk") || VisibleFollowAddon("SelectOk"))
                {
                    StopVentures(run.Target.Name+" · bell reached · check the open window and retry · "+
                        RetainerMenuPolicy.Plain(run.PromptKey),true);
                    return;
                }
            }
            if(run.Stage is VStage.Walk or VStage.Open && run.Location<2 && !run.Request.AtBell){NextBell("Bell could not be reached");return;}
            if(run.Stage==VStage.Saddle){EndVenturePacking(run,now);return;}
            if(run.Stage is VStage.Prepare or VStage.Leave or VStage.Travel or VStage.Switch || run.Returning)
            {StopVentures("Timed out · "+VentureLiveStatus,true,recoverBell:true);return;}
            if(run.HasRetainerDialogue)
            {
                ventureRetry[run.Target.Id]=now.AddMinutes(15);
                StopVentures(run.DialogueStatus,true,recoverBell:true);
                return;
            }
            if(run.Stage is >=VStage.Select and <=VStage.Verify or VStage.Merge or VStage.Pack or VStage.Entrust)
            {
                // A missing receipt must never trigger a second dispatch.
                ventureRetry[run.Target.Id]=now.AddMinutes(15);
                StopVentures(run.Stage is VStage.Ask or VStage.Verify ? "Timed out · "+ventureStatus :
                    "Check the retainer menu · "+run.Stage+" was not confirmed.",true,recoverBell:true);
                return;
            }
            SkipVentureStop(run,now,"Timeout during "+run.Stage);return;
        }
        if(!Player.IsLoaded || Conditions[ConditionFlag.BetweenAreas]||Conditions[ConditionFlag.BetweenAreas51]||Conditions[ConditionFlag.LoggingOut])return;
        if(VentureDuty()||VisibleFollowAddon("SelectYesno") && run.Stage is not (VStage.Supplies or VStage.Gear or VStage.Wardrobe) &&
            !(run.Stage==VStage.Menu && run.Request.Action==SupplyAction.Prepare && run.PrepStage==2)){run.TimingHold="Game activity";ventureStatus="Waiting for the current game activity";return;}
        var current=CurrentSharedCharacter();
        if(current==null||current.ContentId!=Player.ContentId.ToString())return;
        var target=run.Target;
        if(run.Stage==VStage.Switch)
        {
            if(assignedLogin!=null)return;
            if(current.Id!=target.Id){SkipVentureStop(run,now,assignedLoginError);return;}
            run.Owner=Player.ContentId;
            ventureStatus=target.Name+" · checking character data";
            run.Go(VStage.Prepare,now,120);
            return;
        }
        if(run.Owner!=Player.ContentId){StopVentures("Character changed outside the run.",true);return;}
        if(run.Stage==VStage.ParkGc)
        {
            TickGcParking(run,current,now);
            return;
        }
        if(run.Stage==VStage.ReadGcTimers)
        {
            TickGcTimerScan(run,current,now);
            return;
        }
        if(run.Stage==VStage.Wardrobe)
        {
            if(!RewardInventoryReady(now))return;
            if(current.Id!=target.Id || Player.HomeWorld.RowId!=Player.CurrentWorld.RowId || VS.Review.Contains(current.Id))
            {StopVentures("Storage context changed · gear kept",true);return;}
            TickVentureWardrobe(run,now);return;
        }
        if(run.Equipment is {} equipment)
        {
            if(current.Id!=target.Id)throw new InvalidOperationException("Character changed during equipment verification.");
            TickEquipment(run,equipment,now);
            return;
        }
        if(run.Stage==VStage.Gear)
        {
            if(current.Id!=target.Id){StopVentures("Character changed during a gear visit.",true);return;}
            TickVentureGear(run,now);return;
        }
        if(run.Stage==VStage.Supplies)
        {
            if(current.Id!=target.Id || Player.HomeWorld.RowId!=Player.CurrentWorld.RowId || sellerRun.Running ||
                organizeRunning || chestRunning || retrievalRun.Running || TraderRunning || retainerGilRunning)
            {StopVentures("Supply context changed.",true);return;}
            TickSupplyVisit(run,now);return;
        }
        if(run.Stage==VStage.Leave)
        {
            if(run.Request.AtBell && SellerAddon("RetainerList")==null && Conditions[ConditionFlag.OccupiedSummoningBell])return;
            if(!run.Request.AtBell && WorkflowWait(now,true,run.ExitRetainer) is {} leaving)
            {
                ventureStatus=leaving;
                return;
            }
            run.ExitRetainer=0;
            // Both Timers and the officer end here after closing their windows.
            // Keep this character at the front until its FC stop has resolved.
            if(BeginGcParking(run,now))return;
            // A manual cleanup is one character's single trip. Closing the
            // bell is a transition to the officer, not a character boundary.
            var priority=VisitFleetPriority(run,now);
            bool checkSupply=current.Id==target.Id && !run.Request.Joint && !run.Request.AtBell &&
                (run.Request.Action==SupplyAction.Cleanup && run.SupplyAfterPost ||
                 run.Request.Action==SupplyAction.Normal && (run.Done.Count>0 || run.BellPrices.Count>0 || run.FundingHolds.Count>0) &&
                 (!run.Supplied || run.PendingDelivery || run.CheckFunding));
            var remaining=VentureBellPolicy.AfterBell(run.Stops.Count,run.RecheckGear);
            var next=VentureBellPolicy.NextCharacter(remaining,priority);
            if(checkSupply && priority==null && now-run.Started<TimeSpan.FromSeconds(15))
            {
                ventureStatus=target.Name+" · checking submarine timers before the supply check";
                return;
            }
            if(next==VentureContinuation.Wait)
            {
                ventureStatus=$"Checking submarine timers · {remaining} characters remaining";
                return;
            }
            ReleaseVentureWork(run);
            if(checkSupply && priority==false && BeginSupply(run,now,true))return;
            if(!run.RecheckGear)
            {
                if(run.Clock is {} clock)
                {
                    int confirmed=run.BellComplete && run.Skipped==run.StartingSkipped?clock.Confirmed:0;
                    if(clock.Finish(config.VisitTimings??=new(),now,confirmed))SaveConfiguration();
                    run.BellComplete=false;
                    run.BellTotal=0;
                }
                if(run.Request.Action==SupplyAction.Normal)
                    run.Visits.LeftBell(target.Id,run.BellCheckedAt>0?run.BellCheckedAt:now.ToUnixTimeSeconds(),
                        run.BellInterrupted || run.FundingHolds.Count>0 && (run.Request.Joint || priority==true));
                run.FundingHolds.Clear();
                run.RetriedAfterRestock=run.FundingChecked=run.UsedReserve=run.AssigningFromReserve=false;
                run.BellCheckedAt=0;
                run.BellInterrupted=false;
                run.Retainer=0;
                run.MaterialStops.Remove(target.Id);
                run.Stops.Dequeue();
                SaveVentureProgress(run,now);
                run.UnlockVerified=run.AccessCounted=false;
                run.SavedChoices=null;
            }
            else if(!MayPauseForFleet(run) || run.Gear.Rules!=GearRules(target.Id) || VS.Review.Contains(target.Id))
            {StopVentures("Gear pause changed. Review Preparation before shopping.");return;}
            run.RefreshStarter=run.StarterOnly=run.StarterVerified=run.RecheckingStarter=run.EndStarterVisit=false;
            run.StarterSample=null;
            run.Gear=new();
            run.CleanupDue=run.CleanupSpace=run.PendingDelivery=run.WardrobeChecked=false;run.CheckedForSale.Clear();run.SaleHolds.Clear();
            run.CleanupQuote=null;run.CleanupApproved=[];run.SupplyAfterPost=false;run.BellPrices.Clear();
            run.Supplied=run.PublicBell=false;run.Forecast=null;run.Helpers.Clear();run.Original=null;
            run.Location=0;run.Bell=0;run.SpaceTried=run.Reopened=run.EntrustTried=false;run.Done.Clear();
            if(next==VentureContinuation.Submarines)
            {
                if(MayPauseForFleet(run))
                {
                    PauseVenturesForFleet(run,current,now);
                    return;
                }
                run.LastSkip="Submarines first";
                VentureNote(target.Name,$"Submarines first · {run.Stops.Count} characters remaining");
                run.Stops.Clear();
            }
            run.RecheckGear=false;
            run.GcHomeAttempted=false;
            run.Returning=run.Stops.Count==0;
            run.Go(VStage.Prepare,now,120);return;
        }
        if(run.Stage==VStage.Prepare)
        {
            if(run.Returning && !run.HomeSwitchStarted && ContinueBeforeHome(run,current,now))return;
            if(run.Request.AtBell && !run.Returning && !VisibleFollowAddon("RetainerList"))
            {StopVentures("The retainer list closed before starting.");return;}
            if(run.Returning && current.Id==target.Id)
            {
                int total=run.Count+run.InitialSkipped;
                var summary=run.Request.Action switch
                {
                    SupplyAction.GcRequests when run.Request.Daily?.Scan is {} scan=>FinishGcScan(run,scan,now),
                    SupplyAction.GcRequests=>$"GC turn-ins · {run.TurnedIn} verified · {run.Skipped} characters skipped · see Activity",
                    SupplyAction.Delivery=>ExpertDeliveryScan.Summary(run.Request.Batch?.Length??0,run.TurnedIn),
                    SupplyAction.StoreOther=>$"Gear · {run.Stored} stored · {Math.Max(0,(run.Request.Batch?.Length??0)-run.Stored)} kept · see Activity",
                    SupplyAction.Cleanup=>$"Gear · {run.Stored} stored · {run.Posted} listed · {run.TurnedIn} delivered · "+
                        $"{Math.Max(0,(run.Request.Batch?.Length??0)-run.Stored-run.TurnedIn-run.Posted)} kept · {run.TokensBought} Ventures bought"+run.MaterialResult,
                    SupplyAction.Post when run.OtherPost=>$"Selected gear · {run.Posted}/{run.Request.Batch!.Length} listed · "+
                        (VS.Review.Contains(target.Id)?"check the last listing in Expert Delivery":"see Activity for items kept"),
                    SupplyAction.Post=>run.PostResult.Length>0?run.PostResult:"No reward posted · see Activity",
                    SupplyAction.Scan=>VentureBellPolicy.ScanSummary(total,run.CheckedCharacters,run.ScannedRetainers,run.NoneHired,run.HiringLocked,run.Skipped),
                    SupplyAction.Prepare when run.Request.Unlock=>VentureUnlockPolicy.Summary(total,run.Unlocked,run.AlreadyUnlocked,
                        run.CheckedCharacters,run.Skipped-run.SkippedOrders.Count,run.SkippedOrders.Count,run.ReviewHolds.Count),
                    SupplyAction.Prepare=>VentureSupplyPolicy.PreparationSummary(total,run.CheckedCharacters,run.NoneHired,run.HiringLocked,
                        run.Skipped-run.SkippedOrders.Count,run.SkippedOrders.Count,run.ReviewHolds),
                    _=>VentureCounts(run)
                };
                if(run.Posted>0 && run.Request.Action is not (SupplyAction.Post or SupplyAction.Cleanup))summary+=$" · {run.Posted} listed";
                if(run.Request.Unlock)summary+=$" · {run.GuildsUnlocked} classes unlocked";

                if(run.Request.Action==SupplyAction.Prepare)
                    summary+=$" · {run.Starters} starters verified · {run.Equipped} pieces equipped · {run.GearSpent:N0} gil spent on gear";
                SaveVentureProgress(run,now,finished:true);
                StopVentures(summary+VentureBellPolicy.UnlockSummary(run.UnlockNeeded)+(run.LastSkip==""?"":" · "+run.LastSkip));
                if(run.Request.Daily is {Service.Length:>0} finished)ResumeGcGarden(finished.ResumeGarden);
                return;
            }
            if(PauseGatheringForFleet(null,now) is {} wait){
                run.Deadline=now.AddSeconds(180);
                run.TimingHold="Current task";
                ventureStatus=wait;return;
            }
            SetYesAlreadyPause(ref ventureDialoguePause,"EquinoxCompanion.Ventures",true);
            if(WorkflowTravelActive()||OtherRetainerAdventureWork()||sellerRun.Running||localStorageRunning)return;
            bool open=VisibleFollowAddon("RetainerList") && current.Id==target.Id;
            if((!open || run.Request.Unlock && !run.UnlockVerified) && WorkflowWait(now,true) is {} busy){ventureStatus=busy;return;}
            if(run.MaterialStops.TryGetValue(target.Id,out var sharedPlan))
            {
                // A retainer may have returned during the previous visit. Give
                // it priority, then check the remaining demand after the bell.
                if(VentureDue(target.Id,now,false,false,run.Verify.ContainsKey(target.Id),includeMaterials:false))
                    run.MaterialStops.Remove(target.Id);
                else if(current.Id==target.Id)
                {
                    if(open){CloseSellerAddon("RetainerList");return;}
                    StartSharedMaterialStop(run,now,sharedPlan);
                    return;
                }
                else if(!SharedMaterialStop(target.Id,now,out var latest) || latest!=sharedPlan)
                {
                    ventureStatus=target.Name+" · shared materials no longer needed";
                    run.Go(VStage.Leave,now,40);
                    return;
                }
            }
            if(current.Id!=target.Id)
            {
                if(run.Request.AtBell || run.Request.Joint){StopVentures("Character changed.");return;}
                if(!HasRecentWorldStatus(now)){ventureStatus=WorldStatusWait(now);return;}
                if(!StartAssignedCharacterSwitch(target,allowLinkedAccounts:run.Request.Daily is not {Service.Length:>0})){SkipVentureStop(run,now,characterTravelStatus);return;}
                if(run.Returning)run.HomeSwitchStarted=true;
                ventureStatus=(run.Returning?"Returning to ":"Switching to ")+target.Name;
                run.Go(VStage.Switch,now,360);return;
            }
            if(VentureSpace()<0)return;
            if(run.Request.Daily!=null)
            {
                BeginGcTourVisit(run,current,now,open);
                return;
            }
            if(run.Request.Action==SupplyAction.Normal && !run.Returning && !run.Request.Joint &&
                VSnapshot(target.Id) is {} snapshot)
            {
                var cfg=SupplyFor(target.Id);
                run.CleanupSpace|=cfg.Enabled && VentureRewardPolicy.LowSpace(VentureSpace());
                run.CleanupDue|=VentureVisitCleanup(target.Id,cfg,Forecast(target.Id,snapshot with{Tokens=VentureTokens()}),VentureSpace(),now);
            }
            if(!run.Returning && !run.Supplied && !run.Gear.Started && CanCheckPurchase(target) &&
                CheckPendingPurchase(target,now))
            {
                if(now-run.Started<TimeSpan.FromSeconds(30))
                {
                    ventureStatus=target.Name+" · checking previous vendor purchase";
                    run.Next=now.AddMilliseconds(350);
                    return;
                }
                receiptRetry[target.Id]=now.AddHours(1);
                VentureNote(target.Name,"Inventory or receipt unavailable · previous purchase remains on hold");
            }
            if(!run.Returning && !run.Gear.Started && run.Request.Action==SupplyAction.Prepare &&
                (run.ReviewPlan!=null || CanCheckStarter(target)))
                run.StarterOnly=true;
            if(run.Request.Unlock && !run.UnlockVerified && !run.Returning && !run.StarterOnly)
            {
                if(open || Conditions[ConditionFlag.OccupiedSummoningBell]){ventureStatus="Leaving the bell before starting the quest";return;}
                BeginVentureUnlock(run,now);return;
            }
            if(!run.Returning && !run.Request.Joint && !run.Request.AtBell &&
                (run.Request.Action is SupplyAction.Cleanup or SupplyAction.StoreOther || run.Request.Action==SupplyAction.Normal && run.CleanupDue))
            {
                if(run.Request.Action is SupplyAction.Cleanup or SupplyAction.StoreOther && (VS.Review.Contains(target.Id) ||
                    Player.HomeWorld.RowId!=Player.CurrentWorld.RowId))
                {StopVentures("Review pending actions and return home before cleanup");return;}
                if(!RewardInventoryReady(now) || !VentureInventorySettled() || SupplySlots()==null)
                {ventureStatus=target.Name+" · waiting for inventory before cleanup";return;}
                if(open && run.Request.Action is (SupplyAction.Cleanup or SupplyAction.StoreOther) && !run.Supplied)
                {CloseSellerAddon("RetainerList");return;}
                if(run.Request.Action==SupplyAction.StoreOther && Conditions[ConditionFlag.OccupiedSummoningBell])return;
                if(!open && !run.WardrobeChecked && BeginVentureWardrobe(run,now))return;
            }
            // Storage only. Never enter the posting, turn-in or purchase paths.
            if(run.Request.Action==SupplyAction.StoreOther){run.Go(VStage.Leave,now,40);return;}
            if(open && run.Request.Action is SupplyAction.Restock or SupplyAction.Delivery or SupplyAction.Shop)
            {StopVentures("Close the bell before starting a supply trip.");return;}
            if(!open && !run.Supplied && !run.Returning && run.Request.Action!=SupplyAction.Scan &&
                (run.Request.Action!=SupplyAction.Prepare || VSnapshot(target.Id)?.Rows.Length>0) &&
                WaitForVentureAccess(run,now,false))return;
            if(!open && !run.Supplied && !run.Returning && BeginSupply(run,now,false))return;
            if(!run.Returning && run.Request.Action==SupplyAction.Cleanup)
            {
                var settings=SupplyFor(target.Id);
                var reason=PostingBlock(settings);
                if(reason!="" || !SupplyPreview(target.Id).Any(p=>VentureRewardPolicy.InRun(p,run.Request.Batch) &&
                    !run.CheckedForSale.Contains(p.Receipt!) &&
                    VentureRewardPolicy.CanCompare(p,settings,ventureMarket,Player.HomeWorld.RowId,now)))
                {
                    if(reason!="")VentureNote(target.Name,"No listings · "+reason);
                    if(open)CloseSellerAddon("RetainerList");
                    run.Go(VStage.Leave,now,40);return;
                }
            }
            if(open)
            {
                run.Territory=Client.TerritoryType;
                run.Go(VStage.List,now);return;
            }
            if(run.Request.Action==SupplyAction.Normal && VentureSpace()<5 && !run.SpaceTried){BeginVenturePacking(run,now);return;}
            run.Go(VStage.Locate,now,120);return;
        }
        if(current.Id!=target.Id){StopVentures("Unexpected character at the bell.",true);return;}
        if(run.Stage is VStage.Merge or VStage.Saddle or VStage.Pack or VStage.Entrust)
        {TickVenturePacking(run,now);return;}
        if(run.Stage is >=VStage.List and <=VStage.Close)
        {TickVentureBell(run,now);return;}
        if(Objects.LocalPlayer is not {} player)return;
        var home=Player.CurrentWorld.RowId==Player.HomeWorld.RowId;
        var dest=EstateTravelCommand.Parse(run.Location==0?"ws":"epriv")!.Value;
        bool Arrived()
        {
            if(!home)return false;
            if(run.Request.Joint && OwnFleetWorkshop())return true;
            var estate=AddressOf(EstateDestinationHouse(dest.Property));
            var inside=ReadEstateInterior(HousingManager.Instance());
            return estate!=null && inside!=null && EstateTravelCommand.InteriorArrived(dest.Mode,SameEstate(inside,estate),inside.Workshop,inside.Room);
        }
        void NextBell(string reason)
        {
            ReleaseVentureWork(run);run.Bell=0;
            if(run.Request.AtBell || run.Request.Joint || ++run.Location>2)
            {SkipVentureStop(run,now,reason);return;}
            ventureStatus=reason+" · trying "+(run.Location==1?"private house":"nearby bell");
            run.Go(VStage.Locate,now,120);
        }
        if(run.Stage==VStage.Locate)
        {
            if(WorkflowTravelActive())
            {
                if(run.PublicBell && nativeAethernetTrip!=null)ventureStatus="Shaded Bower · "+nativeAethernetStatus;
                return;
            }
            if(WorkflowWait(now,true) is {} waiting){ventureStatus=waiting;return;}
            if(home && (run.Location==2 || run.Reopened || run.Request.Unlock && run.UnlockVerified ||
                (!run.Request.Watch && current.Id==run.Origin.Id)) &&
                VentureBell(player.Position,run.Bell) is {} nearby && TargetWithinInteractionRange(nearby))
            {
                run.Bell=nearby.GameObjectId;run.Territory=Client.TerritoryType;
                run.Go(VStage.Walk,now,25);return;
            }
            if(run.Request.AtBell){SkipVentureStop(run,now,"Original bell unavailable");return;}
            if(run.Location==2)
            {
                bool returningWithGear=run.Gear.Started && run.Gear.Phase==VentureGearPhase.Return;
                if(!home || run.Request.Joint || !(returningWithGear || run.Supplied || run.Verify.ContainsKey(target.Id) || run.Request.Action is SupplyAction.Normal or SupplyAction.Scan or SupplyAction.Prepare or SupplyAction.Post or SupplyAction.Cleanup))
                {SkipVentureStop(run,now,"No workshop, private or nearby bell available");return;}
                if((returningWithGear || run.Request.Action==SupplyAction.Cleanup) && VentureBell(player.Position,0) is {} marketBell && Vector3.Distance(player.Position,marketBell.Position)<=90)
                {
                    run.Bell=marketBell.GameObjectId;run.Territory=Client.TerritoryType;
                    run.Go(VStage.Walk,now,90);return;
                }
                // Old Gridania includes the distant guilds. Being in the right
                // territory alone does not mean the market bell is loaded.
                var townBell=Client.TerritoryType==133?VentureBell(player.Position,0):null;
                if(townBell==null || Vector3.Distance(player.Position,townBell.Position)>100)
                {
                    if(!run.PublicBell)
                    {
                        if(!RequestUnlockedAethernet(26,out var reason)){SkipVentureStop(run,now,reason);return;}
                        run.PublicBell=true;run.BellArrival=default;
                        ventureStatus="Heading to the public bell in Old Gridania";
                        run.Deadline=now.AddMinutes(4);return;
                    }
                    if(!nativeAethernetSucceeded)
                    {
                        SkipVentureStop(run,now,"Public bell travel failed · "+nativeAethernetStatus);return;
                    }
                    // Allow object loading after actual arrival. Travel time is
                    // independent of the time needed for the bell to appear.
                    ventureStatus="Checking for the Shaded Bower bell";
                    if(run.BellArrival==default)run.BellArrival=now;
                    if(now-run.BellArrival>TimeSpan.FromSeconds(45))SkipVentureStop(run,now,"Public bell unavailable");
                    return;
                }
                run.Bell=townBell.GameObjectId;run.Territory=Client.TerritoryType;
                run.Go(VStage.Walk,now,90);return;
            }
            if(Arrived()){run.Territory=Client.TerritoryType;run.Go(VStage.Walk,now,60);return;}
            if(home && (AddressOf(EstateDestinationHouse(dest.Property)) is not {Apartment:false} plot || plot.WorldId!=Player.HomeWorld.RowId))
            {if(now-run.Started<TimeSpan.FromSeconds(5))return;NextBell("No verified "+dest.Label);return;}
            // Use the same Equinox estate runner as /et ws and /et epriv.
            StartEstateTravelCommand(dest,refreshYard:true);
            if(estateTrip==null&&estateHomeReturn==null){
                VentureNote(target.Name,dest.Label+" · "+estateTravelStatus);
                NextBell("Could not start estate travel");return;
            }
            ventureStatus=target.Name+" · travelling to "+dest.Label;
            run.Go(VStage.Travel,now,600);return;
        }
        if(run.Stage==VStage.Travel)
        {
            if(WorkflowTravelActive() || now-run.Started<TimeSpan.FromSeconds(4))return;
            if(!Arrived()){
                VentureNote(target.Name,dest.Label+" · "+estateTravelStatus);
                NextBell("Destination unavailable");return;
            }
            run.Territory=Client.TerritoryType;
            run.Go(VStage.Walk,now,60);return;
        }
        if(!home || Client.TerritoryType!=run.Territory){StopVentures("Left the bell area.");return;}
        if(run.Stage==VStage.Open)
        {
            if(VisibleFollowAddon("RetainerList"))run.Go(VStage.List,now);
            else CheckVentureBellNotice(run,now);
            return;
        }
        if(WorkflowWait(now)!=null)return;
        var bell=VentureBell(player.Position,run.Bell);
        if(bell==null)
        {if(now-run.Started>TimeSpan.FromSeconds(6))NextBell("No Summoning Bell found");return;}
        if(!TargetWithinInteractionRange(bell))
        {
            run.Walking=true;
            if(run.Location==2)
            {
                if(WalkVentureMarket(run,player.Position,bell.Position,now))return;
                IndependentWalk(bell.Position,InteractionLimit(bell),now,allowFlight:false,interactionTarget:bell,useInteractionRegion:true,ventureWalk:run);
            }
            else IndependentWalk(bell.Position,3,now,allowFlight:false,geometryOnly:true,objectRangeArrival:true,ventureWalk:run);
            ventureStatus=target.Name+" · walking to the Summoning Bell";
            if(groundMovementRetry.WaitSeconds(now)>0)ventureStatus+=" · "+independentWalkStatus;
            return;
        }
        if(run.Walking){StopIndependentWalk("Bell reached");run.Walking=false;}
        if(!bell.IsTargetable)return;
        var pause=sellerAutoRetainerPause.Check(now);
        if(!pause.Ready){ventureStatus=pause.Status;return;}
        run.Bell=bell.GameObjectId;
        ventureStatus="Opening the retainer list";
        run.Go(VStage.Open,now,20);
        TargetSystem.Instance()->InteractWithObject((FFXIVClientStructs.FFXIV.Client.Game.Object.GameObject*)bell.Address,false);
    }

    private bool WalkVentureMarket(VRun run,Vector3 position,Vector3 target,DateTimeOffset now,uint vendor=0)
    {
        if(Client.TerritoryType!=133)return false;
        if(run.MarketApproach==null || run.ApproachVendor!=vendor)
        {
            run.ApproachVendor=vendor;
            run.ApproachIndex=0;
            run.ApproachProgress=default;
            run.MarketApproach=vendor==0?VentureBellPolicy.Approach(Client.TerritoryType,position,target):
                VentureBellPolicy.VendorApproach(Client.TerritoryType,position,vendor,target);
        }
        var steps=run.MarketApproach;
        if(run.ApproachIndex>=steps.Length)return false;
        while(run.ApproachIndex<steps.Length && VentureBellPolicy.Reached(position,steps[run.ApproachIndex]))
        {
            StopIndependentWalk("Reached the market approach");
            run.ApproachIndex++;
            run.ApproachProgress=default;
            if(vendor==0 && run.Deadline<now.AddSeconds(40))run.Deadline=now.AddSeconds(40);
        }
        if(run.ApproachIndex>=steps.Length)return false;
        var next=steps[run.ApproachIndex];
        if(run.ApproachProgress==default || Vector3.DistanceSquared(position,run.LastApproachPosition)>1)
        {
            run.ApproachProgress=now;
            run.LastApproachPosition=position;
        }
        if(now-run.ApproachProgress>TimeSpan.FromSeconds(20) ||
            independentWalkFailure.Length>0 && Vector3.DistanceSquared(independentGoal,next)<1)
        {
            StopIndependentWalk("Market approach blocked · checking the public road");
            run.ApproachIndex=steps.Length;
            return false;
        }
        IndependentWalk(next,1.3f,now,allowFlight:false,geometryOnly:true,ventureWalk:run);
        ventureStatus=$"{run.Target.Name} · Shaded Bower · {run.ApproachIndex+1}/{steps.Length}";
        return true;
    }
}
