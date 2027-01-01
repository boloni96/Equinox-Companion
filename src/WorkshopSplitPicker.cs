using Dalamud.Bindings.ImGui;
using System.Numerics;

namespace EquinoxCompanion;

public sealed partial class Plugin
{
    private sealed class SplitPicker(WorkshopQueueSave queue,WorkshopWindow window,WorkshopSplitScope.Block[] groups)
    {
        internal readonly WorkshopQueueSave Queue=queue;
        internal SplitWorkshopRun? ShoppingDuring;
        internal readonly RetrievalEntry[] Source=queue.Items;
        internal readonly int Completed=queue.Completed;
        internal readonly WorkshopBatchCheckpoint? Saved=queue.BatchCheckpoint;
        internal readonly WorkshopWindow Window=window;
        internal readonly WorkshopSplitScope.Block[] Groups=groups;
        internal readonly int Ungrouped=window.Remaining.Length-groups.Sum(g=>g.Count);
        internal readonly HashSet<string> Selected=new(StringComparer.Ordinal);
        internal bool Open=true,Pause,Stop,BuyAll;
        internal string LastGrouped=>Ungrouped>0?Groups[^1].Label:"";
        internal string Notice="";
        internal WorkshopSplitScope? Choice;
        internal void First(int count)
        {
            Selected.Clear();
            foreach(var g in Groups.Take(count))Selected.Add(g.Label);
            Changed();
        }
        internal void Changed()
        {
            Notice="";
            Choice=Selected.Count==0?null:WorkshopSplitScope.Pick(Window.Remaining,Selected);
        }
    }
    private SplitPicker? splitPicker;

    private void ChooseSplitGroups(WorkshopQueueSave q,SplitWorkshopRun? active=null)
    {
        if(!Player.IsLoaded || q.Character!=Player.ContentId || !ReferenceEquals(q,WorkshopSaved()))
            throw new InvalidOperationException("Reopen Big Split on the original crafter.");
        var window=WorkshopBatchPolicy.Window(q,WeeklyItem,ReadWorkshopPhase());
        var groups=WorkshopSplitScope.Blocks(window.Remaining);
        var pick=new SplitPicker(q,window,groups){Pause=q.BatchCheckpoint?.SplitStopAfter??splitPause,ShoppingDuring=active};
        int end=Array.FindIndex(groups,g=>g.Label==q.SplitThroughGroup);
        pick.First(active!=null?1:end>=0?end+1:groups.Length);
        pick.Stop=end>=0;
        if(end<0 && !string.IsNullOrEmpty(q.SplitThroughGroup))
            pick.Notice="Your previous end group is no longer pending. Choose a new range.";
        splitPicker=pick;
    }

