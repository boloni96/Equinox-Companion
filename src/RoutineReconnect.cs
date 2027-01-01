using Dalamud.Game.ClientState.Conditions;
using FFXIVClientStructs.FFXIV.Component.GUI;

namespace EquinoxCompanion;
public sealed partial class Plugin
{
    // A disconnect is the only transition allowed to use this ticket. There
    // is no background login on an ordinary logout, idle watcher or restart.
    private sealed class RoutineConnection(object owner,SharedCharacter who,ulong cid,int slot,string pairing)
    {
        internal readonly object Owner=owner;
        internal readonly SharedCharacter Target=who;
        internal readonly ulong Cid=cid;
        internal readonly int Slot=slot;
        internal readonly string Pairing=pairing;
        internal readonly LoginNetworkRecovery Network=new();
        internal DateTimeOffset Seen,Expires;
        internal bool Active,Submitted;
    }
    private RoutineConnection? routineConnection;
    private DateTimeOffset routineConnectionNext;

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
    }

    private void StopRoutineReconnect(RoutineConnection c,string reason)
    {
        CancelRoutineReconnect(c.Owner);
        if(c.Owner==ventureRun)StopVentures(reason,true);
        if(c.Owner==fleetRun){StopAllFleets();fleetMessage=reason;LogVoyage("",reason);}
    }

    private void ReconnectStatus(RoutineConnection c,string message)
    {
        if(c.Owner is VRun)ventureStatus=message;
        else fleetMessage=message;
    }

    private object? ReconnectOwner()
    {
        if(ventureRun is {Stage:not (VStage.Switch or VStage.WaitFleet or VStage.Unlock)} v &&
            v.Request.Action==SupplyAction.Normal && !v.Request.AtBell && v.TimingHold!="Manual movement")return v;
        return fleetRun;
    }

    private void RememberRoutineLogin(object owner,DateTimeOffset now)
    {
        if(routineConnection is {} prior && ReferenceEquals(prior.Owner,owner) &&
            prior.Pairing==config.PairingKey && prior.Cid==Player.ContentId &&
            (owner is not VRun visit || visit.Owner==prior.Cid && visit.Target.Id==prior.Target.Id))
        {prior.Seen=now;return;}
        routineConnection=null;
        var cid=Player.ContentId;
        if(cid==0 || !VoyagesPaired || !Client.IsLoggedIn || assignedLogin!=null || titleLoginProbe.Active ||
            CurrentSharedCharacter() is not {} actor || actor.ContentId!=cid.ToString())return;
        if(owner is VRun v && (v.Owner!=cid || !AutoVisitHistory.SameLogin(v.Target,actor) || !OwnsVentureRoute(v)))return;
        if(owner is FleetRun f && (f.Owner!=cid || f.Fc!=actor.FcId))return;
        int slot=CurrentLoginServiceAccount();
        if(!RoutineReconnectPolicy.CanPin(cid,actor.ContentId,slot,RecordedCharacterServiceSlot(actor)))return;
        routineConnection=new(owner,actor,cid,slot,config.PairingKey){Seen=now};
    }

    private bool SameRoutineLogin(RoutineConnection c)
    {
        if(!VoyagesPaired || config.PairingKey!=c.Pairing || config.SharedRoster==null)return false;
        var matches=config.SharedRoster.People.SelectMany(x=>x.Characters).Where(x=>x.Id==c.Target.Id).Take(2).ToArray();
        if(matches.Length!=1 || !AutoVisitHistory.SameLogin(c.Target,matches[0]) ||
            !RoutineReconnectPolicy.CanPin(c.Cid,c.Target.ContentId,c.Slot,RecordedCharacterServiceSlot(matches[0])))return false;
        if(c.Owner is VRun v)return v.Owner==c.Cid && AutoVisitHistory.SameLogin(v.Target,matches[0]) &&
            config.SharedRoster.People.Any(p=>p.Id==v.Request.Person && AutoVisitHistory.CanContinue(p,v.Origin,matches[0],c.Cid));
        return c.Owner is FleetRun f && f.Owner==c.Cid && f.Fc==matches[0].FcId &&
            (fleetTour==null || fleetTour.Pairing==c.Pairing && fleetTour.RunningFleet &&
                fleetTour.Stops.TryPeek(out var current) && AutoVisitHistory.SameLogin(current,matches[0]));
    }

    private unsafe void TickRoutineReconnect(DateTimeOffset now)
    {
        routineConnectionNext=now.AddMilliseconds(250);
        var owner=ReconnectOwner();
        if(routineConnection is {} old && !ReferenceEquals(old.Owner,owner))CancelRoutineReconnect(old.Owner);
        if(owner==null)return;
        if(Player.IsLoaded && routineConnection is not {Active:true})
        {
            RememberRoutineLogin(owner,now);
            return;
        }
        if(routineConnection is not {} c)return;
        if(!c.Active)
        {
            if(now-c.Seen>TimeSpan.FromSeconds(60)){routineConnection=null;return;}
            var dialog=SellerAddon("Dialogue");
            if(!LostServerDialogue(dialog) || !RoutineReconnectPolicy.CanReconnect(ReferenceEquals(owner,c.Owner),
                c.Pairing==config.PairingKey,SameRoutineLogin(c),assignedLogin==null && !titleLoginProbe.Active &&
                nativeWorldTrip==null && !loginMenuReturn.Active,!Player.IsLoaded,true,now-c.Seen))return;
            if(!NativeEventButton(dialog,dialog->GetComponentButtonById(4)))return;
            c.Active=true;
            c.Network.Acknowledged(now);
            c.Expires=now.AddMinutes(5);
            if(owner is VRun visit)SaveVentureProgress(visit,now);
            RecordTravelPrompt("Interrupted routine · server disconnect acknowledged",new{c.Target.Name,c.Slot,stage=(owner as VRun)?.Stage.ToString()??"Submarines"});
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
        if(!Player.IsLoaded)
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

        // Login cleared. Wait for fresh actor and inventory state. No callback,
        // menu, item slot or interaction from before the loss is replayed.
        if(Player.ContentId!=0 && Player.ContentId!=c.Cid)
        {StopRoutineReconnect(c,"Unexpected login during recovery. Check "+c.Target.Name+".");return;}
        if(!RoutineReconnectPolicy.Resumed(c.Cid,Player.ContentId,c.Pairing==config.PairingKey,
            CurrentSharedCharacter() is {} current && AutoVisitHistory.SameLogin(c.Target,current),
            character==c.Cid && Client.IsLoggedIn && now>=characterReadyAt && CurrentLoginServiceAccount()==c.Slot &&
            !Conditions[ConditionFlag.BetweenAreas] && !Conditions[ConditionFlag.BetweenAreas51]))return;
        try
        {
            if(owner is VRun v)ResumeDisconnectedVisit(v,now);
            else if(owner is FleetRun f)ResumeDisconnectedFleet(f,now);
            routineConnection=null;
            RecordTravelPrompt("Interrupted routine · checking live state",new{c.Target.Name,c.Slot});
        }
        catch(Exception ex)
        {
            Log.Debug(ex,"Interrupted routine reset failed");
            const string reason="Reconnected · unable to verify the previous visit. Check the saved route.";
            if(owner is VRun)StopVentures(reason,true);
            else {StopAllFleets();fleetMessage=reason;}
        }
    }

    private void ResumeDisconnectedVisit(VRun v,DateTimeOffset now)
    {
        bool held=v.Selection!=null || v.Visit!=null || v.Equipment!=null || v.Posting!=null ||
            VS.Review.Contains(v.Target.Id);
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
        v.Supplied|=held;v.Forecast=null;v.Helpers.Clear();v.TimingHold="";
        // Reopen the bell first when reconciling an unconfirmed dispatch.
        if(v.InterruptedAssignment.Length>0)v.Supplied=true;
        v.Go(VStage.Prepare,now,120);
        ventureStatus=v.Target.Name+" · reconnected · checking live retainer orders";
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
