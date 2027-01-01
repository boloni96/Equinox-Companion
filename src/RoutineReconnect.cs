using Dalamud.Game.ClientState.Conditions;
using FFXIVClientStructs.FFXIV.Component.GUI;

namespace EquinoxCompanion;
public sealed partial class Plugin
{
    // A ticket never survives plugin shutdown. Stopping the parent invalidates
    // it, including when a child was gathering, shopping or opening a retainer.
    private sealed class RoutineConnection(ReconnectKind kind,object owner,SharedCharacter who,ulong cid,int slot,string pairing)
    {
        internal readonly object Owner=owner;
        internal readonly ReconnectKind Kind=kind;
        internal readonly SharedCharacter Target=who;
        internal readonly ulong Cid=cid;
        internal readonly int Slot=slot;
        internal readonly string Pairing=pairing;
        internal readonly LoginNetworkRecovery Network=new();
        internal DateTimeOffset Seen,Expires;
        internal ReconnectStep Step;
        internal bool Active=>Step!=ReconnectStep.Live;
        internal bool Submitted,Inside,StartedReturn;
        internal string Status="Checking the connection…";
    }
    private RoutineConnection? routineConnection;
    private DateTimeOffset routineConnectionNext;
    private bool RoutineReconnectPaused=>routineConnection is {Active:true};

    private unsafe bool LostServerDialogue(AtkUnitBase* dialog)
    {
        if(dialog==null || !dialog->IsReady || !dialog->IsVisible ||
            VisibleFollowAddon("SelectOk") || VisibleFollowAddon("SelectYesno") || VisibleFollowAddon("SelectString"))return false;
        var ok=dialog->GetComponentButtonById(4);
        if(!VisibleLoginButton(ok))return false;
        for(uint i=1;i<=32;i++)
        {
            if(i==4)continue;
            var other=dialog->GetComponentButtonById(i);
            if(other!=null && other->OwnerNode!=null && other->OwnerNode->AtkResNode.IsVisible())return false;
        }
        return RoutineReconnectPolicy.Lost(TravelNodeText(&dialog->UldManager),LoginButtonLabel(ok),true);
    }

    private bool Reconnecting(object run)=>routineConnection is {Active:true} connection && ReferenceEquals(run,connection.Owner);

    private void CancelRoutineReconnect(object run)
    {
        if(routineConnection is not {} c || !ReferenceEquals(c.Owner,run))return;
        routineConnection=null;
        if(assignedLogin?.Network==c.Network)CancelAssignedLogin("Interrupted run stopped.");
        if(c.StartedReturn && (estateTrip!=null || estateHomeReturn!=null))StopEstateTravel("Recovery stopped.");
    }

    private void StopRoutineReconnect(RoutineConnection c,string reason)
    {
        if(!ReferenceEquals(routineConnection,c))return;
        CancelRoutineReconnect(c.Owner);
        RecordTravelPrompt("Interrupted routine stopped",new{job=c.Kind.ToString(),reason});
        switch(c.Kind)
        {
            case ReconnectKind.Venture:if(c.Owner==ventureRun)StopVentures(reason,true);break;
            case ReconnectKind.Fleet:
            case ReconnectKind.FleetTour:
                StopAllFleets();fleetMessage=reason;LogVoyage("",reason);break;
            case ReconnectKind.Workshop:StopDisconnectedWorkshop((WorkshopQueueSave)c.Owner,reason);break;
            case ReconnectKind.Transfer:StopTransferReconnect(c.Owner,reason);break;
            case ReconnectKind.Travel:StopDisconnectedTravel(c.Owner,reason);break;
            case ReconnectKind.DailyOrders:EndGcHandIn(reason);break;
            case ReconnectKind.ArtisanReturn:StopArtisanReturn(reason);break;
            case ReconnectKind.Gathering:
            case ReconnectKind.Crafting:StopReconnectMaterials(c.Owner,reason);break;
        }
    }

    private void ReconnectStatus(RoutineConnection c,string message)
    {
        c.Status=message;
        switch(c.Kind)
        {
            case ReconnectKind.Venture:ventureStatus=message;break;
            case ReconnectKind.Fleet:
            case ReconnectKind.FleetTour:fleetMessage=message;break;
            case ReconnectKind.Workshop:workshopStatus=message;break;
            case ReconnectKind.DailyOrders:gcRequestTurnInStatus=message;break;
            case ReconnectKind.Gathering:
            case ReconnectKind.Crafting:gcRequestsMessage=message;break;
            case ReconnectKind.ArtisanReturn:artisanStatus=message;break;
        }
    }

