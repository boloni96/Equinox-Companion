using System.Numerics;
using Dalamud.Bindings.ImGui;

namespace EquinoxCompanion;

public sealed partial class Plugin
{
    private sealed record FcMemberRow(SharedPerson Person, SharedCharacter Character)
    {
        public string Label => $"{Character.Name} · {Person.Name} / {Character.Account}";
    }

    private enum FcCoverage { Missing, Unverified, NoJournalMaster, Covered, Optional }
    private sealed record FcCoverageRow(string Id, string Name, string World, string Direction, FcCoverage Status,
        FcMemberRow[] Masters, FcMemberRow[] Floaters, FcMemberRow[] Members);
    private string selectedCoverageGroup="";
    private string coverageSearch="";
    private int coverageFilter=7;
    private sealed record FloaterCheck(FcMemberRow Member,string Company,string World,string Details,bool Ready,bool Unverified);
    private static Vector4 FloaterReadinessColor(bool ready, bool unverified) =>
        ready ? new(.45f,.86f,.57f,1) : unverified ? new(.73f,.76f,.8f,1) : new(1,.64f,.28f,1);
    private FloaterCheck[] floaterChecks=[];
    private readonly Dictionary<FcCoverageRow,(string Label,bool Ready,bool Unknown)> fcReadiness=new();
    private static readonly string[] CoverageFilters=["Missing floaters","Covered","No Journal master","Needs verification","Optional backups","All FCs","Floater checklist","FC readiness"];
    private Dictionary<string,string> coverageSummaries=new();
    private string[] coverageFilterLabels=CoverageFilters;
    private readonly Dictionary<string,HashSet<string>> unmatchedFcNames=new();
    private FleetView? coverageView;
    private int coverageAccessRevision;
    private FcCoverageRow[] coverageRows=[];

