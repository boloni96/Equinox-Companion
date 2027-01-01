using Dalamud.Game.ClientState.Conditions;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.UI.Agent;
using FFXIVClientStructs.FFXIV.Client.UI.Info;

namespace EquinoxCompanion;

public sealed partial class Plugin
{
    // Preserve the top-level job, even when its current step owns a helper.
    // Reading this during logout must not depend on a loaded player or UI.
    private object? TransferReconnectOwner()
    {
        if(deliveryRun.Length!=0)
        {
            var s=deliverySessions.FirstOrDefault(x=>x.Id==deliveryRun);
            return s!=null && TransferReconnectPolicy.ActiveDelivery(
                deliveryPairing==config.PairingKey && s.Members.ContainsKey(deliveryClientId),
                s.Stopped,s.Paused,s.Status,deliveryReturning) ? deliveryRun : null;
        }
        if(gatherStorageTrip!=null)return gatherStorageTrip;
        if(retainerAdventure!=null)
            return retainerAdventure.Step==RetainerStep.Switch || sellerRun.Paused ? null : retainerAdventure;
        if(itemTrade.Running)return itemTrade.DeliveryOwned ? null : itemTrade;
        if(gilTrade.Running)return gilTrade;
        if(sellerRun.Running)return sellerRun.Paused ? null : sellerRun;
        if(gearRouting)return gearRemaining;
        if(armoireRunning && !armoirePreviewOnly)return armoireQueue;
        if(retainerGilRunning)return retainerGilPort;
        if(organizeRunning)return organizePort;
        if(retrievalRun.Running)return retrievalRun;
        if(craftingWithdrawalPending)return retrievalPort;
        if(localStorageRunning)return localStorageRemaining;
        if(chestRunning && !fleetChestTransfer)return chestPages;
        return null;
    }

    private bool TransferReconnectNeedsWorkshop(object owner) =>
        ReferenceEquals(owner,retrievalRun) || ReferenceEquals(owner,retrievalPort) ||
        ReferenceEquals(owner,retainerGilPort) || ReferenceEquals(owner,organizePort) ||
        ReferenceEquals(owner,retainerAdventure) || ReferenceEquals(owner,sellerRun) ||
        ReferenceEquals(owner,chestPages) || ReferenceEquals(owner,gatherStorageTrip);

    private bool reconnectTransferWalk;
    private DateTimeOffset reconnectInteractAt;

    private void StopTransferReconnect(object owner,string reason)
    {
        if(reconnectTransferWalk && workshopWalking)
        {
            workshopWalking=false;
            StopIndependentWalk(reason);
        }
        reconnectTransferWalk=false;
        if(!ReferenceEquals(owner,TransferReconnectOwner()))return;
        if(ReferenceEquals(owner,deliveryRun))
        {
            itemTradeOwned=false;
            StopCollectionWork();
            StopLocalItemDelivery(reason);
        }
        else if(ReferenceEquals(owner,gatherStorageTrip))StopGatherStorage(reason);
        else if(ReferenceEquals(owner,retainerAdventure))StopRetainerAdventure(reason);
        else if(ReferenceEquals(owner,itemTrade)){itemTradeOwned=false;StopItemTrade(reason);}
        else if(ReferenceEquals(owner,gilTrade)){gilTradeOwned=false;StopGilTrade(reason);}
        else if(ReferenceEquals(owner,sellerRun))sellerRun.Stop(reason);
        else if(ReferenceEquals(owner,gearRemaining))StopGearStorage(reason);
        else if(ReferenceEquals(owner,armoireQueue))StopArmoireOrganizer(reason);
        else if(ReferenceEquals(owner,retainerGilPort))StopRetainerGil(reason);
        else if(ReferenceEquals(owner,organizePort))StopOrganize(reason);
        else if(ReferenceEquals(owner,retrievalRun))retrievalRun.Stop(reason);
        else if(ReferenceEquals(owner,retrievalPort))CancelCraftingWithdrawal(reason);
        else if(ReferenceEquals(owner,localStorageRemaining) || ReferenceEquals(owner,chestPages))StopChest(reason);
    }