    private VRun? ReconnectVisit()=>ventureRun is {Stage:not (VStage.Switch or VStage.WaitFleet)} v &&
        v.TimingHold!="Manual movement"?v:null;

    private object? ReconnectOwner(out ReconnectKind kind)
    {
        var v=ReconnectVisit();
        var q=WorkshopReconnectOwner();
        var transfer=TransferReconnectOwner();
        var travel=TravelReconnectOwner();
        var tour=fleetTour is {RunningFleet:false,Switching.Length:0} t?t:null;
        var daily=gcHandIn is {Route:null} h?h:null;
        var artisan=ArtisanReturnActive?artisanPause:null;
        kind=AutomationReconnectPolicy.Choose(v!=null,v!=null && IsWorkshopGcTrip(v),fleetRun!=null,
            tour!=null,q!=null,transfer!=null,travel!=null,daily!=null,
            gcGatherRun!=null,gcCraftRun!=null,artisan!=null);
        return kind switch {
            ReconnectKind.Venture=>v,ReconnectKind.Fleet=>fleetRun,ReconnectKind.FleetTour=>tour,
            ReconnectKind.Workshop=>q,ReconnectKind.Transfer=>transfer,ReconnectKind.Travel=>travel,
            ReconnectKind.DailyOrders=>daily,ReconnectKind.ArtisanReturn=>artisan,
            ReconnectKind.Gathering=>gcGatherRun,ReconnectKind.Crafting=>gcCraftRun,_=>null
        };
    }

    // Check the original parent directly while frozen. A recovery trip or a
    // temporary lobby screen must never become the new automation owner.
    private bool SameRoutineOwner(RoutineConnection c)
    {
        object? live=c.Kind switch {
            ReconnectKind.Venture=>ReconnectVisit(),ReconnectKind.Fleet=>fleetRun,ReconnectKind.FleetTour=>fleetTour,
            ReconnectKind.Workshop=>WorkshopReconnectOwner(),ReconnectKind.Transfer=>TransferReconnectOwner(),
            ReconnectKind.Travel=>TravelReconnectOwner(),ReconnectKind.DailyOrders=>gcHandIn,
            ReconnectKind.ArtisanReturn=>ArtisanReturnActive?artisanPause:null,
            ReconnectKind.Gathering=>gcGatherRun,ReconnectKind.Crafting=>gcCraftRun,_=>null
        };
        return AutomationReconnectPolicy.SameOwner(live,c.Owner);
    }

    private bool RoutineLoginBusy()=>assignedLogin!=null || titleLoginProbe.Active ||
        loginMenuReturn.Active || !TravelReconnectMayOwnLogin();

    private void RememberRoutineLogin(DateTimeOffset now)
    {
        if(!VoyagesPaired || RoutineLoginBusy() || Conditions[ConditionFlag.LoggingOut])
        {routineConnection=null;return;}
        if(!Client.IsLoggedIn)
        {
            // Some clients clear the login flag just before unloading the
            // player. Preserve an existing pin briefly without refreshing it.
            if(routineConnection is {} pin && (!AutomationReconnectPolicy.KeepPin(
                pin.Cid,Player.ContentId,pin.Pairing==config.PairingKey,now-pin.Seen) || !SameRoutineOwner(pin)))
                CancelRoutineReconnect(pin.Owner);
            return;
        }
        CheckReconnectMaterials(now);
        var owner=ReconnectOwner(out var kind);
        if(owner==null){routineConnection=null;return;}
        var cid=Player.ContentId;
        if(routineConnection is {} prior && prior.Kind==kind && ReferenceEquals(prior.Owner,owner) &&
            prior.Pairing==config.PairingKey && prior.Cid==cid &&
            (owner is not VRun visit || visit.Owner==cid && visit.Target.Id==prior.Target.Id))
        {
            prior.Seen=now;
            if(!Conditions[ConditionFlag.BetweenAreas] && !Conditions[ConditionFlag.BetweenAreas51])
                prior.Inside=OwnFleetWorkshop();
            return;
        }
        routineConnection=null;
        if(cid==0 || CurrentSharedCharacter() is not {} actor || actor.ContentId!=cid.ToString())return;
        if(owner is VRun v && (v.Owner!=cid || !AutoVisitHistory.SameLogin(v.Target,actor) || !OwnsVentureRoute(v)))return;
        if(owner is FleetRun f && (f.Owner!=cid || f.Fc!=actor.FcId))return;
        if(owner is WorkshopQueueSave q && !AutomationReconnectPolicy.ValidTarget(cid,Player.HomeWorld.RowId,q.Character,q.World))return;
        if(owner is GcHandIn h && h.Owner!=cid || owner is ArtisanPause a && a.Owner!=cid ||
            owner is DailyGatherRun g && g.Owner!=cid || owner is DailyCraftRun job && job.Owner!=cid)return;
        int slot=CurrentLoginServiceAccount();
        if(!RoutineReconnectPolicy.CanPin(cid,actor.ContentId,slot,RecordedCharacterServiceSlot(actor)))return;
        routineConnection=new(kind,owner,actor,cid,slot,config.PairingKey){Seen=now,Inside=OwnFleetWorkshop()};
    }

