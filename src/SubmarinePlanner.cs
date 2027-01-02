using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Colors;
using Lumina.Excel.Sheets;
using SearchBuilds=EquinoxCompanion.SubmarineBuildSearch;

namespace EquinoxCompanion;

public sealed partial class Plugin
{
    private bool plannerFocus, plannerIgnoreUnlocks, plannerMustVisit;
    private string plannerFc = "", plannerVessel = "", plannerQuery = "";
    private int plannerMaxRank;
    private int plannerRank = 1, plannerTarget = 2, plannerHours, plannerFuel, plannerObservedRank;
    private long? plannerExperience;
    private ushort[] plannerParts = [3,4,1,2], plannerEquipped = [];
    private (SubmarineDisplayIndex? Index,string Fc,byte[]? Local,byte[] Known) plannerUnlocks;
    private byte[] PlannerSectors()
    {
        if(plannerFc.Length==0)return [];
        var local=config.FleetUnlockedSectors.GetValueOrDefault(plannerFc);
        if(GetFleetView()?.Index is not {} index)return local??[];
        if(!ReferenceEquals(plannerUnlocks.Index,index) || plannerUnlocks.Fc!=plannerFc || plannerUnlocks.Local!=local)
            plannerUnlocks=(index,plannerFc,local,RecordedFleetSectors(index,plannerFc,local).Order().Select(id=>(byte)id).ToArray());
        return plannerUnlocks.Known;
    }
    private Task<uint[]>? plannerSearch;
    private static readonly string[] PlannerSlots = ["Hull", "Stern", "Bow", "Bridge"];
    private static readonly string[] PlannerClasses = ["Shark","Unkiu","Whale","Coelacanth","Syldra","Modified Shark","Modified Unkiu","Modified Whale","Modified Coelacanth","Modified Syldra"];

    private void OpenVoyagePlanner(string fc, string name, int rank, ushort[]? observed, CachedSubmarine? cached, byte[]? route)
    {
        profitAll=profitEquipped=profitFocus=focusShip=focusGilRoutes=false;
        profitSelected=profitFilter="";
        gilPartsMode=1;
        plannerCompareKey="";
        plannerFc = fc;
        plannerVessel = name;
        plannerRank = plannerObservedRank = Math.Max(1,rank);
        plannerTarget = plannerRank + 1;
        plannerExperience = cached?.Rank == rank ? cached.CurrentExp : null;
        plannerEquipped = observed is {Length:4} && observed.All(x => x > 0) ? observed.ToArray() :
            cached?.PartItems.Select(id => (ushort)(id > 0 ? DataManager.GetExcelSheet<Item>().GetRowOrDefault((uint)id)?.AdditionalData.RowId ?? 0 : 0)).ToArray() ?? [];
        plannerParts = plannerEquipped is {Length:4} && plannerEquipped.All(x => x > 0 && x <= 40) ? plannerEquipped.ToArray() : [3,4,1,2];
        var mode = RecordedOrder(fc,name,Order(fc,name));
        var chosen = ResolveVoyagePlan(mode);
        var recorded = route?.Select(x => (uint)x) ?? cached?.Route.Select(x => (uint)x) ?? [];
        planPoints = (chosen.Length > 0 ? chosen.AsEnumerable() : recorded)
            .Where(x => x is > 0 and <= 255 && DataManager.GetExcelSheet<SubmarineExploration>().TryGetRow(x,out var row) && !row.StartingPoint)
            .Distinct().Take(5).ToList();
        if (planPoints.Count > 0) planMap = Sector(planPoints[0]).Map.RowId;
        planName = mode.StartsWith("Plan · ") ? mode[7..] : "";
        RestoreLootTargets(planName);
        lootFocus=false;
        plannerFocus = true;
        OpenSubmarines();
    }

    private void DrawPlannerVesselPicker()
    {
        if (!ImGui.BeginCombo("Submarine",plannerVessel.Length == 0 ? "Custom build" : plannerVessel)) return;
        if (ImGui.Selectable("Custom build",plannerVessel.Length == 0) && plannerVessel.Length > 0)
        {
            plannerFc = plannerVessel = "";
            plannerObservedRank = 0;
            plannerExperience = null;
            plannerEquipped = [];
        }
        var view = GetFleetView();
        if (view == null) ImGui.TextDisabled("Loading fleets…");
        else
        {
            var index = view.Index;
            foreach (var fc in index.Direct.Keys.Union(index.CompanyCaches.Keys).Order())
            {
                var direct = index.Direct.GetValueOrDefault(fc);
                var cache = index.CompanyCaches.GetValueOrDefault(fc);
                var observed = direct?.Submarines ?? [];
                var cached = cache?.Data.Submarines ?? [];
                var names = observed.Select(x=>x.Name).Union(cached.Select(x=>x.Name)).Where(x=>x.Length>0).Order();
                foreach (var name in names)
                {
                    var live = observed.FirstOrDefault(x=>x.Name==name);
                    var saved = cached.FirstOrDefault(x=>x.Name==name);
                    var newer=saved!=null && (live==null || cache!.ImportedAt>direct!.At);
                    var rank = newer && saved!.Rank>0 ? saved.Rank : live?.Rank ?? saved?.Rank ?? 1;
                    var company = direct?.FcName ?? cache?.FcName ?? fc;
                    if (ImGui.Selectable($"{name} · R{rank} · {company}##{fc}/{name}",plannerFc==fc && plannerVessel==name))
                        OpenVoyagePlanner(fc,name,rank,RecordedParts(live,saved,newer),saved,newer?null:live?.Route);
                }
            }
        }
        ImGui.EndCombo();
    }

