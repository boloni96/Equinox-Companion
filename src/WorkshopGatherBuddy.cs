using Dalamud.Bindings.ImGui;
using FFXIVClientStructs.FFXIV.Client.Game;
using System.Numerics;
using Sheets = Lumina.Excel.Sheets;

namespace EquinoxCompanion;

public sealed partial class Plugin
{
    private WorkshopGatherList? workshopGatherPreview;
    private string workshopGatherNotice = "";
    private HashSet<uint>? workshopGatherableIds;

    private void ResetWorkshopGatherPreview()
    {
        workshopGatherPreview = null;
        workshopGatherNotice = "";
    }

    // Match the three item sources recognized by GBR's clipboard importer.
    // Build the fallback only on a shopping or copy request without a live CanGather provider.
    private static HashSet<uint> WorkshopGatherableIds()
    {
        var ids = new HashSet<uint>();
        foreach (var row in DataManager.GetExcelSheet<Sheets.GatheringItem>()) ids.Add(row.Item.RowId);
        foreach (var row in DataManager.GetExcelSheet<Sheets.FishParameter>()) ids.Add(row.Item.RowId);
        foreach (var row in DataManager.GetExcelSheet<Sheets.SpearfishingItem>()) ids.Add(row.Item.RowId);
        ids.RemoveWhere(id => id == 0 || id >= 1_000_000);
        return ids;
    }

    // Both exports use the same item check. A provider can unload during a request.
    private Func<uint, bool> WorkshopGatherCheck(bool loaded, Action? onFallback = null)
    {
        Func<uint, bool>? live = null;
        if (loaded)
        {
            try
            {
                var ipc = Pi.GetIpcSubscriber<uint, bool>(GatherBuddyIpc + "AutoGather.CanGather");
                if (ipc.HasFunction) live = id => ipc.InvokeFunc(id);
            }
            catch (Exception) { /* Optional plugin is reloading. */ }
        }
        return id =>
        {
            if (live != null)
            {
                try { return live(id); }
                catch (Exception) { live = null; }
            }
            onFallback?.Invoke();
            return (workshopGatherableIds ??= WorkshopGatherableIds()).Contains(id);
        };
    }

    // A normal GBR list optionally credits retainers through Allagan Tools.
    // Never use PreparationRow.Retainers here. It also includes the FC chest.
    private static readonly uint[] WorkshopGatherRetainerPages =
    [
        (uint)InventoryType.RetainerCrystals,
        (uint)InventoryType.RetainerPage1, (uint)InventoryType.RetainerPage2,
        (uint)InventoryType.RetainerPage3, (uint)InventoryType.RetainerPage4,
        (uint)InventoryType.RetainerPage5, (uint)InventoryType.RetainerPage6,
        (uint)InventoryType.RetainerPage7
    ];

    private static Func<uint, uint>? WorkshopGatherRetainers(bool loaded, out bool verified)
    {
        verified = false;
        if (!loaded) return null;
        try
        {
            var get = Pi.GetIpcSubscriber<string, string>(GatherBuddyIpc + "Config.Get");
            if (!get.HasFunction || !bool.TryParse(get.InvokeFunc("autogather.CheckRetainers"), out var enabled))
                return null;
            if (!enabled || !Pi.InstalledPlugins.Any(p => p.InternalName == "InventoryTools" && p.IsLoaded))
            {
                verified = true;
                return null;
            }
            var ready = Pi.GetIpcSubscriber<bool>("AllaganTools.IsInitialized");
            var count = Pi.GetIpcSubscriber<uint, bool, uint[], uint>("AllaganTools.ItemCountOwned");
            if (!ready.HasFunction || !ready.InvokeFunc() || !count.HasFunction) return null;
            verified = true;
            return id => count.InvokeFunc(id, true, WorkshopGatherRetainerPages);
        }
        catch (Exception) { return null; } // Optional plugins may be reloading.
    }

    private static unsafe int WorkshopGatherBagCount(uint itemId)
    {
        var inventory = InventoryManager.Instance();
        if (inventory == null) throw new InvalidOperationException("Wait for your inventory to load before copying.");
        return inventory->GetInventoryItemCount(itemId, false, false, false, 0);
    }

