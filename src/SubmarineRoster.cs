using Dalamud.Bindings.ImGui;
using Lumina.Excel.Sheets;
using Policy=EquinoxCompanion.SubmarineProgression;

namespace EquinoxCompanion;

public sealed partial class Plugin
{
    private sealed record RosterSub(FleetTimerRow Row,SubmarineDetails? Observed,CachedSubmarine? Saved,
        bool CachedFirst,ushort[] Parts,string Person,string Account,string Master,Policy.Boat Boat,
        string Check,string Advice="",bool SelectedOJ=false,string Effective="")
    {
        public string Key=>Row.Fc+"/"+Row.Name;
        public string Label=>Row.Name+" · R"+Row.Rank+" · "+Row.Company+" · "+Row.World;
    }

    private readonly UiProjectionCache<RosterSub[]> rosterSubs=new(2000);
    private int rosterRevision,rosterSort;
    private string rosterFilter="",rosterSelection="",rosterPerson="";
    private bool rosterDescending=true,rosterHigh;
    private int CurrentSubCap()=>plannerMaxRank>0 ? plannerMaxRank :
        (plannerMaxRank=(int)DataManager.GetExcelSheet<SubmarineRank>().Last(r=>r.Capacity>0).RowId);

    private static ushort[] RecordedParts(SubmarineDetails? live,CachedSubmarine? cache,bool newer)
    {
        var parts=new ushort[4];
        for(int i=0;i<4;i++){
            var direct=live?.Parts.ElementAtOrDefault(i)??(ushort)0;
            var item=cache?.PartItems.ElementAtOrDefault(i)??0;
            if(item>0 && (newer || direct==0))
                parts[i]=(ushort)(submarineArt.Value.Parts.FirstOrDefault(p=>p.Slot==i&&p.Item==item)?.Id??0);
            else parts[i]=direct;
        }
        return parts;
    }

    private RosterSub[] RosterSubs(FleetView view)=>rosterSubs.Get(view,rosterRevision.ToString(),Environment.TickCount64,()=>{
        var list=new List<RosterSub>();
        foreach(var group in BuildFleetTimers(view,DateTimeOffset.UtcNow.ToUnixTimeSeconds()).GroupBy(r=>r.Fc)){
            var fc=group.Key;
            var first=group.First();
            var owner=view.Roster is {} roster ? SharedHousePresentation.ResolveFleetOwner(roster,fc,first.World,first.Company) : null;
            var direct=view.Index.Direct.GetValueOrDefault(fc);
            var cache=view.Index.CompanyCaches.GetValueOrDefault(fc);
            var sectors=(config.FleetUnlockedSectors.GetValueOrDefault(fc)??[]).Select(id=>(int)id)
                .Concat(direct?.UnlockedSectors??[]).Concat((direct?.Submarines??[]).SelectMany(s=>s.Route.Select(id=>(int)id)))
                .Concat((cache?.Data.Submarines??[]).SelectMany(s=>s.Route)).ToHashSet();
            bool unlocked=sectors.Contains(15)&&sectors.Contains(10);
            var crew=new List<RosterSub>();
            foreach(var timer in group){
                var live=direct?.Submarines.FirstOrDefault(s=>s.Name==timer.Name);
                var saved=cache?.Data.Submarines.FirstOrDefault(s=>s.Name==timer.Name);
                bool newer=saved!=null && (live==null || cache!.ImportedAt>direct!.At);
                var parts=RecordedParts(live,saved,newer);
                var row=newer && saved!.Rank>0 ? timer with{Rank=saved.Rank} : timer;
                var check=OjBuildStatus(row.Rank,parts);
                if(check=="" && !unlocked)check="Verify O + J unlocks";
                if(live==null || live.RegisterTime==0 || live.Slot is <0 or >3)check="Verify workshop slot";
                var boat=new Policy.Boat(live?.Slot??-1,live?.RegisterTime??0,row.Rank,Order(fc,row.Name),check=="");
                crew.Add(new(row,live,saved,newer,parts,owner?.Person??"?",owner?.Account??"?",owner?.Name??"?",boat,check));
            }
            var enabled=Handoff(fc);
            var fleet=crew.Select(s=>s.Boat).ToArray();
            var now=DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            foreach(var s in crew){
                var b=s.Boat;
                var role=Policy.Role(fleet,enabled??Policy.ThreePlusOne,b,CurrentSubCap(),now);
                bool chosen=Policy.Leveling(b.Mode) && (role==Policy.Best || role==Policy.OJ);
                var effective=enabled==null?b.Mode:role;
                if(effective==Policy.Best && b.Rank>0 && DataManager.GetExcelSheet<SubmarineRank>().TryGetRow((uint)b.Rank,out var level))
                    effective=BestGilOrder(RankGilPlans(level,fc,s.Parts),p=>p.Points.All(id=>sectors.Contains((int)id)));
                string farm=effective==Policy.Best?"BEST · verify access":effective.Replace("Preset · Fight Club · ","");
                string advice=b.Mode==Policy.Best?BestOrderLabel(effective) :
                    b.Mode==Policy.OJ ? "Manual OJ" :
                    !Policy.Leveling(b.Mode) ? (b.Mode=="Off"?"Off":"Manual route") :
                    chosen ? (enabled==null?"BEST":farm)+(enabled?.Weekly==true ?
                        (b.Rank>=CurrentSubCap()?" · cap":" · weekly") : b.Slot==3 ? " · #4" : " · temporary") :
                    enabled?.Weekly==true && (b.Registration==0 || b.Slot is <0 or >3) ? "Verify workshop slots" :
                    enabled?.OneUnlocker==true && effective=="Level up + unlock" ? "Level + unlock" :
                    b.Rank>=CurrentSubCap() ? "At cap · review route" :
                    b.Slot==3 && b.Rank<Policy.Start ? $"#4 → R{Policy.Start}" :
                    b.Rank>=Policy.Start && s.Check!="" ? s.Check :
                    "Level → R"+CurrentSubCap();
                list.Add(s with{Advice=advice,SelectedOJ=chosen || b.Mode==Policy.Best,Effective=effective});
            }
        }
        return list.OrderByDescending(s=>s.Row.Rank).ThenBy(s=>s.Row.Company).ThenBy(s=>s.Boat.Slot).ToArray();
    });