    private unsafe bool ResumeTransferReconnect(object owner, DateTimeOffset now)
    {
        if(!ReferenceEquals(owner,TransferReconnectOwner()))return true;
        if(!FleetBagsLoaded() || StorageOperationsPending() || HelperInCutscene() ||
            VisibleFollowAddon("SelectYesno") || VisibleFollowAddon("SelectString") ||
            VisibleFollowAddon("Talk") || VisibleFollowAddon("InputNumeric") ||
            VisibleFollowAddon("SelectOk") || VisibleFollowAddon("ContextMenu") ||
            VisibleFollowAddon("Trade") || FollowStopTextEntryActive())return false;
        if(ReferenceEquals(owner,deliveryRun))
        {
            ResumeDisconnectedDelivery(now);
            return true;
        }
        if(ReferenceEquals(owner,gatherStorageTrip))
        {
            ResumeDisconnectedGatherStorage(now);
            return true;
        }
        if(ReferenceEquals(owner,retainerAdventure) && retainerAdventure is {} run)
        {
            run.MissingPlotSince=default;
            run.Deadline=now.AddMinutes(2);
            run.Next=now.AddSeconds(1);
            if(run.Step==RetainerStep.Seller && sellerRun.Running)return ResumeDisconnectedSeller(now);
            if(run.Step is RetainerStep.Leave or RetainerStep.Seller)return true;
            if(run.Walking)StopIndependentWalk("Rechecking the retainer route");
            if(run.Step==RetainerStep.Travel && (estateTrip!=null || estateHomeReturn!=null))
                StopEstateTravel("Rechecking the retainer destination");
            if(run.BellPause)ReleaseSellerLocks();
            run.Walking=run.BellPause=false;
            run.StartBell=run.BellTerritory=0;
            run.Step=RetainerStep.Character;
            return true;
        }
        if(ReferenceEquals(owner,itemTrade) || ReferenceEquals(owner,gilTrade))return ResumeDisconnectedTrade(now);
        if(ReferenceEquals(owner,sellerRun))return ResumeDisconnectedSeller(now);
        if(ReferenceEquals(owner,gearRemaining) || ReferenceEquals(owner,armoireQueue))
            return ResumeDisconnectedGear(now);
        if(ReferenceEquals(owner,chestPages) || ReferenceEquals(owner,localStorageRemaining))
            return ResumeDisconnectedChest(now);
        if(!ReopenTransferObject(now))return false;
        if(ReferenceEquals(owner,retainerGilPort))return ResumeDisconnectedGil(now);
        if(ReferenceEquals(owner,organizePort))return ResumeDisconnectedOrganizer(now);
        if(ReferenceEquals(owner,retrievalRun))return ResumeDisconnectedRetrieval(now);
        if(ReferenceEquals(owner,retrievalPort) && Player.ContentId==craftingWithdrawalCharacter &&
            Player.CurrentWorld.RowId==craftingWithdrawalWorld)
        {
            craftingWithdrawalBellAt=default;
            craftingBellId=0;
            craftingWithdrawalDeadline=now.AddSeconds(60);
            return true;
        }
        throw new InvalidOperationException("The active withdrawal changed during reconnect.");
    }

    private unsafe bool ReopenTransferObject(DateTimeOffset now,bool chest=false,bool dresser=false)
    {
        if(chest ? SellerAddon("FreeCompanyChest")!=null : dresser ? ArmoireDresserReady() :
            AtActiveRetainerBell() && SellerAddon("RetainerList")!=null && ReadSellerRetainers().Length>0)
            return true;
        if(now<reconnectInteractAt || Objects.LocalPlayer is not {} self ||
            Conditions[ConditionFlag.OccupiedSummoningBell])return false;
        var obj=chest?FindWorkshopChest(self.Position):dresser?GearObject(false):VentureBell(self.Position,0);
        if(obj==null || obj.Address==0 || !obj.IsTargetable)return false;
        if(OwnFleetWorkshop())
        {
            reconnectTransferWalk=true;
            if(!ApproachWorkshopTarget(obj,4,now))return false;
            reconnectTransferWalk=false;
        }
        if(TargetWithinInteractionRange(obj) && HousingInteract(obj))reconnectInteractAt=now.AddSeconds(4);
        return false;
    }

