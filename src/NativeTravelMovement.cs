using System.Numerics;
namespace EquinoxCompanion;
public sealed partial class Plugin
{
    private DateTimeOffset transitionMenuNext;
    // Call only before a new action. The running action owns its menus and receipts.
    private string? WorkflowWait(DateTimeOffset now,bool leaveBell=false)
    {
        if(!WorkflowTransitionBusy(now,leaveBell))return null;
        if(WorkflowPauses.Active && WorkflowPauses.Check(now) is { Ready:false } wait)return wait.Status;
        if(ArtisanWorkActive && artisanWait!=null)return artisanWait;
        if(gatherHandoff.Holding)return gatherHandoff.Active?NodeWait:SettleWait;
        if(VisibleFollowAddon("SelectYesno"))return "Waiting for you to resolve the open confirmation";
        if(VisibleFollowAddon("Trade") || TraderRunning)return "Waiting for the current trade to finish";
        if(VisibleFollowAddon("Talk") || VisibleFollowAddon("JournalAccept") || VisibleFollowAddon("JournalResult"))
            return "Waiting for the open conversation or quest prompt to finish";
        if(VisibleFollowAddon("RetainerList"))return "Waiting for the summoning bell to close";
        if(now<transitionMenuNext)return "Closing the previous menu";
        if(VisibleFollowAddon("SelectString") || VisibleFollowAddon("SelectIconString") ||
            VisibleFollowAddon("ContextMenu") || VisibleFollowAddon("InputNumeric") || VisibleFollowAddon("Request"))
            return "Waiting for the open game menu to close";
        return "Waiting for the game to finish the previous action";
    }
    private bool WorkflowTravelActive() => nativeWorldTrip!=null || nativeHousingTrip!=null ||
        nativeAethernetTrip!=null || goSeeHomeTrip!=null || goSeeFriendTrip!=null ||
        estateTrip!=null || estateHomeReturn!=null || LifestreamBusy();
    private bool QuestStartPending(ref DateTimeOffset until,DateTimeOffset now,ref string status)
    {
        if(until==default)return false;
        if(now>=until)throw new InvalidOperationException("Quest start timed out. "+status);
        if(WorkflowTravelActive()){status="Waiting for current travel to finish";return true;}
        if(WorkflowWait(now) is {} reason){status=reason;return true;}
        until=default;
        return false;
    }
    private unsafe bool WorkflowTransitionBusy(DateTimeOffset now,bool leaveBell=false)
    {
        // A newly suppressed AutoRetainer can still be finishing an action.
        // Leave its dialogs alone until the handoff has settled.
        if(WorkflowPauses.Active && !WorkflowPauses.Check(now).Ready)return true;
        if(Player.IsLoaded && ArtisanWorkActive && ArtisanDepartureWait(now)!=null)return true;
        if(Player.IsLoaded && GatheringDepartureWait(now)!=null)return true;
        if(!Player.IsLoaded || Conditions[Dalamud.Game.ClientState.Conditions.ConditionFlag.BetweenAreas] ||
           Conditions[Dalamud.Game.ClientState.Conditions.ConditionFlag.BetweenAreas51] ||
           Conditions[Dalamud.Game.ClientState.Conditions.ConditionFlag.LoggingOut] ||
           Conditions[Dalamud.Game.ClientState.Conditions.ConditionFlag.InCombat] || now<transitionMenuNext || TraderRunning || chestRunning ||
           localStorageRunning || organizeRunning || retrievalRun.Running || sellerRun.Running ||
           retainerGilRunning || gearRouting || armoireRunning || HelperInCutscene() ||
           VisibleFollowAddon("Request") || VisibleFollowAddon("JournalAccept") || VisibleFollowAddon("JournalResult") ||
           VisibleFollowAddon("CutSceneSelectString") || VisibleFollowAddon("HousingGardening") ||
           VisibleFollowAddon("SelectYesno") || VisibleFollowAddon("InputNumeric") ||
           VisibleFollowAddon("Trade") || VisibleFollowAddon("Talk") ||
           VisibleFollowAddon("SelectIconString"))return true;
        if(VisibleFollowAddon("ContextMenu"))
        {
            if(SellerAddon("ContextMenu")!=null)
            {
                transitionMenuNext=now.AddSeconds(1);
                RecordTravelPrompt("Closing context menu before next action",new{addon="ContextMenu"});
                CloseSellerAddon("ContextMenu");
            }
            return true;
        }
        if(leaveBell && Conditions[Dalamud.Game.ClientState.Conditions.ConditionFlag.OccupiedSummoningBell])
        {
            foreach(var name in idleSellerWindows)
            {
                if(SellerAddon(name)==null)continue;
                if(StorageOperationsPending())return true;
                transitionMenuNext=now.AddSeconds(1);
                RecordTravelPrompt("Leaving idle Seller window before fleet run",new{addon=name});
                CloseSellerAddon(name);
                return true;
            }
        }
        if(!CloseFleetMenus(now))return true;
        var menu=SellerAddon("SelectString");
        if(menu!=null)
        {
            var choices=TransportChoices(menu);
            int exit=WorkflowLogoutGate.ExitChoice(choices);
            if(exit>=0 && FleetChoiceEnabled(menu,exit)==true)
            {
                transitionMenuNext=now.AddSeconds(1);
                RecordTravelPrompt("Closing menu before next action",new{choice=choices[exit]});
                SelectTravelChoice(menu,exit);
            }
            return true;
        }
        var storage=SellerAddon("FreeCompanyChest")!=null?"FreeCompanyChest":
            SellerAddon("RetainerList")!=null?"RetainerList":null;
        if(storage!=null)
        {
            if(StorageOperationsPending())return true;
            transitionMenuNext=now.AddSeconds(1);
            RecordTravelPrompt("Closing idle storage before next action",new{storage});
            CloseSellerAddon(storage);
            return true;
        }
        return FollowTransitionBusy();
    }
    private static readonly string[] idleSellerWindows=["ItemSearchHistory","ItemSearchResult","RetainerSell","RetainerSellList"];
    private static unsafe bool StorageOperationsPending()
    {
        var inventory=FFXIVClientStructs.FFXIV.Client.Game.InventoryManager.Instance();
        if(inventory==null)return true;
        foreach(var op in inventory->PendingOperations)if(!op.IsEmpty)return true;
        return false;
    }
    private DateTimeOffset nativeMovementDiagnosticAt;
    private bool NativeTravelMovementReady()
    {
        if(!followStopPending&&!followStopUnconfirmed&&!nativeFollowRequested)return true;
        if(nativeFollowRequested&&!followStopPending&&!followStopUnconfirmed)RequestFollowMovementStop();
        nativeTravelStatus=nativeAethernetStatus="Waiting for game follow to stop before walking";
        RecordNativeMovementWait("Game follow still owns movement",new{followStopPending,followStopUnconfirmed,nativeFollowRequested});
        return false;
    }
    private bool TryNativeTravelGround(Vector3 approach,Vector3 player,Vector3 crystal,out Vector3 floor)
    {
        // Object origins can float above the floor. Ground() only probes within
        // 0.7 yalms of the supplied height; preserve the destination platform hint.
        // Retain a planned goal so approaching does not continually restart it.
        if((independentSearch!=null||independentPath!=null)&&Vector3.DistanceSquared(independentGoal,approach)<1){floor=independentGoal;return true;}
        var collision=new GameWalkingCollision(cacheGround:true);
        if(NativeAetheryteApproach.Ground(collision,approach,player,out floor))return true;
        // If the nearest radial point is isolated, try other sides at the same
        // interaction distance instead of repeatedly targeting that point.
        var offset=approach-crystal;var radius=new Vector2(offset.X,offset.Z).Length();
        var angle=MathF.Atan2(offset.Z,offset.X);
        foreach(var turn in new[]{1,-1,2,-2,3,-3}){
            var a=angle+turn*MathF.PI/6;
            var candidate=new Vector3(crystal.X+MathF.Cos(a)*radius,approach.Y,crystal.Z+MathF.Sin(a)*radius);
            if(NativeAetheryteApproach.Ground(collision,candidate,player,out floor)&&collision.InteractionVisible(floor,crystal)){
                RecordNativeMovementWait("Selected connected alternative aetheryte approach",new{turn,position=FollowTravelPosition.From(floor)});return true;
            }
        }
        RecordNativeMovementWait("No supported aetheryte approach",new{player=new{x=player.X,y=player.Y,z=player.Z},crystal=new{x=crystal.X,y=crystal.Y,z=crystal.Z},approach=new{x=approach.X,y=approach.Y,z=approach.Z},territory=Client.TerritoryType});
        return false;
    }
    private void RecordNativeMovementWait(string reason,object detail)
    {
        var now=DateTimeOffset.UtcNow;if(now<nativeMovementDiagnosticAt)return;
        nativeMovementDiagnosticAt=now.AddSeconds(5);
        RecordTravelPrompt("Walking waiting",new{reason,detail});
    }
}
