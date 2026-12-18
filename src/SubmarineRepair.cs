using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.UI;
using FFXIVClientStructs.FFXIV.Component.GUI;
using Lumina.Excel.Sheets;

namespace EquinoxCompanion;

public sealed partial class Plugin
{
    private static unsafe AtkUnitBase* VoyagePartsAddon()
    {
        var parts = SellerAddon("AirShipPartsMenu");
        return parts != null ? parts : SellerAddon("CompanyCraftSupply");
    }

    private unsafe bool CanOpenVesselRepair(FleetRun run, DateTimeOffset now)
    {
        if (!FleetBagsLoaded() || StorageOperationsPending()) return false;
        ref var sub = ref HousingManager.Instance()->WorkshopTerritory->Submersible.Data[run.VesselSlot];
        if (sub.NameString != run.Vessel || sub.RegisterTime == 0) return false;

        ushort[] ids = [sub.HullId, sub.SternId, sub.BowId, sub.BridgeId];
        // This read also verifies each equipped item's part ID against this vessel.
        ReadSubmarineStains(run.VesselSlot, ids, out var condition);
        Span<int> costs = stackalloc int[4];
        var parts = DataManager.GetExcelSheet<SubmarinePart>();
        for (int i = 0; i < ids.Length; i++)
            costs[i] = ids[i] != 0 && parts.TryGetRow(ids[i], out var part) ? (int)part.RepairMaterials : 0;

        var needed = SubmarineVoyagePolicy.BrokenPartCost(condition, costs);
        int held = RetrievalHeld(10373);
        var funding = SubmarineVoyagePolicy.VesselRepairFunding(needed, held);
        if (funding == RepairBudget.Insufficient)
        {
            if (BeginFleetRestock(run, now, 10373, needed ?? 1)) return false;
            string cost = needed is int n ? $"repair kits in bags {held}/{n}" : "no repair kits in bags";
            SkipFleetVessel(run, $"Cannot repair · {cost} · {FleetRestockNote(run, 10373)}");
            return false;
        }
        if (funding == RepairBudget.Funded) return true;
        fleetMessage = $"Checking {run.Vessel}’s equipped components and repair costs";
        return false;
    }