    private sealed unsafe partial class RetrieverPort
    {
        // Clear only transient native UI selections, retaining locks, absolute
        // withdrawal targets, armoury receipts and confirmed retainer progress.
        internal void ResetDisconnectedMenus()
        {
            pending=null;crystalPending=null;crystalRetainer=0;quantity=0;
            contextSent=numericSent=false;inventoryRetainer=0;
            inventoryReadyAt=inventoryMenuNext=openedAt=default;
            transferSortItem=null;transferSortMenu=null;transferSortStage=0;transferSortOwner=0;
            captureAfterTransfer=false;
            navigation.ResetDisconnectedMenus();
        }
    }

    private bool ResumeDisconnectedSeller(DateTimeOffset now)
    {
        if(!ReopenTransferObject(now))return false;
        sellerRun.ResumeSeller(now);
        return true;
    }

    private bool ResumeDisconnectedRetrieval(DateTimeOffset now)
    {
        if(!retrievalPort.ContextMatches)return false;
        retrievalPort.ResetDisconnectedMenus();
        return retrievalRun.ResumeRetrieval(now);
    }

    private unsafe bool ResumeDisconnectedGil(DateTimeOffset now)
    {
        if(retainerGilPort==null || !retainerGilPort.ContextMatches)return false;
        if(retainerGilStage==6)
        {
            var rm=RetainerManager.Instance();
            var inv=InventoryManager.Instance();
            if(inv==null || rm==null || !rm->IsReady)return false;
            var count=rm->GetRetainerCount();
            if(count is 0 or >10)return false;
            uint? remaining=null;
            for(uint i=0;i<count;i++)
            {
                var ret=rm->GetRetainerBySortedIndex(i);
                if(ret!=null && ret->RetainerId==retainerGilTargets[retainerGilIndex])remaining=ret->Gil;
            }
            if(remaining==null)return false;
            if(!TransferReconnectPolicy.ConfirmedGil(retainerGilBefore,retainerGilSource,retainerGilAmount,
                inv->GetGil(),remaining.Value))
                throw new InvalidOperationException("Check both gil balances. The interrupted withdrawal was not repeated.");
            retainerGilTotal+=retainerGilAmount;
        }
        if(retainerGilStage is 5 or 6 && ++retainerGilIndex==retainerGilTargets.Length)
        {
            StopRetainerGil($"Complete · {retainerGilTotal:N0} gil received.");
            return true;
        }
        retainerGilPort.ResetDisconnectedMenus();
        retainerGilNext=now;
        GilStage(0);
        return true;
    }

    private bool ResumeDisconnectedOrganizer(DateTimeOffset now)
    {
        if(organizePort==null || !organizePort.ContextMatches)return false;
        var available=ReadSellerRetainers().Select(r=>r.Id).ToHashSet();
        if(!organizeOwnerOrder.All(available.Contains))return false;
        organizePort.ResetDisconnectedMenus();
        organizeNext=now;
        if(organizeStage is <=3 or 9)
        {
            organizeRoutingTask=null;
            organizeSources=organizeOwnerOrder.ToArray();
            organizeSourceIndex=0;
            organizeInventories.Clear();
            OrganizeStage(0);
        }
        else if(organizeStage>=10)
        {
            organizeSortItem=null;organizeSortMenu=null;
            OrganizeStage(10);
        }
        else if(organizeMoveIndex>=organizeMoves.Length)
            FinishOrganize(organizeUnmoved==0?$"Complete: {organizeTransferred} items delivered.":
                $"Partial: {organizeTransferred} items delivered · {organizeUnmoved} remain.");
        else
        {
            // Preserve an outstanding original source/destination receipt.
            // Stage 5 will verify it before considering any new movement.
            organizeActiveRetainer=organizeMoves[organizeMoveIndex].Retainer;
            OrganizeStage(4);
        }
        return true;
    }

