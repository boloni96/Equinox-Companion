using Dalamud.Bindings.ImGui;
using D=EquinoxCompanion.SubmarineDelivery;
using P=EquinoxCompanion.SubmarineProgression;
using W=EquinoxCompanion.WeeklySparePlan;
using X=EquinoxCompanion.SubmarineExchange;

namespace EquinoxCompanion;

public sealed partial class Plugin
{
    private sealed record PartStop(string Fc,string Company,D.Contact Member,DeliveryItem[] Goal,bool Preview,bool Verified)
    {
        internal int[] Slots {get;init;}=[];
    }
    private sealed record UpgradeLoad(WorkshopUpgradeBatch[] Batches,PartStop[] Rows,string[] Notes,string Stamp,
        bool Combined=false,bool PreferOwn=true)
    {
        internal PartStop[] Prepared=[];
        internal WorkshopDeliveryBoundary? Boundary;
        internal Dictionary<uint,int> KeepChest=[];
        internal DeliveryItem[] KeepBags=[];
        internal string Home="";
        internal W.Pages? PickupPages;
        internal string[] Breakdown=[];
        internal int SavedSubs;
    }

    // An older item-location record cannot release a carrier copy after a
    // withdrawal. Use one current observation per accessible home tab.
    private Dictionary<uint,int> HomeDeliveryChest(string fc,int? mask,W.Pages pages,
        FleetView view,DateTimeOffset now)
    {
        var counts=new Dictionary<uint,int>();
        if(!config.RestockSubmarinesFromChest || mask is not >0)return counts;
        var ids=fleetPartItems.Value;
        for(int tab=0;tab<5;tab++){
            if((mask.Value&(1<<tab))==0)continue;
            string key=$"fc:{fc}:{20000+tab}";
            var (at,stacks)=pages.Latest(key);
            var page=config.FleetChestPages.GetValueOrDefault(key);
            var shared=view.Index.ChestPages.GetValueOrDefault(key);
            if(shared?.Parts!=null && (page==null || shared.At>page.At && !(page.PartsPending>=shared.At)))
                page=shared;
            foreach(uint item in WorkshopUpgradeSupply.Tab(page,at,stacks,now,ids))
                counts[item]=counts.GetValueOrDefault(item)+1;
        }
        return counts;
    }

    private DeliveryItem[] CarrierTradableHold(DeliveryItem[] goals)
    {
        if(roundLiveBags==null || roundStock==null)
            throw new InvalidOperationException("Wait for the carrier's inventory.");
        return goals.Select(i=>{
            var key=new TradeItemKey(i.ItemId,false);
            int bound=Math.Max(0,roundLiveBags.GetValueOrDefault(key)-roundStock.GetValueOrDefault(key));
            return i with{Quantity=Math.Max(0,i.Quantity-bound)};
        }).Where(i=>i.Quantity>0).ToArray();
    }

