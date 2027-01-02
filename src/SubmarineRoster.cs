using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Colors;
using Lumina.Excel.Sheets;
using Policy=EquinoxCompanion.SubmarineProgression;

namespace EquinoxCompanion;

public sealed partial class Plugin
{
    private sealed record RosterSub(FleetTimerRow Row,SubmarineDetails? Observed,CachedSubmarine? Saved,
        bool CachedFirst,ushort[] Parts,string Person,string Account,string Master,Policy.Boat Boat,
        string Check,IReadOnlySet<int> Sectors,Policy.BuildCheck Gear,string Advice="",bool SelectedOJ=false,string Effective="",string Upgrade="",
        Policy.Rotation? Rotation=null,string NextWeek="",string AfterExchange="")
    {
        public string Key=>Row.Fc+"/"+Row.Name;
        public bool SavedTraining {get;init;}
        public string Label=>Row.Name+" · R"+Row.Rank+" · "+Row.Company+" · "+Row.World;
        public bool NeedsUpgrade=>Upgrade.Length>0;
    }

    private readonly UiProjectionCache<RosterSub[]> rosterSubs=new(2000);
    private int rosterRevision,rosterSort;
    private string rosterFilter="",rosterSelection="",rosterPerson="";
    private bool rosterDescending=true,rosterHigh,rosterUpgrades;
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

    // Planning evidence only. A live launch still checks every stop with the game.
    private static HashSet<int> RecordedFleetSectors(SubmarineDisplayIndex index,string fc,byte[]? local)
    {
        var direct=index.Direct.GetValueOrDefault(fc);
        var cache=index.CompanyCaches.GetValueOrDefault(fc);
        return (local??[]).Select(id=>(int)id).Concat(direct?.UnlockedSectors??[])
            .Concat((direct?.Submarines??[]).SelectMany(s=>s.Route.Select(id=>(int)id)))
            .Concat((cache?.Data.Submarines??[]).SelectMany(s=>s.Route))
            .Where(id=>id is >0 and <=255).ToHashSet();
    }