    private FcCoverageRow[] BuildFcCoverage(FleetView view)
    {
        unmatchedFcNames.Clear();
        var people=view.Roster!.People;
        var active=Player.IsLoaded?ReadActor():null;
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

            var house=houses[id].FirstOrDefault();
            var cached=view.Index.CompanyCaches.GetValueOrDefault(id);
            var name=new[]{view.Index.Direct.GetValueOrDefault(id)?.FcName,cached?.FcName,house?.FcName}.FirstOrDefault(n=>!string.IsNullOrWhiteSpace(n) && n!="Free Company" && n!=id)??$"FC {id}";
            var world=listed.Select(m=>m.Character.World).Append(house?.World??"").Append(cached?.World??"").FirstOrDefault(w=>w.Length>0)??"";
            // The native roster can reach this client before the paired character projection.
            // Resolve the Journal identity first; a rank title never determines floater status.
            var access=LatestFcAccess(listed,id);
            if(access!=null && world.Length>0)
            {
                var extra=new List<FcMemberRow>();
                foreach(var observed in access.Members)
                {
                    var matches=members.Where(m=>string.Equals(m.Character.World,world,StringComparison.OrdinalIgnoreCase) &&
                        (observed.Id.Length>0 && m.Character.ContentId.Length>0?m.Character.ContentId==observed.Id:
                        string.Equals(m.Character.Name,observed.Name,StringComparison.OrdinalIgnoreCase))).Take(2).ToArray();
                    if(matches.Length!=1)
                    {
                        if(!unmatchedFcNames.TryGetValue(id,out var names))unmatchedFcNames[id]=names=new();
                        names.Add(observed.Name);
                        continue;
                    }
                    var match=matches[0];
                    bool current=active!=null && observed.Id==active.ContentId && CharacterTravelPolicy.IsCurrent(match.Character,active) &&
                        fcAccessCache.TryGetValue(id,out var live) && DateTimeOffset.UtcNow-live.At<TimeSpan.FromMinutes(2);
                    if(current || match.Character.FcMember!=false && (!Known(match.Character.FcId) || match.Character.FcId==id))
                        extra.Add(match);
                }
                listed=listed.Concat(extra).Distinct().ToArray();
            }
            var owner=SharedHousePresentation.CompanyMaster(view.Roster!,id,world,name);
            var masters=owner!=null?members.Where(m=>m.Character.Id==owner.Id).ToArray():listed.Where(m=>m.Character.FcMaster).ToArray();
            listed=listed.Concat(masters).DistinctBy(m=>m.Character.Id).ToArray();
            var floaters=listed.Where(m=>!masters.Contains(m) && !m.Character.FcMaster && (m.Character.FcMember==true ||
                access?.Members.Any(o=>o.Id.Length>0 && m.Character.ContentId.Length>0?o.Id==m.Character.ContentId:o.Name==m.Character.Name)==true ||
                SharedCharacterGrouping.Group(m.Character)=="Floaters")).ToArray();
            if(masters.Length!=1)
            {
                var status=masters.Length==0 ? FcCoverage.NoJournalMaster : FcCoverage.Unverified;
                rows.Add(new(id,name,world,"Ownership",status,masters,floaters,listed));
                continue;
            }
            var master=masters[0];
            string ownerLabel=master.Person.Name+" / "+master.Character.Account;
            foreach(var person in people)
            {
                bool samePerson=person.Id==master.Person.Id;
                bool separate=person.SeparateFloaterAccounts ?? (person.Name.Trim().ToUpperInvariant() is "EQUINOX" or "EQUINOX EMPIRE" or "GODDESS");
                if(!separate && !samePerson){AddRequirement(null,false);continue;}
                var accounts=(person.Accounts??[]).Select(a=>(Key:a.Id.Length>0?a.Id:a.Name,Name:a.Name))
                    .Concat(person.Characters.Select(c=>(Key:SharedCharacterGrouping.AccountKey(c),Name:c.Account)))
                    .Where(a=>a.Key.Length>0).DistinctBy(a=>a.Key);
                foreach(var account in accounts)
                {
                    if(samePerson && account.Key==SharedCharacterGrouping.AccountKey(master.Character))continue;
                    AddRequirement(account,!separate && samePerson);
                }
                void AddRequirement((string Key,string Name)? account,bool optional)
                {
                    bool Eligible(SharedCharacter c)=>account==null || SharedCharacterGrouping.AccountKey(c)==account.Value.Key;
                    var matched=floaters.Where(m=>m.Person.Id==person.Id && Eligible(m.Character)).ToArray();
                    var candidates=person.Characters.Where(Eligible).ToArray();
                    bool uncertain=candidates.Any(c=>c.FcMember!=false &&
                        (c.World.Length==0 || world.Length==0 || string.Equals(c.World,world,StringComparison.OrdinalIgnoreCase)) &&
                        (!Known(c.FcId) || (c.FcId==id && c.FcMember==null)));
                    var status=optional ? FcCoverage.Optional : matched.Length>0 ? FcCoverage.Covered :
                        uncertain || candidates.Length==0 ? FcCoverage.Unverified : FcCoverage.Missing;
                    var target=person.Name+(account is {} a?" / "+a.Name:"");
                    rows.Add(new(id,name,world,$"{ownerLabel} FCs · {target} "+(optional?"backup":"floaters"),status,masters,matched,listed));
                }
            }
        }
        // Suppress only a conflicting profile row with exactly one corroborated
        // replacement in the same coverage group. Never combine permissions or stock.
        var confirmed=rows.Where(r=>r.Masters.Length==1 && r.Members.Any(m=>
            m.Character.FcId==r.Id && m.Character.FcMember!=false)).ToLookup(r=>r.Direction);
        rows.RemoveAll(r=>r.Masters.Length==1 && r.Floaters.Length==0 && CompanyProfileIdentity.ProfileHandle(r.Id) &&
            confirmed[r.Direction].Count(other=>CompanyProfileIdentity.SupersededProfile(r.Id,other.Id,
                r.Masters[0].Character.Id,other.Masters[0].Character.Id,r.World,other.World,r.Name,other.Name))==1);
        return rows.OrderBy(r=>r.Status).ThenBy(r=>r.Direction).ThenBy(r=>r.World).ThenBy(r=>r.Name).ToArray();
    }

    private void DrawFcManagement()
    {
        var now=DateTimeOffset.UtcNow;
        if(now>=nextFcTeleportCheck)
        {
            nextFcTeleportCheck=now.AddSeconds(1);
            ReadCurrentTeleport();
        }
        var view=GetFleetView();
        if(view?.Roster==null){ ImGui.TextWrapped("Waiting for the paired Journal roster."); return; }
        if(!ReferenceEquals(coverageView,view) || coverageAccessRevision!=fcAccessRevision)
        {
            coverageRows=BuildFcCoverage(view);
            floaterChecks=coverageRows.SelectMany(r=>r.Floaters.Select(m=>(Row:r,Member:m)))
                .DistinctBy(x=>(x.Row.Id,x.Member.Character.Id))
                .Select(x=>CheckFloater(x.Member,x.Row.Name,x.Row.World,LatestFcAccess(x.Row.Members,x.Row.Id),
                    view.Index.NextRegistrationCost(x.Row.Id)!=null))
                .OrderBy(c=>c.Ready).ThenBy(c=>c.Company).ThenBy(c=>c.Member.Label).ToArray();
            fcReadiness.Clear();
            foreach(var row in coverageRows)
            {
                var snapshot=LatestFcAccess(row.Members,row.Id);
                bool openSlot=view.Index.NextRegistrationCost(row.Id)!=null;
                var checks=row.Floaters.Select(m=>CheckFloater(m,row.Name,row.World,snapshot,openSlot)).ToArray();
                var ready=checks.Where(c=>c.Ready).Select(c=>c.Member.Character.Name).ToArray();
                bool unknown=checks.Any(c=>c.Unverified);
                string label=ready.Length>0?"Ready · "+string.Join(", ",ready):unknown?"Readiness unverified":"None ready";
                fcReadiness[row]=(label,ready.Length>0,unknown);
            }
            coverageRows=coverageRows.OrderBy(r=>r.Direction).ThenBy(r=>fcReadiness[r].Ready).ThenBy(r=>r.World).ThenBy(r=>r.Name).ToArray();
            coverageSummaries=coverageRows.GroupBy(r=>r.Direction).ToDictionary(g=>g.Key,g=>
            {
                if(g.All(r=>r.Masters.Length!=1))
                    return $"{g.Count(r=>r.Masters.Length==0)} without a Journal master · {g.Count(r=>r.Masters.Length>1)} conflicting master records";
                int present=g.Count(r=>r.Floaters.Length>0);
                int missing=g.Count(r=>r.Status==FcCoverage.Missing || r.Status==FcCoverage.Optional && r.Floaters.Length==0);
                int unknown=g.Count(r=>r.Status==FcCoverage.Unverified);
                int readinessUnknown=g.Count(r=>r.Floaters.Length>0 && !fcReadiness[r].Ready && fcReadiness[r].Unknown);
                return $"{g.Count(r=>fcReadiness[r].Ready)}/{g.Count()} FCs ready\n{present} with a floater · {missing} missing"+
                    (unknown>0?$"\n{unknown} need membership verification":"")+
                    (readinessUnknown>0?$"\n{readinessUnknown} need readiness verification":"");
            });
            coverageFilterLabels=[..new[]{FcCoverage.Missing,FcCoverage.Covered,FcCoverage.NoJournalMaster,FcCoverage.Unverified,FcCoverage.Optional}
                .Select((status,i)=>$"{CoverageFilters[i]} ({coverageRows.Count(r=>r.Status==status)})"),"All FCs",$"Floater checklist ({floaterChecks.Count(c=>!c.Ready)} to check)","FC readiness"];
            coverageAccessRevision=fcAccessRevision;
            coverageView=view;
        }
        if(coverageRows.Length==0){ ImGui.TextWrapped("No FCs recorded in the paired Journal yet."); return; }
        var width=ImGui.GetContentRegionAvail().X;
        ImGui.SetNextItemWidth(Math.Min(width,ImGui.GetFontSize()*11));
        if(ImGui.BeginCombo("##coverage-filter",coverageFilterLabels[coverageFilter]))
        {
            for(int i=0;i<CoverageFilters.Length;i++)
                if(ImGui.Selectable(coverageFilterLabels[i],coverageFilter==i)) coverageFilter=i;
            ImGui.EndCombo();
        }
        if(coverageFilter!=6)
        {
            if(!coverageSummaries.ContainsKey(selectedCoverageGroup)) selectedCoverageGroup="";
            if(width>ImGui.GetFontSize()*23) ImGui.SameLine();
            ImGui.SetNextItemWidth(-1);
            if(ImGui.BeginCombo("##fc-group-filter",selectedCoverageGroup.Length==0?"All groups":selectedCoverageGroup))
            {
                if(ImGui.Selectable("All groups",selectedCoverageGroup.Length==0)) selectedCoverageGroup="";
                foreach(var group in coverageSummaries.Keys)
                    if(ImGui.Selectable(group,selectedCoverageGroup==group)) selectedCoverageGroup=group;
                ImGui.EndCombo();
            }
        }
        ImGui.SetNextItemWidth(-1);
        ImGui.InputTextWithHint("##fc-search","FC, world, character or account",ref coverageSearch,100);
        ImGui.Separator();
        if(!ImGui.BeginChild("fc-coverage-results",Vector2.Zero,false)){ImGui.EndChild();return;}
        FcCoverage? filter=coverageFilter switch {0=>FcCoverage.Missing,1=>FcCoverage.Covered,
            2=>FcCoverage.NoJournalMaster,3=>FcCoverage.Unverified,4=>FcCoverage.Optional,_=>null};
        var actor=Player.IsLoaded?ReadActor():null;
        string query=coverageSearch.Trim();
        bool Match(string value)=>value.Contains(query,StringComparison.OrdinalIgnoreCase);
        if(coverageFilter==6)
        {
            ImGui.TextWrapped($"{floaterChecks.Length} floaters · {floaterChecks.Count(c=>c.Ready)} ready · {floaterChecks.Count(c=>!c.Ready)} to check");
            foreach(var check in floaterChecks.Where(c=>query.Length==0 || Match(c.Company) || Match(c.World) || Match(c.Member.Label)))
            {
                ImGui.TextWrapped(check.Member.Label+" · "+check.Company+" · "+check.World);
                ImGui.TextColored(FloaterReadinessColor(check.Ready,check.Unverified),check.Ready?"Ready":check.Unverified?"Readiness unverified":"Needs attention");
                ImGui.TextWrapped(check.Details);
                DrawFcCharacterSwitch(check.Member,actor);
                ImGui.Separator();
            }
            ImGui.EndChild();
            return;
        }
        string lastGroup="";
        bool groupOpen=false, any=false;
        foreach(var row in coverageRows)
        {
            if(selectedCoverageGroup.Length>0 && row.Direction!=selectedCoverageGroup) continue;
            if(filter.HasValue && filter!=row.Status) continue;
            if(query.Length>0 && !Match(row.Name) && !Match(row.World) && !Match(row.Id) && !Match(row.Direction) &&
                !row.Members.Any(m=>Match(m.Label))) continue;
            any=true;
            if(lastGroup!=row.Direction)
            {
                lastGroup=row.Direction;
                // Search has its own expansion state so clearing it restores the browsing view.
                bool focus=query.Length>0 || selectedCoverageGroup.Length>0;
                var flags=focus?ImGuiTreeNodeFlags.DefaultOpen:ImGuiTreeNodeFlags.None;
                groupOpen=ImGui.CollapsingHeader(row.Direction+"###fc-group-"+(focus?"focused-":"browse-")+row.Direction,flags);
                if(ImGui.IsItemHovered())
                {
                    ImGui.BeginTooltip();
                    ImGui.TextUnformatted(row.Direction);
                    ImGui.TextUnformatted(coverageSummaries[row.Direction]);
                    ImGui.EndTooltip();
                }
            }
            if(!groupOpen) continue;
            var (label,color)=row.Status switch
            {
                FcCoverage.Missing=>("Missing floater",new Vector4(1,.46f,.45f,1)),
                FcCoverage.Covered=>("Covered",new Vector4(.45f,.86f,.57f,1)),
                FcCoverage.NoJournalMaster=>("No Journal master",new Vector4(1,.84f,.36f,1)),
                FcCoverage.Optional=>(row.Floaters.Length>0?"Backup present":"Optional backup missing",new Vector4(.65f,.8f,.94f,1)),
                _=>("Needs verification",new Vector4(.73f,.76f,.8f,1))
            };
            if(row.Status==FcCoverage.Missing && unmatchedFcNames.ContainsKey(row.Id))label="No linked floater";
            if(row.Floaters.Length>0 && row.Status is FcCoverage.Covered or FcCoverage.Optional)
            {
                var readiness=fcReadiness[row];
                label=(row.Status==FcCoverage.Optional?"Backup present":"Floater present")+" · "+readiness.Label;
                color=FloaterReadinessColor(readiness.Ready,readiness.Unknown);
            }
            ImGui.PushID(row.Id+"/"+row.Direction);
            ImGui.PushStyleColor(ImGuiCol.Text,color);
            var title=$"{row.Name} · {row.World}"+(filter==null || row.Floaters.Length>0 || row.Status==FcCoverage.Optional?$" · {label}":"");
            bool expanded=ImGui.TreeNodeEx(title+"###fc",ImGuiTreeNodeFlags.SpanAvailWidth);
            ImGui.PopStyleColor();
            if(expanded)
            {
                DrawFcMembers(row,actor);
                ImGui.TreePop();
            }
            else if(ImGui.IsItemHovered())
            {
                ImGui.BeginTooltip();
                ImGui.PushTextWrapPos(ImGui.GetFontSize()*30);
                ImGui.TextColored(color,label);
                ImGui.TextWrapped(row.Direction);
                DrawFcMembers(row,actor,preview:true);
                ImGui.PopTextWrapPos();
                ImGui.EndTooltip();
            }
            ImGui.PopID();
        }
        if(!any) ImGui.TextWrapped(query.Length>0?"No matches in this view.":coverageFilter==0?
            "No confirmed missing floaters. Choose All FCs to see the full roster.":"No FCs in this category.");
        ImGui.EndChild();
    }
    private FcAccessSnapshot? LatestFcAccess(FcMemberRow[] members,string id)
    {
        return LatestFcAccess(members.Select(m=>m.Character.FcAccess),id);
    }
    private FcAccessSnapshot? LatestFcAccess(IEnumerable<FcAccessSnapshot?> observations,string id)
    {
        var snapshots=observations.Prepend(fcAccessCache.GetValueOrDefault(id))
            .Where(a=>a?.FcId==id).Select(a=>a!).Distinct().OrderByDescending(a=>a.At).ToArray();
        if(snapshots.Length==0) return null;
        var newest=snapshots[0];
        if(snapshots.Length==1) return newest;
        return newest with {Ranks=snapshots.SelectMany(a=>a.Ranks).DistinctBy(r=>RawRankTitle(r.Name)).ToArray()};
    }
    private static FcAccessRank? MemberRank(FcMemberRow member,FcAccessSnapshot? access)=>MemberRank(member.Character,access);
    private static FcAccessRank? MemberRank(SharedCharacter character,FcAccessSnapshot? access)
    {
        var rank=access?.Members.FirstOrDefault(m=>character.ContentId.Length>0 && m.Id.Length>0?
            m.Id==character.ContentId:m.Name==character.Name)?.Rank;
        return FindObservedRank(access,rank);
    }
    private static string RawRankTitle(string name)
    {
        int split=name.IndexOf(" · ",StringComparison.Ordinal);
        return split>0 && int.TryParse(name[..split],out int n) && n is >=1 and <=15?name[(split+3)..]:name;
    }
    private static FcAccessRank? FindObservedRank(FcAccessSnapshot? access,string? title)
    {
        if(access==null || string.IsNullOrEmpty(title)) return null;
        var matches=access.Ranks.Where(r=>RawRankTitle(r.Name)==RawRankTitle(title)).Take(2).ToArray();
        return matches.Length==1?matches[0]:null;
    }
    private static bool? ObservedRight(FcAccessRank? rank,string right)=>
        rank?.Allowed.Contains(right)==true?true:rank?.Denied.Contains(right)==true?false:null;
    private bool? FcTaskAccess(SharedCharacter character,FcAccessSnapshot? access,params string[] required)
    {
        if(character.FcMember==false || CharacterTeleport(character)==false) return false;
        if(character.FcMaster) return CharacterTeleport(character);
        var rank=access?.FcId==character.FcId?MemberRank(character,access):null;
        if(required.Any(right=>ObservedRight(rank,right)==false)) return false;
        return required.All(right=>ObservedRight(rank,right)==true) && CharacterTeleport(character)==true?true:null;
    }
    private FcAccessSnapshot? RecordedFcAccess(string id) =>
        config.SharedRoster?.People.SelectMany(p=>p.Characters).Where(c=>c.FcId==id && c.FcMember!=false && c.FcAccess?.FcId==id)
            .Select(c=>c.FcAccess).MaxBy(a=>a!.At);
    private FloaterCheck CheckFloater(FcMemberRow m,string company,string world,FcAccessSnapshot? access,bool openSlot)
    {
        var rank=MemberRank(m,access);
        var checks=new List<(string Name,bool? Value)>{("Teleport",CharacterTeleport(m.Character))};
        foreach(var action in new[]{("Deploy","Voyage deployment/recall"),("Collect","Voyage finalization"),("Plant","Planting"),("Harvest","Harvesting")})
            checks.Add((action.Item1,ObservedRight(rank,action.Item2)));
        var registration=ObservedRight(rank,"Registration & dismantling");
        string details=string.Join(" · ",checks.Select(c=>c.Name+" "+(c.Value switch {true=>"✓",false=>"unavailable",null=>"unverified"})));
        details += " · Register/dismantle " + (registration switch { true=>"✓", false=>"unavailable", null=>"unverified" });
        if(openSlot)checks.Add(("Register",registration));
        return new(m,company,world,details,checks.All(c=>c.Value==true),checks.Any(c=>c.Value==null) && checks.All(c=>c.Value!=false));
    }
    private void DrawFcCharacterSwitch(FcMemberRow member,Actor? actor)
    {
        var character=member.Character;
        if(actor!=null && CharacterTravelPolicy.IsCurrent(character,actor))
        {
            ImGui.TextDisabled("Current character");
            return;
        }
        ImGui.PushID(character.Id);
        DrawCharacterTravel(character,false);
        ImGui.PopID();
    }
    private void DrawFcMembers(FcCoverageRow row,Actor? actor,bool preview=false)
    {
        var access=LatestFcAccess(row.Members,row.Id);
        string Capabilities(FcMemberRow m)
        {
            var rank=MemberRank(m,access);
            if(rank==null)
            {
                var title=access?.Members.FirstOrDefault(x=>x.Name==m.Character.Name)?.Rank;
                return (string.IsNullOrEmpty(title)?" · Rank unverified":" · "+title)+" · Register unverified";
            }
            string Can(string right)=>ObservedRight(rank,right) switch {true=>"yes",false=>"unavailable",null=>"unverified"};
            return $" · {rank.Name} · {FleetOperator(m.Character).RegistrationLabel} · Deploy {Can("Voyage deployment/recall")} · Collect {Can("Voyage finalization")} · Plant {Can("Planting")} · Harvest {Can("Harvesting")}";
        }
        var members=row.Masters.Concat(row.Floaters).Concat(row.Members.Except(row.Masters).Except(row.Floaters));
        int shown=0;
        foreach(var member in members)
        {
            if(preview && shown==6)
            {
                ImGui.TextDisabled($"Expand for {row.Members.Length-shown} more.");
                break;
            }
            bool floater=row.Floaters.Contains(member);
            string role=row.Masters.Contains(member)?"FC master":floater?"Floater":"Member";
            string teleport=floater?CharacterTeleport(member.Character) switch {
                true=>" · Teleport unlocked",false=>" · Teleport locked",null=>" · Teleport not observed for this character"
            }:"";
            var title=access?.Members.FirstOrDefault(m=>m.Name==member.Character.Name)?.Rank;
            string detail=floater?Capabilities(member):string.IsNullOrEmpty(title)?"":" · "+title;
            if(row.Masters.Contains(member)) detail+=" · All FC permissions";
            ImGui.TextWrapped(role+" · "+member.Label+teleport+detail);
            if(!preview) DrawFcCharacterSwitch(member,actor);
            shown++;
        }
        if(row.Floaters.Length==0 && unmatchedFcNames.TryGetValue(row.Id,out var unmatched))
        {
            var examples=unmatched.Order(StringComparer.Ordinal).Take(3);
            ImGui.TextWrapped("FC members without a Journal match · "+string.Join(", ",examples)+(unmatched.Count>3?$" (+{unmatched.Count-3})":""));
        }
        if(!preview && access!=null && ImGui.TreeNode("Game roster & rank permissions"))
        {
            foreach(var person in access.Members)
            {
                ImGui.TextWrapped(person.Name+" · "+(person.Rank.Length==0?"Rank unverified":person.Rank));
                if(actor==null || config.SharedRoster==null || (person.Id.Length>0?person.Id!=actor.ContentId:
                    person.Name!=actor.Name || row.World!=actor.HomeWorldName)) continue;
                if(CharacterRegistrationPolicy.Find(config.SharedRoster,actor)==null && ImGui.SmallButton("Register this character in Journal"))
                    OpenCharacterRegistration();
            }
            foreach(var rank in access.Ranks)
                if(ImGui.TreeNode(rank.Name+" · "+rank.Members+" members"))
                {
                    if(row.Masters.Any(m=>MemberRank(m,access)==rank))
                        ImGui.TextWrapped("All FC permissions");
                    else
                    {
                        ImGui.TextWrapped("Allowed / chest access · "+string.Join(", ",rank.Allowed));
                        ImGui.TextWrapped("Unavailable · "+string.Join(", ",rank.Denied));
                    }
                    ImGui.TreePop();
                }
            ImGui.TreePop();
        }
        if(access==null && !preview) ImGui.TextDisabled("Open the in-game FC Members and Rank pages to record access.");
        if(shown==0) ImGui.TextDisabled("No Journal members recorded.");
    }

}
