using Dalamud.Bindings.ImGui;
using System.Numerics;
using Dalamud.Game.ClientState.Conditions;
using FFXIVClientStructs.FFXIV.Client.Game.Control;
namespace EquinoxCompanion;

public sealed partial class Plugin
{
    private Action? pendingStorageAtBell;
    private CraftingWithdrawal.BellPlan? pendingBellPlan;
    private bool storageBellHandoff;
    private RetrievalPreset? craftingWithdrawalPrevious;
    private string? craftingWithdrawalPreviousEditing;
    private bool craftingWithdrawalPending, craftingWithdrawalPrepared, craftingWithdrawalSelected, craftingWithdrawalRequireRecipe;
    private ulong craftingWithdrawalCharacter;
    private uint craftingWithdrawalWorld;
    private DateTimeOffset craftingWithdrawalDeadline, craftingWithdrawalBellAt;
    private DateTimeOffset craftingBellNoticeNext;
    private VentureBellResult craftingBellNotice;
    private ulong craftingBellId;
    private uint craftingBellTerritory;

    private void OpenCraftingWithdrawal(uint itemId, bool rawMaterials)
    {
        if (!RequireOptionalTool("Equinox Organizer")) return;
        if (craftingWithdrawalPending || retrievalRun.Running || organizeRunning || chestRunning || retainerGilRunning)
        {
            PrintEquinox("Finish or stop the current storage operation before choosing another recipe.");
            return;
        }
        // Opening a recipe must not edit the user's saved Entrust/crafting plan.
        // Keep the first draft until explicitly restored, even after another click.
        if (craftingWithdrawalPrevious == null)
        {
            craftingWithdrawalPrevious = new(retrievalName, retrievalItems.ToArray(),
                retrievalMultiplier, retrievalIncludesSubcrafts, Mode: retrievalMode,
                RecipeChoices: new(retrievalRecipeOverrides), Quality: retrievalQuality,
                DestinationRetainer: retrievalSendTo, SendCategories: retrievalSendCategories.ToArray(),
                CategoryWithdrawQuantity: retrievalCategoryWithdraw, CategoryKeepQuantity: retrievalCategoryKeep,
                FilterPlanCategories: retrievalFilterCategories, Entrust: retrievalEntrust);
            linkedPrevious = linkedSelected;
            craftingWithdrawalPreviousEditing = retrievalEditingPreset;
        }
        SelectRetrievalPreset(CraftingWithdrawal.Create(itemId, SearchItemName(itemId), rawMaterials));
        retrievalEditingPreset = null;
        retrievalError = "";
        retrievalExportSteps = [];
        OpenRetriever();
        retrievalSubtract = true;
        QueueCraftingWithdrawal(false, true);
    }

    private static bool AtActiveRetainerBell() => Conditions[ConditionFlag.OccupiedSummoningBell] && RetainerToolsContext();

    private void QueueCraftingWithdrawal(bool selected, bool requireRecipe = false, CraftingWithdrawal.BellPlan? plan = null)
    {
        pendingBellPlan = plan;
        pendingStorageAtBell=null;craftingWithdrawalPending = true; craftingWithdrawalPrepared = false;
        craftingWithdrawalSelected = selected; craftingWithdrawalRequireRecipe = requireRecipe;
        craftingWithdrawalCharacter = Player.ContentId; craftingWithdrawalWorld = Player.CurrentWorld.RowId;
        craftingWithdrawalDeadline = DateTimeOffset.UtcNow.AddSeconds(30); craftingWithdrawalBellAt = default;
        craftingBellNoticeNext=default;craftingBellNotice=VentureBellResult.Unknown;
        craftingBellId=0;craftingBellTerritory=Client.TerritoryType;
    }

    private void CancelCraftingWithdrawal(string message)
    {
        if (!craftingWithdrawalPending) return;
        craftingWithdrawalPending = false;pendingStorageAtBell=null;pendingBellPlan=null;
        if (workshopWithdrawalPending)
            workshopWithdrawalError = message.Length > 0 ? message : "The pending retainer transfer was cancelled.";
        retrievalPort.Release();
        if (message.Length > 0) { retrievalError = message; PrintEquinox(message); }
    }