    private void DrawPlannerParts()
    {
        if (!ImGui.BeginTable("planner-parts", 5, ImGuiTableFlags.SizingFixedFit | ImGuiTableFlags.RowBg | ImGuiTableFlags.BordersInnerV)) return;
        ImGui.TableSetupColumn("Class");
        foreach (var slot in PlannerSlots) ImGui.TableSetupColumn(slot);
        ImGui.TableHeadersRow();
        for (int type=0; type<PlannerClasses.Length; type++)
        {
            ImGui.TableNextRow();
            ImGui.TableNextColumn();
            ImGui.TextUnformatted(PlannerClasses[type]);
            for (int slot=0; slot<4; slot++)
            {
                ImGui.TableNextColumn();
                var id = (ushort)(4*type+(slot+2)%4+1);
                if (ImGui.RadioButton("##part"+id,plannerParts[slot]==id)) plannerParts[slot]=id;
            }
        }
        ImGui.EndTable();
        if (plannerEquipped.Length==4 && plannerEquipped.All(id=>id is >0 and <=40) && ImGui.SmallButton("Restore equipped build"))
        {
            plannerParts=plannerEquipped.ToArray();
            plannerRank=Math.Clamp(plannerObservedRank,1,plannerMaxRank);
        }
    }

    private void DrawPlannerRoute()
    {
        if (ImGui.BeginCombo("Sea",DataManager.GetExcelSheet<SubmarineMap>().GetRow(planMap).Name.ToString()))
        {
            foreach (var sea in DataManager.GetExcelSheet<SubmarineMap>().Where(x=>x.RowId!=0 && x.Name.ToString().Length>0))
                if (ImGui.Selectable(sea.Name.ToString(),planMap==sea.RowId) && planMap!=sea.RowId)
                {
                    planMap=sea.RowId;
                    planPoints.Clear();
                    lootTargets.Clear();
                }
            ImGui.EndCombo();
        }
        DrawSubmarineRoute(planPoints.Select(x=>(int)x),$"Selected sectors · {planPoints.Count}/5");
        var unlocks=PlannerSectors();
        if (ImGui.BeginTable("planner-sectors", 3, ImGuiTableFlags.SizingFixedFit | ImGuiTableFlags.RowBg | ImGuiTableFlags.BordersInnerV))
        {
            ImGui.TableSetupColumn("Sector");
            ImGui.TableSetupColumn("Rank");
            ImGui.TableSetupColumn("FC unlock");
            ImGui.TableHeadersRow();
            foreach (var row in DataManager.GetExcelSheet<SubmarineExploration>())
            {
                if (row.StartingPoint || row.RowId is 0 or >255 || row.Map.RowId!=planMap || row.Destination.ToString().Length==0) continue;
                ImGui.TableNextRow();
                ImGui.TableNextColumn();
                var selected=planPoints.Contains(row.RowId);
                ImGui.BeginDisabled(!selected && planPoints.Count>=5);
                if (ImGui.Checkbox($"{row.Location} · {row.Destination}##{row.RowId}",ref selected))
                {
                    if (selected) planPoints.Add(row.RowId);
                    else{
                        planPoints.Remove(row.RowId);
                        foreach(var goal in lootTargets.Where(p=>p.Value==row.RowId).ToArray())lootTargets.Remove(goal.Key);
                    }
                }
                ImGui.EndDisabled();
                ImGui.TableNextColumn();
                ImGui.TextUnformatted(row.RankReq.ToString());
                ImGui.TableNextColumn();
                ImGui.TextUnformatted(unlocks.Length==0 ? "Unknown" : unlocks.Contains((byte)row.RowId) ? "Unlocked" : "Unconfirmed");
            }
            ImGui.EndTable();
        }
    }

    private void DrawFarmingTargets(Dictionary<uint,uint> targets)
    {
        if(targets.Count==0)return;
        string Label(KeyValuePair<uint,uint> p)=>$"{SearchItemName(p.Key)} ({Sector(p.Value).Location})";
        var text=string.Join(" · ",targets.Take(3).Select(Label));
        ImGui.TextWrapped("Loot · "+text+(targets.Count>3?$" · +{targets.Count-3}":""));
        if(targets.Count>3 && ImGui.IsItemHovered())
            ImGui.SetTooltip(string.Join("\n",targets.Select(Label)));
    }

    private void DrawCustomLootTargets()
    {
        if(planPoints.Count==0)return;
        ImGui.SameLine();
        ImGui.SetNextItemWidth(ImGui.GetFontSize()*10);
        int count=lootTargets.Count(t=>planPoints.Contains(t.Value));
        if(!ImGui.BeginCombo("##route-targets",count==0?"Loot targets…":$"Loot targets · {count}"))return;
        LoadFleetLoot();
        ImGui.TextDisabled("Pick a stop for each item, then save the plan.");
        foreach(var point in planPoints){
            var stop=fleetLoot!.FirstOrDefault(l=>l.Sector==point);
            if(stop==null)continue;
            ImGui.Separator();
            ImGui.TextUnformatted(Sector(point).Destination.ToString());
            foreach(var id in stop.Items){
                var tier=stop.Tier(id);
                if(tier==0)continue;
                bool selected=lootTargets.GetValueOrDefault(id)==point;
                if(ImGui.Checkbox($"{SearchItemName(id)} · T{tier}+##loot-{point}-{id}",ref selected)){
                    // Changing priorities here never removes a route stop.
                    if(selected)lootTargets[id]=point;
                    else lootTargets.Remove(id);
                }
            }
        }
        ImGui.EndCombo();
    }