    // Resolve saved selections against live registrations and current equipment.
    // Frame ingredients, unassigned extra kits and loaned parts never become cargo.
    private UpgradeLoad PreparedParts(WorkshopUpgradeBatch[] batches,bool combined=false,bool preferOwn=true,
        WorkshopDeliveryBoundary? boundary=null,List<SubmarineKits.Slot>? registration=null)
    {
        if(boundary!=null && WorkshopCargoBlocked(boundary))
            throw new InvalidOperationException("The completed groups changed. Reopen delivery at a settled group boundary.");
        if(boundary!=null && WorkshopResumeBlocker() is {} blocked)
            throw new InvalidOperationException(blocked);
        if(boundary!=null && ReadWorkshopPhase()!=null)
            throw new InvalidOperationException("Finish the active workshop phase before delivering a group.");
        var view=GetFleetView();
        if(view?.Roster==null || submarineDisplayCache.Busy || submarineDisplayCache.Error.Length>0 ||
            CurrentSharedCharacter() is not {} source || source.ContentId!=Player.ContentId.ToString())
            throw new InvalidOperationException("Wait for the paired carrier and fleet records.");
        var contacts=D.Contacts(view.Roster);
        var carrier=contacts.FirstOrDefault(c=>c.Id==source.Id && c.Character.ContentId==source.ContentId);
        var crew=RosterSubs(view).ToLookup(s=>s.Row.Fc);
        var pages=RecordedSparePages();
        var now=DateTimeOffset.UtcNow;
        var rows=new List<PartStop>();
        var notes=new List<string>();
        var breakdown=new List<string>();
        var keepChest=new Dictionary<uint,int>();
        var stamp=new List<string>();
        // The carrier's own FC might have no receipt in this queue at all.
        // Its two shifts still get first claim, even when that FC is unchecked.
        var home=source.FcId;
        var live=FrameCompany();
        if(live!=0 && home!=live.ToString() || source.FcMember==true && (home.Length==0 || home=="0"))
            throw new InvalidOperationException("Refresh the carrier’s home FC before using workshop stock.");
        var homeNeed=home.Length>0 && home!="0"?new Dictionary<uint,int>(WorkshopHomeReserve(home)):new Dictionary<uint,int>();
        var access=DisplayFleetAccess(source);
        var homeChest=HomeDeliveryChest(home,W.Fresh(access.ChestAt,now)?access.ChestMask:null,pages,view,now);
        if(combined)registration=KnownKits(view.Index,true,planning:true);
        var kitChest=new Dictionary<uint,int>();
        foreach(var slot in registration??[]){
            if(slot.Fc!=home || slot.FromChest==null)continue;
            foreach(var (item,n) in slot.FromChest){
                homeChest[item]=Math.Max(0,homeChest.GetValueOrDefault(item)-n);
                kitChest[item]=kitChest.GetValueOrDefault(item)+n;
            }
        }
        int HomeTabCount(uint item,int need)
        {
            var key=new TradeItemKey(item,false);
            int bound=roundLiveRecipient==source.Id && roundLiveBags!=null && roundStock!=null?
                Math.Max(0,roundLiveBags.GetValueOrDefault(key)-roundStock.GetValueOrDefault(key)):0;
            return Math.Min(Math.Max(0,need-bound),homeChest.GetValueOrDefault(item));
        }
        var fitsByFc=W.Latest(batches).Where(f=>boundary==null || boundary.Allows(f.Fc)).ToLookup(f=>f.Fc);
        var outgoing=combined && boundary==null?config.OutboundVoyageSpares.GetValueOrDefault(Player.ContentId):null;
        foreach(var fc in fitsByFc.Select(g=>g.Key).Union(outgoing?.Keys.AsEnumerable()??Enumerable.Empty<string>())){
            var group=fitsByFc[fc];
            var company=crew[fc].FirstOrDefault()?.Row.Company??fc;
            var record=batches.Reverse().SelectMany(b=>b.Companies).FirstOrDefault(c=>c.Fc==fc);
            var members=contacts.Where(c=>c.CanReceive(fc) && FleetOperator(c.Character).Voyages)
                .OrderByDescending(c=>FleetOperator(c.Character).VerifiedVoyages)
                .ThenByDescending(c=>c.Character.FcMaster || PairedMasterId(fc,c.Character.World)==c.Id)
                .ThenBy(c=>c.Floater).ThenBy(c=>c.Label).ThenBy(c=>c.Id);
            var op=D.UpgradeOperator(carrier,fc,members,record?.Recipient,preferOwn);
            var fits=new List<WorkshopFitSelection>();
            string? reason=op==null?"refresh the synced FC operator":
                Loans(fc).Count>0?"return the borrowed parts first":
                config.PendingVoyageExchanges.ContainsKey(fc)?"finish the pending part swap first":null;
            var refits=new List<string>();
            foreach(var fit in group){
                if(reason!=null)break;
                var same=crew[fc].Where(s=>s.Boat.Slot==fit.Slot).ToArray();
                if(same.Length!=1){reason=$"verify slot #{fit.Slot+1} · {fit.Name}";break;}
                var sub=same[0];
                var current=W.CurrentFit(fit,sub.Row.Fc,sub.Boat.Slot,sub.Boat.Registration,sub.Parts);
                if(current==null){
                    reason=$"#{fit.Slot+1} {fit.Name} · "+(fit.Registration==0 || fit.Registration!=sub.Boat.Registration?
                        "registration changed or unknown":"incomplete current or planned build");
                    break;
                }
                fits.Add(current);
                if(!sub.Parts.SequenceEqual(fit.Fitted) && !sub.Parts.SequenceEqual(fit.Target))
                    refits.Add($"#{fit.Slot+1} {sub.Row.Name}");
            }
            if(op==null || reason!=null){
                if(fc==source.FcId)
                    throw new InvalidOperationException(company+" · "+reason+" before using carrier stock.");
                notes.Add(company+" · skipped · "+reason);continue;
            }
            bool redirected=record!=null && !string.IsNullOrEmpty(record.Recipient) && op.Id!=record.Recipient;
            if(redirected)notes.Add($"{company} · {op.Label} · {op.AccountLabel} · saved operator {record!.Operator}");
            var rights=DisplayFleetAccess(op.Character);
            var mask=W.Fresh(rights.ChestAt,now)?rights.ChestMask:null;
            var spares=record is {Included:true}?record.Need:Array.Empty<uint>();
            if(outgoing?.GetValueOrDefault(fc) is {} extras)spares=spares.Union(extras).ToArray();
            // Existing bag/chest spares are not another order. A normal refit
            // which consumes the same item must still leave the spare available.
            var currentFits=fits.OrderBy(f=>f.Slot).ToArray();
            bool share=Handoff(fc) is {Weekly:true,ShareParts:true};
            var changes=W.DeliveryChanges(currentFits,share);
            var ids=changes.Select(WeeklyItem).ToHashSet();
            var protect=(record?.Held??[]).Union(config.LocalVoyageSpares.GetValueOrDefault(fc)??[]);
            if(share && fc!=home && currentFits.Length==4 && currentFits.Count(f=>f.Target.SequenceEqual(P.GilKit()))==2 &&
               !redirected && protect.Any(ids.Contains)){
                var history=deliveryStockCache.Read(view.Roster,DiscoveryReads(),false).Bags;
                var aliases=ProjectedSpareAliases(fc,op,history,pages,now,currentFits.Select(f=>f.Fitted).ToArray(),record,changes);
                protect=protect.Except(aliases);
            }
            var extra=spares.Union(protect.Where(id=>ids.Contains(id) || op.Id==source.Id)).ToArray();
            var required=W.Cargo(currentFits,WeeklyItem,extra,[],share);
            var chest=op.Id==source.Id?required.ToDictionary(i=>i.ItemId,i=>HomeTabCount(i.ItemId,i.Quantity)):
                fc==home?HomeDeliveryChest(fc,mask,pages,view,now):
                config.RestockSubmarinesFromChest?pages.Accessible(fc,mask,now):new Dictionary<uint,int>();
            var goal=W.Cargo(currentFits,WeeklyItem,extra,chest,share);
            bool restricted=false;
            if(boundary!=null && op.Id!=source.Id){
                var allowed=boundary.Limit(fc,goal);
                int omitted=goal.Sum(i=>i.Quantity)-allowed.Sum(i=>i.Quantity);
                restricted=omitted>0;
                if(omitted>0)notes.Add($"{company} · {omitted} parts outside the finished group excluded");
                goal=allowed;
            }
            var covered=required.Select(i=>i with{Quantity=Math.Min(i.Quantity,chest.GetValueOrDefault(i.ItemId))})
                .Where(i=>i.Quantity>0).ToArray();
            if(fc==source.FcId)
                foreach(var i in covered)keepChest[i.ItemId]=i.Quantity;
            if(op.Id==source.Id)
                foreach(var i in required)homeNeed[i.ItemId]=Math.Max(homeNeed.GetValueOrDefault(i.ItemId),i.Quantity);
            int count=goal.Sum(i=>i.Quantity);
            if(refits.Count>0 && count>0)
                notes.Add($"{company} · {count} parts needed in bags · saved builds kept · equipment changed on "+string.Join(", ",refits));
            breakdown.Add($"{company} · {op.Label} · {currentFits.Length} subs · {covered.Sum(i=>i.Quantity)} in FC chest · {count} bag target");
            foreach(var f in currentFits)
                breakdown.Add($"  #{f.Slot+1} {f.Name} · {P.Code(f.Fitted)} → {P.Code(f.Target)}");
            if(covered.Length>0)breakdown.Add("  FC chest · "+RoundAmounts(covered));
            if(count>0)breakdown.Add("  Before checking bags · "+RoundAmounts(goal));
            stamp.Add(string.Join("|",fc,op.Pick,share,string.Join(",",currentFits.Select(f=>
                $"{f.Slot}-{f.Registration}-{P.Code(f.Fitted)}-{P.Code(f.Target)}")),
                string.Join(",",covered.Select(i=>i.ItemId+"x"+i.Quantity)),
                string.Join(",",goal.Select(i=>i.ItemId+"x"+i.Quantity))));
            if(goal.Length==0){
                if(restricted)continue;
                notes.Add(company+(covered.Length==0?" · covered by fitted parts and refits":
                    $" · {covered.Sum(i=>i.Quantity)} kept in FC chest · no delivery needed"));continue;
            }
            if(op.Id==source.Id)notes.Add("Keep for "+company+" · "+RoundAmounts(goal));
            rows.Add(new(fc,company,op,goal,crew[fc].Any(s=>s.Row.Rank<P.Start),!redirected && record?.Estimate!=true));
        }
        // A saved home refit and the live strategy can describe the same
        // kits. Allocate the larger requirement once, then credit tabs once.
        var keepBags=new Dictionary<uint,int>();
        foreach(var (item,count) in homeNeed){
            int stored=Math.Max(keepChest.GetValueOrDefault(item),HomeTabCount(item,count));
            if(stored>0)keepChest[item]=stored;
            if(count>stored)keepBags[item]=count-stored;
        }
        var prepared=rows.ToArray();
        if(combined){
            if(batches.Length==0 && boundary==null)notes.Add("No upgrade receipts. Save the FC selections in Submarine upgrades to include them.");
            var excluded=workshopKitOwner==Player.ContentId && workshopKitPairing==config.PairingKey?
                workshopExcludedSlots:new HashSet<(string Fc,int Number)>();
            var slots=registration!;
            if(boundary!=null){
                var members=contacts.ToDictionary(c=>c.Id);
                var allowed=boundary.Pick(slots.Where(s=>!excluded.Contains((s.Fc,s.Number)) &&
                    s.Holder is {} h && h.Owner!=source.Id && members.GetValueOrDefault(h.Owner)?.CanReceive(s.Fc)==true &&
                    Loans(s.Fc).Count==0 && !config.PendingVoyageExchanges.ContainsKey(s.Fc)));
                excluded=slots.Select(s=>(s.Fc,s.Number)).Where(k=>!allowed.Contains(k)).ToHashSet();
            }
            stamp.Add("kits/"+workshopUpgradeKit+"/"+config.PairingKey);
            foreach(var kit in D.Targets(slots,contacts,excluded)){
                if(!kit.Available || kit.Receiver is not {} member){
                    if(kit.NeedsVisit)notes.Add(kit.Company+" · skipped · select a synced kit recipient");
                    continue;
                }
                var kitGoal=kit.Goal;
                if(boundary!=null && member.Id!=source.Id){
                    if(!kit.NeedsVisit)continue;
                    var selected=slots.Where(s=>s.Fc==kit.Fc && s.Holder?.Owner==member.Id &&
                        kit.Slots.Contains(s.Number)).ToArray();
                    if(selected.Length!=kit.Slots.Length)
                        throw new InvalidOperationException("Registration slots changed. Reopen delivery.");
                    kitGoal=WorkshopDeliveryBoundary.KitLimit(kitGoal,selected);
                }
                if(kitGoal.Length==0)continue;
                var existing=rows.Find(r=>r.Fc==kit.Fc && r.Member.Id==member.Id);
                if(existing!=null)rows.Remove(existing);
                var goal=D.Sum((existing?.Goal??[]).Concat(kitGoal));
                var stop=new PartStop(kit.Fc,kit.Company,member,goal,existing?.Preview??false,
                    kit.Verified && (existing?.Verified??true)){Slots=kit.Slots};
                rows.Add(stop);
                stamp.Add(string.Join("|",kit.Fc,member.Pick,string.Join(",",kit.Slots),
                    string.Join(",",goal.Select(i=>i.ItemId+"x"+i.Quantity))));
                if(member.Id==source.Id){
                    // Registration consumes a separate physical copy.
                    foreach(var i in kit.Goal)keepBags[i.ItemId]=keepBags.GetValueOrDefault(i.ItemId)+i.Quantity;
                    notes.Add("Keep for registration · "+kit.Company+" · "+RoundAmounts(kit.Goal));
                }
            }
        }
        foreach(var (item,n) in kitChest)keepChest[item]=keepChest.GetValueOrDefault(item)+n;
        var held=keepBags.OrderBy(p=>p.Key).Select(p=>new DeliveryItem(p.Key,false,p.Value)).ToArray();
        stamp.Add("home/"+home+"/"+string.Join(",",keepChest.OrderBy(p=>p.Key).Select(p=>p.Key+"x"+p.Value))+
            "/"+string.Join(",",held.Select(i=>i.ItemId+"x"+i.Quantity)));
        return new(batches,rows.ToArray(),notes.ToArray(),string.Join("/",stamp),combined,preferOwn){
            Boundary=boundary,Home=crew[home].FirstOrDefault()?.Row.Company??home,KeepBags=held,
            Prepared=prepared,KeepChest=keepChest,PickupPages=pages,Breakdown=breakdown.ToArray(),SavedSubs=fitsByFc.Sum(g=>g.Count())};
    }

