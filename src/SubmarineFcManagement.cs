using System.Numerics;
using Dalamud.Bindings.ImGui;

namespace EquinoxCompanion;

public sealed partial class Plugin
{
    private sealed record FcMemberRow(SharedPerson Person, SharedCharacter Character)
    {
        public string Label => $"{Character.Name} · {Person.Name} / {Character.Account}";
    }

    private enum FcCoverage { Missing, Unverified, NoJournalMaster, Covered }
    private sealed record FcCoverageRow(string Id, string Name, string World, string Direction, FcCoverage Status,
        FcMemberRow[] Masters, FcMemberRow[] Floaters, FcMemberRow[] Members);
    private FleetView? coverageView;
    private FcCoverageRow[] coverageRows=[];

    private static FcCoverageRow[] BuildFcCoverage(FleetView view)
    {
        var people=view.Roster!.People;
        var members=people.SelectMany(p=>p.Characters.Select(c=>new FcMemberRow(p,c))).ToArray();
        static bool Known(string? id)=>!string.IsNullOrWhiteSpace(id) && id!="0";
        var companies=members.Where(m=>m.Character.FcMember!=false && Known(m.Character.FcId))
            .ToLookup(m=>m.Character.FcId);
        var houses=members.SelectMany(m=>m.Character.Houses).Concat(view.Roster.GardenHouses??[])
            .Where(h=>h.Type=="Free Company house" && Known(h.FcId)).ToLookup(h=>h.FcId);
        var ids=companies.Select(g=>g.Key).Union(view.Index.Direct.Keys).Union(view.Index.CompanyCaches.Keys).Union(houses.Select(g=>g.Key)).Where(Known);
        var rows=new List<FcCoverageRow>();
        foreach(var id in ids)
        {
            var listed=companies[id].OrderBy(m=>m.Person.Name).ThenBy(m=>m.Character.Name).ToArray();
            var masters=listed.Where(m=>m.Character.FcMaster).ToArray();
            var house=houses[id].FirstOrDefault();
            var cached=view.Index.CompanyCaches.GetValueOrDefault(id);
            var name=new[]{view.Index.Direct.GetValueOrDefault(id)?.FcName,cached?.FcName,house?.FcName}.FirstOrDefault(n=>!string.IsNullOrWhiteSpace(n))??$"FC {id}";
            var world=listed.Select(m=>m.Character.World).Append(house?.World??"").Append(cached?.World??"").FirstOrDefault(w=>w.Length>0)??"";
            var floaters=listed.Where(m=>SharedCharacterGrouping.Group(m.Character)=="Floaters").ToArray();
            if(masters.Length!=1 || people.Length<2)
            {
                var status=masters.Length==0 ? FcCoverage.NoJournalMaster : FcCoverage.Unverified;
                rows.Add(new(id,name,world,"Ownership & pairing",status,masters,floaters,listed));
                continue;
            }
            var owner=masters[0].Person;
            foreach(var partner in people.Where(p=>p.Id!=owner.Id))
            {
                var matched=floaters.Where(m=>m.Person.Id==partner.Id).ToArray();
                bool uncertain=partner.Characters.Any(c=>c.FcMember!=false &&
                    (c.World.Length==0 || world.Length==0 || string.Equals(c.World,world,StringComparison.OrdinalIgnoreCase)) &&
                    (!Known(c.FcId) || (c.FcId==id && c.FcMember==null)));
                var status=matched.Length>0 ? FcCoverage.Covered : uncertain || partner.Characters.Length==0 ? FcCoverage.Unverified : FcCoverage.Missing;
                rows.Add(new(id,name,world,$"{owner.Name}’s FCs · {partner.Name} floaters",status,masters,matched,listed));
            }
        }
        return rows.OrderBy(r=>r.Status).ThenBy(r=>r.Direction).ThenBy(r=>r.World).ThenBy(r=>r.Name).ToArray();
    }

    private void DrawFcManagement()
    {
        var view=GetFleetView();
        if(view?.Roster==null){ ImGui.TextWrapped("Waiting for the paired Journal roster."); return; }
        if(!ReferenceEquals(coverageView,view))
        {
            coverageRows=BuildFcCoverage(view);
            coverageView=view;
        }
        if(coverageRows.Length==0){ ImGui.TextWrapped("No FCs recorded in the paired Journal yet."); return; }
        foreach(var section in coverageRows.GroupBy(r=>r.Status))
        {
            var (label,color)=section.Key switch
            {
                FcCoverage.Missing=>("Missing partner floater",new Vector4(1,.46f,.45f,1)),
                FcCoverage.Covered=>("Covered",new Vector4(.45f,.86f,.57f,1)),
                FcCoverage.NoJournalMaster=>("No master recorded in Journal",new Vector4(1,.84f,.36f,1)),
                _=>("Needs verification",new Vector4(.73f,.76f,.8f,1))
            };
            ImGui.TextColored(color,$"{label} · {section.Count()}");
            foreach(var direction in section.GroupBy(r=>r.Direction))
            {
                ImGui.TextUnformatted(direction.Key);
                foreach(var row in direction)
                {
                    ImGui.PushID(row.Id+"/"+direction.Key);
                    bool expanded=ImGui.TreeNodeEx($"{row.Name} · {row.World}###fc",ImGuiTreeNodeFlags.SpanAvailWidth);
                    if(expanded)
                    {
                        DrawFcMembers(row);
                        ImGui.TreePop();
                    }
                    else if(ImGui.IsItemHovered())
                    {
                        ImGui.BeginTooltip();
                        ImGui.PushTextWrapPos(ImGui.GetFontSize()*30);
                        ImGui.TextColored(color,label);
                        ImGui.TextWrapped(row.Direction);
                        DrawFcMembers(row,preview:true);
                        ImGui.PopTextWrapPos();
                        ImGui.EndTooltip();
                    }
                    ImGui.PopID();
                }
            }
        }
    }
    private static void DrawFcMembers(FcCoverageRow row,bool preview=false)
    {
        var members=row.Masters.Select(m=>"FC master · "+m.Label)
            .Concat(row.Floaters.Select(m=>"Floater · "+m.Label))
            .Concat(row.Members.Except(row.Masters).Except(row.Floaters)
                .Select(m=>SharedCharacterGrouping.Group(m.Character)+" · "+m.Label));
        int shown=0;
        foreach(var member in members)
        {
            if(preview && shown==6)
            {
                ImGui.TextDisabled($"Expand for {row.Members.Length-shown} more.");
                break;
            }
            ImGui.TextWrapped(member);
            shown++;
        }
        if(shown==0) ImGui.TextDisabled("No Journal members recorded.");
    }

}
