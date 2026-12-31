using Dalamud.Bindings.ImGui;
using System.Numerics;

namespace EquinoxCompanion;

public sealed partial class Plugin
{
    // A paired edit while the preview is open must not cause a disabled
    // retainer to inherit the checkmark of a previously enabled order.
    private readonly HashSet<(string Key,VentureOrder Order)> levelToQuickKeys=[];
    private void DrawLevelToQuick(SharedPerson person,bool own,SharedCharacter[] selected,VentureDirectory directory)
    {
        const string title="Level to 10 → Quick Exploration";
        const string button="Level to 10 → Quick…";
        SameLineIfFits(ButtonWidth(button));
        ImGui.BeginDisabled(!own || VentureBusy || selected.Length==0);
        bool opened=ImGui.SmallButton(button);
        if(opened)
        {
            levelToQuickKeys.Clear();
            ImGui.OpenPopup(title);
        }
        ImGui.EndDisabled();
        MarketHelp("Review Level up and Quick Exploration orders on selected characters. Only eligible, already enabled retainers are checked by default.");
        if(!BeginVenturePopup(title,36))return;
        try
        {
            var ready=new List<(SharedCharacter Character,string Key,VentureRetainer Row,VentureOrder Current,VentureQuickChoice Choice)>();
            var skipped=new List<string>();
            int capped=0,checks=0,held=0,noClass=0;
            foreach(var c in selected)
            {
                var classes=new HashSet<int>();
                int blocked=0;
                foreach(var profile in directory.For(c.Id))
                {
                    var row=profile.Row;
                    var key=VK(c.Id,row);
                    var order=VOrder(key);
                    // Include orders already pointing at Quick as well as
                    // Level orders, even if the switch is already configured.
                    if(!VentureLevelPreparation.ShowQuickOrder(order))continue;
                    var choice=QuickFor(c,profile);
                    switch(choice)
                    {
                        case VentureQuickChoice.Train:
                        case VentureQuickChoice.Ready:
                            ready.Add((c,key,row,order,choice));
                            if(opened && order.Enabled)levelToQuickKeys.Add((key,order));
                            break;
                        case VentureQuickChoice.OwnerCap:classes.Add(row.Job);blocked++;break;
                        case VentureQuickChoice.CheckBell:checks++;break;
                        case VentureQuickChoice.OnHold:held++;break;
                        case VentureQuickChoice.NoClass:noClass++;break;
                    }
                }
                if(blocked==0)continue;
                capped+=blocked;
                skipped.Add($"{c.Name} · {blocked} waiting for "+string.Join(", ",classes.Select(VentureJob))+" Lv 10");
            }
            int trainees=ready.Count(item=>item.Choice==VentureQuickChoice.Train);
            ImGui.TextColored(SupplyBlue,$"{trainees} train to Lv 10 · {ready.Count-trainees} Quick next · {capped+checks+held+noClass} skipped");
            SameLineIfFits(32);
            WorkshopInfoHint("Checked retainers below level 10 train before Quick Exploration. Active trips and skipped assignments stay unchanged.");
            if(capped>0 && ImGui.TreeNode($"{capped} need a higher level on their owner###owner-cap"))
            {
                foreach(var line in skipped)ImGui.TextWrapped(line);
                ImGui.TreePop();
            }
            if(checks+held+noClass>0)ImGui.TextWrapped($"{checks} need a bell scan · {held} on hold · {noClass} missing a class");
            if(ready.Count==0)ImGui.TextWrapped("No eligible Level up or Quick orders. To change other assignments, choose Quick Exploration under Bulk actions.");
            else
            {
                int enabled=ready.Count(item=>item.Current.Enabled);
                if(ImGui.SmallButton($"Select enabled ({enabled})"))
                {
                    levelToQuickKeys.Clear();
                    foreach(var item in ready)if(item.Current.Enabled)levelToQuickKeys.Add((item.Key,item.Current));
                }
                SameLineIfFits(ButtonWidth($"Select all eligible ({ready.Count})"));
                if(ImGui.SmallButton($"Select all eligible ({ready.Count})"))
                    foreach(var item in ready)levelToQuickKeys.Add((item.Key,item.Current));
                if(ImGui.BeginChild("##level-choices",new Vector2(0,ImGui.GetFrameHeightWithSpacing()*Math.Min(9,ready.Count)+6)))
                {
                    foreach(var item in ready)
                    {
                        var selection=(item.Key,item.Current);
                        bool include=levelToQuickKeys.Contains(selection);
                        string action=item.Choice==VentureQuickChoice.Train?"Level → Quick":"Quick next";
                        if(item.Current.Enabled && (item.Choice==VentureQuickChoice.Train?
                            item.Current is {Mode:VentureMode.Level,QuickAtTen:true}:item.Current.Mode==VentureMode.Quick))
                            action+=" · already set";
                        string status=item.Current.Enabled?"On":"Off";
                        if(VenturePopupCheck("level-"+item.Key,$"{status} · {item.Character.Name} · {VentureLabel(item.Row)} · {action}",ref include))
                        {
                            if(include)levelToQuickKeys.Add(selection);
                            else levelToQuickKeys.Remove(selection);
                        }
                    }
                }
                ImGui.EndChild();
            }
            var chosen=ready.Where(item=>levelToQuickKeys.Contains((item.Key,item.Current))).ToArray();
            ImGui.TextColored(SupplyBlue,$"{chosen.Length} of {ready.Count} eligible selected");
            int turningOn=chosen.Count(item=>!item.Current.Enabled);
            if(turningOn>0)ImGui.TextColored(SupplyOrange,$"This will enable {turningOn} currently disabled orders.");
            ImGui.TextWrapped("Always ON can run enabled orders. Start checks all due orders on these characters using your usual gear and Venture settings.");
            ImGui.BeginDisabled(!own || VentureBusy || chosen.Length==0);
            bool apply=ImGui.Button($"Apply ({chosen.Length})");
            SameLineIfFits(ButtonWidth("Apply & start"));
            bool start=ImGui.Button("Apply & start");
            ImGui.EndDisabled();
            if((apply || start) && own && !VentureBusy && chosen.Length>0)
            {
                foreach(var item in chosen)
                {
                    var next=VentureLevelPreparation.AssignQuick(item.Current,true,item.Choice);
                    if(next!=item.Current)VentureSet("o/"+item.Key,next);
                }
                if(start)RequestVentures(person,chosen.Select(item=>item.Character).DistinctBy(c=>c.Id));
                ImGui.CloseCurrentPopup();
            }
            SameLineIfFits(ButtonWidth("Cancel"));
            if(ImGui.Button("Cancel"))ImGui.CloseCurrentPopup();
        }
        finally{EndVenturePopup();}
    }
}
