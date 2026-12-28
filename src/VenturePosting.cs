using Dalamud.Game.ClientState.Conditions;
using FFXIVClientStructs.FFXIV.Client.Game.Control;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.UI;
using FFXIVClientStructs.FFXIV.Client.UI.Agent;
using FFXIVClientStructs.FFXIV.Component.GUI;

namespace EquinoxCompanion;

public sealed partial class Plugin
{
    private enum PostPhase { Price, Select, Stage, Move, ReopenBell, Market, Stock, Open, Compare, RetryCompare, Reference, Apply, Cancel, Receipt, Close }
    private enum ListingReceipt { Observe, Dismiss, Recall, Reopen, Verify }
    private sealed class VenturePosting(SellerPort port,VentureMarket.Check quote)
    {
        public readonly SellerPort Port=port;
        public readonly VentureMarket.Check Quote=quote;
        public readonly Queue<SupplyPiece> Queue=[];
        public readonly HashSet<ulong> Visited=[];
        public SellerRetainerRef Retainer=new(0,"");
        public MarketStock[] Stock=[];
        public MarketStock[]? Observed;
        public ListingReceipt Receipt;
        public VentureArmouryMove? Armoury;
        public string ReceiptDetail="";
        public readonly HashSet<(uint Id,int Bag,int Slot)> Attempted=[];
        public DateTimeOffset StableSince;
        public SupplyPiece? Piece;
        public (int Bag,int Slot)? Destination;
        public PostPhase Phase;
        public int Initial,Price;
        public uint Editor;
        public SellerComparison? Comparison;
        public VentureRewardPolicy.LookupFailure? Failure;
        public VentureRewardPolicy.ReferenceUse RequestedUse;
        public bool Retried;
        public DateTimeOffset Retry,Opened,Requested;
        public VentureMarket.BellPrice? DeliveryPrice;
        public Task<MarketResult>? Search;
        public CancellationTokenSource? Stop;
        public MarketResult? Reference;
        public string Source="";
        public void EndSearch()
        {
            Stop?.Cancel();Stop?.Dispose();Stop=null;
            if(Search?.IsFaulted==true)_=Search.Exception;
            Search=null;
        }
    }
    private async Task<MarketResult> ReadOtherReference(string dc,IReadOnlyDictionary<uint,string> worlds,SupplyPiece piece,CancellationToken token)
    {
        var results=await marketSearch.GearListings(dc,worlds,[piece.Id],piece.OtherHq,token).ConfigureAwait(false);
        return results.TryGetValue(piece.Id,out var result)?result:new MarketResult([],[dc],DateTimeOffset.UtcNow);
    }

    private bool VenturePostingActive=>ventureRun?.Posting!=null;
    private static bool CanUseWorldPrice(VRun run,SupplySettings cfg)=>
        cfg.Deliver && !run.Request.AtBell && !run.Request.Joint &&
        (run.Request.Action==SupplyAction.Cleanup ||
         run.Request.Action==SupplyAction.Normal && cfg.Enabled && cfg.ListRewards && run.CleanupDue);
    private readonly Dictionary<string,DateTimeOffset> ventureCleanupRetry=[];
    private string PostingBlock(SupplySettings cfg)
    {
        if(cfg.SaleLimit<=0)return "Set a positive marketable gear ceiling";
        if(!config.Seller.Enabled)return "Enable Market & Seller";
        if(!marketHooksEnabled || marketLoadFailed || marketLoad!=null || sellerResultHook?.IsEnabled!=true)
            return "Seller live comparison unavailable";
        if(Player.CurrentWorld.RowId!=Player.HomeWorld.RowId)return "Return to your home world";
        if(gearRouting || armoireRunning || sellerRun.Running)return "Finish the current gear or price run";
        return "";
    }

    // Only the currently logged-in character can wake Always ON for inventory
    // pressure. Unavailable prices or full retainers cannot cause a tight loop.
    private bool RewardCleanupDue(string cid,SupplySettings cfg,SupplyForecast forecast,DateTimeOffset now)
    {
        if(ventureCleanupRetry.GetValueOrDefault(cid)>now || VS.Loot.GetValueOrDefault(cid) is not {Count:>0} loot ||
            !loot.Any(x=>!x.Retired) || !VentureRewardPolicy.Due(cfg,forecast with{Tokens=VentureTokens()},VentureSpace()))return false;
        bool sell=cfg.ListRewards && PostingBlock(cfg)=="";
        var funds=SupplyFunds();
        bool deliver=cfg.Deliver && funds.Rank>=6 && funds.Max>0 && (funds.Max>funds.Balance ||
            VentureRewardPolicy.RoomBatch(cfg,VentureTokens(),funds.Balance,funds.Max,SupplyToday(cid),1)>0) &&
            supplyRetry.GetValueOrDefault(cid)<=now &&
            (VentureRewardPolicy.LowSpace(VentureSpace()) ||
             forecast.NeedsDeliveryForRestock(cfg,funds.Balance,SupplyToday(cid),VS.Recovering.Contains(cid)));
        bool storage=cfg.StoreRewards && cfg.KeepAppearances && config.EnableRetriever;
        return (sell||deliver||storage) && SupplyPreview(cid).Any(p=>p.Verified && (storage && p.StoreReward || deliver && p.Automatic ||
            VentureRewardPolicy.Candidate(p,cfg) && (sell && VentureRewardPolicy.CanCompare(p,cfg,ventureMarket,Player.HomeWorld.RowId,now)
                || ventureMarket.Due(Player.HomeWorld.RowId,p,now))));
    }