    // Open at the common workshop level, outside any More or batch popup.
    private void DrawSplitPicker(WorkshopQueueSave q)
    {
        const string popup="Big Split · choose batches";
        if(splitPicker is not {} pick)return;
        if(!ReferenceEquals(q,pick.Queue) || Player.ContentId!=q.Character)
        {splitPicker=null;return;}
        if(pick.Open){ImGui.OpenPopup(popup);pick.Open=false;}
        float width=ImGui.GetFontSize()*27;
        ImGui.SetNextWindowSizeConstraints(new(340,0),new(650,650));
        if(!ImGui.BeginPopup(popup)){splitPicker=null;return;}
        ImGui.PushTextWrapPos(ImGui.GetCursorPosX()+width);
        try
        {
            ImGui.TextWrapped(q.Name+" · Where Is Cheap");
            if(ImGui.RadioButton("Non-gatherable only",!pick.BuyAll)){pick.BuyAll=false;pick.Notice="";}
            WorkshopInfoHover("List materials GBR cannot gather and any required HQ shortages.");
            SameLineIfFits(ButtonWidth("Buy all missing")+ImGui.GetFrameHeight());
            if(ImGui.RadioButton("Buy all missing",pick.BuyAll)){pick.BuyAll=true;pick.Notice="";}
            WorkshopInfoHover("Include gatherable ingredients, crystals and shards for the checked groups. Frames stay in the workshop. Opens a shopping list without spending gil or changing GBR.");
            if(pick.Ungrouped>0)ImGui.TextWrapped($"{pick.Ungrouped} ungrouped projects at the end are excluded.");
            if(ImGui.SmallButton("All remaining"))pick.First(pick.Groups.Length);
            ImGui.SameLine();
            if(ImGui.SmallButton("Next group"))pick.First(1);
            ImGui.SameLine();
            if(ImGui.SmallButton("Next two"))pick.First(2);
            ImGui.SameLine();
            if(ImGui.SmallButton("Clear"))pick.First(0);
            ImGui.BeginChild("purchase-groups",new Vector2(width,ImGui.GetTextLineHeightWithSpacing()*
                Math.Clamp(pick.Groups.Length+1,3,8)),true);
            foreach(var group in pick.Groups)
            {
                bool selected=pick.Selected.Contains(group.Label);
                ImGui.PushID(group.Start);
                if(ImGui.Checkbox($"{group.Label} · {group.Count} projects",ref selected))
                {
                    if(selected)pick.Selected.Add(group.Label);else pick.Selected.Remove(group.Label);
                    pick.Changed();
                }
                ImGui.PopID();
            }
            ImGui.EndChild();
            var choice=pick.Choice;
            bool stale=!ReferenceEquals(pick.Source,q.Items) || pick.Completed!=q.Completed ||
                !ReferenceEquals(pick.Saved,q.BatchCheckpoint) || !WorkshopQueueBook.CanSwitch(q);
            bool reviewing=pick.ShoppingDuring!=null;
            bool busy=reviewing?!CanInspectSplit(pick.ShoppingDuring!):WorkshopUiBusy || workshopSplit!=null || VentureBusy;
            bool canSet=!reviewing && choice?.Prefix==true && (pick.Saved==null || pick.Saved.SplitRun || pick.Saved.SplitPreparation);
            if(choice==null)ImGui.TextWrapped("Select one or more groups.");
            else
            {
                ImGui.TextWrapped($"{choice.Labels.Length} of {pick.Groups.Length} groups · {choice.Parts.Length} projects");
                if(canSet)
                {
                    if(!choice.All)ImGui.Checkbox("Stop after the selected batches",ref pick.Stop);
                    string end=choice.RunEnd(pick.Stop,pick.LastGrouped);
                    ImGui.TextWrapped(end.Length==0?"Buy for the selection. Continue through the queue.":$"Stop after storing {end}.");
                    if(pick.Groups.Length>1)ImGui.Checkbox("Pause between groups for delivery",ref pick.Pause);
                }
                else ImGui.TextWrapped(reviewing?"Shopping only. Your active batch and stop settings stay unchanged.":
                    "Shopping only. To run a range, select consecutive groups starting with the current one.");
            }
            if(stale)ImGui.TextWrapped("The queue changed. Close and choose batches again.");
            if(busy)ImGui.TextWrapped(reviewing?"Wait for the crafter and inventory to settle.":"Finish or stop the active task before changing batches.");
            ImGui.BeginDisabled(choice==null || stale || busy);
            if(ImGui.Button(canSet?"Save + open Where Is Cheap":"Open Where Is Cheap · shopping only",new Vector2(width,0)))
                Apply(true);
            WorkshopInfoHover("Recheck this selection together against bags, stored materials and helper purchases. No automatic spending.");
            if(canSet && ImGui.Button("Save run settings only",new Vector2(width,0)))Apply(false);
            ImGui.EndDisabled();
            if(ImGui.SmallButton("Cancel"))ImGui.CloseCurrentPopup();
            if(pick.Notice.Length!=0)ImGui.TextWrapped(pick.Notice);

            void Apply(bool shop)
            {
                try
                {
                    if(choice==null || stale || busy || !ReferenceEquals(q,WorkshopSaved()) ||
                        !pick.Window.Remaining.SequenceEqual(WorkshopBatchPolicy.Window(q,WeeklyItem,ReadWorkshopPhase()).Remaining))
                        throw new InvalidOperationException("Queue changed. Choose batches again.");
                    var plan=shop?ReadSplitPurchases(q,pick.Saved?.Quality??workshopWithdrawQuality,pick.Selected,
                        includeGatherables:pick.BuyAll,shoppingOnly:!canSet):null;
                    if(canSet)
                    {
                        q.SplitThroughGroup=choice.RunEnd(pick.Stop,pick.LastGrouped);
                        splitPause=pick.Pause;
                        if(pick.Saved is {} saved)
                        {
                            saved.SplitThroughGroup=q.SplitThroughGroup;
                            saved.SplitStopAfter=pick.Pause;
                        }
                        if(!shop)splitShopping=null;
                        SaveConfiguration();
                        workshopStatus=q.SplitThroughGroup.Length==0?"Big Split · continue through the queue":
                            "Big Split · stop after "+q.SplitThroughGroup;
                    }
                    if(plan!=null && !OpenSplitShopping(q,plan))
                    {
                        pick.Notice=workshopStatus;
                        return;
                    }
                    ImGui.CloseCurrentPopup();
                }
                catch(Exception ex){pick.Notice=ex.Message;}
            }
        }
        finally{ImGui.PopTextWrapPos();ImGui.EndPopup();}
    }
}
