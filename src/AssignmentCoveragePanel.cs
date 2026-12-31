using Dalamud.Bindings.ImGui;
namespace EquinoxCompanion;
public sealed partial class Plugin
{
    private AssignmentCoverageResult? assignmentCoverage;
    private ulong assignmentCoverageCharacter;
    private bool assignmentCoverageDirty=true;
    private (uint Item,string Label)[] assignmentCoverageDetails=[];
    private Dictionary<ulong,ChestStack[]> assignmentCoverageStock=[];
    private int assignmentCoverageRevision;
    private unsafe void DrawAssignmentCoverage(ulong[] owners,Dictionary<ulong,string> names,List<RetainerAssignment> rows)
    {
        if(ImGui.SmallButton("Refresh assignment check"))assignmentCoverageDirty=true;
        if(ImGui.IsWindowAppearing()||assignmentCoverageCharacter!=Player.ContentId)assignmentCoverageDirty=true;
        if(assignmentCoverageDirty){
            var stock=RecordedOrganizerInventories(owners,false);
            assignmentCoverageStock=stock;assignmentCoverageRevision++;assignmentRecommendation=null;
            assignmentCoverage=AssignmentCoverage.Check(owners,stock,rows,config.RetrievalPresets,OrganizeCategory);
            assignmentCoverageCharacter=Player.ContentId;assignmentCoverageDirty=false;
            var categoryNames=StorageGroups().SelectMany(g=>g.Categories).ToDictionary(c=>c.Id,c=>c.Name);
            var lines=new List<(uint Item,string Label)>();
            foreach(var group in assignmentCoverage.Missing.GroupBy(x=>x.Category)){
                lines.Add((0,categoryNames.GetValueOrDefault(group.Key,"Category "+group.Key)+$" · {group.Count()} item types · {group.Sum(x=>x.Slots)} slots"));
                foreach(var item in group)lines.Add((item.Item,MyInventoryName(item.Item)+$" ×{item.Quantity:N0} · "+
                    string.Join(", ",item.Retainers.Select(id=>names.GetValueOrDefault(id,id.ToString())))));
            }
            assignmentCoverageDetails=lines.ToArray();
        }
        var check=assignmentCoverage!;
        ImGui.TextWrapped($"{check.Missing.Select(x=>x.Category).Distinct().Count()} categories · {check.Missing.Length} item types without homes · {check.Missing.Sum(x=>x.Slots)} slots");
        if(ImGui.IsItemHovered()){
            ImGui.BeginTooltip();ImGui.PushTextWrapPos(ImGui.GetFontSize()*38);
            var groups=check.Missing.GroupBy(x=>x.Category).ToArray();
            ImGui.TextUnformatted("No assigned home:");
            foreach(var group in groups){
                var label=StorageGroups().SelectMany(g=>g.Categories).FirstOrDefault(c=>c.Id==group.Key)?.Name??("Category "+group.Key);
                ImGui.TextUnformatted(label+$" · {group.Count()} item types · {group.Sum(x=>x.Slots)} slots");
                foreach(var x in group.Take(4))DrawItemLine(x.Item,MyInventoryName(x.Item),preview:false);
                if(group.Count()>4)ImGui.TextDisabled("…");
            }
            ImGui.TextWrapped("Expand Missing assignment details below for every item and its retainer. Based on recorded inventories; Refresh rechecks without moving items.");
            ImGui.PopTextWrapPos();ImGui.EndTooltip();
        }
        ImGui.TextDisabled($"Recorded inventories checked: {check.CheckedRetainers}/{check.TotalRetainers} · {check.MisplacedSlots} slots outside assigned homes");
        if(check.CheckedRetainers<check.TotalRetainers)ImGui.TextWrapped("Incomplete check: open the bell and missing retainer inventories, then Refresh.");
        if(!config.UseRetainerAssignments.Contains(Player.ContentId))ImGui.TextDisabled("Assignments are currently disabled.");
        if(ImGui.TreeNode("Missing assignment details")){
            ImGui.BeginChild("assignmentMissingDetails",new System.Numerics.Vector2(0,ImGui.GetTextLineHeightWithSpacing()*9),true);
            ImGui.TextWrapped("Recorded retainer stock · independent of the current transfer plan");
            SameLineIfFits(32);
            WorkshopInfoHint("The current transfer plan and filters don't limit this check. Specific items and saved-plan items still count as assigned. HQ and NQ share one item type. Each occupied stack counts as one slot. Missing inventories are unknown.");
            if(assignmentCoverageDetails.Length==0)ImGui.TextWrapped("No unassigned items in the checked records.");
            foreach(var (item,label) in assignmentCoverageDetails){
                if(item==0){ImGui.Separator();ImGui.TextWrapped(label);}
                else DrawItemLine(item,label);
            }
            ImGui.EndChild();ImGui.TreePop();
        }
        DrawAssignmentSetups(owners,names,rows);
        ImGui.Separator();
    }
}
