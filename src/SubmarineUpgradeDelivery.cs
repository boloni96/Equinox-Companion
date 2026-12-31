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
        internal Dictionary<uint,int> KeepChest=[];
        internal W.Pages? PickupPages;
        internal string[] Breakdown=[];
        internal int SavedSubs;
    }

    // Resolve saved selections against live registrations and current equipment.
    // Frame ingredients, unassigned extra kits and loaned parts never become cargo.
    private UpgradeLoad PreparedParts(WorkshopUpgradeBatch[] batches,bool combined=false,bool preferOwn=true)
    {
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
        var fitsByFc=W.Latest(batches).ToLookup(f=>f.Fc);
        var outgoing=combined?config.OutboundVoyageSpares.GetValueOrDefault(Player.ContentId):null;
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
            var chest=config.RestockSubmarinesFromChest && W.Fresh(rights.ChestAt,now)?
                pages.Accessible(fc,rights.ChestMask,now):new Dictionary<uint,int>();
            var spares=record is {Included:true}?record.Need:Array.Empty<uint>();
            if(outgoing?.GetValueOrDefault(fc) is {} extras)spares=spares.Union(extras).ToArray();
            // Existing bag/chest spares are not another order. A normal refit
            // which consumes the same item must still leave the spare available.
            var currentFits=fits.OrderBy(f=>f.Slot).ToArray();
            bool share=Handoff(fc) is {Weekly:true,ShareParts:true};
            var ids=W.DeliveryChanges(currentFits,share).Select(WeeklyItem).ToHashSet();
            var protect=(record?.Held??[]).Union(config.LocalVoyageSpares.GetValueOrDefault(fc)??[]);
            var extra=spares.Union(protect.Where(id=>ids.Contains(id) || op.Id==source.Id)).ToArray();
            var required=W.Cargo(currentFits,WeeklyItem,extra,[],share);
            var goal=W.Cargo(currentFits,WeeklyItem,extra,chest,share);
            var covered=required.Select(i=>i with{Quantity=Math.Min(i.Quantity,chest.GetValueOrDefault(i.ItemId))})
                .Where(i=>i.Quantity>0).ToArray();
            if(fc==source.FcId)
                foreach(var i in covered)keepChest[i.ItemId]=i.Quantity;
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
                notes.Add(company+(covered.Length==0?" · covered by fitted parts and refits":
                    $" · {covered.Sum(i=>i.Quantity)} kept in FC chest · no delivery needed"));continue;
            }
            if(op.Id==source.Id)notes.Add("Keep for "+company+" · "+RoundAmounts(goal));
            rows.Add(new(fc,company,op,goal,crew[fc].Any(s=>s.Row.Rank<P.Start),!redirected && record?.Estimate!=true));
        }
        var prepared=rows.ToArray();
        if(combined){
            if(batches.Length==0)notes.Add("No upgrade receipts. Save the FC selections in Submarine upgrades to include them.");
            var excluded=workshopKitOwner==Player.ContentId && workshopKitPairing==config.PairingKey?
                workshopExcludedSlots:new HashSet<(string Fc,int Number)>();
            var slots=KnownKits(view.Index,true,planning:true);
            stamp.Add("kits/"+workshopUpgradeKit+"/"+config.PairingKey);
            foreach(var kit in D.Targets(slots,contacts,excluded)){
                if(!kit.Available || kit.Receiver is not {} member){
                    if(kit.NeedsVisit)notes.Add(kit.Company+" · skipped · select a synced kit recipient");
                    continue;
                }
                if(kit.Goal.Length==0)continue;
                var existing=rows.Find(r=>r.Fc==kit.Fc && r.Member.Id==member.Id);
                if(existing!=null)rows.Remove(existing);
                var goal=D.Sum((existing?.Goal??[]).Concat(kit.Goal));
                var stop=new PartStop(kit.Fc,kit.Company,member,goal,existing?.Preview??false,
                    kit.Verified && (existing?.Verified??true)){Slots=kit.Slots};
                rows.Add(stop);
                stamp.Add(string.Join("|",kit.Fc,member.Pick,string.Join(",",kit.Slots),
                    string.Join(",",goal.Select(i=>i.ItemId+"x"+i.Quantity))));
                if(member.Id==source.Id)notes.Add("Keep for registration · "+kit.Company+" · "+RoundAmounts(kit.Goal));
            }
        }
        return new(batches,rows.ToArray(),notes.ToArray(),string.Join("/",stamp),combined,preferOwn){
            Prepared=prepared,KeepChest=keepChest,PickupPages=pages,Breakdown=breakdown.ToArray(),SavedSubs=fitsByFc.Sum(g=>g.Count())};
    }

    private void OpenPreparedDelivery(WorkshopUpgradeBatch[] batches,bool combined=false)
    {
        if(!CanOpenKitDelivery || spareDraft!=null || WorkshopUiBusy || fleetRun!=null ||
            HasSpareTransfer(Player.ContentId) || StorageOperationsPending())
            throw new InvalidOperationException("Finish active workshop, swap or delivery work first.");
        if(!combined && batches.Length==0)throw new InvalidOperationException("Review upgrades and save the FC selections first.");
        RefreshRoundStock(true);
        var load=PreparedParts(batches,combined);
        if(load.Rows.All(r=>r.Member.Id==roundLiveRecipient))
            throw new InvalidOperationException("No remote deliveries. "+string.Join(" · ",load.Notes));
        spareDraft=new(new(Player.ContentId,config.PairingKey),[],roundCheckEstate,load);
        kitDraft=null;deliveryNotice="";
        OpenItemDelivery();
    }

    private void DrawPreparedDeliveryButton(WorkshopQueueSave queue)
    {
        ImGui.BeginDisabled(!CanOpenKitDelivery || spareDraft!=null || WorkshopUiBusy || fleetRun!=null);
        if(ImGui.Button("Deliver all · new subs + credits + upgrades + spares…",new System.Numerics.Vector2(-1,0)))
            RetrievalTry(()=>OpenPreparedDelivery(queue.UpgradeBatches,true));
        ImGui.EndDisabled();
        if(queue.UpgradeBatches.Length==0){
            if(queue.Items.Length>0)ImGui.TextWrapped("For older queues, review the selected subs in Submarine upgrades and save the plan for delivery.");
            return;
        }
        ImGui.BeginDisabled(!CanOpenKitDelivery || spareDraft!=null || WorkshopUiBusy || fleetRun!=null);
        if(ImGui.Button("Deliver prepared upgrades + spares…",new System.Numerics.Vector2(-1,0)))
            RetrievalTry(()=>OpenPreparedDelivery(queue.UpgradeBatches));
        ImGui.EndDisabled();
    }
}
