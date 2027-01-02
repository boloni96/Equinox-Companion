namespace EquinoxCompanion;

public sealed partial class Plugin
{
    private bool CollectingDelivery=>deliveryRun.Length!=0 &&
        deliverySessions.Any(s=>s.Id==deliveryRun && s.Plan.Collection!=null && !s.Stopped && s.Status!="complete");

    // A donor can be interrupted by an Alt unload. Keep their outstanding
    // manifest in Journal, and retain scan progress on this client.
    private sealed class CollectionWork(string session,CollectionPlan plan)
    {
        internal readonly string Session=session;
        internal readonly CollectionPolicy Policy=new(plan);
        internal readonly HashSet<string> RetainersDone=[],StorageDone=[];
        internal readonly HashSet<TradeItemKey> RejectedMerges=[];
        internal (string From,string To) Pair;
        internal readonly Dictionary<TradeItemKey,int> Withdrawn=[],Stored=[];
        internal readonly Dictionary<uint,int> Garden=[];
        internal Dictionary<TradeItemKey,int>? Untouched;
        internal string Leg="";
        internal int StoreSerial;
        internal bool Preparing,Blocked,Depositing,HasOffer,HomeDeferred;
        internal NativeWorldTrip? HomeVisit;
    }
    private CollectionWork? collectionWork;
    private CollectionSpaceFailure? collectionSpaceFailure;

    // A game capacity rejection grants no credit. After the trade window closes
    // both clients independently report their live totals to the existing
    // reconciliation endpoint. Only Journal can release the remaining offer.
    private void CheckCollectionSpace(DeliverySession s,DateTimeOffset now)
    {
        if(!s.Paused || s.Plan.Collection==null || s.Reason!=CollectionPolicy.SpacePause ||
           s.Plan.Legs.ElementAtOrDefault(s.Index) is not {Started:true,Attempt:0} leg ||
           collectionSpaceFailure is not {} failure || failure.Checks>=3 ||
           !failure.Matches(s.Id,s.Index,leg.Attempt,itemTrade.Owner,itemTrade.Trades,now) ||
           leg.Reconciliation?.ContainsKey(deliveryClientId)==true ||
           deliveryReconcile!=null || DeliveryWriting || deliveryMustReconcile || now<deliveryTick ||
           now-failure.Observed<TimeSpan.FromSeconds(3) || TraderRunning || StorageOperationsPending())return;
        // Read the receiver first so the two submissions don't race on one revision.
        var partner=s.Members.FirstOrDefault(p=>p.Value.AccountKey==leg.ToAccount);
        if(partner.Value==null || deliveryAccount==leg.FromAccount &&
            leg.Reconciliation?.ContainsKey(partner.Key)!=true)return;
        var frame=ReadGilTradeFrame();
        if(!frame.Ready || frame.TradeOpen || frame.Confirmation || frame.OtherDialog || frame.SyncPending ||
           frame.Character!=itemTrade.Character)return;
        if(deliveryAccount==leg.ToAccount){
            var work=CollectionState(s,leg);
            foreach(var row in itemTrade.Offer)work.RejectedMerges.Add(row.Key);
        }
        deliveryTick=now.AddSeconds(1);
        if(ReconcileRound(s,false))failure.Checks++;
    }

    private void StopCollectionWork()
    {
        StopCollectionExit();
        StopCollectionRetainers();
        StopCollectionStorage();
        if(collectionWork is {} work){
            work.Preparing=work.Depositing=false;
            work.Blocked=false;
            work.HomeVisit=null;work.HomeDeferred=false;
        }
    }

    private CollectionWork CollectionState(DeliverySession s,DeliveryLeg leg)
    {
        if(collectionWork==null || collectionWork.Session!=s.Id)
            collectionWork=new(s.Id,s.Plan.Collection!);
        var work=collectionWork;
        if(work.Pair!=(leg.From,leg.To)){
            work.RejectedMerges.Clear();
            work.Pair=(leg.From,leg.To);
        }
        if(work.Leg!=leg.Id){
            work.Leg=leg.Id;
            work.HomeVisit=null;work.HomeDeferred=false;
            work.Preparing=work.Depositing=work.Blocked=work.HasOffer=false;
            work.Withdrawn.Clear();work.Stored.Clear();work.Garden.Clear();work.Untouched=null;
            work.StoreSerial=s.StoredSerial;
        }
        return work;
    }

