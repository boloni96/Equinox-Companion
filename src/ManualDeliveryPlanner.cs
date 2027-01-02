using Dalamud.Bindings.ImGui;

namespace EquinoxCompanion;

public sealed partial class Plugin
{
    private readonly Dictionary<(string Owner,TradeItemKey Key),DeliveryCopies?> manualCopyCounts = [];

    // Stock and copy eligibility come from the same character and observation.
    // Never apply the open client's bound copies to another supplier.
    private DeliveryCopies? ManualCopies(string owner, TradeItemKey key)
    {
        if (owner.Length == 0) return null;
        if (owner == roundLiveRecipient && roundLiveBags != null && roundStock != null)
            return new DeliveryCopies(roundLiveBags.GetValueOrDefault(key), roundStock.GetValueOrDefault(key));
        if (manualCopyCounts.TryGetValue((owner,key), out var saved)) return saved;
        return manualCopyCounts[(owner,key)] = roundBags.Copies(owner, key);
    }

    private ManualDeliveryStock ManualStock(string owner, string second = "")
    {
        int Reserve(uint id) {
            if (owner != roundLiveRecipient) return 0;
            if (!roundReserved.TryGetValue(id, out var amount))
                roundReserved[id] = amount = GardenDeliveryReserve(id);
            return amount;
        }
        int? Held(string recipient, TradeItemKey key) =>
            second.Length != 0 && recipient == second ? RelayOnHand(recipient,key) : RoundOnHand(recipient,key);
        return new(key => ManualCopies(owner,key), Reserve, Held);
    }

    private ManualDeliveryStock WorkshopRouteStock(string owner,bool preview,string second="")
    {
        var stock=ManualStock(owner,second);
        if(preview)stock.Evidence=[];
        if(spareDraft?.Upgrade is {Combined:true} load)
            foreach(var row in load.Prepared.Where(r=>r.Member.Id!=owner))
                stock.Prioritize(row.Member.Id,row.Goal);
        return stock;
    }

    // A carrier must be able to pass the stock on, unlike a final recipient.
    private int? RelayOnHand(string owner, TradeItemKey key) =>
        ManualCopies(owner,key) is {} copies ? copies.Tradable : RoundOnHand(owner,key);

    private void DrawDeliverySkips(ManualDeliveryStock stock, bool pickup = false)
    {
        if (stock.Skipped.Count == 0) return;
        var skipped = stock.Skipped.Select(p => new DeliveryItem(p.Key.Item,p.Key.Hq,p.Value)).ToArray();
        if(pickup && stock.Evidence is {} evidence)DrawPartPickup(skipped,evidence);
        else DrawDeliveryLine(DeliverySummary("Left out this run · unavailable, reserved or untradable",skipped));
    }

    private DeliveryRoundStop[] AvailableTopUps(string source,DeliveryRoundStop[] targets,
        DeliveryItem[] reserve,bool preview,bool pickup=false)
    {
        var stock=pickup?WorkshopRouteStock(source,preview):ManualStock(source);
        var allocated=stock.Allocate(targets,true,protectedStock:reserve);
        if(preview)DrawDeliverySkips(stock,pickup);
        return DeliveryRoundStop.Visits(allocated,true,RoundOnHand);
    }

