using Dalamud.Bindings.ImGui;
using System.Numerics;

namespace EquinoxCompanion;

public sealed partial class Plugin
{
    private readonly HashSet<string> levelToQuickKeys=[];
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
        MarketHelp("Select characters, then review their disabled Level up orders. Retainers keep their assigned classes.");
        if(!BeginVenturePopup(title,36))return;
        try
        {
            var ready=new List<(SharedCharacter Character,string Key,VentureRetainer Row,VentureOrder Next)>();
            var skipped=new List<string>();
            int capped=0,checks=0,held=0;
            foreach(var c in selected)
            {
                var owner=VS.Owners.GetValueOrDefault(c.Id);
                bool hold=VS.Review.Contains(c.Id) || VS.VentureQuestNeeded.Contains(c.Id) || VS.BellResults.ContainsKey(c.Id);
                var classes=new HashSet<int>();
                int blocked=0;
                foreach(var profile in directory.For(c.Id))
                {
                    var row=profile.Row;
                    var key=VK(c.Id,row);
                    var order=VOrder(key);
                    switch(VentureLevelPreparation.Inspect(profile,order,owner,hold))
                    {
                        case LevelPreparation.Ready:
                            ready.Add((c,key,row,VentureLevelPreparation.Enable(profile,order,owner,hold)));
                            if(opened)levelToQuickKeys.Add(key);
                            break;
                        case LevelPreparation.OwnerCap:
                            classes.Add(row.Job);blocked++;break;
                        case LevelPreparation.CheckBell:checks++;break;
                        case LevelPreparation.OnHold:held++;break;
                    }
                }
                if(blocked==0)continue;
                capped+=blocked;
                skipped.Add($"{c.Name} · {blocked} waiting for "+string.Join(", ",classes.Select(VentureJob))+" Lv 10");
            }
            ImGui.TextWrapped("Only disabled Level up orders on selected characters are shown. Classes and existing enabled orders stay unchanged.");
            if(capped>0 && ImGui.TreeNode($"{capped} need a higher level on their owner###owner-cap"))
            {
                foreach(var line in skipped)ImGui.TextWrapped(line);
                ImGui.TreePop();
            }
            if(checks+held>0)ImGui.TextColored(SupplyOrange,$"Skipped · {checks} need a bell scan · {held} on hold");
            if(ready.Count==0)ImGui.TextWrapped("No eligible orders. Scan at a bell if retainer or character levels have changed.");
            else
            {
                if(ImGui.BeginChild("##level-choices",new Vector2(0,ImGui.GetFrameHeightWithSpacing()*Math.Min(9,ready.Count)+6)))
                {
                    foreach(var item in ready)
                    {
                        bool include=levelToQuickKeys.Contains(item.Key);
                        string action=item.Next.QuickAtTen?"Level up":"Quick now";
                        if(VenturePopupCheck("level-"+item.Key,$"{item.Character.Name} · {VentureLabel(item.Row)} · {action}",ref include))
                        {
                            if(include)levelToQuickKeys.Add(item.Key);
                            else levelToQuickKeys.Remove(item.Key);
                        }
                    }
                }
                ImGui.EndChild();
            }
            var chosen=ready.Where(item=>levelToQuickKeys.Contains(item.Key)).ToArray();
            int training=chosen.Count(item=>item.Next.QuickAtTen);
            ImGui.TextColored(SupplyBlue,$"{training} level first · {chosen.Length-training} Quick now");
            ImGui.TextWrapped("Always ON can run enabled orders. Start checks all due orders on these characters using your usual gear and Venture settings.");
            ImGui.BeginDisabled(!own || VentureBusy || chosen.Length==0);
            bool start=ImGui.Button($"Enable & start ({chosen.Length})");
            SameLineIfFits(ButtonWidth("Enable only"));
            bool enable=ImGui.Button("Enable only");
            ImGui.EndDisabled();
            if((enable || start) && own && !VentureBusy && chosen.Length>0)
            {
                foreach(var item in chosen)VentureSet("o/"+item.Key,item.Next);
                if(start)RequestVentures(person,chosen.Select(item=>item.Character));
                ImGui.CloseCurrentPopup();
            }
            SameLineIfFits(ButtonWidth("Cancel"));
            if(ImGui.Button("Cancel"))ImGui.CloseCurrentPopup();
        }
        finally{EndVenturePopup();}
    }
}
