using System.Numerics;

namespace EquinoxCompanion;

public sealed partial class Plugin
{
    private void RecheckAdventureAfterLogin(DateTimeOffset now)
    {
        var ready=now.AddSeconds(3);
        if(questChainActive)questChainNext=ready;
        if(independentQuestId!=0)
        {
            // Re-enter through the live journal, including revision, sequence
            // and objective checks for saved steps. Retain reward receipts.
            guildContact=null;
            var destination=independentTravelDestination;
            bool continuingShard=independentTravelOwned && nativeAethernetTrip?.Destination==destination;
            ResetIndependentStep(now);
            independentTravelOwned=continuingShard;
            if(continuingShard)
            {
                independentTravelAt=now;
                independentTravelDestination=destination;
            }
            else if(questNavigationPoint==null)independentSequence=-1;
            independentStartUntil=now.AddMinutes(2);
            independentQuestNext=ready;
            questToolsStatus="Reconnected · checking quest progress";
        }
        if(nativeEventActive)
        {
            ResetQuestCutscene();
            nativeEventSceneOwned=false;
            nativeEventSceneIdentity="";
            nativeEventNpc=0;
            nativeEventStartUntil=now.AddMinutes(2);
            nativeEventStepAt=now;
            nativeEventNext=ready;
            nativeEventActionAt=nativeEventInteractionAt=nativeEventUnavailableAt=default;
        }
        if(eventAccountActive)
        {
            eventAccountLoadedCharacter=0;
            eventAccountNext=ready;
            eventAccountStageAt=eventAccountActionAt=now;
        }
        if(nativeEventActive || eventAccountActive || rewardRun?.Key=="keybound")
        {
            eventAccountMoveOwned=eventEntranceSceneOwned=false;
            eventEntranceInteractionAt=default;
            eventSaucerTravelOwned=nativeAethernetTrip!=null && eventSaucerTravelOwned;
            eventSaucerTravelAt=eventSaucerTravelOwned?now:default;
        }
        if(rewardRun is {} run)
        {
            run.Next=ready;
            run.Deadline=now.AddMinutes(5);
            run.Vendor=0;
            run.Walking=run.Closing=run.CounterTried=false;
            run.Shop=run.Menu="";
            run.OpenAttempt=default;
            run.LastVendorPosition=null;
            run.ApproachNpc=run.Teleport=0;
            // Only the selection can be discarded. An issued confirmation or
            // changed balance must wait for both parts of the original receipt.
            if(run.Selected && !run.Confirmed && run.Offers.TryPeek(out var offer))
            {
                if(KeyboundBagCount(offer.Item)==run.Held && RewardBalance(offer.Currency)==run.Wallet)
                    run.Selected=false;
                else run.Confirmed=true;
            }
        }
        if(KeyboundReconnectActive)
        {
            keyboundSeen=keyboundAwaiting=keyboundRecallTried=keyboundRecalling=keyboundClearing=false;
            keyboundWord=keyboundSent=keyboundExpected=keyboundLastSubmitted=keyboundPendingSubmission="";
            keyboundTarget=0;
            keyboundRecent.Clear();
            keyboundOpenAttempts=0;
            keyboundSubmitAt=keyboundHold=keyboundMissing=default;
            keyboundNext=keyboundLoopNext=ready;
            keyboundRegistrarOwned=keyboundQueueOwned=false;
            keyboundRegistrarCharacter=0;
            keyboundResultsReadyAt=default;
            keyboundStatus="Reconnected · checking round and queue";
        }
        if(!keyboundBuying)return;
        keyboundBuyNext=ready;
        keyboundBuyDeadline=now.AddSeconds(50);
        keyboundUseDeadline=now.AddSeconds(30);
        keyboundBuyerOpened=false;
        keyboundGreetingCount=0;
        keyboundVisitedTabs.Clear();
        keyboundTabFingerprint=keyboundRowFingerprint="";
        keyboundTabStableAt=default;
        keyboundRequestedTab=null;
        keyboundTabPrimed=keyboundEquipmentCheckSent=false;
        keyboundBuyShop="";
        keyboundBuyIndex=0;
        keyboundBuyStatus="Reconnected · checking purchases and inventory";
        if(keyboundStartRequest is {} request)
        {
            // This preflight has sent no purchase. The usual plan, location
            // and nearby MGC trader checks will all run again.
            if(Targets.Target!=null && Targets.Target.GameObjectId!=request.Target)
                throw new InvalidOperationException("Reward check target changed while offline.");
            keyboundStartRequest=request with {Deadline=now.AddSeconds(45),Target=Targets.Target?.GameObjectId??0};
            return;
        }
        if(keyboundUsingRewards)return; // Leave an in-flight item use pending.
        keyboundBuyerObject=0;
        keyboundBuySelected=false;
        if(keyboundBuyIntent is {Submitted:true} || keyboundBuyConfirmed)
            keyboundBuyConfirmed=true;
        else
        {
            // The purchase book keeps the reservation. A fresh quote still
            // has to match its wallet, held quantity and exact item.
            keyboundBuyIntent=null;
            keyboundBuyItem=null;
        }
    }

    private void ReacquireRewardTrader()
    {
        if(Objects.LocalPlayer is not {} self || VisibleFollowAddon("Talk") || VisibleFollowAddon("SelectString") ||
            PurchaseShop().Length!=0 || KeyboundPurchaseDialogVisible())return;
        var candidates=Objects.Where(o=>o.IsTargetable && KeyboundIsTrader(o) &&
            Vector3.Distance(o.Position,self.Position)<=o.HitboxRadius+4).Take(2).ToArray();
        if(candidates.Length!=1)return;
        if(Targets.Target is {} current && current.GameObjectId!=candidates[0].GameObjectId)
            throw new InvalidOperationException("Another target was selected after login.");
        Targets.Target=candidates[0];
        keyboundBuyerObject=candidates[0].GameObjectId;
    }
}