    private RosterSub[] RosterSubs(FleetView view)=>rosterSubs.Get(view,rosterRevision.ToString(),Environment.TickCount64,()=>{
        var list=new List<RosterSub>();
        var kit=Policy.GilKit();
        var kitByRank=new Dictionary<int,Policy.BuildCheck>();
        foreach(var group in BuildFleetTimers(view,DateTimeOffset.UtcNow.ToUnixTimeSeconds()).GroupBy(r=>r.Fc)){
            var fc=group.Key;
            var first=group.First();
            var owner=view.Roster is {} roster ? SharedHousePresentation.ResolveFleetOwner(roster,fc,first.World,first.Company) : null;
            var direct=view.Index.Direct.GetValueOrDefault(fc);
            var sectors=RecordedFleetSectors(view.Index,fc,config.FleetUnlockedSectors.GetValueOrDefault(fc));
            bool unlocked=sectors.Contains(15)&&sectors.Contains(10);
            var enabled=Handoff(fc);
            var crew=new List<RosterSub>();
            foreach(var timer in group){
                var live=direct?.Submarines.FirstOrDefault(s=>s.Name==timer.Name);
                var (saved,newer,rank)=view.Index.VesselForReturn(fc,timer.Name,timer.Return,live);
                var parts=RecordedParts(live?.ReturnTime==timer.Return?live:null,saved,newer);
                var row=timer with{Rank=rank};
                var gear=OjBuildStatus(row.Rank,parts);
                var check=gear.Reason;
                if(check=="" && !unlocked)check="Verify O + J unlocks";
                if(live==null || live.RegisterTime==0 || live.Slot is <0 or >3)check="Verify workshop slot";
                var boat=new Policy.Boat(live?.Slot??-1,live?.RegisterTime??0,row.Rank,Order(fc,row.Name),check=="");
                if(row.Rank>0 && DataManager.GetExcelSheet<SubmarineRank>().TryGetRow((uint)row.Rank,out var rankInfo))
                    boat=boat with{Experience=StartingExp(fc,boat,row.Return,saved,rankInfo.ExpToNext)};
                // A planned fit is never credited to a role before it is installed.
                string upgrade="";
                if(gear.NeedsParts && (WorkshopTarget(fc,boat) is not {} assigned || assigned.Parts.SequenceEqual(kit))){
                    if(!kitByRank.TryGetValue(row.Rank,out var target))
                        kitByRank[row.Rank]=target=OjBuildStatus(row.Rank,kit);
                    if(Policy.RecommendGilKit(boat,gear,target,enabled!=null)){
                        var swaps=Policy.Upgrades(parts,kit).Count();
                        upgrade=$"{Policy.Code(parts)} → {Policy.Code(kit)} · {swaps} part"+(swaps==1?"":"s");
                        if(!unlocked)check+=" · Verify O + J unlocks";
                    }
                }
                crew.Add(new(row,live,saved,newer,parts,owner?.Person??"?",owner?.Account??"?",owner?.Name??"?",boat,check,sectors,gear,Upgrade:upgrade));
            }
            var fleet=crew.Select(s=>s.Boat).ToArray();
            var now=DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            var training=LevelPreference(fc);
            if(enabled is {Weekly:true} weekly)enabled=SubmarineLevelKits.Anchor(weekly,fleet,CurrentSubCap(),training,
                slot=>crew.First(s=>s.Boat.Slot==slot).Parts,now);
            var rotation=Policy.PlanFleet(fleet,enabled,CurrentSubCap(),now);
            var next=Policy.NextShift(fleet,rotation,CurrentSubCap(),now);
            var after=Policy.AfterSharing(fleet,next);
            bool mixed=enabled==null && fleet.Any(b=>b.Mode.StartsWith(CustomPlanPrefix,StringComparison.Ordinal));
            foreach(var s in crew){
                var b=s.Boat;
                bool savedTraining=mixed && Policy.Leveling(b.Mode) && b.Rank>0 && b.Rank<CurrentSubCap() &&
                    WorkshopTarget(fc,b)==null;
                var role=rotation.Order(b);
                bool chosen=rotation.Applies(b) && rotation.Farmers.Contains(b.Slot);
                var nextRole=next.Order(b);
                var afterRole=after.Order(b);
                var best=Policy.Best;
                if((role==Policy.Best || nextRole==Policy.Best) && b.Rank>0 &&
                    DataManager.GetExcelSheet<SubmarineRank>().TryGetRow((uint)b.Rank,out var level))
                    best=BestGilOrder(RankGilPlans(level,fc,s.Parts),p=>p.Points.All(id=>sectors.Contains((int)id)));
                var effective=role==Policy.Best?best:role;
                string farm=effective==Policy.Best?"BEST · verify access":effective.Replace("Preset · Fight Club · ","");
                var leveling=training!=null && SubmarineLevelKits.Training(rotation,b,CurrentSubCap());
                string advice=savedTraining?"EXP after farming reservations":
                    leveling?LevelKitStatus(training!,s.Parts):s.NeedsUpgrade ? "Upgrade build" :
                    chosen ? farm+(enabled?.Weekly==true ?
                        (b.Rank>=CurrentSubCap()?" · cap":" · weekly") : b.Slot==3 ? " · #4" : " · temporary") :
                    role==Policy.Best?BestOrderLabel(effective) :
                    role==Policy.OJ ? "Saved OJ" :
                    !Policy.Leveling(role) ? (role=="Off"?"Off":"Saved route") :
                    enabled?.Weekly==true && (b.Registration==0 || b.Slot is <0 or >3) ? "Verify workshop slots" :
                    b.Rank>=CurrentSubCap() ? "At cap · review route" :
                    enabled is {Weekly:false} && b.Slot==3 && b.Rank<Policy.Start ? $"#4 → R{Policy.Start}" :
                    b.Rank>=Policy.Start && s.Check!="" ? s.Check :
                    effective=="Level up + unlock" ? "Level + unlock" :
                    "Level → R"+CurrentSubCap();
                list.Add(s with{Advice=advice,SelectedOJ=chosen || role==Policy.Best,Effective=effective,Rotation=rotation,NextWeek=nextRole==Policy.Best?best:nextRole,AfterExchange=afterRole!=nextRole?afterRole:"",
                    SavedTraining=savedTraining,Upgrade=leveling || savedTraining?"":s.Upgrade});
            }
        }
        return list.OrderByDescending(s=>s.Row.Rank).ThenBy(s=>s.Row.Company).ThenBy(s=>s.Boat.Slot).ToArray();
    });

