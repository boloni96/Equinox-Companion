using Dalamud.Bindings.ImGui;
namespace EquinoxCompanion;
public sealed partial class Plugin
{
    private uint[] ReadAutoRetainerProtection()
    {
        return EntrustSelection.ReadProtectionDirectory(Pi.ConfigFile.DirectoryName!);
    }
    private void ImportRetrievalAsNewPlan()
    {
        var imported=RetainerRetrieval.Import(retrievalPaste,ResolveRetrievalItem,ReadAutoRetainerProtection);
        SaveNewRetrievalPlan(imported);
    }
    private void SaveNewRetrievalPlan(RetrievalPreset imported)
    {
        var current=new RetrievalPreset(retrievalName,retrievalItems.ToArray(),retrievalMultiplier,retrievalIncludesSubcrafts,Mode:retrievalMode,RecipeChoices:new(retrievalRecipeOverrides),Quality:retrievalQuality,DestinationRetainer:retrievalSendTo,SendCategories:retrievalSendCategories.ToArray(),CategoryWithdrawQuantity:retrievalCategoryWithdraw,CategoryKeepQuantity:retrievalCategoryKeep,FilterPlanCategories:retrievalFilterCategories,Entrust:retrievalEntrust);
        var updated=EntrustSelection.AddImportedPlan(config.RetrievalPresets,linkedSelected == null ? current : new RetrievalPreset("",[]),retrievalEditingPreset,imported);
        config.RetrievalPresets=updated.ToList();SaveConfiguration();SelectRetrievalPreset(updated[^1]);
    }

    private void DrawImportedEntrust()
    {
        var plan=retrievalEntrust!;
        if(ImGui.SmallButton("Withdraw items…")){retrievalEntrustWithdrawal=true;retrievalPreviewDirty=true;}
        MarketHelp("Withdraw listed items allowed by the category filter. Set withdrawal quantities separately from Keep in bags. Your Entrust rules remain saved.");
        ImGui.SameLine();if(ImGui.SmallButton("Entrust…"))ImGui.OpenPopup("ImportedEntrustOptions");
        MarketHelp("Entrust matching bag items and crystals above Keep in bags. HQ and NQ share that amount. Protected items stay in your bags.");
        if(ImGui.BeginPopup("ImportedEntrustOptions")){
            var q=(int)retrievalQuality;ImGui.SetNextItemWidth(160);if(ImGui.Combo("Quality",ref q,"Any quality\0NQ only\0HQ only\0")){retrievalQuality=(RetrievalQuality)q;if(retrievalEditingPreset!=null)RetrievalTry(SaveRetrievalPreset);}
            DrawRetrievalSendControls(true);ImGui.EndPopup();
        }
        if(plan.Protected.Length>0){ImGui.TextDisabled($"{plan.Protected.Length} protected items");MarketHelp("Protected items are excluded from Entrust. The imported protection snapshot is unchanged by withdrawal.");}
        DrawEditablePlanRows("EntrustSelection",VisibleTransferRows(),false);
    }
}