    private bool SameRoutineLogin(RoutineConnection c)
    {
        if(!VoyagesPaired || config.PairingKey!=c.Pairing || config.SharedRoster==null)return false;
        var matches=config.SharedRoster.People.SelectMany(x=>x.Characters).Where(x=>x.Id==c.Target.Id).Take(2).ToArray();
        if(matches.Length!=1 || !AutoVisitHistory.SameLogin(c.Target,matches[0]) ||
            !RoutineReconnectPolicy.CanPin(c.Cid,c.Target.ContentId,c.Slot,RecordedCharacterServiceSlot(matches[0])))return false;
        if(c.Owner is VRun v)return v.Owner==c.Cid && AutoVisitHistory.SameLogin(v.Target,matches[0]) &&
            config.SharedRoster.People.Any(p=>p.Id==v.Request.Person && AutoVisitHistory.CanContinue(p,v.Origin,matches[0],c.Cid));
        if(c.Owner is FleetRun f)return f.Owner==c.Cid && f.Fc==matches[0].FcId &&
            (fleetTour==null || fleetTour.Pairing==c.Pairing && fleetTour.RunningFleet &&
                fleetTour.Stops.TryPeek(out var current) && AutoVisitHistory.SameLogin(current,matches[0]));
        if(c.Owner is FleetTour tour)return tour.Pairing==c.Pairing;
        if(c.Owner is WorkshopQueueSave q && q.Character!=c.Cid)return false;
        return c.Target.FcId==matches[0].FcId;
    }

    private void TickRoutineReconnect(DateTimeOffset now)
    {
        routineConnectionNext=now.AddMilliseconds(250);
        try{ObserveRoutineConnection(now);}
        catch(Exception ex)
        {
            if(routineConnection is {Active:true} c)
                StopRoutineReconnect(c,"Reconnect stopped · check the last confirmed action before resuming.");
            else routineConnection=null;
            Log.Debug(ex,"Interrupted routine check");
        }
    }