    private unsafe void TickVesselRepair(FleetRun run, bool vesselMenu, DateTimeOffset now,
        Action<FleetStep, string> step)
    {
        var parts = VoyagePartsAddon();
        if (run.RepairRejected)
        {
            SkipFleetVessel(run, "Repair rejected by the game · insufficient Magitek Repair Materials");
            return;
        }
        if (run.Step == FleetStep.RepairClosing)
        {
            if (parts != null && now >= run.RepairRetryAt && SellerAddon("SelectYesno") == null)
            {
                FleetCallback(parts, 5);
                run.RepairRetryAt = now.AddSeconds(3);
            }
            if (parts == null && vesselMenu)
            {
                run.RepairWindowOwned = false;
                step(FleetStep.Vessel, "Preparing voyage after repairs");
            }
            return;
        }

        // Match both the active vessel (checked by TickFleet) and its inventory slot.
        var workshop = HousingManager.Instance()->WorkshopTerritory;
        ref var sub = ref workshop->Submersible.Data[run.VesselSlot];
        if (sub.NameString != run.Vessel || !FleetBagsLoaded()) return;
        var container = InventoryManager.Instance()->GetInventoryContainer(InventoryType.HousingInteriorPlacedItems2);
        var offset = run.VesselSlot * 5;
        if (container == null || !container->IsLoaded || container->Size < offset + 4) return;
        var prompt = (AddonSelectYesno*)SellerAddon("SelectYesno");

        if (run.Step is FleetStep.RepairPrompt or FleetStep.RepairReceipt)
        {
            var item = container->GetInventorySlot(offset + run.RepairSlot);
            if (item == null || item->ItemId != run.RepairItem) return;
            if (prompt == null && item->Condition > 0)
            {
                CaptureFleetWear(run, now);
                RefreshFleetBudget(now);
                LogVoyage(run.Vessel, "Repaired " + DataManager.GetExcelSheet<Item>().GetRow(run.RepairItem).Name.ExtractText());
                step(FleetStep.Repair, "Checking remaining components");
                return;
            }
            if (run.Step == FleetStep.RepairPrompt && prompt == null && parts != null && now >= run.RepairRetryAt)
            {
                RequestVesselRepair(parts, run.RepairSlot);
                run.RepairRetryAt = now.AddSeconds(3);
                fleetMessage = "Waiting for the component repair prompt";
            }
            if ((run.Step == FleetStep.RepairPrompt || now >= run.RepairRetryAt) && prompt != null && prompt->PromptText != null &&
                prompt->YesButton != null && prompt->YesButton->IsEnabled)
            {
                var text = new Lumina.Text.ReadOnly.ReadOnlySeStringSpan(prompt->PromptText->NodeText.AsSpan()).ExtractText();
                bool Matches(string question) => SubmarineVoyagePolicy.MatchesRepairPrompt(question, run.RepairConfirmation)
                    || SubmarineVoyagePolicy.MatchesEnglishRepair(question, run.RepairComponent, run.RepairCost);
                if (Matches(text) || Matches(FleetText((AtkUnitBase*)prompt, 0)))
                {
                    FleetCallback((AtkUnitBase*)prompt, 0);
                    run.RepairRetryAt = now.AddSeconds(3);
                    if (run.Step != FleetStep.RepairReceipt) step(FleetStep.RepairReceipt, "Verifying component condition");
                }
                else
                {
                    fleetMessage = "Waiting for the matching repair confirmation for " + run.Vessel;
                    if (text.Length > 0 && run.LastRepairPrompt != text)
                    {
                        run.LastRepairPrompt = text;
                        LogVoyage(run.Vessel, $"Repair prompt differed · expected {run.RepairCost} kits for {run.RepairComponent} · shown: {text}");
                    }
                }
            }
            return;
        }

        if (parts == null || prompt != null) return;
        for (int slot = 0; slot < 4; slot++)
        {
            var item = container->GetInventorySlot(offset + slot);
            if (item == null || item->ItemId == 0) return;
            if (item->Condition != 0) continue;
            uint partId = slot switch { 0 => sub.HullId, 1 => sub.SternId, 2 => sub.BowId, _ => sub.BridgeId };
            var definition = DataManager.GetExcelSheet<Item>().GetRowOrDefault(item->ItemId);
            if (definition?.AdditionalData.RowId != partId || !DataManager.GetExcelSheet<SubmarinePart>().TryGetRow(partId, out var part)) return;
            var cost = (uint)part.RepairMaterials;
            var kits = (uint)RetrievalHeld(10373);
            var funding = SubmarineVoyagePolicy.RepairFunding(cost, kits);
            if (funding == RepairBudget.Unknown) return;
            if (funding == RepairBudget.Insufficient)
            {
                if (BeginFleetRestock(run, now, 10373, (int)cost)) return;
                SkipFleetVessel(run, $"Cannot repair {definition.Value.Name.ExtractText()} · needs {cost} kits, {kits} in bags · {FleetRestockNote(run,10373)}");
                return;
            }
            run.RepairSlot = slot;
            run.RepairItem = item->ItemId;
            run.RepairConfirmation = VoyageText.EvaluateFromAddon(6587, [new(item->ItemId), new(10373u), new(cost), new(kits)]).ExtractText();
            run.RepairComponent = definition.Value.Name.ExtractText();
            run.RepairCost = cost;
            run.LastRepairPrompt = "";
            if (string.IsNullOrWhiteSpace(run.RepairConfirmation) && run.RepairComponent.Length == 0) return;
            RequestVesselRepair(parts, slot);
            run.RepairRetryAt = now.AddSeconds(3);
            step(FleetStep.RepairPrompt, "Repairing " + definition.Value.Name.ExtractText());
            return;
        }

        FleetCallback(parts, 5);
        run.RepairRetryAt = now.AddSeconds(3);
        step(FleetStep.RepairClosing, "Closing repair panel");
    }

    private static unsafe void RequestVesselRepair(AtkUnitBase* parts, int slot)
    {
        var args = stackalloc AtkValue[6];
        new Span<AtkValue>(args, 6).Clear();
        args[0].SetInt(3);
        args[2].SetInt(slot);
        parts->FireCallback(6, args, true);
    }
}