    private unsafe void TickCraftingWithdrawal(DateTimeOffset now)
    {
        if (!craftingWithdrawalPending) return;
        try
        {
            if (!config.EnableRetriever) throw new InvalidOperationException("Transfer cancelled. Organizer is disabled.");
            if (!Player.IsLoaded) throw new InvalidOperationException("Transfer cancelled. The character is no longer loaded.");
            string? conflict = sellerRun.Running ? "Seller" : TraderRunning ? "Gil & Item Trader" :
                organizeRunning ? "Another Organizer operation" : chestRunning ? "A chest transfer" :
                retainerGilRunning ? "A retainer gil transfer" : null;
            var blocker = CraftingWithdrawal.BellBlocker(craftingWithdrawalCharacter, craftingWithdrawalWorld,
                Player.ContentId, Player.CurrentWorld.RowId, Player.HomeWorld.RowId, Conditions[ConditionFlag.InCombat],
                Conditions[ConditionFlag.BetweenAreas] || Conditions[ConditionFlag.BetweenAreas51], HelperInCutscene(), conflict);
            if (blocker != null) throw new InvalidOperationException("Transfer cancelled. " + blocker);
            if (now >= craftingWithdrawalDeadline) throw new InvalidOperationException("Could not open the summoning bell in time. Move within reach and try the transfer again.");
            if (retrievalCatalogTask?.IsCompleted == true) { retrievalCatalog = retrievalCatalogTask.GetAwaiter().GetResult(); retrievalCatalogTask = null; }
            if (retrievalCatalog == null) return;
            if (!craftingWithdrawalPrepared)
            {
                if (craftingWithdrawalRequireRecipe && retrievalItems.Any(x => !retrievalCatalog.Recipes.ContainsKey(x.ItemId) && !retrievalCatalog.WorkshopByItem.ContainsKey(x.ItemId)))
                    throw new InvalidOperationException("No crafting recipe is available for this item. Select the recipe result in the crafting log.");
                PreviewRetrieval(craftingWithdrawalSelected);
                if (retrievalPlan.Length == 0) throw new InvalidOperationException("Choose at least one item.");
                if (retrievalPreview.All(x => x.Need == 0))
                {
                    if(workshopWithdrawalPending && workshopReceipt.Retries>0 && retrievalSubtract &&
                        workshopWithdrawalTargets.All(e=>RetrievalHeld(e.Key,workshopWithdrawalActiveQuality)>=e.Value)){
                        craftingWithdrawalPending=false;pendingBellPlan=null;retrievalPort.Release();return;
                    }
                    CancelCraftingWithdrawal("You already have the required materials in your bags."); return;
                }
                pendingBellPlan ??= new(retrievalPlan, retrievalQuality, retrievalSubtract, retrievalTransferAll, RetrievalTradeFilter);
                craftingWithdrawalPrepared = true;
            }
            if (!retrievalPort.Prepare()) return;
            if (SellerAddon("RetainerList") != null)
            {
                // The native list and occupied flag can arrive on different frames.
                if (craftingWithdrawalBellAt == default) craftingWithdrawalBellAt = now;
                if (!AtActiveRetainerBell() || ReadSellerRetainers().Length == 0) return;
                craftingWithdrawalPending = false;
                var expected = pendingBellPlan;
                pendingBellPlan = null;
                if(pendingStorageAtBell is {} storage){
                    pendingStorageAtBell=null;storageBellHandoff=true;
                    try{storage();}finally{storageBellHandoff=false;if(!organizeRunning)retrievalPort.Release();}
                }else{
                    StartCheckedRetrieval(craftingWithdrawalSelected, expected);
                    if(!retrievalRun.Running){
                        retrievalPort.Release();
                        if(workshopWithdrawalPending && retrievalError.Length > 0)workshopWithdrawalError=retrievalError;
                        else if(retrievalError.Length > 0)PrintEquinox("Transfer cancelled. "+retrievalError);
                    }
                }
                return;
            }
            if (craftingWithdrawalBellAt != default)
            {
                // Only advance known, speakerless pages at the bell opened by this request.
                // A manually closed list is never reopened.
                if (now>=craftingBellNoticeNext && AtSummoningBell &&
                    VentureBellPolicy.MatchesVisit(craftingWithdrawalCharacter,Player.ContentId,
                        craftingBellTerritory,Client.TerritoryType,craftingBellId,true,false) &&
                    BellNoticeComplete(now,ref craftingBellNotice,ref craftingBellNoticeNext))
                    CancelCraftingWithdrawal(VentureBellPolicy.Label(craftingBellNotice));
                return;
            }
            var player = Objects.LocalPlayer;
            if (player == null) throw new InvalidOperationException("Your character is not ready.");
            var bell = Objects.Where(x => x.ObjectKind == Dalamud.Game.ClientState.Objects.Enums.ObjectKind.EventObj && x.IsTargetable && Vector3.Distance(x.Position, player.Position) <= 4.5f &&
                string.Equals(DataManager.GetExcelSheet<Lumina.Excel.Sheets.EObjName>(Dalamud.Game.ClientLanguage.English).GetRowOrDefault(x.BaseId)?.Singular.ToString(), "summoning bell", StringComparison.OrdinalIgnoreCase))
                .OrderBy(x => Vector3.DistanceSquared(x.Position, player.Position)).FirstOrDefault();
            if (bell == null) throw new InvalidOperationException("No summoning bell within reach. Move closer, then click Withdraw again.");
            CloseSellerAddon("RecipeNote");
            craftingBellId=bell.GameObjectId;
            TargetSystem.Instance()->InteractWithObject((FFXIVClientStructs.FFXIV.Client.Game.Object.GameObject*)bell.Address, false);
            craftingWithdrawalBellAt = now;
        }
        catch (RetrievalRecipeChoiceException e) { CancelCraftingWithdrawal(e.Message); retrievalRecipeChoice = e.ItemId; }
        catch (Exception e) { CancelCraftingWithdrawal(e.Message); }
    }

    private void DrawCraftingWithdrawalRestore()
    {
        if (craftingWithdrawalPending)
        {
            ImGui.TextUnformatted("Preparing transfer / opening nearby bell…");
            ImGui.SameLine(); if (ImGui.SmallButton("Cancel transfer")) CancelCraftingWithdrawal("Transfer cancelled.");
            return;
        }
        if (craftingWithdrawalPrevious == null) return;
        ImGui.BeginDisabled(retrievalRun.Running||organizeRunning||chestRunning||retainerGilRunning);
        if (ImGui.SmallButton("Restore previous list"))
        {
            SelectRetrievalPreset(craftingWithdrawalPrevious, linkedPrevious);
            linkedPrevious = null;
            retrievalEditingPreset = craftingWithdrawalPreviousEditing;
            craftingWithdrawalPrevious = null;
            craftingWithdrawalPreviousEditing = null;
            retrievalError = "";
        }
        ImGui.EndDisabled();
        if (ImGui.IsItemHovered()) ImGui.SetTooltip("Restore the list you were working on before opening this temporary selection. Saved presets are unchanged.");
    }
}