    private void CopyWorkshopGatherList()
    {
        PrepareWorkshopMaterials();
        if (workshopPreparation is not { } current || retrievalCatalog == null)
            throw new InvalidOperationException(workshopPreparationNotice);
        var plan = CraftingPreparation.ArtisanPlan(current, workshopPreparationOutputs, RetrievalRecipes(), workshopExportMissing);
        plan = WorkshopGatherList.WithBuffer(plan, WorkshopSaved().MaterialBufferPercent);
        var loaded = GatherBuddyLoaded();
        var usedGameData = false;
        var canGather = WorkshopGatherCheck(loaded, () => usedGameData = true);

        var retainers = WorkshopGatherRetainers(loaded, out var verified);
        WorkshopGatherList.Have Have(uint id) => new(WorkshopGatherBagCount(id), retainers?.Invoke(id) ?? 0);
        var result = WorkshopGatherList.Build(plan.Missing, workshopExportMissing, canGather, Have);
        if (result.Materials.Length == 0)
        {
            workshopGatherPreview = result;
            workshopGatherNotice = "No gatherable materials in this selection. Clipboard unchanged.";
            return;
        }
        ImGui.SetClipboardText(result.ClipboardText());
        workshopGatherPreview = result;
        var counts = retainers == null ? "bags" : "bags + retainers";
        workshopGatherNotice = $"Copied {result.Materials.Length} gatherable items · {result.Skipped.Length} skipped. " +
            (result.MissingOnly ? $"GBR targets include {counts} plus shortages." : "Full raw requirements copied.") +
            "\nGBR → Auto-Gather → clipboard beside + → name the list → Import. Enable it when ready.";
        if (usedGameData) workshopGatherNotice += "\nUsed game data because GBR's item check is unavailable.";
        if (!verified && result.MissingOnly) workshopGatherNotice += "\nCheck GBR’s retainer setting. Only bags were verified.";
        if (!retrievalStockComplete && result.MissingOnly) workshopGatherNotice += "\nIncomplete retainer records. Verify shortages before gathering.";
        if (result.Materials.Any(m => m.MultipleLoads))
            workshopGatherNotice += "\nOver 9,999 shards, crystals or clusters of one type. Gather in batches and refresh after moving or using stock.";
    }

    private void DrawWorkshopGatherButton(PreparationPlan? plan)
    {
        ImGui.BeginDisabled(plan == null || (workshopExportMissing && plan.Missing.Length == 0));
        if (ImGui.Button("Copy GatherBuddy list", new Vector2(-1, 0)))
        {
            RetrievalTry(CopyWorkshopGatherList);
            ImGui.CloseCurrentPopup();
        }
        ImGui.EndDisabled();
        if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
            ImGui.SetTooltip("Copy a native GatherBuddy Reborn Auto-Gather list. Use the clipboard icon above GBR's lists.\n" +
                (workshopExportMissing
                    ? "Includes your buffer and deducts recorded stock, including the FC chest. Copy again if you move stock."
                    : "Full raw requirements plus your buffer. GBR checks its own inventory totals.") +
                "\nNo Artisan import needed. Existing lists and Auto-Gather stay unchanged.");
    }

    private void DrawWorkshopGatherPreview()
    {
        if (workshopGatherPreview is not { } review) return;
        ImGui.TextWrapped(workshopGatherNotice);
        if (!ImGui.CollapsingHeader("GatherBuddy targets and skipped items")) return;
        if (review.MissingOnly)
            ImGui.TextWrapped("Companion deducted recorded FC chest stock. Gather before withdrawing it or copy again after withdrawal.");
        foreach (var item in review.Materials)
        {
            DrawOrganizerItemName(item.Source.ItemId, item.Source.Name);
            ImGui.SameLine();
            ImGui.TextUnformatted((review.MissingOnly ? $"· missing {item.Source.Quantity:N0} " : "") +
                $"· GBR target {item.Target:N0}" + (item.MultipleLoads ? " · batches" : ""));
        }
        if (review.Skipped.Length > 0) ImGui.TextUnformatted("Outside Auto-Gather");
        foreach (var item in review.Skipped)
        {
            DrawOrganizerItemName(item.ItemId, item.Name);
            ImGui.SameLine();
            ImGui.TextUnformatted($"× {item.Quantity:N0}");
        }
    }
}
