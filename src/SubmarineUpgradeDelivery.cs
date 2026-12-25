using Dalamud.Bindings.ImGui;
using D=EquinoxCompanion.SubmarineDelivery;
using P=EquinoxCompanion.SubmarineProgression;
using W=EquinoxCompanion.WeeklySparePlan;
using X=EquinoxCompanion.SubmarineExchange;

namespace EquinoxCompanion;

public sealed partial class Plugin
{
    private sealed record PartStop(string Fc,string Company,D.Contact Member,DeliveryItem[] Goal,bool Preview,bool Verified);
    private sealed record UpgradeLoad(WorkshopUpgradeBatch[] Batches,PartStop[] Rows,string[] Notes,string Stamp);

    // Resolve saved selections against live registrations and current equipment.
    // Frame ingredients, unassigned extra kits and loaned parts never become cargo.
    private UpgradeLoad PreparedParts(WorkshopUpgradeBatch[] batches)
    {
        var view=GetFleetView();
        if(view?.Roster==null || submarineDisplayCache.Busy || submarineDisplayCache.Error.Length>0 ||
            CurrentSharedCharacter() is not {} source || source.ContentId!=Player.ContentId.ToString())
            throw new InvalidOperationException("Wait for the paired carrier and fleet records.");
        var contacts=D.Contacts(view.Roster);
        var crew=RosterSubs(view).ToLookup(s=>s.Row.Fc);
        var pages=RecordedSparePages();
        var now=DateTimeOffset.UtcNow;
        var rows=new List<PartStop>();
        var notes=new List<string>();
        var stamp=new List<string>();
        foreach(var group in W.Latest(batches).GroupBy(f=>f.Fc)){
            string fc=group.Key;
            var company=crew[fc].FirstOrDefault()?.Row.Company??fc;
            var record=batches.Reverse().SelectMany(b=>b.Companies).FirstOrDefault(c=>c.Fc==fc);
            var members=contacts.Where(c=>c.CanReceive(fc) && FleetOperator(c.Character).Voyages)
                .OrderByDescending(c=>FleetOperator(c.Character).VerifiedVoyages)
                .ThenByDescending(c=>c.Character.FcMaster || PairedMasterId(fc,c.Character.World)==c.Id)
                .ThenBy(c=>c.Floater).ThenBy(c=>c.Label).ThenBy(c=>c.Id);
            var op=members.FirstOrDefault(c=>string.IsNullOrEmpty(record?.Recipient) || c.Id==record.Recipient);
            var fits=new List<WorkshopFitSelection>();
            bool changed=Loans(fc).Count>0 || config.PendingVoyageExchanges.ContainsKey(fc);
            foreach(var fit in group){
                var sub=crew[fc].SingleOrDefault(s=>s.Boat.Slot==fit.Slot);
                if(sub==null || fit.Registration==0 || sub.Boat.Registration!=fit.Registration ||
                    !X.Valid(sub.Parts) || !X.Valid(fit.Target) ||
                    !sub.Parts.SequenceEqual(fit.Fitted) && !sub.Parts.SequenceEqual(fit.Target)){
                    changed=true;break;
                }
                fits.Add(fit with{Fitted=sub.Parts.ToArray()});
            }
            if(op==null || changed){
                string reason=op==null?"refresh the synced FC operator":"review changed builds, slots or open swaps";
                if(crew[fc].Any(s=>s.Row.Fc==source.FcId))
                    throw new InvalidOperationException(company+" · "+reason+" before using carrier stock.");
                notes.Add(company+" · skipped · "+reason);continue;
            }
            var rights=DisplayFleetAccess(op.Character);
            var chest=config.RestockSubmarinesFromChest && W.Fresh(rights.ChestAt,now)?
                pages.Accessible(fc,rights.ChestMask,now):new Dictionary<uint,int>();
            var spares=record is {Included:true}?record.Need:Array.Empty<uint>();
            // Existing bag/chest spares are not another order. A normal refit
            // which consumes the same item must still leave the spare available.
            var ids=W.Changes(fits.ToArray()).Select(WeeklyItem).ToHashSet();
            var protect=(record?.Held??[]).Union(config.LocalVoyageSpares.GetValueOrDefault(fc)??[]);
            var goal=W.Cargo(fits.ToArray(),WeeklyItem,spares.Union(protect.Where(id=>ids.Contains(id) ||
                op.Id==source.Id)),chest);
            stamp.Add(string.Join("|",fc,op.Pick,string.Join(",",fits.Select(f=>P.Code(f.Fitted))),
                string.Join(",",goal.Select(i=>i.ItemId+"x"+i.Quantity))));
            if(goal.Length==0){
                notes.Add(company+" · covered by fitted parts, refits or FC chest");continue;
            }
            if(op.Id==source.Id)notes.Add("Keep for "+company+" · "+RoundAmounts(goal));
            rows.Add(new(fc,company,op,goal,crew[fc].Any(s=>s.Row.Rank<P.Start),record?.Estimate!=true));
        }
        return new(batches,rows.ToArray(),notes.ToArray(),string.Join("/",stamp));
    }

    private void OpenPreparedDelivery(WorkshopUpgradeBatch[] batches)
    {
        if(!CanOpenKitDelivery || spareDraft!=null || WorkshopUiBusy || fleetRun!=null ||
            HasSpareTransfer(Player.ContentId) || StorageOperationsPending())
            throw new InvalidOperationException("Finish active workshop, swap or delivery work first.");
        if(batches.Length==0)throw new InvalidOperationException("Review upgrades and save the FC selections first.");
        RefreshRoundStock(true);
        var load=PreparedParts(batches);
        if(load.Rows.All(r=>r.Member.Id==roundLiveRecipient))
            throw new InvalidOperationException("No remote deliveries. "+string.Join(" · ",load.Notes));
        spareDraft=new(new(Player.ContentId,config.PairingKey),[],roundCheckEstate,load);
        kitDraft=null;deliveryNotice="";
        OpenItemDelivery();
    }

    private void DrawPreparedDeliveryButton(WorkshopQueueSave queue)
    {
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
