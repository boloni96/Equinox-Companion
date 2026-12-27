using Dalamud.Bindings.ImGui;
namespace EquinoxCompanion;
public sealed partial class Plugin
{
    private bool chestCrystals;
    private int chestCrystalFamily,chestCrystalElement,chestCrystalAmount=9999;
    private (int Family,int Element) crystalIconFilter=(-1,-1);
    private uint[] crystalIconIds=[];
    private void DrawChestSelection()
    {
        ImGui.SetNextItemWidth(-1);
        if(ImGui.BeginCombo("##ChestSelection",chestCrystals?"Crystals · no plan":retrievalName)){
            DrawChestPlanChoices();
            ImGui.EndCombo();
        }
        MarketHelp("Crystals works directly without a saved plan. Other lists use the current Organizer quantities and settings.");
    }
    private void DrawChestPlanChoices()
    {
        DrawSavedPlanSearch();
        if(string.IsNullOrWhiteSpace(planNameSearch)){
            if(ImGui.Selectable("Crystals · no plan",chestCrystals))chestCrystals=true;
            if(ImGui.Selectable("Current list · "+retrievalName,!chestCrystals))chestCrystals=false;
        }
        var plans=MatchingSavedPlans();
        foreach(var plan in plans){DrawPlanIcons(plan);if(ImGui.Selectable(plan.Name,!chestCrystals&&retrievalEditingPreset==plan.Name)){SelectRetrievalPreset(plan);chestCrystals=false;}DrawRetrievalPresetContents(plan);}
        if(plans.Length==0)ImGui.TextDisabled("No matching saved plans.");
    }
    private void DrawChestCrystalOptions()
    {
        if(ImGui.BeginTable("CrystalControls", 2, ImGuiTableFlags.SizingFixedFit)){
            ImGui.TableNextRow();ImGui.TableNextColumn();ImGui.SetNextItemWidth(ImGui.GetFontSize()*10);ImGui.Combo("##CrystalFamily",ref chestCrystalFamily,"All crystals\0Shards\0Crystals\0Clusters\0");
            ImGui.TableNextColumn();ImGui.SetNextItemWidth(ImGui.GetFontSize()*10);ImGui.Combo("##CrystalElement",ref chestCrystalElement,"All elements\0Fire\0Ice\0Wind\0Earth\0Lightning\0Water\0");
            ImGui.TableNextRow();ImGui.TableNextColumn();ImGui.SetNextItemWidth(ImGui.GetFontSize()*7);ImGui.InputInt("##CrystalQuantity",ref chestCrystalAmount,0,0);chestCrystalAmount=Math.Clamp(chestCrystalAmount,1,9999);MarketHelp("Withdraw this many more of each selected type, limited by stock and the 9,999 carrying cap.");
            ImGui.TableNextColumn();DrawChestKeepControl();ImGui.EndTable();
        }
        if(crystalIconFilter!=(chestCrystalFamily,chestCrystalElement)){
            crystalIconFilter=(chestCrystalFamily,chestCrystalElement);
            crystalIconIds=CrystalTransferSelection.Items(chestCrystalFamily,chestCrystalElement);
        }
        if(ImGui.TreeNode($"Selected crystals · {crystalIconIds.Length}###CrystalItemPreview")){
            foreach(var item in crystalIconIds)DrawItemLine(item,SearchItemName(item));
            ImGui.TreePop();
        }
        ImGui.TextDisabled("Withdraw: quantity each · Entrust: all above Keep");
    }
    private void DrawChestKeepControl()
    {
        ImGui.SetNextItemWidth(-1);if(ImGui.InputInt("##ChestKeep",ref chestKeep,0,0)){chestKeep=Math.Clamp(chestKeep,0,RetainerRetrieval.MaxQuantity);config.StorageKeepInBags=chestKeep;SaveConfiguration();}
        MarketHelp("Keep in bags: crystal entrust and duplicate deposits leave this amount of each type. Saved until you change it.");
    }
}