    private unsafe void ObserveRoutineConnection(DateTimeOffset now)
    {
        bool loaded=Player.IsLoaded && Player.ContentId!=0;
        if(loaded && routineConnection is not {Active:true}){RememberRoutineLogin(now);return;}
        if(routineConnection is not {} c)return;
        if(!SameRoutineOwner(c)){CancelRoutineReconnect(c.Owner);return;}
        if(c.Step is ReconnectStep.Live or ReconnectStep.Grace)
        {
            if(loaded || RoutineLoginBusy() || now-c.Seen>TimeSpan.FromSeconds(60))
            {CancelRoutineReconnect(c.Owner);return;}
            var dialog=SellerAddon("Dialogue");
            if(!LostServerDialogue(dialog))
            {
                c.Step=AutomationReconnectPolicy.Grace(loaded,false,now-c.Seen)?ReconnectStep.Grace:ReconnectStep.Live;
                return;
            }
            if(!RoutineReconnectPolicy.CanReconnect(true,c.Pairing==config.PairingKey,SameRoutineLogin(c),
                !RoutineLoginBusy(),!loaded,true,now-c.Seen))
            {StopRoutineReconnect(c,"Account or character changed. Check the connection error.");return;}
            c.Step=ReconnectStep.Grace;
            if(!NativeEventButton(dialog,dialog->GetComponentButtonById(4)))return;
            c.Step=ReconnectStep.Login;
            // Object IDs from the abandoned session cannot prove that a
            // visible gathering point still owns an unfinished swing.
            gatherHandoff.Observe(0,0,now,GatheringSignals.None,0,false);
            gatherApproach.Clear();
            c.Network.Acknowledged(now);
            c.Expires=now.AddMinutes(5);
            if(c.Owner is VRun visit)SaveVentureProgress(visit,now);
            RecordTravelPrompt("Interrupted routine · server disconnect acknowledged",new{c.Target.Name,c.Slot,
                job=c.Kind.ToString(),stage=(c.Owner as VRun)?.Stage.ToString(),c.Inside});
        }
        if(!SameRoutineLogin(c) || titleLoginProbe.Active || assignedLogin!=null && assignedLogin.Network!=c.Network)
        {StopRoutineReconnect(c,"Reconnect cancelled · character, account or login changed.");return;}
        if(assignedLogin is {} login)
        {
            c.Expires=login.Deadline.AddMinutes(1);
            ReconnectStatus(c,"Reconnecting · "+characterTravelStatus);
            return;
        }
        if(now>=c.Expires)
        {StopRoutineReconnect(c,"Connection did not recover · check "+c.Target.Name+" before resuming.");return;}
        if(!loaded)
        {
            if(c.Submitted)
            {
                StopRoutineReconnect(c,"Login for "+c.Target.Name+" interrupted · "+assignedLoginError);
                return;
            }
            ReconnectStatus(c,"Connection lost · waiting to reconnect "+c.Target.Name);
            if(now<c.Network.RetryAt || Client.IsLoggedIn || Conditions[ConditionFlag.LoggingOut] ||
                Conditions[ConditionFlag.BetweenAreas] || Conditions[ConditionFlag.BetweenAreas51] ||
                VisibleFollowAddon("Dialogue") || VisibleFollowAddon("SelectOk") || VisibleFollowAddon("SelectYesno") ||
                LifestreamBusy() || !HasRecentWorldStatus(now))return;
            if(SellerAddon("_TitleMenu")==null && SellerAddon("_CharaSelectListMenu")==null &&
                SellerAddon("TitleDCWorldMap")==null)return;
            if(!StartAssignedMenuLogin(c.Target,c.Slot,c.Network))return;
            c.Submitted=true;
            RecordTravelPrompt("Interrupted routine · verified login requested",new{c.Target.Name,c.Slot});
            return;
        }
        if(Player.ContentId!=c.Cid)
        {StopRoutineReconnect(c,"Unexpected login during recovery. Check "+c.Target.Name+".");return;}
        bool changing=Conditions[ConditionFlag.BetweenAreas] || Conditions[ConditionFlag.BetweenAreas51] ||
            Conditions[ConditionFlag.LoggingOut];
        if(!AutomationReconnectPolicy.CanRestore(Client.IsLoggedIn,CurrentLoginServiceAccount()==c.Slot,
            character==c.Cid && now>=characterReadyAt,changing,!changing && FleetBagsLoaded()))
        {ReconnectStatus(c,"Checking "+c.Target.Name+" and loading inventory");return;}
        if(CurrentSharedCharacter() is not {} current || !AutoVisitHistory.SameLogin(c.Target,current) ||
            current.FcId!=c.Target.FcId || WorldName(Player.HomeWorld.RowId)!=c.Target.World)
        {StopRoutineReconnect(c,"Check the paired character, FC and Home World before resuming.");return;}
        if(!PrepareRoutineReturn(c,now))return;
        ReconnectStatus(c,"Reconnected · verifying "+c.Kind+" progress");
        if(!ResumeInterruptedRoutine(c,now))return;
        routineConnection=null;
        RecordTravelPrompt("Interrupted routine · checking live state",new{c.Target.Name,c.Slot,job=c.Kind.ToString()});
    }