    private int CollectionKeep(CollectionWork work,TradeItemKey key)
    {
        int keep=work.Policy.Keep(key,OrganizeCategory);
        if(keep<0 || OrganizerGearProtected(key.Item))return -1;
        if(!work.Garden.TryGetValue(key.Item,out var garden))
            work.Garden[key.Item]=garden=GardenDeliveryReserve(key.Item);
        return Math.Max(keep,garden);
    }

    private void CheckCollectionOffer(DeliverySession s,DeliveryLeg leg,TradeBagSlot[] bags)
    {
        var work=CollectionState(s,leg);
        RefreshGearSetProtection();
        var counts=ItemTradePlan.BagCounts(bags.Where(b=>b.Tradable));
        var reserve=CollectionPolicy.Counts(leg.Keep??[]);
        var cargo=CollectionPolicy.Counts(leg.From==s.Plan.Collection!.Alt?s.AltCargo??[]:[]);
        foreach(var i in leg.Items){
            var key=new TradeItemKey(i.ItemId,i.Hq);
            int keep=CollectionPolicy.Reserve(CollectionKeep(work,key),counts.GetValueOrDefault(key),
                cargo.GetValueOrDefault(key),reserve.GetValueOrDefault(key));
            if(keep<0 || counts.GetValueOrDefault(key)-i.Quantity<keep)
                throw new InvalidOperationException("The selected item or its protected reserve changed. Review "+SearchItemName(i.ItemId)+".");
        }
    }

    // A hint is only a travel destination for this stop. The actual manifest
    // still goes through collectOffer / collectTake once storage is closed.
    private CollectionPreparing? PreparingCollection(DeliverySession s,CollectionLocation? location)
    {
        if(s.Plan.Collection==null || s.Id!=deliveryRun || !Player.IsLoaded || s.Paused || s.Stopped ||
           s.Status!="ready" || deliveryMustReconcile || deliveryReconcile!=null ||
           collectionWork is not {Preparing:true,HasOffer:true} work || work.Session!=s.Id ||
           s.Plan.Legs.ElementAtOrDefault(s.Index) is not {Offered:null,Checked:false,Started:false} leg ||
           work.Leg!=leg.Id || leg.FromAccount!=deliveryAccount || leg.FromContentId!=Player.ContentId.ToString() ||
           leg.Armed.Count!=0 || leg.Baseline.Count!=0 || leg.Receipts.Count!=0 || WorkflowTravelActive() ||
           (collectionScan==null && collectionBell==null))return null;
        var home=Player.CurrentWorld.RowId==Player.HomeWorld.RowId && Player.HomeWorld.RowId!=0;
        if(home && RecipientFcAddress() is {} estate && estate.WorldId==Player.HomeWorld.RowId &&
           CollectionInterior(estate) is CollectionExitArea.Workshop or CollectionExitArea.Hall)
            return new(leg.Id,leg.Attempt,"estate");
        // An outdoor stop can change while the donor still has to visit
        // the workshop. Travel only to the World until the destination is known.
        var places=s.Plan.Collection.Storage & (CollectionStorageSource.FcChest|CollectionStorageSource.Indoor|CollectionStorageSource.Outdoor);
        if(location!=null && (places==0 || collectionScan?.Open?.Source==CollectionStorageSource.FcChest))
            return new(leg.Id,leg.Attempt,"current");
        return home ? new(leg.Id,leg.Attempt,"world") : null;
    }