    private bool BeginVenturePosting(VRun run,DateTimeOffset now)
    {
        bool manual=run.Request.Action is SupplyAction.Post or SupplyAction.Cleanup;
        if(!manual && run.Request.Action!=SupplyAction.Normal)return false;
        var cid=run.Target.Id;
        var cfg=SupplyFor(cid);
        var selected=run.Request.PostOnly;
        bool other=run.OtherPost;
        if(manual && (run.Request.Action==SupplyAction.Post && selected==null && !other ||
            run.OtherPostStarted || run.CheckedForSale.Count!=0 || run.PostResult!=""))return false;
        if(other)
        {
            run.OtherPostStarted=true;
            if(!VentureRewardPolicy.OtherBatch(run.Request.Batch) || run.Request.OtherLimit!=cfg.SaleLimit ||
                run.Request.Watch || run.Request.Joint || run.Request.Origin!=cid)return false;
        }
        if(!manual && (!run.CleanupDue || !cfg.Enabled || !cfg.ListRewards || run.Request.Joint))return false;
        var pieces=SupplyPreview(cid).Where(p=>other?run.Request.Batch!.Any(p.SameOther):
            VentureRewardPolicy.Candidate(p,cfg,selected) &&
            (run.Request.Action!=SupplyAction.Cleanup || !p.Automatic && VentureRewardPolicy.InRun(p,run.Request.Batch)) &&
            !run.CheckedForSale.Contains(p.Receipt!)).OrderBy(p=>p.Bag>3).ThenBy(p=>p.Receipt?.At??0).ToArray();
        if(pieces.Length==0)
        {
            if(manual)run.PostResult="Gear changed or protected · kept";
            return false;
        }
        if(!other)
        {
            foreach(var p in pieces)run.CheckedForSale.Add(p.Receipt!);
            ventureCleanupRetry[cid]=now.AddMinutes(20);
        }
        string reason=VS.Review.Contains(cid)?VS.ReviewMessage(cid):PostingBlock(cfg);
        if(reason=="" && (VisibleFollowAddon("RetainerSell") || VisibleFollowAddon("RetainerSellList") ||
            VisibleFollowAddon("ItemSearchResult") || VisibleFollowAddon("ItemSearchHistory")))reason="Close the other market windows";
        if(reason!="")
        {
            run.PostResult=(other?"Kept selected gear · ":"Kept venture gear · ")+reason;
            VentureNote(run.Target.Name,run.PostResult);
            return false;
        }
        var home=Player.HomeWorld.RowId;
        // Manual gear goes straight to the live editor. This scope binds
        // the original slots only. It carries no delivery price receipts.
        var check=other?new VentureMarket.Check(run.Owner,home,pieces,now){Done=true}:
            run.CleanupQuote is {Done:true,Aborted:false} previous && pieces.All(p=>previous.Tracks(run.Owner,home,p))?
            previous:ventureMarket.Begin(run.Owner,home,pieces,now);
        if(check==null)return false;
        run.Posting=new(new SellerPort(this),check);
        foreach(var p in pieces)run.Posting.Queue.Enqueue(p);
        run.Go(VStage.Posting,now);
        run.PriceCheck=other?null:check;
        ventureStatus=run.Target.Name+" · Checking gear on the home market";
        return true;
    }

    private unsafe void ReleaseVenturePosting(VRun run)
    {
        if(run.Posting==null)return;
        CloseVentureArmoury(run.Posting.Armoury,run.Owner);
        run.Posting.EndSearch();
        if(run.PriceCheck!=null)ventureMarket.Cancel();
        if(SellerAddon("RetainerSell")!=null)manualSuspendUntilClose=true;
        sellerComparison.Clear();
        manualEditor=null;manualCompareAt=manualEditorAt=default;manualDecision=null;
        ReleaseMarketBuddyLock();
        run.Posting=null;run.PriceCheck=null;
        previewRefresh=0;
    }

    private unsafe SellerRetainerRef? FreeVentureSeller(VenturePosting visit)
    {
        var manager=RetainerManager.Instance();
        if(manager==null || !manager->IsReady)return null;
        for(uint i=0;i<Math.Min(10,(int)manager->GetRetainerCount());i++)
        {
            var r=manager->GetRetainerBySortedIndex(i);
            if(r==null || !r->Available || r->RetainerId==0 || (byte)r->Town==0 || r->MarketItemCount>=20 ||
                visit.Visited.Contains(r->RetainerId))continue;
            return new(r->RetainerId,r->NameString);
        }
        return null;
    }

    private static unsafe bool ReadyToList(ulong id)
    {
        var manager=RetainerManager.Instance();
        var active=manager==null?null:manager->GetActiveRetainer();
        return active!=null && active->RetainerId==id && active->Available && (byte)active->Town!=0 &&
            active->MarketItemCount<20 && SellerActive(id);
    }