    private bool PrepareRoutineReturn(RoutineConnection c,DateTimeOffset now)
    {
        if(c.Step==ReconnectStep.Login)
        {
            c.Expires=now.AddMinutes(3);
            var needsRoom=c.Kind switch {
                ReconnectKind.Transfer=>TransferReconnectNeedsWorkshop(c.Owner),
                ReconnectKind.Workshop=>WorkshopReconnectNeedsRoom((WorkshopQueueSave)c.Owner),
                ReconnectKind.Crafting=>true,_=>false
            };
            bool workshopOrigin=c.Inside || c.Kind==ReconnectKind.Workshop && frameRun is {Recycle:true};
            if(!AutomationReconnectPolicy.ReturnToWorkshop(workshopOrigin,OwnFleetWorkshop(),c.Kind,needsRoom))
            {c.Step=ReconnectStep.Recheck;return true;}
            if(Player.CurrentWorld.RowId!=Player.HomeWorld.RowId || c.Target.FcId.Length==0 ||
                WorkflowTravelActive() || !TravelReconnectMayOwnLogin())
                throw new InvalidOperationException("Cannot verify workshop return.");
            if(workshopWalking){StopIndependentWalk("Restarting the workshop approach");workshopWalking=false;}
            StartEstateTravelCommand(EstateTravelCommand.Parse("ws")!.Value,refreshYard:true);
            if(estateTrip==null && estateHomeReturn==null)throw new InvalidOperationException(estateTravelStatus);
            c.Step=ReconnectStep.Return;c.StartedReturn=true;c.Expires=now.AddMinutes(10);
            RecordTravelPrompt("Reconnect · returning to the FC workshop",new{c.Target.Name});
            return false;
        }
        if(c.Step==ReconnectStep.Return)
        {
            if(WorkflowTravelActive()){ReconnectStatus(c,"Returning to workshop · "+estateTravelStatus);return false;}
            if(!OwnFleetWorkshop())throw new InvalidOperationException("Workshop arrival was not confirmed.");
            c.Step=ReconnectStep.Recheck;c.Expires=now.AddMinutes(3);
        }
        return true;
    }

    private void TickReconnectApproach(RoutineConnection c,DateTimeOffset now)
    {
        if(Player.ContentId!=c.Cid || c.Pairing!=config.PairingKey || now<characterReadyAt)return;
        if(c.Step==ReconnectStep.Return)
        {
            UpdateNativeAethernet(now);UpdateNativeHousing(now);UpdateNativeGardenMove(now);
            UpdateEstateTravel(now);
        }
        if(c.Step==ReconnectStep.Return || c.Kind==ReconnectKind.Transfer && workshopWalking)
            UpdateIndependentWalk(now);
    }

    private bool ResumeInterruptedRoutine(RoutineConnection c,DateTimeOffset now)
    {
        switch(c.Kind)
        {
            case ReconnectKind.Venture:ResumeDisconnectedVisit((VRun)c.Owner,now);break;
            case ReconnectKind.Fleet:ResumeDisconnectedFleet((FleetRun)c.Owner,now);break;
            case ReconnectKind.FleetTour:
                var t=(FleetTour)c.Owner;
                t.Deadline=now.AddMinutes(6);t.TimingHold="";t.Switching="";fleetTourNext=now;break;
            case ReconnectKind.Workshop:ResumeDisconnectedWorkshop((WorkshopQueueSave)c.Owner,now);break;
            case ReconnectKind.Transfer:return ResumeTransferReconnect(c.Owner,now);
            case ReconnectKind.Travel:ResumeDisconnectedTravel(c.Owner,now);break;
            case ReconnectKind.DailyOrders:ResumeGcHandIn((GcHandIn)c.Owner,now);break;
            case ReconnectKind.Gathering:
            case ReconnectKind.Crafting:return ResumeReconnectMaterials(c.Owner,now);
            case ReconnectKind.ArtisanReturn:ResumeArtisanReturn((ArtisanPause)c.Owner,now);break;
            default:throw new InvalidOperationException("Unknown reconnect task");
        }
        return true;
    }