    private void DrawPlannerPlanControls()
    {
        ImGui.SetNextItemWidth(Math.Max(110,ImGui.GetContentRegionAvail().X*0.52f));
        ImGui.InputTextWithHint("##planner-name","Plan name",ref planName,60);
        ImGui.SameLine();
        if (ImGui.SmallButton("Load…")) ImGui.OpenPopup("planner-load");
        if (ImGui.BeginPopup("planner-load"))
        {
            void Choices(IEnumerable<KeyValuePair<string,uint[]>> choices,bool paired)
            {
                foreach (var (name,points) in choices.OrderBy(x=>x.Key))
                {
                    if (points.Length==0) continue;
                    bool picked=ImGui.Selectable(name);
                    HoverVoyageLoot(points);
                    if (picked)
                    {
                        planName=name;
                        planPoints=points.ToList();
                        planMap=Sector(points[0]).Map.RowId;
                        RestoreLootTargets(paired ? name : "");
                    }
                }
            }
            if (ImGui.BeginMenu("Paired plans")) { Choices(config.VoyagePlans,true); ImGui.EndMenu(); }
            if (ImGui.BeginMenu("Presets")) {
                DrawRankedGilPresets();
                Choices(PopularVoyagePlans.Where(p=>!SubmarineProgression.Routes.Any(r=>p.Key=="Fight Club · "+r.Route)),false);
                ImGui.EndMenu();
            }
            ImGui.EndPopup();
        }
        ImGui.SameLine();
        if (ImGui.SmallButton("Clear draft"))
        {
            planName="";
            planPoints.Clear();
            lootTargets.Clear();
        }
        if(plannerFc.Length>0 && planPoints.Count>0){
            var known=PlannerSectors();
            var missing=planPoints.Where(id=>!known.Contains((byte)id)).ToArray();
            if(missing.Length>0){
                var steps=SubmarineVoyagePolicy.DiscoverySteps(missing,id=>known.Contains(id));
                ImGui.TextColored(ImGuiColors.ParsedGold,SectorHint(missing,steps));
            }
        }
        ImGui.BeginDisabled(planName.Trim().Length==0 || planPoints.Count==0);
        bool save=ImGui.SmallButton("Save plan");
        bool assign=false;
        if (plannerVessel.Length>0)
        {
            ImGui.SameLine();
            var route=planPoints.Count==0 ? null : OrderedDraft();
            bool impossible=route!=null && route.Minimum>route.Ceiling;
            ImGui.BeginDisabled(impossible);
            assign=ImGui.SmallButton("Save and assign to "+plannerVessel);
            ImGui.EndDisabled();
            if(impossible && ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
                ImGui.SetTooltip("This route exceeds every current build. Save the draft or remove a stop.");

        }
        if (save || assign)
        {
            SaveOrderedVoyage(assign);
        }
        ImGui.EndDisabled();
    }

    private float plannerFooterHeight;
    private void DrawVoyagePlanner()
    {
        var ranks = DataManager.GetExcelSheet<SubmarineRank>();
        if (plannerMaxRank == 0) plannerMaxRank = (int)ranks.Last(r => r.Capacity > 0).RowId;
        var maxRank = plannerMaxRank;
        bool wide=ImGui.GetContentRegionAvail().X>ImGui.GetFontSize()*26;
        if(wide) ImGui.SetNextItemWidth(ImGui.GetContentRegionAvail().X*0.39f);
        DrawPlannerVesselPicker();
        if(wide) { ImGui.SameLine(); ImGui.SetNextItemWidth(ImGui.GetContentRegionAvail().X*0.52f); }
        if (ImGui.SliderInt("Rank",ref plannerRank,1,maxRank)) plannerTarget = Math.Max(plannerRank,plannerTarget);
        var rank = ranks.GetRow((uint)plannerRank);
        var parts = plannerParts.Select(id => DataManager.GetExcelSheet<SubmarinePart>().GetRow(id)).ToArray();
        var stats = FleetStats((uint)plannerRank,plannerParts);
        var capacity = parts.Sum(p => (int)p.Components);
        var valid = capacity <= rank.Capacity && parts.All(p => p.Rank <= plannerRank);
        if (!valid) ImGui.TextWrapped("This build exceeds the rank or component capacity. Choose compatible parts under Build.");
        var footerSpace=Math.Min(ImGui.GetContentRegionAvail().Y*0.45f,
            plannerFooterHeight>0 ? plannerFooterHeight : ImGui.GetFrameHeightWithSpacing()*6);
        if (ImGui.BeginTabBar("voyage-planning"))
        {
        if (BeginFleetTab("Build",footerSpace))
        {
            if (plannerVessel.Length > 0)
                ImGui.TextWrapped(plannerEquipped is {Length:4} && plannerEquipped.All(x=>x is > 0 and <=40)
                    ? "Equipped · " + string.Join(" / ", plannerEquipped.Select(x=>PlannerClasses[(x-1)/4]))
                    : "Equipped parts unavailable. Choose a hypothetical build below.");
            DrawPlannerParts();
            EndFleetTab();
        }
        if (BeginFleetTab("Route",footerSpace))
        {
            if(ImGui.SmallButton("Choose loot…")) OpenFleetLoot();
            DrawCustomLootTargets();
            DrawFarmingTargets(lootTargets);
            DrawPlannerRoute();
            EndFleetTab();
        }
        if (BeginFleetTab("Best EXP",footerSpace))
        {
            DrawPlannerSearch(valid,stats.Speed,stats.Range);
            EndFleetTab();
        }
        if (BeginFleetTab("Ship",footerSpace,focusShip?ImGuiTabItemFlags.SetSelected:ImGuiTabItemFlags.None))
        {
            focusShip=false;gilPartsMode=1;profitEquipped=false;
            DrawPlannerBuildComparison(rank);
            EndFleetTab();
        }
        if (BeginFleetTab("Gil/day",footerSpace,focusGilRoutes?ImGuiTabItemFlags.SetSelected:ImGuiTabItemFlags.None))
        {
            focusGilRoutes=false;
            DrawGilRoutes(rank);
            EndFleetTab();
        }
        if (BeginFleetTab("Profit",footerSpace,profitFocus?ImGuiTabItemFlags.SetSelected:ImGuiTabItemFlags.None))
        {
            profitFocus=false;
            DrawVoyageProfit();
            EndFleetTab();
        }
        if (BeginFleetTab("Leveling",footerSpace))
        {
            plannerTarget = Math.Clamp(plannerTarget,plannerRank,maxRank);
            ImGui.SliderInt("Target rank",ref plannerTarget,plannerRank,maxRank);
            if (plannerTarget == plannerRank) ImGui.TextUnformatted("Target rank reached.");
            else if (planPoints.Count > 0 && valid && planPoints.All(x=>Sector(x).RankReq<=plannerRank) && PlannerRouteOrder(stats.Speed,stats.Range).Length>0)
            {
                long needed = 0;
                for (var r = plannerRank; r < plannerTarget; r++) needed += ranks.GetRow((uint)r).ExpToNext;
                var exp = plannerRank == plannerObservedRank ? plannerExperience : null;
                needed = Math.Max(0, needed - (exp ?? 0));
                var reward = planPoints.Sum(id => (long)Sector(id).ExpReward);
                if (reward > 0)
                {
                    long launches = (needed+reward-1)/reward;
                    long tanks = launches * planPoints.Sum(id => (int)Sector(id).CeruleumTankReq);
                    ImGui.TextWrapped($"{launches:N0} launches repeating this route · {needed:N0} base XP needed · {tanks:N0} C.T total.");
                }
                ImGui.TextWrapped(exp.HasValue ? $"Uses {exp:N0} recorded XP in this rank." : "Assumes zero XP in the starting rank.");
            }
            else ImGui.TextWrapped("Choose a reachable route and compatible parts for a leveling estimate.");
            EndFleetTab();
        }
        if (BeginFleetTab("Info",footerSpace))
        {
            ImGui.TextWrapped("Stat colors use the highest breakpoint among selected sectors. White means unknown. Red is below minimum. Pink meets T2 or Normal. Green hits the final target exactly. Gold exceeds it. Parentheses show the target.");
            ImGui.TextWrapped("Best EXP compares base XP/day for routes of up to five sectors on this map, including the fixed 12 hours, travel and survey time. Bonus XP and bonus loot are variable.");
            ImGui.TextWrapped("Ship ranks part combinations by their fastest reachable order, then by repair cost.");
            ImGui.TextWrapped("Custom plans compare estimated target items per day when data is available. A → B → G defaults to Pelagic Clay and Basaltic Clay if you leave the targets empty. The preview uses the draft build. Active FC strategies and explicit workshop fits take priority.");
            ImGui.TextWrapped("Leveling projects repeats of the draft route. Repair estimates start with four fully repaired parts.");
            ImGui.TextWrapped("Save plan shares the route and loot targets through Journal pairing. Save and assign also shares this vessel’s voyage choice. Planning parts and rank are local previews.");
            EndFleetTab();
        }
        ImGui.EndTabBar();
        }
        // Ship and Gil/day can change the build or rank in the same frame.
        if(rank.RowId!=plannerRank || !parts.Select(x=>(ushort)x.RowId).SequenceEqual(plannerParts)){
            rank=ranks.GetRow((uint)plannerRank);
            parts=plannerParts.Select(id=>DataManager.GetExcelSheet<SubmarinePart>().GetRow(id)).ToArray();
            stats=FleetStats((uint)plannerRank,plannerParts);
            capacity=parts.Sum(p=>(int)p.Components);
            valid=capacity<=rank.Capacity && parts.All(p=>p.Rank<=plannerRank);
        }
        ImGui.BeginChild("planner-summary",System.Numerics.Vector2.Zero,false);
        var footerStart=ImGui.GetCursorPosY();
        ImGui.Separator();
        var bp=RouteBreakpoints();
        int Threshold(int n)=>bp.Length==5 ? bp[n] : 0;
        var route=planPoints.Count>0 ? OrderedDraft() : null;
        int surveillance=rank.SurveillanceBonus+parts.Sum(p=>(int)p.Surveillance);
        int retrieval=rank.RetrievalBonus+parts.Sum(p=>(int)p.Retrieval);
        int favor=rank.FavorBonus+parts.Sum(p=>(int)p.Favor);
        DrawRuleNumber(VoyageStat.Surveillance, "Surv.",surveillance,Threshold(0),Threshold(1));
        ImGui.SameLine();
        DrawRuleNumber(VoyageStat.Retrieval, "Retr.",retrieval,Threshold(2),Threshold(3));
        ImGui.SameLine();
        DrawRuleNumber(VoyageStat.Favor, "Favor",favor,Threshold(4));
        DrawRuleNumber(VoyageStat.Range, "Range",stats.Range,route?.Distance??0);
        ImGui.SameLine();
        ImGui.TextUnformatted($"{SubmarineProgression.Code(plannerParts)} · Speed {stats.Speed} · R.K {parts.Sum(p=>(int)p.RepairMaterials)} · Capacity {capacity}/{rank.Capacity}");
        if(route!=null)
        {
            ImGui.TextWrapped(OrderedDraftLabel(route));
            HoverVoyageLoot(route.Order);
            bool ratesShown=false;
            if(valid && stats.Range>=route.Minimum && plannerRank>=route.Rank)
            {
                var order=PlannerRouteOrder(stats.Speed,stats.Range);
                ImGui.TextWrapped(plannerOrderSummary);
                if(order.Length==planPoints.Count)
                    ratesShown=DrawPlannerRewardRates(order,surveillance,retrieval,favor,stats.Speed,stats.Range);
            }
            DrawRouteWarning(route);
            ImGui.TextDisabled(!config.AutoFitSubmarineUpgrades?"Custom plan · Auto-fit off":
                "Auto-fit on return · "+(ratesShown?"Target items/day":lootTargets.Count==0?"T2, Normal, Favor":"Selected loot first")+
                (config.RestockSubmarinesFromChest?" · bags + saved FC parts":" · bags only"));
        }
        DrawPlannerPlanControls();
        plannerFooterHeight=ImGui.GetCursorPosY()-footerStart+2*ImGui.GetStyle().ItemSpacing.Y;
        ImGui.EndChild();
    }

    private string plannerOrderKey = "", plannerOrderSummary = "";
    private uint[] plannerOrder = [];
    private (int,int,int,int,int) plannerRewardStats;
    private uint[] plannerRewardOrder=[];
    private Dictionary<uint,uint> plannerRewardTargets=[];
    private string plannerRewardSummary="";

    private bool DrawPlannerRewardRates(uint[] order,int surveillance,int retrieval,int favor,int speed,int range)
    {
        var stats=(surveillance,retrieval,favor,speed,range);
        bool same=plannerRewardStats==stats && order.AsSpan().SequenceEqual(plannerRewardOrder) &&
            lootTargets.Count==plannerRewardTargets.Count;
        if(same)foreach(var (item,sector) in lootTargets)
            if(!plannerRewardTargets.TryGetValue(item,out var prior) || prior!=sector){same=false;break;}
        if(!same){
            var rates=PlanRewardRates(order,lootTargets,surveillance,retrieval,favor,speed,range);
            var text=RewardRateText(rates);
            plannerRewardSummary=text.Length==0?"":"Estimated · "+text;
            plannerRewardStats=stats;
            plannerRewardOrder=order.ToArray();
            plannerRewardTargets=new(lootTargets);
        }
        if(plannerRewardSummary.Length==0)return false;
        ImGui.TextWrapped(plannerRewardSummary);
        if(ImGui.IsItemHovered())ImGui.SetTooltip(
            "Estimated items per 24 hours for the previewed build, assuming immediate redeployment.\n"+
            "Each stop uses its loot tier, retrieval and favor. Actual drops vary."+
            (lootTargets.Count==0?"\nA → B → G uses Pelagic Clay and Basaltic Clay by default.":""));
        return true;
    }

    private uint[] PlannerRouteOrder(int speed,int range)
    {
        var key = $"{speed}/{range}/{string.Join(",",planPoints)}";
        if (key != plannerOrderKey)
        {
            plannerOrderKey = key;
            plannerOrder = OrderFleetRoute(planPoints.ToArray(),speed,range);
            plannerOrderSummary = DescribeFleetRoute(plannerOrder,speed,range);
        }
        return plannerOrder;
    }

    private bool focusShip;
    private int shipSort,shipPage;
    private SearchBuilds.Build[] plannerBuilds = [];

    private void PreviewGilShip(bool endgame,bool recorded=false)
    {
        plannerRank=endgame ? CurrentSubCap() : Math.Clamp(Math.Max(SubmarineProgression.Start,recorded?plannerObservedRank:plannerRank),1,CurrentSubCap());
        plannerTarget=Math.Min(plannerRank+1,CurrentSubCap());
        planName=endgame?"Fight Club · JORZ":"Fight Club · OJ";
        planPoints=PopularVoyagePlans[planName].ToList();
        planMap=Sector(planPoints[0]).Map.RowId;
        lootTargets.Clear();
        plannerIgnoreBreakpoints=plannerIgnoreFavor=plannerBaseParts=false;
        plannerLootTier=plannerRetrievalTier=2;
        shipSort=0;shipPage=0;focusShip=true;plannerCompareKey="";
    }

    private SearchBuilds.Build[] SearchShipBuilds(SubmarineRank rank,uint[] points,ushort[] equipped,
        bool baseOnly,int surveillance,int retrieval,int favor,bool bestOnly=false,ushort[]? fixedParts=null)
    {
        if(points.Length is <1 or >5 || !AvailableRoute(points,(int)rank.RowId,_=>true))return [];
        var sheet=DataManager.GetExcelSheet<SubmarinePart>();
        var slots=Enumerable.Range(0,4).Select(slot=>Enumerable.Range(0,10)
            .Select(type=>sheet.GetRow((uint)(4*type+(slot+2)%4+1)))
            .Where(p=>fixedParts==null || fixedParts.Length==4 && fixedParts[slot]==p.RowId)
            .Select(p=>new SearchBuilds.Part((ushort)p.RowId,p.Rank,p.Components,p.Speed,p.Range,p.Surveillance,p.Retrieval,p.Favor,p.RepairMaterials)).ToArray()).ToArray();
        var port=DataManager.GetExcelSheet<SubmarineExploration>().First(r=>r.StartingPoint && r.Map.RowId==Sector(points[0]).Map.RowId);
        var all=points.Select(Sector).Prepend(port).ToArray();
        return SearchBuilds.Find(new((int)rank.RowId,rank.Capacity,rank.SpeedBonus,rank.RangeBonus,
            rank.SurveillanceBonus,rank.RetrievalBonus,rank.FavorBonus),slots,equipped,baseOnly,surveillance,retrieval,favor,
            speed=>SearchBuilds.Routes(points.Length,(i,j)=>{
                var leg=FleetLeg(all[i],all[j],speed);
                return new(leg.Seconds+(int)(all[j].SurveyDurationmin*4200.0/speed),leg.Distance);
            }),bestOnly);
    }
    private int plannerMinSurveillance, plannerMinRetrieval, plannerMinFavor;
    private bool plannerBaseParts, plannerIgnoreBreakpoints, plannerIgnoreFavor;
    private int plannerLootTier=2, plannerRetrievalTier=2;
    private string plannerCompareKey = "";

    private void DrawPlannerBuildComparison(SubmarineRank rank)
    {
        if(ImGui.SmallButton($"OJ · R{SubmarineProgression.Start}+")){PreviewGilShip(false);return;}
        if(ImGui.IsItemHovered())ImGui.SetTooltip($"Preview OJ at the recorded rank or R{SubmarineProgression.Start}, whichever is higher. Resets Ship filters.");
        ImGui.SameLine();
        if(ImGui.SmallButton("JORZ · R"+CurrentSubCap())){PreviewGilShip(true);return;}
        if(ImGui.IsItemHovered())ImGui.SetTooltip("Preview an endgame gil route with T3, optimal retrieval and favor.");
        SameLineIfFits(100);
        if(ImGui.SmallButton("Compare gil/day")){focusGilRoutes=true;gilPartsMode=1;}
        if (planPoints.Count == 0) { ImGui.TextWrapped("Choose sectors in Route to compare builds."); return; }
        var limits=RouteBreakpoints();
        ImGui.TextWrapped("Selected route · "+string.Join(" → ",planPoints.Select(id=>Sector(id).Location.ToString())));
        var ranking=RankGilPlans(rank,plannerFc,plannerParts);
        if(ranking[0].Daily>0){
            var best=ranking[0];
            ImGui.TextWrapped("Best for selection · "+best.Summary+(best.Known?"":" · verify unlocks"));
        }
        ImGui.Checkbox("Ignore breakpoints",ref plannerIgnoreBreakpoints);
        if (ImGui.IsItemHovered()) ImGui.SetTooltip("Use your own minimum loot stats. Rank, capacity and voyage range still apply.");
        SameLineIfFits(ButtonWidth("Unmodified parts only")+ImGui.GetFrameHeight());
        ImGui.Checkbox("Unmodified parts only",ref plannerBaseParts);
        int surveillanceMinimum, retrievalMinimum, favorMinimum;
        if (plannerIgnoreBreakpoints)
        {
            ImGui.InputInt("Minimum surveillance",ref plannerMinSurveillance);
            ImGui.InputInt("Minimum retrieval",ref plannerMinRetrieval);
            ImGui.InputInt("Minimum favor",ref plannerMinFavor);
            surveillanceMinimum=Math.Max(0,plannerMinSurveillance);
            retrievalMinimum=Math.Max(0,plannerMinRetrieval);
            favorMinimum=Math.Max(0,plannerMinFavor);
        }
        else
        {
            if (limits.Length!=5)
            {
                ImGui.TextWrapped("Missing loot thresholds for this route. Select Ignore breakpoints to compare by custom minimums.");
                return;
            }
            ImGui.TextWrapped($"Surveillance · T2 {limits[0]} / T3 {limits[1]}     Retrieval · Normal {limits[2]} / Optimal {limits[3]}     Favor {limits[4]}");
            ImGui.SetNextItemWidth(75);
            ImGui.Combo("Loot tier",ref plannerLootTier,"T1\0T2\0T3\0");
            SameLineIfFits(90+ButtonWidth("Retrieval"));
            ImGui.SetNextItemWidth(90);
            ImGui.Combo("Retrieval",ref plannerRetrievalTier,"Poor\0Normal\0Optimal\0");
            SameLineIfFits(ButtonWidth("Ignore favor")+ImGui.GetFrameHeight());
            ImGui.Checkbox("Ignore favor",ref plannerIgnoreFavor);
            surveillanceMinimum=plannerLootTier==0 ? 0 : limits[plannerLootTier-1];
            retrievalMinimum=plannerRetrievalTier==0 ? 0 : limits[plannerRetrievalTier+1];
            favorMinimum=plannerIgnoreFavor ? 0 : limits[4];
        }
        if(!AvailableRoute(planPoints.ToArray(),(int)rank.RowId,_=>true)){
            ImGui.TextWrapped("Check rank and route. Choose up to five different sectors in the same sea.");
            return;
        }
        if(plannerFc.Length>0){
            var known=PlannerSectors();
            if(planPoints.Any(id=>!known.Contains((byte)id)))
                ImGui.TextWrapped("Preview only · some sector unlocks are unconfirmed for this FC.");
        }
        ImGui.SetNextItemWidth(ImGui.GetFontSize()*10);
        ImGui.Combo("Order##ship",ref shipSort,"Fastest\0Fewest swaps\0Fewest modified\0Fewest repair kits\0");
        var key=$"{rank.RowId}/{surveillanceMinimum}/{retrievalMinimum}/{favorMinimum}/{plannerBaseParts}/{shipSort}/{string.Join(",",planPoints)}/{string.Join(",",plannerEquipped)}";
        if(key!=plannerCompareKey){
            var builds=SearchShipBuilds(rank,planPoints.ToArray(),plannerEquipped,plannerBaseParts,surveillanceMinimum,retrievalMinimum,favorMinimum);
            plannerBuilds=builds.OrderBy(r=>shipSort switch{1=>r.Changes,2=>r.Modified,3=>r.Repair,_=>r.Seconds})
                .ThenBy(r=>r.Seconds).ThenBy(r=>r.Repair).ThenBy(r=>r.Changes).ToArray();
            plannerCompareKey=key;
            shipPage=0;
        }
        if(plannerBuilds.Length==0){ImGui.TextWrapped("No compatible build meets these requirements.");return;}
        if(shipSort==0 && !plannerParts.SequenceEqual(plannerBuilds[0].Parts) &&
            ImGui.SmallButton("Preview fastest · "+SubmarineProgression.Code(plannerBuilds[0].Parts))){
            plannerParts=plannerBuilds[0].Parts.ToArray();shipPage=0;
        }
        var picked=plannerBuilds.FirstOrDefault(b=>b.Parts.AsSpan().SequenceEqual(plannerParts));
        if(picked!=null){
            ImGui.TextUnformatted($"{SubmarineProgression.Code(picked.Parts)} · range {picked.Range}/{picked.Needed} · {picked.Modified} modified");
            if(plannerVessel.Length>0){
                if(ImGui.SmallButton("Prepare selected parts in FC workshop"))
                    OpenPartWorkshop(plannerFc+"/"+plannerVessel,plannerParts.ToArray());
            }
        }else ImGui.TextWrapped("Select a matching build below to preview its stats and prepare parts.");
        const int pageSize=20;
        var lastPage=(plannerBuilds.Length-1)/pageSize;
        ImGui.BeginDisabled(shipPage==0);
        if(ImGui.SmallButton("<##ship-prev"))shipPage--;
        ImGui.EndDisabled();
        ImGui.SameLine();ImGui.TextUnformatted($"{shipPage+1}/{lastPage+1} · {plannerBuilds.Length:N0} builds");
        ImGui.SameLine();ImGui.BeginDisabled(shipPage==lastPage);
        if(ImGui.SmallButton(">##ship-next"))shipPage++;
        ImGui.EndDisabled();
        if(lastPage>1){
            ImGui.SetNextItemWidth(-1);
            int pageNumber=shipPage+1;
            if(ImGui.SliderInt("##ship-page",ref pageNumber,1,lastPage+1,"Page %d"))shipPage=Math.Clamp(pageNumber-1,0,lastPage);
        }
        if(!ImGui.BeginTable("build-comparison",8,ImGuiTableFlags.SizingFixedFit|ImGuiTableFlags.RowBg|ImGuiTableFlags.BordersInnerV|ImGuiTableFlags.ScrollX,
            new System.Numerics.Vector2(0,ImGui.GetTextLineHeightWithSpacing()*(Math.Min(pageSize,plannerBuilds.Length-shipPage*pageSize)+3))))return;
        ImGui.TableSetupColumn("Parts");
        ImGui.TableSetupColumn("Duration");
        ImGui.TableSetupColumn("R.K");
        ImGui.TableSetupColumn("Surv.");
        ImGui.TableSetupColumn("Retr.");
        ImGui.TableSetupColumn("Favor");
        ImGui.TableSetupColumn("Swaps");
        ImGui.TableSetupColumn("Range");
        ImGui.TableHeadersRow();
        int Limit(int i)=>limits.Length==5 ? limits[i] : 0;
        foreach (var result in plannerBuilds.Skip(shipPage*pageSize).Take(pageSize))
        {
            var time = TimeSpan.FromSeconds(result.Seconds);
            var names = string.Join(" / ",result.Parts.Select(x => PlannerClasses[(x-1)/4]));
            ImGui.TableNextRow();
            ImGui.TableNextColumn();
            var codes=SubmarineProgression.Code(result.Parts);
            var partsCellEnd=ImGui.GetCursorScreenPos().X+ImGui.GetContentRegionAvail().X;
            if (ImGui.Selectable(codes+"##"+string.Join(",",result.Parts),plannerParts.SequenceEqual(result.Parts),ImGuiSelectableFlags.SpanAllColumns)) plannerParts=result.Parts.ToArray();
            if (ImGui.IsItemHovered() && ImGui.GetMousePos().X<partsCellEnd) ImGui.SetTooltip(names);
            ImGui.TableNextColumn(); ImGui.TextUnformatted($"{(int)time.TotalHours}h {time.Minutes}m");
            ImGui.TableNextColumn(); ImGui.TextUnformatted(result.Repair.ToString());
            ImGui.TableNextColumn(); DrawRuleNumber(VoyageStat.Surveillance, "", result.Surveillance, Limit(0), Limit(1), compact:true);
            ImGui.TableNextColumn(); DrawRuleNumber(VoyageStat.Retrieval, "", result.Retrieval, Limit(2), Limit(3), compact:true);
            ImGui.TableNextColumn(); DrawRuleNumber(VoyageStat.Favor, "", result.Favor, Limit(4), compact:true);
            ImGui.TableNextColumn(); ImGui.TextUnformatted(plannerEquipped.Length==4 && plannerEquipped.All(id=>id>0)?result.Changes.ToString():"?");
            ImGui.TableNextColumn(); ImGui.TextUnformatted($"{result.Range}/{result.Needed}");
        }
        ImGui.EndTable();
    }

    private void DrawPlannerSearch(bool valid,int speed,int range)
    {
        ImGui.TextWrapped($"Voyage map · {DataManager.GetExcelSheet<SubmarineMap>().GetRow(planMap).Name}");
        ImGui.InputInt("Maximum hours (0 = unlimited)",ref plannerHours);
        ImGui.InputInt("Maximum tanks (0 = unlimited)",ref plannerFuel);
        plannerHours = Math.Clamp(plannerHours,0,168);
        plannerFuel = Math.Clamp(plannerFuel,0,9999);
        ImGui.Checkbox("Include every sector in the draft",ref plannerMustVisit);
        ImGui.Checkbox("Include unverified or locked sectors in preview",ref plannerIgnoreUnlocks);
        var known = PlannerSectors();
        if (known.Length == 0 && !plannerIgnoreUnlocks) ImGui.TextWrapped("FC unlocks unavailable. Open the voyage panel or include unverified sectors for a preview.");
        var required = plannerMustVisit ? planPoints.ToArray() : [];
        var key = $"{plannerFc}/{planMap}/{plannerRank}/{speed}/{range}/{plannerHours}/{plannerFuel}/{plannerIgnoreUnlocks}/{string.Join(",",required)}/{string.Join(",",known)}";
        var running = plannerSearch is {IsCompleted:false};
        ImGui.BeginDisabled(!valid || running || known.Length == 0 && !plannerIgnoreUnlocks);
        if (ImGui.Button(running ? "Calculating…" : "Find highest base XP/day"))
        {
            var sheet = DataManager.GetExcelSheet<SubmarineExploration>();
            var port = sheet.First(r => r.StartingPoint && r.Map.RowId == planMap);
            var rows = sheet.Where(r => !r.StartingPoint && r.RowId is >0 and <=255 && r.Map.RowId == planMap &&
                r.RankReq <= plannerRank && (plannerIgnoreUnlocks || known.Contains((byte)r.RowId))).Prepend(port).ToArray();
            var legs = new (int Seconds,int Range)[rows.Length,rows.Length];
            for (int i=0;i<rows.Length;i++)
                for(int j=1;j<rows.Length;j++)
                {
                    var leg = FleetLeg(rows[i],rows[j],speed);
                    legs[i,j]=(leg.Seconds+(int)(rows[j].SurveyDurationmin*4200.0/speed),leg.Distance);
                }
            var stops = rows.Select(r=>(Id:r.RowId,XP:(long)r.ExpReward,Fuel:(int)r.CeruleumTankReq)).ToArray();
            int seconds = plannerHours == 0 ? int.MaxValue : plannerHours*3600, fuel = plannerFuel == 0 ? int.MaxValue : plannerFuel;
            plannerQuery = key;
            plannerSearch = Task.Run(()=>SubmarineVoyagePolicy.FindPlannerRoute(stops,legs,required,range,seconds,fuel));
        }
        ImGui.EndDisabled();
        if (plannerSearch is {IsFaulted:true}) { _ = plannerSearch.Exception; ImGui.TextWrapped("Calculation failed. Try again."); }
        if (key != plannerQuery || plannerSearch is not {IsCompletedSuccessfully:true}) return;
        var best = plannerSearch.Result;
        if (best.Length == 0) { ImGui.TextWrapped("No route satisfies these limits."); return; }
        DrawSubmarineRoute(best.Select(x=>(int)x),"Highest base XP/day");
        ImGui.TextWrapped(DescribeFleetRoute(best,speed,range));
        if (ImGui.Button("Use in route draft")){
            planPoints=best.ToList();
            foreach(var target in lootTargets.Where(t=>!planPoints.Contains(t.Value)).ToArray())lootTargets.Remove(target.Key);
        }
    }

}