    private void DrawManualHandoff()
    {
        try {
            // As in Journal, a saved intermediary only participates on a same-account route.
            var middle=RoundAccount(deliverySource)==RoundAccount(deliveryRecipient)?deliveryIntermediary:"";
            foreach(var id in new[]{deliverySource,deliveryRecipient,middle})
                if(id.Length!=0 && DeliveryCharacter(id) is {} participant && DeliveryTeleport.Blocked(participant)){
                    ImGui.TextWrapped(participant.Name+" · "+DeliveryTeleport.Note(participant)+". Choose another character.");
                    return;
                }
            DeliveryOrganizerLoad? organizer=null;
            if(deliveryOrganizer.ContainsKey(HandoffItems))
            {
                if(deliverySource.Length==0)return;
                RefreshRoundStock();
                organizer=DeliveryPlanLoad(HandoffItems,deliverySource);
            }
            var items = organizer?.Items ?? (string.IsNullOrWhiteSpace(deliveryItemsText) ? Array.Empty<DeliveryItem>() :
                ParseDeliveryItems(deliveryItemsText).Items);
            DeliveryItem[] Prepare(bool launch) {
                if (items.Length == 0 || deliverySource.Length == 0) return [];
                RefreshRoundStock(force:launch);
                if(launch && organizer!=null && !DeliveryPlanLoad(HandoffItems,deliverySource).Same(organizer))
                    throw new InvalidOperationException("Supplier inventory changed. Review the updated Organizer items.");
                if (roundLiveRecipient != deliverySource && CurrentSharedCharacter()?.Id == deliverySource)
                    throw new InvalidOperationException("Waiting for the supplier's bags.");
                if (roundLiveRecipient != deliverySource && deliverySupplyProtocol >= 4) {
                    if (!launch) ImGui.TextWrapped("The supplier will offer up to each requested amount from live bags.");
                    return items;
                }
                var stock = ManualStock(deliverySource);
                var stops = stock.Allocate([new DeliveryRoundStop(deliveryRecipient,items,false)], false,protectedStock:organizer?.Reserve);
                if (!launch) {
                    if (roundLiveRecipient != deliverySource)
                        ImGui.TextWrapped("Using recorded supplier bags where available. The supplier checks live copies before trading.");
                    DrawDeliverySkips(stock);
                    if (stock.Skipped.Count > 0 && stops.Length > 0)
                        DrawDeliveryLine(DeliverySummary("Will send",stops[0].Items));
                }
                return stops.Length == 0 ? [] : stops[0].Items;
            }

            var preview = Prepare(false);
            if (preview.Length == 0 && deliverySource.Length != 0 && organizer==null && deliveryItemsText.Length != 0)
                ImGui.TextDisabled("Nothing available to send.");
            ImGui.BeginDisabled(preview.Length == 0);
            bool create = ImGui.Button("Create shared delivery");
            ImGui.EndDisabled();
            if (!create) return;
            var fresh = Prepare(true);
            if (fresh.Length == 0) { deliveryNotice = "Nothing available. No delivery started."; return; }
            DeliveryPost(new {type="create",liveStock=true,plan=new {source=deliverySource,recipient=deliveryRecipient,
                intermediary=deliveryIntermediary,preferredHouse=deliveryPreferred,materiaHouse=deliveryMateria,items=fresh}});
            if(organizer!=null && deliverySource==roundLiveRecipient)TrackDeliveryPlans(deliverySource,[organizer]);
        } catch (InvalidOperationException e) { ImGui.TextWrapped(e.Message); }
    }

    private void DrawManualRelay(SharedCharacter first, DeliveryRoundStop[] outbound, DeliveryRoundStop[] returning,
        Dictionary<string,DeliveryOrganizerLoad> loads)
    {
        if(DeliveryCharacter(roundSecondCarrier) is {} carrier && DeliveryTeleport.Blocked(carrier)){
            ImGui.TextWrapped(carrier.Name+" · "+DeliveryTeleport.Note(carrier)+". Choose another second carrier.");
            return;
        }
        var reserve=DeliveryOrganizerPolicy.Reserves(loads.Values);
        DeliveryRelayPlan Build(bool preview) {
            if(!preview)VerifyDeliveryLoads(first.Id,loads);
            var stock = ManualStock(first.Id,roundSecondCarrier);
            var plan = stock.Relay(first.Id,roundSecondCarrier,outbound,returning,roundTopUp,
                key => ManualCopies(roundSecondCarrier,key),sourceReserve:reserve);
            if (preview) DrawDeliverySkips(stock);
            return plan;
        }
        var plan = Build(true);
        if (plan.Stops.Length == 0) {
            ImGui.TextWrapped("No visits needed. Items are stocked or unavailable.");
            return;
        }
        DrawRelayLaunch(plan, () => Build(false),organizer:loads);
    }
}