    private unsafe bool ResumeDisconnectedChest(DateTimeOffset now)
    {
        if(chestOwner!=Player.ContentId || chestWorld!=Player.CurrentWorld.RowId)
            throw new InvalidOperationException("Storage owner or world changed.");
        if(!localStorageRunning)
        {
            var fc=InfoProxyFreeCompany.Instance();
            if(fc==null || fc->Id==0)return false;
            if(fc->Id!=chestCompany)throw new InvalidOperationException("FC changed during storage.");
            if(!ReopenTransferObject(now,chest:true))return false;
            BeginChestPage(now); // keeps chestPending for live receipt validation
            return true;
        }
        if(Client.TerritoryType!=localStorageTerritory)
            throw new InvalidOperationException("Storage location changed.");
        if(NativeSaddleTransfer && SellerAddon("InventoryBuddy")==null && SellerAddon("InventoryBuddy2")==null)
        {
            if(now<reconnectInteractAt)return false;
            var agents=AgentModule.Instance();
            var bag=agents==null?null:agents->GetAgentByInternalId(AgentId.InventoryBuddy);
            if(bag!=null){bag->Show();reconnectInteractAt=now.AddSeconds(4);}
            return false;
        }
        if(LocalStoragePolicy.Storeroom(localStorageType) && !HousingStorageUiActive())return false;
        RequireLocalStorage(localStorageKey,localStorageType);
        if(NativeSaddleTransfer)
        {
            saddleDepositMenu=null;
            if(!saddleDepositSelected){saddleDepositReceipt=null;localStoragePending=null;}
        }
        chestDeadline=now.AddSeconds(20);
        chestNext=now;
        return true;
    }

    private bool ResumeDisconnectedGear(DateTimeOffset now)
    {
        if(armoireRunning)
        {
            if(armoireCharacter!=Player.ContentId || Client.TerritoryType!=armoireTerritory)
                throw new InvalidOperationException("Armoire owner or location changed.");
            armoireOpenedLookup=false;
            if(!ReopenTransferObject(now,dresser:true) || armoirePhase!=0 && !GearLoadCabinet())return false;
            armoireDeadline=now.AddSeconds(30);
            armoireNext=now;
            return true;
        }
        if(gearCharacter!=Player.ContentId || Player.CurrentWorld.RowId!=gearWorld ||
            Client.TerritoryType!=gearTerritory)throw new InvalidOperationException("Gear storage location changed.");
        ReleaseGearWalk("Checking the current gear location");
        if(gearPhase==3 && retrievalRun.Running &&
            (!ReopenTransferObject(now) || !ResumeDisconnectedRetrieval(now)))return false;
        if(gearPhase==5 && (gearContextSent || gearConfirmationSent || gearDresserCheckSent))
            throw new InvalidOperationException("Check the last dresser selection before resuming.");
        if(gearPhase is 1 or 5 or 6 && (!ReopenTransferObject(now,dresser:true) || !GearLoadCabinet()))return false;
        if(gearPhase is 0 or 2 or 4)gearLookupOwned=false;
        gearInteractAt=default;gearNext=now;
        gearDeadline=now.AddSeconds(60);
        return true;
    }

