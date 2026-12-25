using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Colors;
using P=EquinoxCompanion.SubmarineProgression;

namespace EquinoxCompanion;

public sealed partial class Plugin
{
    private string SpareSourceText()=>config.RestockSubmarinesFromChest
        ?"Bags first. Borrow missing normal spares from the FC chest and return them after the swap."
        :"Bags only. Enable FC chest restocking to borrow temporary parts.";

    private void DrawSpareStatus(string fc)
    {
        if(config.MissingVoyageSpares.GetValueOrDefault(fc) is {Length:>0} missing)
            ImGui.TextWrapped(SpareRequest(missing));
        foreach(var loan in Loans(fc).ToArray()){
            string part=SearchItemName(loan.Item);
            ImGui.TextColored(ImGuiColors.ParsedGold,$"Return pending · {part} · FC tab {loan.Page-19999} · {loan.State}");
            if(!Player.IsLoaded || loan.Operator!=Player.ContentId || Player.CurrentWorld.RowId!=loan.World ||
                FrameCompany().ToString()!=fc){
                ImGui.TextWrapped("Resume on the character who borrowed this part.");continue;
            }
            if(fleetRun!=null || config.PendingVoyageExchanges.ContainsKey(fc) || !FleetBagsLoaded() ||
                StorageOperationsPending() || chestRunning || workshopRunning)continue;
            int count=WeeklyHeld(loan.Part);
            if(count==1 && loan.State=="held"){
                ImGui.TextWrapped("Leave room on the original FC tab and resume Auto Submarines.");continue;
            }
            ImGui.TextWrapped("The last transfer is uncertain. Check the FC tab and your bags before confirming.");
            ImGui.PushID("confirmLoan"+loan.Item);
            if(count==1 && ImGui.SmallButton("I verified the borrowed part in my bags")){
                var ledger=Loans(fc);
                ledger[ledger.IndexOf(loan)]=loan with{State="held"};
                SaveConfiguration();
            }
            if(count==0 && ImGui.SmallButton("I verified it is back in the FC chest")){
                var ledger=Loans(fc);
                ledger.Remove(loan);
                if(ledger.Count==0)config.VoyageSpareLoans.Remove(fc);
                SaveConfiguration();
            }
            if(count>1)ImGui.TextWrapped("Multiple copies in bags. Return the loan manually and check the original FC tab.");
            ImGui.PopID();
        }
    }

    private void DrawSpareRequests(WorkshopQueueSave q)
    {
        if(config.MissingVoyageSpares.Count==0 || !Player.IsLoaded || q.Character!=Player.ContentId)return;
        string fc=FrameCompany().ToString();
        if(config.MissingVoyageSpares.GetValueOrDefault(fc) is not {Length:>0} missing ||
            Handoff(fc) is not {Weekly:true,ShareParts:true})return;
        var needed=missing.Where(id=>id is >=1 and <=4).Distinct().ToArray();
        if(needed.Length==0 || !FleetBagsLoaded())return;
        ImGui.TextWrapped("2+2 · Last workshop check · "+SpareNames(needed));
        var ids=needed.Where(id=>WeeklyHeld(id)==0).Select(WeeklyItem).ToArray();
        var outstanding=P.Outstanding(ids,new Dictionary<uint,int>(),q.Items.Select(e=>(e.ItemId,e.Quantity)),q.Completed);
        if(outstanding.Count==0){
            ImGui.TextDisabled("Spare parts in bags or already queued. The next rotation checks stock again.");return;
        }
        ImGui.TextWrapped("Craft one of each missing part, or put a compatible spare in the FC chest.");
        ImGui.BeginDisabled(WorkshopUiBusy || retrievalCatalog==null || fleetRun!=null);
        if(ImGui.SmallButton($"Queue missing 2+2 spares ({outstanding.Count})"))
            RetrievalTry(()=>AddWorkshopProjects(outstanding.Keys.Select(id=>new RetrievalEntry(id,SearchItemName(id),1)).ToArray()));
        ImGui.EndDisabled();
    }
}
