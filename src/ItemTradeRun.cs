using System.Numerics;
namespace EquinoxCompanion;
internal enum ItemTradeAction { None,Request,AddItem,LockOffer,Confirm,Approach }
internal enum ItemTradeStage { Stopped,Waiting,Opening,Filling,Locking,Confirming,Settling,Between,Complete }
internal enum DeliveryMeetingRoute { Planned, VerifyPair, Nearby }
internal readonly record struct DeliveryTradePosition(Vector3 Self,Vector3 Partner,bool Visible)
{
    // Use the trader's existing five-yalm proximity check to choose where
    // to meet. A request still needs line of sight and the tighter reach.
    internal static bool Nearby(Vector3 self,Vector3 partner)=>Vector3.DistanceSquared(self,partner)<=25f;
    internal static DeliveryMeetingRoute Meeting(Vector3? self,Vector3? partner,bool senderPresent,bool receiverPresent)
    {
        if(self is not {} from || partner is not {} to || !Nearby(from,to))return DeliveryMeetingRoute.Planned;
        return senderPresent && receiverPresent?DeliveryMeetingRoute.Nearby:DeliveryMeetingRoute.VerifyPair;
    }
    internal const float Reach=2f;
    internal bool InRange(float limit)=>Visible && Vector3.DistanceSquared(Self,Partner)<=limit*limit;
    internal bool StableSince(DeliveryTradePosition first)=>
        Vector3.DistanceSquared(Self,first.Self)<=.12f*.12f && Vector3.DistanceSquared(Partner,first.Partner)<=.12f*.12f;
}
internal sealed record ItemTradeFrame(GilTradeFrame Context,TradeBagSlot[] Bags,TradeItemAmount[] Local,TradeItemAmount[] Remote,bool CanReceive,DeliveryTradePosition? Position=null);
internal readonly record struct DeliveryTradeKey(string Run,string Attempt);
// Only the sender waiting in trade range gets earlier Journal reads. A slow
// receiver must not leave the whole delivery list polling at this frequency.
internal sealed class DeliveryReadyPoll
{
    private DeliveryTradeKey? waiting;
    private int expedited;
    internal DateTimeOffset WhileWaiting(DeliveryTradeKey key,DateTimeOffset now,DateTimeOffset scheduled)
    {
        if(waiting!=key){waiting=key;expedited=0;}
        var sooner=now.AddMilliseconds(400);
        if(expedited>=2 || scheduled<=sooner)return scheduled;
        expedited++;
        return sooner;
    }
}
// Both copies of a completed handoff often arrive on the same Journal
// revision. Let the receiver report first, but never depend on that order.
internal sealed class DeliveryReceiptWait
{
    private DeliveryTradeKey? current;
    private DateTimeOffset until;
    internal bool Wait(DeliveryTradeKey key,bool sending,int receipts,DateTimeOffset now)
    {
        if(!sending || receipts!=0)return false;
        if(current!=key){current=key;until=now.AddMilliseconds(1600);}
        return now<until;
    }
}
internal sealed class ItemTradeRun
{
    internal ItemTradeStage Stage{get;private set;}
    internal bool Running=>Stage is not (ItemTradeStage.Stopped or ItemTradeStage.Complete);
    internal bool Sending{get;private set;}
    internal DeliveryTradeKey? Owner{get;private set;}
    internal bool DeliveryOwned=>Running && Owner.HasValue;
    // Manual trades stop when their panel closes. An automated trade belongs to
    // one delivery attempt, even if a manual panel is also open.
    internal bool CanContinue(bool enabled,bool panelAvailable,DeliveryTradeKey current)=>
        enabled && Running && (Owner is {} owner ? owner==current : panelAvailable);
    internal ulong Character{get;private set;}
    internal uint Partner{get;private set;}
    internal int Trades{get;private set;}
    internal int Done{get;private set;}
    internal string Status{get;private set;}="Choose items from your bags.";
    internal TradeBatchSlot? NextItem{get;private set;}
    internal TradeItemAmount[] Remaining{get;private set;}=[];
    internal TradeItemAmount[] Offer{get;private set;}=[];
    private TradeBatchSlot[] batch=[];
    private Dictionary<TradeItemKey,int> before=[];
    private uint wallet;
    private int submitted;
    private bool completion,confirmed,restrictedReceive;
    private DateTimeOffset started,stageAt,offerAt,requestAfter;
    private DeliveryTradePosition? standing;
    private DateTimeOffset standingAt;
    private int rangeRetries;
    private bool rangeRejected,openingSeen,approached;
    internal float DeliveryReach=>rangeRetries switch {0=>DeliveryTradePosition.Reach,1=>1.35f,_=>1f};
    private void ResetApproach()
    {
        standing=null;
        rangeRetries=0;
        rangeRejected=openingSeen=approached=false;
    }
    internal void ObserveRangeError(string text,DateTimeOffset now)
    {
        // Only the carrier's outstanding, unopened request can own this error.
        if(DeliveryOwned && Sending && Stage==ItemTradeStage.Opening && !openingSeen &&
            now>=stageAt && now-stageAt<=TimeSpan.FromSeconds(5) &&
            text.Trim().TrimEnd('.').Equals("Too far away",StringComparison.OrdinalIgnoreCase))
            rangeRejected=true;
    }
    private static bool RequestBusy(GilTradeFrame f)=>!f.CanRequest;
    private ItemTradeAction CheckDeliveryRange(ItemTradeFrame frame,DateTimeOffset now)
    {
        if(RequestBusy(frame.Context) || frame.Position is not {} position){
            standing=null;
            Status="Waiting to verify the trade and both positions…";
            return ItemTradeAction.None;
        }
        if(!position.InRange(DeliveryReach)){
            standing=null;
            approached=true;
            Status=rangeRetries==0?"Walking closer to trade…":"Too far away · walking closer before retrying…";
            return ItemTradeAction.Approach;
        }
        if(!frame.Context.PartnerNearby){standing=null;return ItemTradeAction.None;}
        if(standing is not {} first || !position.StableSince(first)){
            if(standing.HasValue)approached=true;
            standing=position;
            standingAt=now;
        }
        Status=rangeRetries==0?"Checking that both players have stopped…":"Checking positions before retrying trade…";
        // Already beside each other needs just a short stationary sample.
        // Keep the full settling time after movement or a distance rejection.
        var settle=TimeSpan.FromMilliseconds(approached || rangeRetries>0 ? 600 : 300);
        return now-standingAt>=settle?ItemTradeAction.Request:ItemTradeAction.None;
    }
    internal bool VerifyDispatch(DeliveryTradePosition? live,DateTimeOffset now)
    {
        if(!DeliveryOwned || !Sending || Stage!=ItemTradeStage.Opening)return false;
        if(live is {} position && standing is {} first && position.InRange(DeliveryReach) && position.StableSince(first))return true;
        // No native request has been sent. Sample both players again.
        standing=null;
        approached=true;
        Move(ItemTradeStage.Waiting,now,"Rechecking trade distance…");
        return false;
    }
    internal bool Start(bool send,TradeItemAmount[] items,ItemTradeFrame frame,DateTimeOffset now,bool exactReceive=false,DeliveryTradeKey? owner=null)
    {
        if(Running)return false;var f=frame.Context;
        Owner=null;
        if(owner is {} key){
            if(string.IsNullOrEmpty(key.Run)||string.IsNullOrEmpty(key.Attempt)){Status="No active delivery attempt.";return false;}
            exactReceive=!send;
        }
        if(f.Character==0||!f.Ready||!f.PartnerNearby||f.PartnerEntity==0){Status="Stand beside the selected player before starting.";return false;}
        if(f.TradeOpen||f.OtherDialog||f.Confirmation){Status="Close the existing trade or dialog first.";return false;}
        try{
            Remaining=ItemTradePlan.Counts(items).Select(x=>new TradeItemAmount(x.Key.Item,x.Key.Hq,x.Value)).ToArray();
            if((send||exactReceive)&&(Remaining.Length==0||Remaining.Any(x=>x.Quantity<=0)))throw new InvalidOperationException("Select items and quantities first.");
            if(send)ItemTradePlan.Next(Remaining,frame.Bags);
        }catch(Exception e){Status=e.Message;return false;}
        Owner=owner;restrictedReceive=!send&&exactReceive;Sending=send;Character=f.Character;Partner=f.PartnerEntity;wallet=f.Wallet;before=ItemTradePlan.BagCounts(frame.Bags);
        started=now;Done=Trades=0;Offer=[];batch=[];NextItem=null;submitted=0;completion=confirmed=false;ResetApproach();
        Move(ItemTradeStage.Waiting,now,send?"Ready to send items.":"Waiting for items from your selected player…");return true;
    }
    internal void Stop(string why){Status=why+(confirmed||Stage==ItemTradeStage.Settling?" The last trade may still settle; check your bags before restarting.":"");Stage=ItemTradeStage.Stopped;NextItem=null;}
    private ItemTradeAction Halt(string why){Stop(why);return ItemTradeAction.None;}
    private void Move(ItemTradeStage stage,DateTimeOffset now,string status){Stage=stage;stageAt=now;Status=status;}
    private bool DeltaMatches(TradeBagSlot[] bags,bool completed){var current=ItemTradePlan.BagCounts(bags);var expected=new Dictionary<TradeItemKey,int>(before);if(completed)foreach(var (key,qty) in ItemTradePlan.Counts(Offer))expected[key]=expected.GetValueOrDefault(key)+(Sending?-qty:qty);return expected.Keys.Union(current.Keys).All(k=>expected.GetValueOrDefault(k)==current.GetValueOrDefault(k));}
    // NextItem has already advanced submitted. A missing menu must leave the
    // entire earlier offer intact. A receipt must also include this exact slot.
    internal bool MatchesPending(ItemTradeFrame frame,TradeBatchSlot slot,bool included)
    {
        var f=frame.Context;
        return Sending && Stage==ItemTradeStage.Filling && submitted>0 && NextItem==slot &&
            !confirmed && !completion && f.Ready && f.Character==Character && f.Wallet==wallet &&
            f.PartnerNearby && f.PartnerEntity==Partner && f.TradePartner==Partner && f.TradeOpen &&
            f.TradeReady && !f.SyncPending && !f.Confirmation && !f.OtherDialog && !f.CompletionObserved &&
            !f.InventoryBusy && f.LocalState==3 && f.RemoteState==3 && f.LocalGil==0 && f.RemoteGil==0 &&
            frame.Remote.Length==0 && frame.Bags.Contains(slot.Source) && DeltaMatches(frame.Bags,false) &&
            ItemTradePlan.Same(frame.Local,ItemTradePlan.Amounts(batch.Take(included?submitted:submitted-1)));
    }
    internal bool ResumeUnsent(ItemTradeFrame frame,DateTimeOffset now)
    {
        var context=frame.Context;
        if(DeliveryOwned || !Running || confirmed || completion ||
            Stage is not (ItemTradeStage.Waiting or ItemTradeStage.Between or ItemTradeStage.Opening or ItemTradeStage.Filling) ||
            context.Character!=Character || context.PartnerEntity!=Partner || !context.Ready || !context.PartnerNearby ||
            RequestBusy(context) || context.Wallet!=wallet ||
            !DeltaMatches(frame.Bags,false) || now-started>=TimeSpan.FromMinutes(30))return false;
        Offer=[];batch=[];submitted=0;NextItem=null;ResetApproach();
        requestAfter=now.AddSeconds(2);
        Move(ItemTradeStage.Between,now,"Reconnected · original partner and bags verified");
        return true;
    }
    internal ItemTradeAction Step(ItemTradeFrame frame,DateTimeOffset now)
    {
        if(!Running)return ItemTradeAction.None;var f=frame.Context;
        if(f.Character!=Character)return Halt("Stopped: character changed.");
        if(Stage is ItemTradeStage.Locking or ItemTradeStage.Confirming){
            var readable=f.TradeOpen&&f.TradeReady&&!f.SyncPending;
            var matches=f.TradePartner==Partner&&f.LocalGil==0&&f.RemoteGil==0&&ItemTradePlan.Same(Sending?frame.Local:frame.Remote,Offer)&&(Sending?frame.Remote:frame.Local).Length==0;
            if(f.CompletionObserved||readable&&matches&&f.LocalState==6){
                if(readable&&f.LocalState>=3&&f.RemoteState>=3&&!matches)return Halt("Stopped: completed offer changed.");
                completion=f.CompletionObserved;Move(ItemTradeStage.Settling,now,"Checking completed item transfer…");
            }
        }
        if(Stage==ItemTradeStage.Settling){
            completion|=f.CompletionObserved;
            if(f.Wallet!=wallet)return Halt("Stopped: unexpected gil change.");
            if(completion&&!f.TradeOpen&&!f.Confirmation&&DeltaMatches(frame.Bags,true)){
                Done+=Offer.Sum(x=>x.Quantity);Trades++;confirmed=completion=false;
                if(Sending||restrictedReceive){var sent=ItemTradePlan.Counts(Offer);Remaining=Remaining.Select(x=>x with{Quantity=x.Quantity-sent.GetValueOrDefault(x.Key)}).Where(x=>x.Quantity>0).ToArray();}
                before=ItemTradePlan.BagCounts(frame.Bags);Offer=[];batch=[];submitted=0;NextItem=null;ResetApproach();
                if((Sending||restrictedReceive)&&Remaining.Length==0)Move(ItemTradeStage.Complete,now,$"{(Sending?"Sent":"Received")} {Done:N0} items · {Trades} completed trades.");
                else{
                    requestAfter=now+GilTradeFrame.NextBatchDelay;
                    Move(ItemTradeStage.Between,now,$"{Done:N0} items transferred · preparing next trade…");
                }
            }else if(now-stageAt>TimeSpan.FromSeconds(12))return Halt("Stopped: item transfer was not confirmed. Check your bags.");
            return ItemTradeAction.None;
        }
        // The receiver has no outbound request. Remember its first visible
        // window too, even if the native trade arrays aren't readable yet.
        var opening=Stage==ItemTradeStage.Opening ||
            (DeliveryOwned && !Sending && Stage is (ItemTradeStage.Waiting or ItemTradeStage.Between));
        if(opening && f.TradeOpen)openingSeen=true;
        if(DeliveryOwned && opening && openingSeen && !f.TradeOpen)
            return Halt("Stopped: trade closed while opening.");
        var canApproach=DeliveryOwned && !f.TradeOpen && (Stage is ItemTradeStage.Waiting or ItemTradeStage.Between ||
            Stage==ItemTradeStage.Opening && !openingSeen && rangeRejected);
        if(!f.Ready||(!f.PartnerNearby&&!canApproach)||f.PartnerEntity!=Partner)return Halt("Stopped: character, area or selected player changed.");
        if(now-started>TimeSpan.FromMinutes(30)||now-stageAt>TimeSpan.FromSeconds(60))return Halt("Stopped: no progress or session expired.");
        if(f.OtherDialog)return Halt("Stopped: another dialog needs attention.");
        if(f.Wallet!=wallet||!DeltaMatches(frame.Bags,false))return Halt("Stopped: inventory or gil changed outside the confirmed trade.");
        if(f.TradeOpen&&(!f.TradeReady||f.SyncPending))return ItemTradeAction.None;
        if(f.TradeOpen&&(f.TradePartner!=Partner||f.LocalGil!=0||f.RemoteGil!=0))return Halt("Stopped: wrong partner or gil added to an items-only trade.");
        if(f.TradeOpen&&(f.LocalState is <1 or >6||f.RemoteState is <1 or >6))return Halt("Stopped: unknown trade state.");
        if(f.TradeOpen&&(Sending?frame.Remote:frame.Local).Length>0)return Halt("Stopped: items were added on the wrong side.");
        // An empty window can appear before both sides reach the editable
        // state required by the item menu. Wait on this same request with
        // the original deadline. Never retry or replay an item submission.
        if(DeliveryOwned && opening && f.TradeOpen && frame.Local.Length==0 && frame.Remote.Length==0){
            if(f.Confirmation || f.CompletionObserved || f.LocalState>3 || f.RemoteState>3)
                return Halt("Stopped: unexpected lock or confirmation before the first item.");
            if(f.LocalState<3 || f.RemoteState<3 || f.InventoryBusy){
                Status="Waiting for both players and inventory to be ready…";
                return ItemTradeAction.None;
            }
        }
        if(Stage==ItemTradeStage.Between){
            if(now<requestAfter){
                // Observe positions while the previous trade clears. No movement
                // or request can be dispatched until this interval ends.
                if(DeliveryOwned && Sending)CheckDeliveryRange(frame,now);
                return ItemTradeAction.None;
            }
            Move(ItemTradeStage.Waiting,now,"Ready for next trade.");
        }
        if(Stage==ItemTradeStage.Opening && !f.TradeOpen && rangeRejected && !openingSeen){
            // A pending or late-opening native trade always wins over a retry.
            if(RequestBusy(f) || now-stageAt<TimeSpan.FromSeconds(1))return ItemTradeAction.None;
            if(rangeRetries>=2)return Halt("Stopped: still too far away after two closer approaches.");
            rangeRetries++;
            rangeRejected=false;
            standing=null;
            Move(ItemTradeStage.Waiting,now,"Too far away · rechecking trade distance…");
        }
        if(Stage==ItemTradeStage.Waiting){
            if(Sending){
                if(f.TradeOpen)return Halt("Stopped: an unexpected trade opened.");
                if(DeliveryOwned){
                    var next=CheckDeliveryRange(frame,now);
                    if(next!=ItemTradeAction.Request)return next;
                }else if(RequestBusy(f))return ItemTradeAction.None;
                try{batch=ItemTradePlan.Next(Remaining,frame.Bags);}catch(Exception e){return Halt(e.Message);}
                Offer=ItemTradePlan.Amounts(batch);
                Move(ItemTradeStage.Opening,now,"Requesting item trade…");
                return ItemTradeAction.Request;
            }
            if(!f.TradeOpen)return ItemTradeAction.None;Move(ItemTradeStage.Filling,now,"Waiting for their item offer…");
        }
        if(Stage==ItemTradeStage.Opening){if(!f.TradeOpen)return ItemTradeAction.None;if(frame.Local.Length!=0||frame.Remote.Length!=0)return Halt("Stopped: new trade already contains items.");if(f.LocalState!=3)return ItemTradeAction.None;Move(ItemTradeStage.Filling,now,"Adding selected item quantities…");}
        if(!f.TradeOpen)return Halt("Stopped: trade was cancelled or closed.");
        if(Stage==ItemTradeStage.Filling){
            if(f.LocalState!=3)return Halt("Stopped: offer was accepted before item preparation finished.");
            if(Sending){
                var expected=ItemTradePlan.Amounts(batch.Take(submitted));
                if(!ItemTradePlan.Same(frame.Local,expected)){
                    if(submitted>0&&ItemTradePlan.Same(frame.Local,ItemTradePlan.Amounts(batch.Take(submitted-1)))&&now-offerAt<TimeSpan.FromSeconds(8))return ItemTradeAction.None;
                    return Halt("Stopped: offered items do not match the selected quantities.");
                }
                if(submitted<batch.Length){NextItem=batch[submitted++];offerAt=now;return ItemTradeAction.AddItem;}
                if(now-offerAt<TimeSpan.FromMilliseconds(800))return ItemTradeAction.None;
            }else{
                if(frame.Remote.Length==0)return ItemTradeAction.None;
                if(restrictedReceive){var wanted=ItemTradePlan.Counts(Remaining);if(ItemTradePlan.Counts(frame.Remote).Any(x=>x.Value>wanted.GetValueOrDefault(x.Key)))return Halt("Stopped: offered items exceed or differ from this delivery manifest.");}
                if(!frame.CanReceive)return Halt("Stopped: not enough room for these items.");
                if(!ItemTradePlan.Same(Offer,frame.Remote)){Offer=frame.Remote.ToArray();offerAt=now;}
                if(now-offerAt<TimeSpan.FromMilliseconds(800)||f.RemoteState<4)return ItemTradeAction.None;
            }
            Move(ItemTradeStage.Locking,now,"Waiting for both players to accept…");return ItemTradeAction.LockOffer;
        }
        if(!ItemTradePlan.Same(Sending?frame.Local:frame.Remote,Offer))return Halt("Stopped: accepted item offer changed.");
        if(Stage==ItemTradeStage.Locking){if(f.LocalState<4){if(now-stageAt>TimeSpan.FromSeconds(5))return Halt("Stopped: offer did not lock.");return ItemTradeAction.None;}Move(ItemTradeStage.Confirming,now,"Waiting for item trade confirmation…");}
        if(Stage==ItemTradeStage.Confirming){
            if(f.LocalState<4)return Halt("Stopped: offer unlocked.");
            if(f.RemoteState<4||!f.Confirmation)return ItemTradeAction.None;
            confirmed=true;Move(ItemTradeStage.Settling,now,"Confirming item transfer…");return ItemTradeAction.Confirm;
        }
        return ItemTradeAction.None;
    }
}

