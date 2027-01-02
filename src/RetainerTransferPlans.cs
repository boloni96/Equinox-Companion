using Dalamud.Bindings.ImGui;
namespace EquinoxCompanion;
public sealed partial class Plugin
{
    private void DrawMissingEntrustAssignments(ulong destination)
    {
        if(destination==StorageAutoRouting.AllRetainers&&config.UseRetainerAssignments.Contains(Player.ContentId)&&!StorageAssignments.HasSelections(config.RetainerAssignments.GetValueOrDefault(Player.ContentId)??[],config.RetrievalPresets))
            ImGui.TextWrapped("This character has no assignments. Choose a retainer, add assignments, or turn off Use assignments.");
    }
    private bool DrawEntrustDestination(string label)
    {
        var names=retrievalKnownRetainers.GetValueOrDefault(Player.ContentId)??new Dictionary<ulong,string>();
        var assigned=config.UseRetainerAssignments.Contains(Player.ContentId);
        var all=retrievalSendTo==StorageAutoRouting.AllRetainers;var changed=false;
        if(ImGui.BeginCombo(label,all?(assigned?"Assignments":"All retainers"):names.GetValueOrDefault(retrievalSendTo,"Choose destination"))){
            if(ImGui.Selectable("Assignments · this character",all&&assigned)){
                retrievalSendTo=StorageAutoRouting.AllRetainers;config.UseRetainerAssignments.Add(Player.ContentId);changed=true;
            }
            if(ImGui.Selectable("All retainers",all&&!assigned)){
                retrievalSendTo=StorageAutoRouting.AllRetainers;config.UseRetainerAssignments.Remove(Player.ContentId);changed=true;
            }
            foreach(var row in names)if(ImGui.Selectable(row.Value+"##send"+row.Key,retrievalSendTo==row.Key)){retrievalSendTo=row.Key;changed=true;}
            ImGui.EndCombo();
        }
        MarketHelp("Entrust fills matching stacks across eligible retainers before using empty slots. HQ and NQ stay separate. Assignments uses this character’s saved items, plans and categories and leaves unassigned items in bags. Choosing a named retainer sends only to that retainer. Keep amounts and protection rules still apply.");
        DrawMissingEntrustAssignments(retrievalSendTo);
        if(changed){SaveConfiguration();InvalidateOrganizePreview();if(retrievalEditingPreset!=null)RetrievalTry(SaveRetrievalPreset);}
        return changed;
    }
    private void DrawRetrievalSendControls(bool inline=false)
    {
        if(!inline&&!ImGui.CollapsingHeader("Entrust this plan"))return;
        ImGui.SetNextItemWidth(200);DrawEntrustDestination("To retainer");ImGui.SameLine();DrawAssignmentEditor();
        var entries=VisibleTransferRows();
        ImGui.TextDisabled($"{entries.Length} listed items · assignments choose destinations only");
        if(entries.Length>0&&ImGui.TreeNode("Show plan items")){
            var height=ImGui.GetTextLineHeightWithSpacing();
            ImGui.BeginChild("EntrustPlanItems",new(0,height*Math.Min(8,entries.Length)),false);
            var clip=ImGui.ImGuiListClipper();clip.Begin(entries.Length,height);
            while(clip.Step())for(var i=clip.DisplayStart;i<clip.DisplayEnd;i++){
                var e=entries[i];
                DrawItemRowIcon(e.ItemId,retrievalQuality==RetrievalQuality.HqOnly,compact:true);
                ImGui.TextUnformatted(e.Name+(retrievalEntrust?.Protected.Contains(e.ItemId)==true?" · protected":""));
            }
            clip.End();clip.Destroy();ImGui.EndChild();ImGui.TreePop();
        }
        if(ImGui.Button("Entrust plan"))SendRetrievalList(false);
    }
}