    private static unsafe bool SameRewardEditor(VenturePosting visit,SupplyPiece piece,int? price)
    {
        var edit=(AddonRetainerSell*)SellerAddon("RetainerSell");
        if(edit==null || edit->Quantity==null || edit->Quantity->Value!=1 || edit->AskingPrice==null ||
            visit.Editor!=0 && ((AtkUnitBase*)edit)->Id!=visit.Editor ||
            price.HasValue && edit->AskingPrice->Value!=price.Value)return false;
        var native=SellerEditorItem(out var type,out var index);
        return native!=null && (int)type==piece.Bag && piece.Bag is >=0 and <=3 && index==piece.Slot &&
            native->ItemId==piece.Id && PlainPiece(native,piece.OtherHq);
    }

    private static unsafe bool VentureInventorySettled()
    {
        var manager=InventoryManager.Instance();
        if(manager==null)return false;
        foreach(var op in manager->PendingOperations)if(!op.IsEmpty)return false;
        return true;
    }

    // The review was persisted before submitting. Keep it until the player
    // verifies the item. A failed receipt does not own the rest of the queue.
    private bool TryLeaveUnconfirmedListing(VRun run,DateTimeOffset now)
    {
        if(!Player.IsLoaded || run.Posting is not { Piece: {} piece } visit ||
            !RetainerExitPolicy.CanLeaveListing(!run.Request.AtBell,visit.Phase==PostPhase.Receipt,
                VS.Review.Contains(run.Target.Id),run.Owner,Player.ContentId,
                CurrentSharedCharacter()?.Id==run.Target.Id,Client.TerritoryType==run.Territory,
                visit.Retainer.Id,CurrentRetainerIdentity(),AtSummoningBell))return false;
        run.ExitRetainer=visit.Retainer.Id;
        var note=$"Listing unconfirmed · {SearchItemName(piece.Id)} · {visit.Retainer.Name} · {visit.Receipt}"+
            (visit.ReceiptDetail==""?"":" · "+visit.ReceiptDetail)+
            " · supplies on hold for this character. Check the item and listings in Expert Delivery.";
        run.LastSkip=run.PostResult=note;
        run.Skipped++;
        run.Supplied=true;
        run.SupplyAfterPost=run.PendingDelivery=run.CleanupDue=false;
        VentureNote(run.Target.Name,note);
        PrintEquinox(run.Target.Name+" · "+note);
        ReleaseVentureWork(run);
        run.Go(VStage.Leave,now,60);
        ventureStatus="Leaving the bell · "+note;
        return true;
    }