    private string RecordedOrder(string fc,string name,string saved)
    {
        if(saved!=Policy.Best && (!Policy.Leveling(saved)||Handoff(fc)==null))return saved;
        if(GetFleetView() is not {} view)return saved;
        return RosterSubs(view).FirstOrDefault(s=>s.Row.Fc==fc && s.Row.Name==name && s.Boat.Mode==saved)?.Effective??saved;
    }

    private void OpenRosterShip(RosterSub sub,bool endgame)
    {
        OpenVoyagePlanner(sub.Row.Fc,sub.Row.Name,sub.Row.Rank,sub.Parts,sub.Saved,sub.Observed?.Route);
        PreviewGilShip(endgame,recorded:true);
    }

    private void DrawSubmarineRoster(FleetView view,long now)
    {
        var all=RosterSubs(view);
        ImGui.SetNextItemWidth(ImGui.GetFontSize()*11);
        ImGui.InputTextWithHint("##sub-query","Sub, FC, world, owner…",ref rosterFilter,96);
        ImGui.SameLine();
        ImGui.SetNextItemWidth(ImGui.GetFontSize()*7);
        if(ImGui.BeginCombo("##sub-owner",rosterPerson==""?"Everyone":rosterPerson)){
            if(ImGui.Selectable("Everyone",rosterPerson==""))rosterPerson="";
            foreach(var person in all.Select(s=>s.Person).Distinct().Order())
                if(ImGui.Selectable(person,rosterPerson==person))rosterPerson=person;
            ImGui.EndCombo();
        }
        SameLineIfFits(85);
        ImGui.Checkbox($"R{Policy.Start}+",ref rosterHigh);
        ImGui.SetNextItemWidth(ImGui.GetFontSize()*8);
        if(ImGui.Combo("Sort",ref rosterSort,"Rank\0Return\0Name\0FC\0World\0Person\0Account\0Slot\0Build\0Suggestion\0Voyage\0FC master\0"))
            rosterDescending=rosterSort==0;
        ImGui.SameLine();
        if(ImGui.SmallButton(rosterDescending?"Descending":"Ascending"))rosterDescending=!rosterDescending;
        SameLineIfFits(105);
        if(ImGui.SmallButton("Stored loot"))ShowStored();
        SameLineIfFits(110);
        if(ImGui.SmallButton("Fleet profit")){
            focusShip=focusGilRoutes=false;
            plannerFocus=profitFocus=profitAll=true;
        }
        object SortValue(RosterSub s)=>rosterSort switch{
            1=>s.Row.Return,2=>s.Row.Name,3=>s.Row.Company,4=>s.Row.World,5=>s.Person,6=>s.Account,
            7=>s.Boat.Slot,8=>Policy.Code(s.Parts),9=>s.Advice,10=>s.Boat.Mode,11=>s.Master,_=>s.Row.Rank};
        var filtered=all.Where(s=>(!rosterHigh || s.Row.Rank>=Policy.Start) && (rosterPerson==""||s.Person==rosterPerson)
            && (rosterFilter=="" || (s.Label+" "+s.Master+" "+s.Person+" "+s.Account+" "+s.Advice+" "+Policy.Code(s.Parts))
                .Contains(rosterFilter,StringComparison.OrdinalIgnoreCase)));
        var rows=(rosterDescending ? filtered.OrderByDescending(SortValue) : filtered.OrderBy(SortValue))
            .ThenBy(s=>s.Row.Company).ThenBy(s=>s.Boat.Slot).ToArray();
        SameLineIfFits(100);
        ImGui.TextDisabled($"{rows.Length}/{all.Length} subs");
        var selected=rows.FirstOrDefault(s=>s.Key==rosterSelection);
        if(selected!=null)DrawRosterActions(selected);
        else ImGui.TextDisabled("Select a sub for FC strategy, Ship and FC workshop.");
        if(!ImGui.BeginTable("sub-roster",12,ImGuiTableFlags.ScrollX|ImGuiTableFlags.ScrollY|ImGuiTableFlags.RowBg|
            ImGuiTableFlags.SizingFixedFit|ImGuiTableFlags.Resizable|ImGuiTableFlags.Reorderable|ImGuiTableFlags.Hideable))return;
        foreach(var label in new[]{"Submarine","Rank","#","Strategy / next","Person","FC","World","Account","Build","Return","Saved voyage","FC master"})
            ImGui.TableSetupColumn(label);
        ImGui.TableSetupScrollFreeze(1,1);ImGui.TableHeadersRow();
        foreach(var s in rows){
            var r=s.Row;
            ImGui.TableNextRow();ImGui.TableNextColumn();
            if(ImGui.Selectable(r.Name+"##roster-"+s.Key,s.Key==rosterSelection,ImGuiSelectableFlags.SpanAllColumns))
                rosterSelection=s.Key==rosterSelection?"":s.Key;
            DrawVesselBuildHover(s.Observed,s.Saved,s.CachedFirst,s.Label+"\n"+s.Advice+" · "+(s.Check==""?"OJ ready":s.Check));
            ImGui.TableNextColumn();ImGui.TextUnformatted(r.Rank>0?r.Rank.ToString():"?");
            ImGui.TableNextColumn();ImGui.TextUnformatted(s.Boat.Slot>=0?(s.Boat.Slot+1).ToString():"?");
            ImGui.TableNextColumn();
            var strategy=Handoff(r.Fc);
            ImGui.TextUnformatted((strategy==null?"":strategy.Value.Weekly?"2+2 · ":"3+1 · ")+s.Advice);
            ImGui.TableNextColumn();ImGui.TextUnformatted(s.Person);
            ImGui.TableNextColumn();ImGui.TextUnformatted(r.Company);
            DrawFleetTimerHover(view,r,false);
            ImGui.TableNextColumn();ImGui.TextUnformatted(r.World);
            ImGui.TableNextColumn();ImGui.TextUnformatted(s.Account);
            ImGui.TableNextColumn();ImGui.TextUnformatted(Policy.Code(s.Parts));
            ImGui.TableNextColumn();ImGui.TextUnformatted(r.Return==0?"Idle":r.Return<0?"?":r.Return<=now?"Returned":VoyageTimer(r.Return));
            ImGui.TableNextColumn();ImGui.TextUnformatted(s.Boat.Mode);
            ImGui.TableNextColumn();ImGui.TextUnformatted(s.Master);
        }
        ImGui.EndTable();
    }