    private void TickCollection(DeliverySession s,DeliveryLeg leg,bool sending,DateTimeOffset now)
    {
        if(TraderRunning)throw new InvalidOperationException("Finish trading before collection.");
        var work=CollectionState(s,leg);
        deliveryActionDeadline=now.AddMinutes(15);
        if(sending==(leg.Offered!=null)){
            deliveryNotice=sending?"Waiting for carrier capacity.":"Waiting for the donor to check bags and storage.";
            if(!sending)TravelWhilePreparing(s,leg,now);
            else deliveryPoll=deliveryCapacityPoll.WhileWaiting(new(s.Id,leg.Id+":"+leg.Attempt),now,deliveryPoll);
            return;
        }
        // No stock means no trade, no trip and no need to make carrier space.
        // An empty take closes just this donor. Journal keeps any earlier cargo.
        if(!sending && leg.Offered is {Length:0} && !work.Depositing && work.Stored.Count==0){
            DeliveryPost(new{type="collectTake",id=s.Id,revision=s.Revision,clientId=deliveryClientId,
                legId=leg.Id,items=Array.Empty<DeliveryItem>(),venue=""});
            return;
        }
        if(collectionBell==null && collectionScan==null &&
           (WorkflowTravelActive() || WorkflowTransitionBusy(now))){
            deliveryNotice="Waiting for travel or inventory updates.";return;
        }
        if(collectionBell is {} visit && now<visit.Next){deliveryNotice=visit.Status;return;}
        RefreshGearSetProtection();
        if(!protectedGearSetsReady)throw new InvalidOperationException("Cannot verify saved gear sets. Collection paused.");
        var bags=ReadItemTradeBags();
        if(sending)CollectFromDonor(s,leg,work,bags,now);
        else CollectToCarrier(s,leg,work,bags,now);
    }