    private void ResumeDisconnectedVisit(VRun v,DateTimeOffset now)
    {
        if(gcHandIn?.Route==v)EndGcHandIn("Reconnected · checking live GC requests");
        if(v.Request.Daily is {} tour && !GcTourValid(tour,now))
        {StopVentures("GC day or pairing changed while offline.");return;}
        if(v.UnlockVisit!=null)StopVentureUnlock(v,"Rechecking unlocks after login");
        if(v.Request.Daily?.Scan is {} scan)scan.Windows=null; // old native window IDs have expired
        if(v.Request.Daily!=null && nativeWorldTrip?.Owner=="gc-requests")
            StopNativeWorldTravel("Rechecking the GC destination");
        v.GcHomeAttempted=false;
        v.PrepStage=v.PrepJob=0;
        v.RefreshStarter=v.StarterOnly=v.StarterVerified=v.RecheckingStarter=v.EndStarterVisit=false;
        v.StarterSample=null;
        v.ClassConfirmed=default;
        v.WardrobeChecked=false;
        bool verifyTransaction=VS.Review.Contains(v.Target.Id);
        bool normal=v.Request.Action==SupplyAction.Normal;
        if(v.PriceCheck!=null)ventureMarket.Cancel();
        if(v.Stage==VStage.Travel && (estateTrip!=null || estateHomeReturn!=null))StopEstateTravel("Recovering visit");
        ReleaseVentureWork(v);
        if(v.Stage==VStage.Verify && v.Row!=null)
        {
            // The Assign click was already sent. A fresh list can verify an
            // active timer but may not authorize a second click in this visit.
            v.Done.Add(v.Row.Id);v.FundingHolds.Remove(v.Row.Id);
            v.InterruptedAssignment=v.Target.Id;
        }
        v.Bell=v.Retainer=v.ExitRetainer=0;v.Location=0;v.Territory=0;
        v.Equipment=null;v.Merge=null;v.BeforeLoot=null;v.Rewards=[];v.Selection=null;v.RecheckGear=false;
        if(v.InterruptedAssignment.Length==0)v.Original=v.Task=null;
        v.PromptWindow=v.PromptKey="";v.BellNotice=VentureBellResult.Unknown;
        v.Gear=new();v.CleanupDue=v.CleanupSpace=v.PendingDelivery=v.SupplyAfterPost=false;
        v.CleanupQuote=null;v.CleanupApproved=[];v.BellPrices.Clear();
        v.PublicBell=v.Reopened=v.EntrustTried=false;v.BellArrival=default;
        // Fresh approval, inventory, live officer list and verified delivery
        // receipts decide what is still needed. Retain all persisted holds.
        v.Supplied=normal && (v.Supplied || verifyTransaction);
        v.Forecast=null;v.Helpers.Clear();v.TimingHold="";
        if(verifyTransaction)VentureNote(v.Target.Name,"Reconnected · pending transaction kept on hold");
        if(v.Request.Action==SupplyAction.Post && verifyTransaction)
        {StopVentures("Reconnected · check the last listing before resuming.");return;}
        // Reopen the bell first when reconciling an unconfirmed dispatch.
        if(v.InterruptedAssignment.Length>0)v.Supplied=true;
        // A bell-only command may reopen the nearby bell. It may not expand
        // into a tour or take the player to another estate.
        if(v.Request.AtBell && !v.Returning){v.Reopened=true;v.Go(VStage.Locate,now,120);}
        else v.Go(VStage.Prepare,now,120);
        ventureStatus=v.Target.Name+" · reconnected · checking "+v.Title;
        VentureNote(v.Target.Name,ventureStatus);
        SaveVentureProgress(v,now);
    }

    private void ResumeDisconnectedFleet(FleetRun old,DateTimeOffset now)
    {
        // Keep the tour's current stop and operator. Re-read the FC workshop,
        // including deployed timers and saved parts loans, from the new client.
        EndFleet("Reconnected · checking the workshop again");
        StartFleet(old.Only);
        if(fleetRun is not {} fresh)
        {
            var reason=fleetMessage;
            StopAllFleets();fleetMessage="Reconnect · "+reason;return;
        }
        if(fleetTour!=null)fleetTour.Deadline=now.AddMinutes(6);
        fresh.Sent=old.Sent;
        fresh.Collected.UnionWith(old.Collected);
        fresh.WeeklyNames.UnionWith(old.WeeklyNames);
        fresh.NewVessels.UnionWith(old.NewVessels);
        fresh.RegistrationBlocked=old.RegistrationBlocked || old.Step==FleetStep.Register && (old.RegistrationSubmitted || old.RegistrationConfirmed);
        fresh.HadSkippedVessel=old.HadSkippedVessel;
        if(old.Step is FleetStep.Receipt or FleetStep.Collected or FleetStep.RepairReceipt)
        {
            fresh.Attempted.Add(old.Vessel);
            fresh.HadSkippedVessel=true;
            LogVoyage(old.Vessel,"Connection lost before confirmation · check vessel before retrying");
        }
    }
}