    private void DrawRosterActions(RosterSub s)
    {
        ImGui.PushID("action/"+s.Key);
        ImGui.TextWrapped(s.Label+" · "+(s.Check==""?"OJ ready":s.Check));
        if(s.Row.Rank>0 && DataManager.GetExcelSheet<SubmarineRank>().TryGetRow((uint)s.Row.Rank,out var level)){
            var fitted=RankGilPlans(level,s.Row.Fc,s.Parts);
            var best=fitted.FirstOrDefault(p=>p.Known && p.Daily>0)??fitted[0];
            if(best.Daily>0){
                ImGui.TextWrapped("Best equipped · "+best.Summary+(best.Known?"":" · verify unlocks"));
                if(ImGui.SmallButton("Preview "+best.Route.Route)){
                    OpenVoyagePlanner(s.Row.Fc,s.Row.Name,s.Row.Rank,s.Parts,s.Saved,s.Observed?.Route);
                    PreviewGilRoute(best);
                }
                SameLineIfFits(155);
            }else ImGui.TextWrapped("Equipped · "+Policy.Code(s.Parts)+" · No full-rate estimate. "+fitted.First(p=>p.Route.Route=="OJ").Summary);
        }
        var current=Handoff(s.Row.Fc);
        int strategy=current==null?0:current.Value.Weekly?2:1;
        ImGui.SetNextItemWidth(ImGui.GetFontSize()*8);
        if(ImGui.Combo("FC strategy",ref strategy,"Off\0" + "3+1\0" + "2+2 weekly\0")){
            var start=DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            SetHandoff(s.Row.Fc,strategy switch{
                1=>Policy.ThreePlusOne,
                2=>Policy.TwoPlusTwo(start),
                _=>(Policy.Choice?)null});
            current=Handoff(s.Row.Fc);
        }
        if(ImGui.IsItemHovered())ImGui.SetTooltip($"From R{Policy.Start}, qualifying leveling orders use BEST for gil. 3+1 hands off to slot 4 when ready. 2+2 rotates every seven days. Manual routes, BEST and Off stay as assigned.");
        if(current is {Weekly:true} weekly){
            var now=DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            var week=weekly.WeekIndex(now);
            var next=weekly.WeeklyFrom+(week+1)*Policy.Week;
            ImGui.TextWrapped($"Week {week+1} · next swap {DisplayTime.Local(DateTimeOffset.FromUnixTimeSeconds(next))} · on return");
            if(!Policy.Leveling(s.Boat.Mode))ImGui.TextWrapped("This order stays fixed. Choose Level up or Level up + unlock to rotate this sub.");
        }
        SameLineIfFits(85);
        if(ImGui.SmallButton("Ship · OJ"))OpenRosterShip(s,false);
        SameLineIfFits(105);
        if(ImGui.SmallButton("Gil/day")){
            OpenVoyagePlanner(s.Row.Fc,s.Row.Name,s.Row.Rank,s.Parts,s.Saved,s.Observed?.Route);
            focusGilRoutes=true;gilPartsMode=2;
        }
        SameLineIfFits(105);
        if(ImGui.SmallButton("FC workshop"))OpenPartWorkshop(s.Key,null);
        SameLineIfFits(70);
        if(ImGui.SmallButton("Profit")){
            OpenVoyagePlanner(s.Row.Fc,s.Row.Name,s.Row.Rank,s.Parts,s.Saved,s.Observed?.Route);
            profitEquipped=true;profitFocus=true;
        }
        SameLineIfFits(75);
        if(ImGui.SmallButton("Options"))ImGui.OpenPopup("sub-settings");
        if(ImGui.BeginPopup("sub-settings")){
            ImGui.TextUnformatted(s.Label);
            DrawVoyageOrder(s.Row.Fc,s.Row.Name);
            if(ImGui.Button("Compare JORZ at rank cap"))OpenRosterShip(s,true);
            ImGui.TextUnformatted("FC strategies manage leveling orders only.");
            if(current?.Weekly==true){
                ImGui.TextUnformatted("Gil pair alternates #2 + #4 and #1 + #3 every seven days.");
                ImGui.TextUnformatted($"R{Policy.Start}+ with qualifying gear and unlocks. Capped subs keep farming.");
                ImGui.TextUnformatted("Fixed gil orders count toward two. Open places rotate among ready subs.");
            }else ImGui.TextUnformatted($"3+1 hands off to slot 4 when ready at R{Policy.Start}+. Fixed OJ or BEST occupies the gil job.");
            if(Handoff(s.Row.Fc) is {} settings){
                var bestGil=settings.BestGil;
                if(ImGui.Checkbox("Best gil/day with equipped parts",ref bestGil)){
                    settings=settings with{BestGil=bestGil};
                    SetHandoff(s.Row.Fc,settings);
                }
                if(ImGui.IsItemHovered())ImGui.SetTooltip("Off keeps fixed OJ. On chooses the best estimated daily gross from unlocked Fight Club routes that meet T3, optimal retrieval, favor and range at launch.");
                var one=settings.OneUnlocker;
                if(ImGui.Checkbox("One unlocker per FC",ref one))
                    SetHandoff(s.Row.Fc,settings with{OneUnlocker=one});
                if(ImGui.IsItemHovered())ImGui.SetTooltip("The highest-ranked leveling sub outside the gil job handles unlocks. Others focus on XP/day. Saved orders stay intact.");
                ImGui.TextUnformatted("Next dispatch estimate · "+s.Effective);
            }
            if(current is {Weekly:false} && s.Boat.Slot is >=0 and <3 && s.Boat.Fit && Policy.Leveling(s.Boat.Mode) &&
                ImGui.Button("Prefer this sub until #4 is ready"))
                SetHandoff(s.Row.Fc,Handoff(s.Row.Fc).GetValueOrDefault() with{Slot=s.Boat.Slot,Registration=s.Boat.Registration});
            ImGui.EndPopup();
        }
        ImGui.PopID();
    }
}
