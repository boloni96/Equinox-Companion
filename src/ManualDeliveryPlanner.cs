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

    // A carrier must be able to pass the stock on, unlike a final recipient.
    private int? RelayOnHand(string owner, TradeItemKey key) =>
        ManualCopies(owner,key) is { HasBlocked: true } copies ? copies.Tradable : RoundOnHand(owner,key);

    private void DrawManualSkips(ManualDeliveryStock stock)
    {
        if (stock.Skipped.Count == 0) return;
        var skipped = stock.Skipped.Select(p => new DeliveryItem(p.Key.Item,p.Key.Hq,p.Value)).ToArray();
        ImGui.TextWrapped("Skipped from this run · only tradable copies can be sent");
        DrawDeliveryLine(DeliverySummary("",skipped));
    }

    private void DrawManualHandoff()
    {
        try {
            var items = string.IsNullOrWhiteSpace(deliveryItemsText) ? Array.Empty<DeliveryItem>() :
                ParseDeliveryItems(deliveryItemsText).Items;
            DeliveryItem[] Prepare(bool launch) {
                if (items.Length == 0 || deliverySource.Length == 0) return [];
                RefreshRoundStock(force:launch);
                if (roundLiveRecipient != deliverySource && CurrentSharedCharacter()?.Id == deliverySource)
                    throw new InvalidOperationException("Waiting for the supplier's bags.");
                var stock = ManualStock(deliverySource);
                var stops = stock.Allocate([new DeliveryRoundStop(deliveryRecipient,items,false)], false);
                if (!launch) {
                    if (roundLiveRecipient != deliverySource)
                        ImGui.TextWrapped("Using recorded supplier bags where available. The supplier checks live copies before trading.");
                    DrawManualSkips(stock);
                }
                return stops.Length == 0 ? [] : stops[0].Items;
            }

            var preview = Prepare(false);
            if (preview.Length == 0 && deliverySource.Length != 0 && deliveryItemsText.Length != 0)
                ImGui.TextDisabled("No tradable items to send.");
            ImGui.BeginDisabled(preview.Length == 0);
            bool create = ImGui.Button("Create shared delivery");
            ImGui.EndDisabled();
            if (!create) return;
            var fresh = Prepare(true);
            if (fresh.Length == 0) { deliveryNotice = "No tradable items left. No delivery started."; return; }
            DeliveryPost(new {type="create",plan=new {source=deliverySource,recipient=deliveryRecipient,
                intermediary=deliveryIntermediary,preferredHouse=deliveryPreferred,materiaHouse=deliveryMateria,items=fresh}});
        } catch (InvalidOperationException e) { ImGui.TextWrapped(e.Message); }
    }

    private void DrawManualRelay(SharedCharacter first, DeliveryRoundStop[] outbound, DeliveryRoundStop[] returning)
    {
        DeliveryRelayPlan Build(bool preview) {
            var stock = ManualStock(first.Id,roundSecondCarrier);
            var plan = stock.Relay(first.Id,roundSecondCarrier,outbound,returning,roundTopUp,
                key => ManualCopies(roundSecondCarrier,key));
            if (preview) DrawManualSkips(stock);
            return plan;
        }
        var plan = Build(true);
        if (plan.Stops.Length == 0) {
            ImGui.TextWrapped("No visits needed. Items are stocked or untradable.");
            return;
        }
        DrawRelayLaunch(plan, () => Build(false));
    }
}