    private unsafe void TickVenturePosting(VRun run,DateTimeOffset now)
    {
        var v=run.Posting!;
        var cid=run.Target.Id;
        var cfg=SupplyFor(cid);
        var home=Player.HomeWorld.RowId;
        bool manual=run.Request.Action is SupplyAction.Post or SupplyAction.Cleanup;
        bool other=run.OtherPost;
        bool Inspect(SupplyPiece actual,SupplyPiece original)
        {
            if(!other)return VentureRewardPolicy.CanInspect(actual,original,cfg,ventureMarket,v.Quote,run.Owner,home,now);
            if(!v.Quote.Tracks(run.Owner,home,original) || !run.Request.Batch!.Any(original.SameOther) ||
               cfg.SaleLimit!=run.Request.OtherLimit || cfg.SaleLimit<=0)return false;
            var relocated=v.Armoury is {} m && m.Source.SameOther(original)?m.Moved:null;
            return VentureRewardPolicy.OtherMatches(actual,original,relocated) &&
                (relocated==null || actual.SameOther(relocated));
        }
        void LogResult(string message)
        {
            run.PostResult=message;
            VentureNote(run.Target.Name,message);
        }
        void Step(PostPhase state)
        {
            v.Phase=state;
            run.Deadline=now.AddSeconds(25);
            run.Next=now.AddMilliseconds(350);
        }
        void Finish()
        {
            ReleaseVenturePosting(run);
            run.Go(VStage.List,now);
        }
        void Skip(string reason)
        {
            LogResult($"Kept {SearchItemName(v.Queue.Peek().Id)} · "+reason);
            v.Queue.Dequeue();
            v.Piece=null;
            Step(PostPhase.Stock);
        }
        string block=PostingBlock(cfg);
        if(block!="" || !SellerContext(run.Owner,v.Quote.World) || run.Owner!=v.Quote.Owner ||
            !manual && (!cfg.Enabled || !cfg.ListRewards || !run.CleanupDue) ||
            other && cfg.SaleLimit!=run.Request.OtherLimit && v.Phase!=PostPhase.Receipt ||
            VS.Review.Contains(cid) && v.Phase!=PostPhase.Receipt)
        {
            StopVentures("Listing paused · "+(block==""?"owner, world or permissions changed":block),true);
            return;
        }
        ventureStatus=$"{run.Target.Name} · {(other?"Selected gear":"Venture gear")} · {v.Phase} · {v.Retainer.Name}"+
            (v.Piece==null?"":" · "+SearchItemName(v.Piece.Id));
        if(v.Phase==PostPhase.Price)
        {
            if(!v.Quote.Done)return;
            run.PriceCheck=null;
            var fresh=SupplyPreview(cid);
            int count=v.Queue.Count;
            for(int i=0;i<count;i++)
            {
                var original=v.Queue.Dequeue();
                var p=fresh.FirstOrDefault(original.SameDrop);
                if(p!=null && Inspect(p,original))
                {
                    if(!other)run.SaleHolds.Add(p.Receipt!);
                    v.Queue.Enqueue(p);
                    if(!other && !ventureMarket.Above(home,p.Id,cfg.SaleLimit,now))
                        VentureNote(run.Target.Name,$"Checking {SearchItemName(p.Id)} at a retainer · home price incomplete");
                }
                else if(manual || !v.Quote.Received.Contains(original.Id))
                    LogResult($"Kept {SearchItemName(original.Id)} · "+(!other && !v.Quote.Received.Contains(original.Id)?
                        "home market check unavailable":p==null?"reward changed":p.Block==""?"now within delivery ceiling":p.Block));
            }
            if(v.Queue.Count==0){Finish();return;}
            manualSuspendUntilClose=false;
            manualEditor=null;sellerComparison.Clear();
            Step(PostPhase.Select);return;
        }
        if(v.Phase==PostPhase.ReopenBell)
        {
            if(!Conditions[ConditionFlag.OccupiedSummoningBell] || SellerAddon("RetainerList")==null)return;
            Step(PostPhase.Select);return;
        }
        // Process ordinary bags first, then stage ONLY the head of the queue.
        // The next Armoury reward stays put until this item leaves the editor.
        if(v.Phase is PostPhase.Stage or PostPhase.Move)
        {
            if(Conditions[ConditionFlag.OccupiedSummoningBell] || SellerAddon("RetainerList")!=null ||
               SellerAddon("RetainerSellList")!=null || SellerAddon("RetainerSell")!=null ||
               (v.Phase==PostPhase.Stage && WorkflowWait(now)!=null) || WorkflowTravelActive() ||
               !RewardInventoryReady(now) || !VentureInventorySettled())
            {v.StableSince=default;return;}
            if(run.Bell==0 || Objects.LocalPlayer is not {} self || VentureBell(self.Position,run.Bell) is not {} bell ||
               !TargetWithinInteractionRange(bell) || !bell.IsTargetable || run.Port==null || !run.Port.Prepare())return;
            if(SupplySlots() is not {} slots)return;
            var candidate=v.Queue.Peek();
            if(v.Phase==PostPhase.Stage)
            {
                if(SellerAddon("ContextMenu")!=null)return;
                if(candidate.Bag>3 && v.Attempted.Add((candidate.Id,candidate.Bag,candidate.Slot)) &&
                    slots.Any(x=>x.Key.Bag is >=0 and <=3 && x.Value==0) &&
                    SupplyPreview(cid).FirstOrDefault(candidate.SameDrop) is {} held &&
                    Inspect(held,candidate))
                {
                    var label=DataManager.GetExcelSheet<Lumina.Excel.Sheets.Addon>().GetRow(1388).Text.ExtractText();
                    if(string.IsNullOrWhiteSpace(label))throw new InvalidOperationException("Return to Inventory unavailable.");
                    v.Armoury=new(held,label,now);
                    v.Piece=held;v.Destination=null;v.StableSince=default;
                    Step(PostPhase.Move);return;
                }
                Step(PostPhase.ReopenBell);
                TargetSystem.Instance()->InteractWithObject((FFXIVClientStructs.FFXIV.Client.Game.Object.GameObject*)bell.Address,false);
                return;
            }
            var move=v.Armoury!;
            var originalPiece=move.Source;
            if(!move.Sent)
            {
                if(!slots.Any(x=>x.Key.Bag is >=0 and <=3 && x.Value==0) ||
                   SupplyPreview(cid).FirstOrDefault(x=>VentureRewardPolicy.SameCopies(originalPiece,x)) is not {} eligible ||
                   !Inspect(eligible,candidate))
                {StopVentures("Armoury reward, free space or protections changed. No move sent.",true);return;}
                RequestVentureArmouryMove(run,move,slots,now);
                return;
            }
            if(SellerAddon("ContextMenu")!=null ||
               VentureRewardPolicy.ReturnedToInventory(originalPiece,move.Before!,slots,other) is not {} to)
            {
                v.StableSince=default;
                if(now-move.Since>TimeSpan.FromSeconds(8))
                    StopVentures($"Return to Inventory unconfirmed · {SearchItemName(originalPiece.Id)} · check bags and Armoury Chest. No listing submitted.",true);
                return;
            }
            if(v.StableSince==default || v.Destination!=to){v.StableSince=now;v.Destination=to;return;}
            if(now-v.StableSince<TimeSpan.FromSeconds(1.5))return;
            if(other)move.Moved=originalPiece with{Bag=to.Bag,Slot=to.Slot};
            else
            {
                var loot=VS.Loot.GetValueOrDefault(cid);
                int index=loot?.IndexOf(originalPiece.Receipt!)??-1;
                if(index<0){StopVentures("Armoury receipt changed. Check bags before retrying.",true);return;}
                var relocated=originalPiece.Receipt! with{Bag=to.Bag,Slot=to.Slot};
                loot![index]=relocated;
                move.Moved=VentureRewardPolicy.StagedPiece(originalPiece,to,relocated);
                VentureRewardPolicy.MoveSelection(run.Request.Batch,originalPiece,move.Moved);
                run.CheckedForSale.Add(relocated);run.SaleHolds.Add(relocated);
                ventureDirty=true;
                SaveConfiguration();
            }
            previewRefresh=0;
            VentureNote(run.Target.Name,$"Moved {SearchItemName(originalPiece.Id)} · Armoury → bag {to.Bag+1}, slot {to.Slot+1}");
            CloseVentureArmoury(move,run.Owner);
            v.Piece=null;
            Step(PostPhase.Stage);return;
        }
        run.Port??=new(this){Character=run.Owner,World=home};
        if(!run.Port.Prepare())return;
        if(!AcquireMarketBuddyLock()){StopVentures("Seller lock unavailable · "+sellerNotice,true);return;}
        if(v.Phase==PostPhase.Select)
        {
            if(v.Retainer.Id==0)
            {
                if(SellerAddon("RetainerList")==null)return;
                if(v.Queue.Count==0){Finish();return;}
                if(FreeVentureSeller(v) is not {} seller)
                {
                    LogResult($"Kept {v.Queue.Count} reward(s) · no available retainer sale slots");
                    Finish();return;
                }
                if(VentureSpace()>0 && v.Queue.Peek() is {Bag:>3} head && !v.Attempted.Contains((head.Id,head.Bag,head.Slot)))
                {
                    if(Objects.LocalPlayer is not {} player || VentureBell(player.Position,run.Bell) is not {} nearby ||
                       !TargetWithinInteractionRange(nearby))
                    {LogResult("Cannot verify the nearby bell · remaining gear kept");Finish();return;}
                    run.Bell=nearby.GameObjectId;
                    CloseSellerAddon("RetainerList");
                    Step(PostPhase.Stage);return;
                }
                v.Visited.Add(seller.Id);
                v.Retainer=seller;
            }
            if(!v.Port.SelectRetainer(v.Retainer))return;
            Step(PostPhase.Market);return;
        }
        var id=v.Retainer.Id;
        if(v.Phase==PostPhase.Close)
        {
            if(SellerAddon("RetainerSell")!=null || !v.Port.CloseRetainer(id))return;
            v.Retainer=new(0,"");
            Step(PostPhase.Select);return;
        }
        if(v.Phase==PostPhase.Market)
        {
            if(!v.Port.OpenMarket(id))return;
            Step(PostPhase.Stock);return;
        }
        // An optimistic sale-list update is not a receipt. Dismiss and recall
        // the same retainer, keeping the review lock until the second read.
        if(v.Phase==PostPhase.Receipt)
        {
            ventureStatus=$"Verifying listing · {v.Retainer.Name} · {SearchItemName(v.Piece!.Id)} · {v.Receipt}";
            switch(v.Receipt)
            {
                case ListingReceipt.Dismiss:
                    if(SellerAddon("RetainerSell")!=null || !v.Port.CloseRetainer(id))return;
                    sellerInventoryRetainer=0;
                    v.Receipt=ListingReceipt.Recall;return;
                case ListingReceipt.Recall:
                    if(!v.Port.SelectRetainer(v.Retainer))return;
                    v.Receipt=ListingReceipt.Reopen;return;
                case ListingReceipt.Reopen:
                    if(!v.Port.OpenMarket(id))return;
                    sellerInventoryRetainer=0;
                    v.Receipt=ListingReceipt.Verify;return;
            }
        }
        if(!SellerActive(id) || SellerAddon("RetainerSellList")==null)
        {
            StopVentures("Retainer or selling list changed · check the last item.",true);return;
        }
        if(v.Phase==PostPhase.Receipt)
        {
            if(SellerAddon("RetainerSell")!=null || !VentureInventorySettled() ||
                ReadSellerStock(id) is not {} after || SupplySlots() is not {} live)return;
            var sent=v.Piece!;
            bool gone=VentureRewardPolicy.SelectedGone(sent,live);
            if(v.Receipt==ListingReceipt.Observe)
            {
                if(!VentureRewardPolicy.Posted(v.Stock,after,sent.Id,v.Price,gone,sent.OtherHq))return;
                v.Observed=after;v.Receipt=ListingReceipt.Dismiss;
                run.Deadline=now.AddSeconds(50);
                return;
            }
            if(v.Receipt!=ListingReceipt.Verify)return;
            if(!VentureRewardPolicy.ListingConfirmed(v.Stock,v.Observed,after,sent,v.Price,live,other))
            {
                if(!other)CheckVentureArmouryReturn(run,v,sent,live,after,now);
                return;
            }
            if(!other && (VS.Loot.GetValueOrDefault(cid) is not {} receipts || !VentureReceiptPolicy.Retire(receipts,sent)))
            {StopVentures("Listing receipt changed · verify the selling list before retrying",true);return;}
            ventureDirty=true;previewRefresh=0;
            SupplyVerified(cid);
            SaveConfiguration();
            RememberMarketStock(id,after,now);
            var name=SearchItemName(sent.Id);
            var log=new MarketPriceLog(now,id,v.Retainer.Name,sent.Id,name,sent.OtherHq,0,v.Price,"Listed",(other?"Selected gear · ":"Verified venture reward · ")+v.Source);
            marketLedger=marketLedger with{Prices=[..marketLedger.Prices.TakeLast(1999),log]};DirtyMarket();
            LogResult($"Listed {name} · {v.Price:N0} gil · {v.Retainer.Name} · {v.Source}");
            run.Posted++;
            v.Queue.Dequeue();
            v.Piece=null;
            v.Retry=now.AddSeconds(1);
            Step(PostPhase.Stock);return;
        }
        if(v.Phase==PostPhase.Cancel)
        {
            if(SellerAddon("RetainerSell")!=null || SellerAddon("ItemSearchHistory")!=null ||
                SellerAddon("ItemSearchResult")!=null || !VentureInventorySettled())return;
            // Do not release a sale hold until the editor has closed, stock is
            // unchanged and the same reward is still present and eligible.
            if(!other && v.DeliveryPrice is {} proof && v.Piece is {} kept &&
               ReadSellerStock(id) is {} stock && VentureRewardPolicy.SameStock(v.Stock,stock) &&
               SupplyPreview(cid).FirstOrDefault(x=>VentureRewardPolicy.SameCopies(kept,x)) is {} actual &&
               VentureRewardPolicy.CanInspect(actual,v.Queue.Peek(),cfg,ventureMarket,v.Quote,run.Owner,home,now) &&
               ventureMarket.Record(proof,run.Owner,home,actual,cfg.SaleLimit,now) &&
               cfg.Deliver && run.Request.Action!=SupplyAction.Post)
            {
                previewRefresh=0;
                run.BellPrices[kept.Receipt!]=proof;
                if(SupplyPreview(cid,delivery:run).FirstOrDefault(kept.SameDrop)?.Automatic==true)
                {
                    run.SaleHolds.Remove(kept.Receipt!);
                    run.PendingDelivery=true;
                    var source=proof.Reference is {} otherPrice
                        ?$"Where Is Cheap · {otherPrice.Listing.World} · {otherPrice.Listing.Price:N0} gil"
                        :$"live median {proof.Quote!.Median:N0}, lowest {proof.Quote.Asking:N0} gil";
                    LogResult($"Check at GC · {SearchItemName(kept.Id)} · {source}");
                }
                else run.BellPrices.Remove(kept.Receipt!);
            }
            if(v.DeliveryPrice?.Reference!=null && v.Piece is {} held && !run.BellPrices.ContainsKey(held.Receipt!))
                LogResult($"Kept {SearchItemName(held.Id)} · reward, price or delivery permission changed");
            v.Queue.Dequeue();
            v.Piece=null;
            Step(PostPhase.Stock);return;
        }
        if(v.Phase==PostPhase.Stock)
        {
            if(v.Queue.Count==0 || !manual && FleetPriorityState(now,false)==true)
            {
                if(v.Queue.Count>0){LogResult("Submarines first · remaining rewards kept");v.Queue.Clear();}
                Step(PostPhase.Close);return;
            }
            if(now<v.Retry || !VentureInventorySettled() || ReadSellerStock(id) is not {} current)return;
            if(current.Length>=20 || !ReadyToList(id)){Step(PostPhase.Close);return;}
            if(SellerAddon("RetainerSell")!=null || SellerAddon("ItemSearchResult")!=null || SellerAddon("ItemSearchHistory")!=null)
            {StopVentures("Another sale editor opened. Check the current item.",true);return;}
            var expected=v.Queue.Peek();
            var location=v.Armoury is {Moved:{} moved} staged && staged.Source.SameDrop(expected)?moved:expected;
            var next=SupplyPreview(cid).FirstOrDefault(location.SameDrop);
            if(next==null || !Inspect(next,expected))
            {Skip("reward, protection or price changed");return;}
            v.Stock=current;v.Piece=next;v.Editor=0;v.Comparison=null;
            v.Failure=null;v.Retried=false;v.RequestedUse=VentureRewardPolicy.ReferenceUse.None;
            v.DeliveryPrice=null;v.Reference=null;v.Source="";
            if(next.Bag>3)
            {
                // A bag slot might have opened after a successful listing.
                if(!v.Attempted.Contains((expected.Id,expected.Bag,expected.Slot)) && VentureSpace()>0)
                {
                    v.Piece=null;
                    v.Visited.Remove(id);
                    Step(PostPhase.Close);return;
                }
                Skip("no confirmed move into an ordinary bag");return;
            }
        }
        var piece=v.Piece!;
        bool StillEligible()=>ReadyToList(id) && SupplyPreview(cid).Any(x=>VentureRewardPolicy.SameCopies(piece,x) &&
            Inspect(x,v.Queue.Peek()));
        if(v.Phase==PostPhase.Stock)
        {
            if(!VentureInventorySettled() || ReadSellerStock(id) is not {} rows)return;
            if(!StillEligible() || !VentureRewardPolicy.SameStock(v.Stock,rows))
            {Skip("item, permissions or selling list changed");return;}
            if(SellerAddon("RetainerSell")!=null || SellerAddon("ItemSearchResult")!=null ||
                SellerAddon("ItemSearchHistory")!=null || AgentRetainer.Instance()==null)
            {StopVentures("Unexpected market window · check your reward.",true);return;}
            sellerComparison.Clear();
            v.Opened=now;
            Step(PostPhase.Open);
            AgentRetainer.Instance()->OpenRetainerSell((InventoryType)piece.Bag,(ushort)piece.Slot);
            return;
        }
        var edit=(AddonRetainerSell*)SellerAddon("RetainerSell");
        if(v.Phase==PostPhase.Open)
        {
            if(edit==null || edit->Quantity==null || edit->AskingPrice==null)return;
            if(!SameRewardEditor(v,piece,null)){StopVentures("Seller opened another item. Check the editor.",true);return;}
            v.Editor=((AtkUnitBase*)edit)->Id;
            v.Initial=edit->AskingPrice->Value;
            if(!BeginSellerComparison(piece.Id))return;
            v.Retry=now.AddSeconds(3);
            Step(PostPhase.Compare);return;
        }
        if(edit==null || !SameRewardEditor(v,piece,v.Initial))
        {StopVentures("Venture sale editor changed · check the last item.",true);return;}

        void Keep(string reason)
        {
            v.EndSearch();
            if(v.DeliveryPrice?.Reference==null)LogResult($"Kept {SearchItemName(piece.Id)} · "+reason);
            CloseSellerAddon("ItemSearchHistory");CloseSellerAddon("ItemSearchResult");
            sellerComparison.Clear();
            var owned=(AddonRetainerSell*)SellerAddon("RetainerSell");
            if(owned==null || !SameRewardEditor(v,piece,v.Initial) ||
                !SellerButton((AtkUnitBase*)owned,owned->Cancel,22))
            {StopVentures("Review the open sale editor. No listing submitted.",true);return;}
            Step(PostPhase.Cancel);
        }
        if(v.Phase==PostPhase.RetryCompare)
        {
            if(SellerAddon("ItemSearchHistory")!=null || SellerAddon("ItemSearchResult")!=null)
            {
                if(run.Deadline-now<TimeSpan.FromSeconds(20))Keep("comparison window did not close");
                return;
            }
            if(!StillEligible() || sellerComparison.Item!=0){Keep("item or comparison changed before retry");return;}
            // Retry the price request once. The sale itself is never retried.
            if(BeginSellerComparison(piece.Id))
            {
                v.Opened=now;v.Retry=now.AddSeconds(3);
                v.Failure=null;
                Step(PostPhase.Compare);return;
            }
            // The editor is still verified, but the compare button is unavailable.
            // Keep the first failed request as the reason for the external lookup.
            v.Phase=PostPhase.Compare;
        }
        if(v.Phase==PostPhase.Compare && v.Failure==null)
        {
            var result=ReadSellerComparison(cfg.SaleLimit);
            if(VentureRewardPolicy.Unavailable(sellerComparison,piece.Id,home,v.Opened,now,piece.OtherHq) is {} failure)
            {
                v.Failure=failure;
                if(!v.Retried)
                {
                    v.Retried=true;
                    CloseSellerAddon("ItemSearchHistory");CloseSellerAddon("ItemSearchResult");
                    sellerComparison.Clear();
                    VentureNote(run.Target.Name,$"{SearchItemName(piece.Id)} · {failure.Reason} · retrying once");
                    Step(PostPhase.RetryCompare);run.Next=now.AddSeconds(3);return;
                }
            }
            else if(result==null)
            {
                if(run.Deadline-now<TimeSpan.FromSeconds(4))Keep("live comparison unavailable");
                return;
            }
            else if(result.At<v.Opened || result.At>now || result.ItemId!=piece.Id || result.WorldId!=home)
            {Keep("live comparison changed");return;}
            else v.Comparison=result;
        }
        if(v.Phase==PostPhase.Reference)
        {
            ventureStatus=$"{run.Target.Name} · Where Is Cheap · {SearchItemName(piece.Id)}";
            if(v.Search is not {IsCompleted:true} query)
            {
                if(now-v.Requested>TimeSpan.FromSeconds(11))Keep("Where Is Cheap timed out");
                return;
            }
            if(!query.IsCompletedSuccessfully){Keep("Where Is Cheap unavailable");return;}
            v.Reference=query.GetAwaiter().GetResult();
            v.EndSearch();
        }
        bool outfit=!other && IsSellerLevelOneOutfit(piece.Id);
        int? calculated=null;
        var decision=v.Comparison is {} comparison
            ?VentureRewardPolicy.Price(piece.Id,home,cfg.SaleLimit,comparison,KnownSellerRetainers(),
                config.Seller,now,outfit,out calculated,piece.OtherHq,other)
            :new SellerDecision(SellerStatus.Skipped,null,v.Failure?.Reason??"retainer price unavailable","Retainer");
        if(!StillEligible()){Keep("reward, protection or price changed");return;}
        bool checkForDelivery=CanUseWorldPrice(run,cfg) && piece.Rarity is 2 or 3 &&
            !config.Seller.MinimumPrices.ContainsKey(piece.Id) && !ventureMarket.Above(home,piece.Id,cfg.SaleLimit,now) &&
            (v.Comparison==null || VentureMarket.RecentSales(v.Comparison,now).Median<=cfg.SaleLimit);
        var use=VentureRewardPolicy.ReferencePlan(piece.Id,home,cfg.SaleLimit,v.Comparison,v.Failure,v.Opened,
            config.Seller,now,outfit,calculated,other?null:ventureMarket.Get(home,piece.Id),checkForDelivery,piece.OtherHq);
        if(other && use==VentureRewardPolicy.ReferenceUse.Information)use=VentureRewardPolicy.ReferenceUse.None;
        bool fallback=use!=VentureRewardPolicy.ReferenceUse.None;
        if(fallback && v.Phase==PostPhase.Compare)
        {
            CloseSellerAddon("ItemSearchHistory");CloseSellerAddon("ItemSearchResult");
            sellerComparison.Clear();
            v.Requested=now;
            v.RequestedUse=use;
            v.Stop=new CancellationTokenSource(TimeSpan.FromSeconds(10));
            if(other)
            {
                if(OtherGearScope(home) is not {} scope){Keep("Home data center unavailable");return;}
                v.Search=ReadOtherReference(scope.Dc,scope.Worlds,piece,v.Stop.Token);
            }
            else v.Search=marketSearch.VentureListings(piece.Id,v.Stop.Token);
            string why=v.Failure?.Reason??"insufficient home price data";
            VentureNote(run.Target.Name,$"{SearchItemName(piece.Id)} · {why} · checking {(other?OtherDcName:"Where Is Cheap")}");
            Step(PostPhase.Reference);return;
        }
        if(fallback!=(v.Reference!=null) || use!=v.RequestedUse){Keep("price source or rules changed");return;}
        if(v.Reference!=null)
        {
            VentureMarket.WorldPrice? reference=null;
            if(other)
            {
                if(OtherGearScope(home) is not {} scope){Keep("Home data center unavailable");return;}
                decision=VentureRewardPolicy.OtherReference(piece,home,cfg.SaleLimit,v.Reference,scope.Worlds,v.Requested,config.Seller,now);
            }
            else decision=VentureRewardPolicy.ReferencePrice(piece.Id,home,cfg.SaleLimit,v.Reference,v.Requested,config.Seller,now,out reference);
            if(checkForDelivery && reference!=null && v.Phase==PostPhase.Reference)
            {
                v.DeliveryPrice=new(run.Owner,home,piece.Receipt!,null,reference);
                Keep(decision.Reason);return;
            }
            if(use==VentureRewardPolicy.ReferenceUse.Information)
            {
                Keep($"Low home price · {decision.Reason} · no confirmed turn-in");
                return;
            }
        }
        if(!decision.CanApply || decision.Price is not int price)
        {
            if(!other && calculated is >0 && calculated<=cfg.SaleLimit && v.Phase==PostPhase.Compare && v.Comparison is {} verified)
                v.DeliveryPrice=VentureMarket.FromBell(run.Owner,home,piece,cfg.SaleLimit,verified,v.Opened,now);
            Keep(decision.Reason);return;
        }
        if(v.Phase is PostPhase.Compare or PostPhase.Reference)
        {
            v.Source=v.Reference==null?decision.Source:decision.Reason;
            v.Price=price;
            CloseSellerAddon("ItemSearchHistory");CloseSellerAddon("ItemSearchResult");
            sellerComparison.Clear();
            Step(PostPhase.Apply);return;
        }
        if(v.Phase!=PostPhase.Apply || SellerAddon("ItemSearchHistory")!=null || SellerAddon("ItemSearchResult")!=null)return;
        if(price!=v.Price || ReadSellerStock(id) is not {} final || !VentureRewardPolicy.SameStock(v.Stock,final))
        {Keep("Seller rules or selling slots changed");return;}
        if(!VentureInventorySettled() || edit->Confirm==null || !edit->Confirm->IsEnabled)return;
        edit->AskingPrice->SetValue(price);
        if(!SameRewardEditor(v,piece,price) || !StillEligible())
        {StopVentures("Price or item could not be verified. Nothing submitted.",true);return;}
        SupplyPending(cid,$"{(other?"Selected gear":"Venture")} listing · {SearchItemName(piece.Id)}{(piece.OtherHq?" HQ":"")} · {price:N0} gil · {v.Retainer.Name}");
        v.ReceiptDetail="";v.StableSince=default;
        v.Receipt=ListingReceipt.Observe;
        v.Observed=null;
        Step(PostPhase.Receipt);
        if(!SellerButton((AtkUnitBase*)edit,edit->Confirm,21))
        {
            SupplyVerified(cid);
            StopVentures("Listing button unavailable. No confirmation sent.",true);
        }
    }
}