    private void CollectFromDonor(DeliverySession s,DeliveryLeg leg,CollectionWork work,TradeBagSlot[] bags,DateTimeOffset now)
    {
        var plan=s.Plan.Collection!;
        var alt=leg.From==plan.Alt;
        var cargo=CollectionPolicy.Counts(alt?s.AltCargo??[]:[]);
        var stock=ItemTradePlan.BagCounts(bags.Where(b=>b.Tradable && b.Quantity>0));
        if(!plan.IncludesBags)
            work.Untouched??=stock.ToDictionary(p=>p.Key,p=>Math.Max(0,p.Value-cargo.GetValueOrDefault(p.Key)));
        int Keep(TradeItemKey k)=>CollectionPolicy.Reserve(CollectionKeep(work,k),stock.GetValueOrDefault(k),
            cargo.GetValueOrDefault(k),work.Untouched?.GetValueOrDefault(k)??0);
        var credit=new Dictionary<TradeItemKey,int>(cargo);
        foreach(var (key,count) in work.Withdrawn)credit[key]=checked(credit.GetValueOrDefault(key)+count);
        var items=CollectionPolicy.Select(stock,Keep,plan.IncludesBags,credit);
        work.HasOffer=items.Length>0;
        if(cargo.Any(p=>stock.GetValueOrDefault(p.Key)<p.Value || Keep(p.Key)<0))
            throw new InvalidOperationException("Alt's confirmed cargo is missing or protected. Review bags before continuing.");
        if(work.HomeVisit is {} trip){
            if(nativeWorldTrip!=null || WorkflowTransitionBusy(now) || StorageOperationsPending())return;
            work.HomeVisit=null;
            if(!trip.Arrived || Player.CurrentWorld.RowId!=trip.Home){
                // An explicit second refusal, before even opening a source, is
                // the only failure that permits continuing with portable stock.
                var owner=trip.CarrierRoute?.Departure;
                var same=owner is {Sending:true} && owner==RecoveryTarget(s) && trip.Character==Player.ContentId &&
                    trip.Source==Player.CurrentWorld.RowId && trip.Home==Player.HomeWorld.RowId &&
                    trip.Home==trip.Leg && trip.Leg==trip.Destination && trip.Service==CurrentLoginServiceAccount();
                var before=s.Status=="ready" && !s.Paused && !deliveryMustReconcile && !leg.Checked &&
                    leg.Offered==null && !leg.Started && leg.Armed.Count==0 && leg.Baseline.Count==0 && leg.Receipts.Count==0;
                var idle=collectionScan==null && !TraderRunning && !WorkflowTravelActive() && !VisibleFollowAddon("Trade") &&
                    !AtSummoningBell && (collectionBell==null || collectionBell is {Step:CollectionBellStep.Home,
                        Entrust:false,Bell:0,Pending:null,Crystal:null,Port:null,Confirmed:0} bell && ReferenceEquals(bell.Travel,trip));
                if(!CollectionTravelPolicy.CanDeferHome(trip.HomeVisitDeclined,trip.VisitRetried,trip.TransferCommitted,
                    same,before,idle))
                    throw new InvalidOperationException("Donor home return ended before arrival. "+nativeTravelStatus);
                StopCollectionRetainers();
                work.HomeDeferred=true;
                work.RetainersDone.Add(leg.From);
                deliveryNotice="Donor return declined twice · keeping bag items and checking accessible storage.";
                workflowRecovery.Record(now,"Collection",deliveryNotice);
                return;
            }
        }
        // Fill remaining slots before a trip, unless this is an urgent Alt
        // handoff. Always finish and close a storage visit before offering.
        bool space=bags.Any(b=>b.Container<=3 && b.Item==0);
        if(!leg.Overflow && (work.Preparing || !work.Blocked && (space || items.Length==0))){
            work.Preparing=true;
            void Credit(TradeItemKey key,int count)=>work.Withdrawn[key]=checked(work.Withdrawn.GetValueOrDefault(key)+count);
            if(plan.IncludesRetainers && !work.RetainersDone.Contains(leg.From)){
                DeliveryItem[] Select(ChestStack[] slots)=>slots.Where(x=>x.CanDeposit && x.Quantity>0 && Keep(new(x.Item,x.Hq))>=0)
                    .GroupBy(x=>new TradeItemKey(x.Item,x.Hq)).Select(g=>new DeliveryItem(g.Key.Item,g.Key.Hq,g.Sum(x=>x.Quantity))).ToArray();
                var done=TickCollectionRetainers(now,false,Select,i=>Credit(new(i.ItemId,i.Hq),i.Quantity),out var full,out deliveryNotice);
                if(!done)return;
                // If nothing can be handed over, another visit to the same
                // full inventory would make no progress. Try the other sources.
                if(!full || items.Length==0)work.RetainersDone.Add(leg.From);
                if(full && items.Length==0)Log.Information("Collection skipped remaining retainer stock. Donor has no space or transferable items.");
                work.Blocked=full && items.Length>0;work.Preparing=false;return;
            }
            var storage=CollectionTravelPolicy.Accessible(plan.Storage,work.HomeDeferred);
            if(storage!=CollectionStorageSource.None && !work.StorageDone.Contains(leg.From)){
                if((storage&(CollectionStorageSource.FcChest|CollectionStorageSource.Indoor|CollectionStorageSource.Outdoor))!=0 &&
                   Player.CurrentWorld.RowId!=Player.HomeWorld.RowId){
                    CollectionWorld(Player.HomeWorld.RowId,now);return;
                }
                var done=TickCollectionStorage(now,storage,k=>Keep(k)>=0?int.MaxValue:0,Credit,out var full,out deliveryNotice);
                if(!done)return;
                if(!full)work.StorageDone.Add(leg.From);
                work.Blocked=full;work.Preparing=false;return;
            }
            work.Preparing=false;
        }
        if(items.Length==0 && cargo.Count!=0)
            throw new InvalidOperationException("Review Alt's confirmed cargo before continuing.");
        if(items.Length==0 && work.Blocked){
            Log.Information("Collection skipped remaining storage. Donor has no space or transferable items.");
            collectionResume=null;
        }
        if(work.Withdrawn.Any(p=>stock.GetValueOrDefault(p.Key)<p.Value+(work.Untouched?.GetValueOrDefault(p.Key)??0)))
            throw new InvalidOperationException("The donor's bags changed after a withdrawal. Check the original stacks before continuing.");
        var keep=items.Select(i=>i with{Quantity=stock[new(i.ItemId,i.Hq)]-i.Quantity}).Where(i=>i.Quantity>0).ToArray();
        var address=RecipientFcAddress();
        bool estate=address!=null;
        if(estate && items.Length!=0 && Player.CurrentWorld.RowId==Player.HomeWorld.RowId){
            var access=AtReceiverEstate(address);
            if(access==false){
                var interior=CollectionInterior(address!);
                if(interior==CollectionExitArea.Unknown){deliveryNotice="Checking the current estate.";return;}
                access=interior is CollectionExitArea.Workshop or CollectionExitArea.Hall ? true : RoundFcTeleport(now);
            }
            if(!access.HasValue){deliveryNotice="Checking collection estate access.";return;}
            estate=access.Value;
        }
        DeliveryPost(new{type="collectOffer",id=s.Id,revision=s.Revision,clientId=deliveryClientId,legId=leg.Id,items,keep,estate});
    }

