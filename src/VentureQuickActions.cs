using Dalamud.Bindings.ImGui;
using System.Numerics;

namespace EquinoxCompanion;

public sealed partial class Plugin
{
    private VentureQuickChoice QuickFor(SharedCharacter c,VentureProfile profile)=>
        VentureLevelPreparation.QuickChoice(profile,VS.Owners.GetValueOrDefault(c.Id),
            VS.VentureQuestNeeded.Contains(c.Id) || VS.BellResults.ContainsKey(c.Id) || VS.Review.Contains(c.Id));

    private string QuickLabel(VentureQuickChoice choice,int job)=>choice switch
    {
        VentureQuickChoice.Ready=>"Quick Exploration next",
        VentureQuickChoice.Train=>"Level up → Quick at 10",
        VentureQuickChoice.NoClass=>"No class assigned",
        VentureQuickChoice.OwnerCap=>"Owner needs "+VentureJob(job)+" Lv 10",
        VentureQuickChoice.OnHold=>"Review Preparation",
        _=>"Check levels and timers at the bell"
    };

    private void DrawQuickActions(SharedPerson person,SharedCharacter[] members,VentureDirectory directory)
    {
        var rows=members.SelectMany(c=>directory.For(c.Id)
            .Where(p=>ventureBulkJob==0 || p.Row.Job>0 && VJobGroup(p.Row.Job)==ventureBulkJob)
            .Select(p=>(Character:c,Row:p.Row,Choice:QuickFor(c,p)))).ToArray();
        int ready=rows.Count(x=>x.Choice==VentureQuickChoice.Ready);
        int train=rows.Count(x=>x.Choice==VentureQuickChoice.Train);
        int eligible=ready+train, skipped=rows.Length-eligible;
        var summary=$"{ready} Quick next · {train} level first · {skipped} skipped";
        ImGui.TextWrapped(summary);
        if(skipped>0 && ImGui.TreeNode($"Skipped retainers ({skipped})###quick-skipped"))
        {
            if(ImGui.BeginChild("##quick-skips",new Vector2(0,ImGui.GetFrameHeightWithSpacing()*Math.Min(8,skipped)+6)))
                foreach(var item in rows)
                    if(item.Choice is not (VentureQuickChoice.Ready or VentureQuickChoice.Train))
                        ImGui.TextWrapped($"{item.Character.Name} · {item.Row.Name} · {QuickLabel(item.Choice,item.Row.Job)}");
            ImGui.EndChild();
            ImGui.TreePop();
        }
        string label=ventureSelectedOnly?"Apply to selected characters":"Set all "+(ventureBulkJob==0?"retainers":VentureJobs[ventureBulkJob]);
        ImGui.BeginDisabled(eligible==0 || VentureBusy);
        if(ImGui.Button(label))ImGui.OpenPopup("Apply Quick Exploration");
        ImGui.EndDisabled();
        if(!BeginVenturePopup("Apply Quick Exploration",34))return;
        try
        {
            ImGui.TextWrapped($"{person.Name} · {summary}");
            ImGui.TextWrapped($"Enable and replace the next assignment for {eligible} eligible retainers? Current ventures continue. Skipped orders stay unchanged.");
            if(ImGui.BeginChild("##quick-eligible",new Vector2(0,ImGui.GetFrameHeightWithSpacing()*Math.Clamp(eligible,2,9)+6)))
                foreach(var item in rows)
                    if(item.Choice is VentureQuickChoice.Ready or VentureQuickChoice.Train)
                        ImGui.TextWrapped($"{item.Character.Name} · {VentureLabel(item.Row)} · {QuickLabel(item.Choice,item.Row.Job)}");
            ImGui.EndChild();
            ImGui.BeginDisabled(eligible==0 || VentureBusy);
            if(ImGui.Button($"Apply eligible ({eligible})"))
            {
                foreach(var item in rows)
                {
                    if(item.Choice is not (VentureQuickChoice.Ready or VentureQuickChoice.Train))continue;
                    var key=VK(item.Character.Id,item.Row);
                    var order=VOrder(key);
                    var next=VentureLevelPreparation.AssignQuick(order,true,item.Choice);
                    if(next!=order)VentureSet("o/"+key,next);
                }
                ventureStatus=summary;
                ImGui.CloseCurrentPopup();
            }
            ImGui.EndDisabled();
            SameLineIfFits(ButtonWidth("Cancel"));
            if(ImGui.Button("Cancel"))ImGui.CloseCurrentPopup();
        }
        finally{EndVenturePopup();}
    }
}