    private bool ResumeDisconnectedTrade(DateTimeOffset now)
    {
        // Reacquire the selected partner by name, home world and entity,
        // never by current target. Never confirm/close a new trade window.
        if(itemTrade.Running)
        {
            itemTradeOwned=false;
            var frame=ReadItemTradeFrame();
            if(!frame.Context.PartnerNearby || !frame.Context.Ready)return false;
            if(!itemTrade.ResumeUnsent(frame,now))
                throw new InvalidOperationException("Check the interrupted item trade before starting another.");
            itemTradeCompletion.Clear();
            itemTradePending=null;itemTradeMenuSelection=null;itemTradeMenu=0;
            itemTradeMenuSelected=itemTradeQuantitySent=false;
        }
        else
        {
            gilTradeOwned=false;
            var frame=ReadGilTradeFrame();
            if(!frame.PartnerNearby || !frame.Ready)return false;
            if(!gilTrade.ResumeUnsent(frame,now))
                throw new InvalidOperationException("Check the interrupted gil trade before starting another.");
            gilTradeCompletion.Clear();
        }
        return true;
    }

    private void ResumeDisconnectedDelivery(DateTimeOffset now)
    {
        var session=deliverySessions.First(s=>s.Id==deliveryRun);
        var leg=session.Plan.Legs.ElementAtOrDefault(session.Index);
        deliveryMustReconcile|=TransferReconnectPolicy.ReviewTrade(itemTrade.DeliveryOwned || deliveryTrade.Length!=0,
            leg?.Started==true,leg?.Receipts.Count??0,
            collectionScan?.Pending!=null || collectionBell?.Pending!=null || collectionBell?.Crystal!=null);
        itemTradeOwned=false;
        HoldDeliveryWork("Checking the interrupted delivery");
        // Preserve Journal reservations, completed legs and collection receipts.
        // Require a new authoritative read after any outstanding request finishes.
        deliveryReconnectRefresh=deliveryRun;
        deliveryReconnectBy=now.AddSeconds(35);
        deliveryReconnectRead=null;
        deliveryPoll=deliveryHeartbeat=deliveryIdentityCheck=deliveryTick=now;
        deliveryActionDeadline=now.AddMinutes(15);
        deliverySwitchRequested=false;
        deliveryAccountMismatchSince=default;
        roundCarrierArrival=null;
        deliveryReconcile=null;
        if(deliveryReturning && nativeWorldTrip==null)deliveryReturning=false;
    }

    private string deliveryReconnectRefresh="";
    private DateTimeOffset deliveryReconnectBy;
    private Task<DeliveryReply>? deliveryReconnectRead;

    private void ResumeDisconnectedGatherStorage(DateTimeOffset now)
    {
        if(gatherStorageTrip is not {} j)return;
        if(j.Owner!=Player.ContentId || !config.EnableRetriever ||
            config.GatherStorage.GetValueOrDefault(j.Owner)!=j.Settings || !GatherBuddyLoaded() ||
            GatherProgress(true) is not {} current || current.Key!=j.ListKey)
        {
            StopGatherStorage("Gathering list, owner or settings changed during reconnect.");
            return;
        }
        if(j.Walking && workshopWalking){workshopWalking=false;StopIndependentWalk("Rechecking the workshop bell");}
        if(j.Travel && (estateTrip!=null || estateHomeReturn!=null))StopEstateTravel("Rechecking the workshop");
        j.Opened=j.Walking=j.Travel=false;
        j.Deadline=now.AddMinutes(10);
        j.Next=now.AddSeconds(1);
        if(!j.Paused && AutoGatherEnabled())
        {
            j.Step=GatherStop.Node;
            return;
        }
        if(AutoGatherEnabled())
        {
            StopGatherStorage("GatherBuddy resumed outside this storage trip.");
            return;
        }
        // Keep the original organizer receipt and retainer-count baselines.
        // The old storage worker cannot tick until this trip reopens the bell.
        if(j.Step is GatherStop.Entrust or GatherStop.Verify)j.Reopen=j.Step;
        j.Paused=true;
        j.Step=GatherStop.Pause;
        gatherHandoff.Paused(now);
        gatherStorageStatus="Rechecking workshop storage after reconnect";
    }
}