    private void OpenPreparedDelivery(WorkshopUpgradeBatch[] batches,bool combined=false)
    {
        if(!CanOpenKitDelivery || spareDraft!=null || WorkshopUiBusy || fleetRun!=null ||
            HasSpareTransfer(Player.ContentId) || StorageOperationsPending())
            throw new InvalidOperationException("Finish active workshop, swap or delivery work first.");
        if(!combined && batches.Length==0)throw new InvalidOperationException("Review upgrades and save the FC selections first.");
        var queue=config.WorkshopQueues.FirstOrDefault(q=>q.Character==Player.ContentId);
        WorkshopDeliveryBoundary? boundary=null;
        if(queue!=null && WorkshopDeliveryBoundary.Split(queue)){
            if(!ReferenceEquals(batches,queue.UpgradeBatches))
                throw new InvalidOperationException("Reopen delivery from the active workshop queue.");
            boundary=WorkshopDeliveryBoundary.Read(queue,WeeklyItem);
        }
        RefreshRoundStock(true);
        var load=PreparedParts(batches,combined,boundary:boundary);
        if(load.Rows.All(r=>r.Member.Id==roundLiveRecipient))
            throw new InvalidOperationException("No remote deliveries. "+string.Join(" · ",load.Notes));
        spareDraft=new(new(Player.ContentId,config.PairingKey),[],roundCheckEstate,load);
        kitDraft=null;deliveryNotice="";
        OpenItemDelivery();
    }

    private void DrawPreparedDeliveryButton(WorkshopQueueSave queue)
    {
        bool split=WorkshopDeliveryBoundary.Split(queue);
        bool busy=!CanOpenKitDelivery || spareDraft!=null || WorkshopUiBusy || fleetRun!=null ||
            split && (workshopSplit!=null || !WorkshopDeliveryBoundary.Settled(queue));
        ImGui.BeginDisabled(busy);
        if(ImGui.MenuItem(split?"Completed groups · kits + upgrades…":
            "Deliver all · kits, credits, upgrades and spares…"))
            RetrievalTry(()=>OpenPreparedDelivery(queue.UpgradeBatches,true));
        ImGui.EndDisabled();
        if(queue.UpgradeBatches.Length==0){
            if(!split && queue.Items.Length>0)WorkshopInfoHover("For older queues, review the selected submarines under Add projects → Submarine upgrades and save the plan for delivery.");
            return;
        }
        ImGui.BeginDisabled(busy);
        if(ImGui.MenuItem(split?"Completed FC upgrades and spares…":"Prepared upgrades and spares…"))
            RetrievalTry(()=>OpenPreparedDelivery(queue.UpgradeBatches));
        ImGui.EndDisabled();
    }
}