    private string RecordedOrder(string fc,string name,string saved)
    {
        if(saved=="Off" || (saved!=Policy.Best && Handoff(fc)==null))return saved;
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
        ImGui.InputTextWithHint("##sub-query","Sub, FC, build, advice…",ref rosterFilter,96);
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
        SameLineIfFits(ButtonWidth("Upgrades")+ImGui.GetFrameHeight());
        ImGui.Checkbox("Upgrades",ref rosterUpgrades);
        if(ImGui.IsItemHovered())ImGui.SetTooltip($"R{Policy.Start}+ with a confirmed OJ stat or range shortfall that {Policy.Code(Policy.GilKit())} fixes. Working builds stay on their current strategy.");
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
        var filtered=all.Where(s=>(!rosterHigh || s.Row.Rank>=Policy.Start) && (!rosterUpgrades || s.NeedsUpgrade)
            && (rosterPerson==""||s.Person==rosterPerson)
            && (rosterFilter=="" || (s.Label+" "+s.Master+" "+s.Person+" "+s.Account+" "+s.Advice+" "+s.Check+" "+s.Upgrade+" "+Policy.Code(s.Parts))
                .Contains(rosterFilter,StringComparison.OrdinalIgnoreCase)));
        var rows=(rosterDescending ? filtered.OrderByDescending(SortValue) : filtered.OrderBy(SortValue))
            .ThenBy(s=>s.Row.Company).ThenBy(s=>s.Boat.Slot).ToArray();
        SameLineIfFits(100);
        ImGui.TextDisabled($"{rows.Length}/{all.Length} subs");
        if(rosterUpgrades && rows.Length>0){
            var batch=$"Review {rows.Length} in FC workshop";
            SameLineIfFits(ButtonWidth(batch));
            if(ImGui.SmallButton(batch))OpenGilKitReview(rows);
            if(ImGui.IsItemHovered())ImGui.SetTooltip("Preselect just the filtered submarines. Review missing parts and stock before queuing anything.");
        }
        var selected=rows.FirstOrDefault(s=>s.Key==rosterSelection);
        if(selected!=null)DrawRosterActions(selected);
        else ImGui.TextDisabled("Select a sub for voyages and parts. Set rotations in FC strategies.");
        if(!ImGui.BeginTable("sub-roster",12,ImGuiTableFlags.ScrollX|ImGuiTableFlags.ScrollY|ImGuiTableFlags.RowBg|
            ImGuiTableFlags.SizingFixedFit|ImGuiTableFlags.Resizable|ImGuiTableFlags.Reorderable|ImGuiTableFlags.Hideable))return;
        foreach(var label in new[]{"Submarine","Rank","#","Next action","Person","FC","World","Account","Build","Return","Saved voyage","FC master"})
            ImGui.TableSetupColumn(label);
        ImGui.TableSetupScrollFreeze(1,1);ImGui.TableHeadersRow();
        foreach(var s in rows){
            var r=s.Row;
            ImGui.TableNextRow();ImGui.TableNextColumn();
            if(ImGui.Selectable(r.Name+"##roster-"+s.Key,s.Key==rosterSelection,ImGuiSelectableFlags.SpanAllColumns))
                rosterSelection=s.Key==rosterSelection?"":s.Key;
            DrawVesselBuildHover(s.Observed,s.Saved,s.CachedFirst,s.Label+"\n"+s.Advice+" · "+(s.Check==""?"OJ ready":s.Check)+
                (s.NeedsUpgrade?"\n"+s.Upgrade+"\nReview missing parts in FC workshop.":""));
            ImGui.TableNextColumn();ImGui.TextUnformatted(r.Rank>0?r.Rank.ToString():"?");
            ImGui.TableNextColumn();ImGui.TextUnformatted(s.Boat.Slot>=0?(s.Boat.Slot+1).ToString():"?");
            ImGui.TableNextColumn();
            if(s.NeedsUpgrade)ImGui.TextColored(ImGuiColors.ParsedGold,s.Advice);
            else ImGui.TextUnformatted(s.Advice);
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
        var current=Handoff(s.Row.Fc);
        ImGui.TextWrapped(s.Label+" · "+(s.NeedsUpgrade?"OJ · "+s.Check:s.Check==""?"OJ ready":s.Check));
        if(AutoFitStatus(s) is {Length:>0} fit)ImGui.TextWrapped(fit);
        if(s.Row.Rank>0 && DataManager.GetExcelSheet<SubmarineRank>().TryGetRow((uint)s.Row.Rank,out var level)){
            // A kit preview is deliberately local to the selected row. Keep
            // Equipped, voyage orders and profit forecasts on the observed parts.
            var plans=RankGilPlans(level,s.Row.Fc,s.NeedsUpgrade?Policy.GilKit():s.Parts);
            bool fixedOj=current is {} strategy ? !strategy.BestGil : s.Boat.Mode==Policy.OJ;
            bool Confirmed(GilPlan p)=>p.Points.All(id=>s.Sectors.Contains((int)id));
            var best=s.NeedsUpgrade && fixedOj ? plans.First(p=>p.Mode==Policy.OJ) :
                plans.FirstOrDefault(p=>p.Daily>0 && Confirmed(p))??plans[0];
            if(s.NeedsUpgrade)ImGui.TextColored(ImGuiColors.ParsedGold,s.Upgrade);
            if(best.Daily>0){
                if(s.NeedsUpgrade){
                    SameLineIfFits(ImGui.GetFontSize()*18);
                    ImGui.TextWrapped($"Kit estimate · {best.Route.Route} · {best.Daily:N0} gil/day"+(Confirmed(best)?"":" · verify unlocks"));
                }else ImGui.TextWrapped("Best equipped · "+best.Summary+(Confirmed(best)?"":" · verify unlocks"));
                if(ImGui.SmallButton((s.NeedsUpgrade?"Preview kit · ":"Preview ")+best.Route.Route)){
                    OpenVoyagePlanner(s.Row.Fc,s.Row.Name,s.Row.Rank,s.Parts,s.Saved,s.Observed?.Route);
                    PreviewGilRoute(best);
                }
                SameLineIfFits(ButtonWidth("Ship · OJ"));
            }else if(!s.NeedsUpgrade)ImGui.TextWrapped("Equipped · "+Policy.Code(s.Parts)+" · No full-rate estimate. "+plans.First(p=>p.Route.Route=="OJ").Summary);
        }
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
            ImGui.TextUnformatted("Next dispatch estimate · "+s.Effective);
            if(current!=null)ImGui.TextWrapped(!Policy.Enabled(s.Boat)?"Off · Choose a saved voyage to enable.":
                s.Rotation?.Applies(s.Boat)==true?"FC strategy takes priority. Your saved voyage stays unchanged.":
                "Using saved voyage. See FC strategies → Details for requirements.");
            ImGui.EndPopup();
        }
        ImGui.PopID();
    }
}