    private DeliveryItem[] CollectionBatch(DeliverySession s,DeliveryLeg leg,DeliveryItem[] offer,TradeBagSlot[] bags)
    {
        var rejected=CollectionState(s,leg).RejectedMerges;
        // A handoff restored from an earlier client has no record of which
        // merges failed. Reserve real slots for that first recovery batch.
        return CollectionPolicy.FitBatch(offer,bags,id=>OrganizerStackLimit(id),
            requireSpace:leg.Attempt>0 && rejected.Count==0,rejected:rejected);
    }

    private void CollectToCarrier(DeliverySession s,DeliveryLeg leg,CollectionWork work,TradeBagSlot[] bags,DateTimeOffset now)
    {
        var plan=s.Plan.Collection!;
        var main=leg.To==s.Plan.Source;
        var offer=leg.Offered!;
        var items=CollectionBatch(s,leg,offer,bags);
        bool blocked=offer.Length>0 && items.Length==0;
        if(main && work.Stored.Count!=0 && !work.Depositing){
            if(s.StoredSerial==work.StoreSerial){
                var moved=work.Stored.Select(x=>new DeliveryItem(x.Key.Item,x.Key.Hq,x.Value)).ToArray();
                DeliveryPost(new{type="collectStored",id=s.Id,revision=s.Revision,clientId=deliveryClientId,legId=leg.Id,
                    serial=work.StoreSerial+1,items=moved});
                return;
            }
            work.Stored.Clear();work.StoreSerial=s.StoredSerial;
        }
        if(!main && blocked){
            if(leg.Flushed || (s.AltCargo?.Length??0)==0 && !plan.IncludesBags)
                throw new InvalidOperationException("Alt needs more inventory or crystal space. The pending donor is saved.");
            deliveryNotice="Alt is full · handing off to Main before returning to this donor.";
            DeliveryPost(new{type="collectFlush",id=s.Id,revision=s.Revision,clientId=deliveryClientId,legId=leg.Id});
            return;
        }
        if(main && (work.Depositing || blocked)){
            var cargo=CollectionPolicy.Counts(s.MainCargo??[]);
            DeliveryItem[] Select(ChestStack[] slots){
                var available=slots.Where(x=>x.CanDeposit && x.Quantity>0).GroupBy(x=>new TradeItemKey(x.Item,x.Hq))
                    .ToDictionary(g=>g.Key,g=>g.Sum(x=>x.Quantity));
                var remaining=cargo.ToDictionary(x=>x.Key,x=>Math.Max(0,x.Value-work.Stored.GetValueOrDefault(x.Key)));
                return CollectionPolicy.Select(available,k=>CollectionPolicy.Reserve(CollectionKeep(work,k),
                    available.GetValueOrDefault(k),remaining.GetValueOrDefault(k),0),plan.MainStock,remaining);
            }
            void Moved(DeliveryItem item){
                var key=new TradeItemKey(item.ItemId,item.Hq);
                int confirmed=Math.Min(cargo.GetValueOrDefault(key),work.Stored.GetValueOrDefault(key)+item.Quantity);
                if(confirmed>0)work.Stored[key]=confirmed;
            }
            if(!work.Depositing && cargo.Count==0 && !plan.MainStock)
                throw new InvalidOperationException("Main has no collected cargo to entrust. Free space or allow matching items on Main.");
            work.Depositing=true;
            if(TickCollectionRetainers(now,true,Select,Moved,out _,out var storage))work.Depositing=false;
            deliveryNotice="Making room on Main · "+storage;
            return;
        }
        DeliveryPost(new{type="collectTake",id=s.Id,revision=s.Revision,clientId=deliveryClientId,legId=leg.Id,items,venue=items.Length==0?"":CollectionVenue(leg,s)});
    }
}
