using Dalamud.Bindings.ImGui;
using F=EquinoxCompanion.SubmarineForecast;
using Policy=EquinoxCompanion.SubmarineProgression;

namespace EquinoxCompanion;

public sealed partial class Plugin
{
    private bool profitAll;
    private string profitSelected="",profitFilter="",profitFleetFilter="";
    private int profitSort;
    private static bool ProfitInput(string name,int value,int min,int max,Action<int> change)
    {
        ImGui.SetNextItemWidth(ImGui.GetFontSize()*8);
        if(!ImGui.InputInt(name,ref value))return false;
        change(Math.Clamp(value,min,max));
        return true;
    }
    private void ProfitSettings()
    {
        if(!ImGui.TreeNode("Costs, drops and assumptions"))return;
        var costs=ProfitCosts();
        bool save=ProfitInput("Gil per tank",costs.Tank,0,999999999,v=>config.VoyageTankGil=v);
        save|=ProfitInput("Gil per repair kit",costs.Kit,-1,999999999,v=>config.VoyageKitGil=v);
        save|=ProfitInput("Trips per repair if unknown",costs.Interval,1,100,v=>config.VoyageRepairInterval=v);
        save|=ProfitInput("Market fee %",costs.Fee,0,100,v=>config.VoyageSaleFee=v);
        save|=ProfitInput("Share of world demand %",costs.Share,1,100,v=>config.VoyageMarketShare=v);
        if(save)SaveConfiguration();
        ImGui.TextWrapped("Tank 0 excludes FC credits · Kit -1 uses the 7-day world median");
        SameLineIfFits(32);
        WorkshopInfoHint("Enter your crafting cost if known. Recorded repair intervals for each vessel, build, route and part take priority over the fallback.");
        ImGui.Checkbox("Prefer my recorded returns",ref profitPersonal);
        ImGui.Checkbox("Allow below optimal retrieval",ref profitAllowLowRetrieval);
        ImGui.TextWrapped("Requires FC unlocks, rank, range, T3 surveillance and favor. Lower retrieval adds uncertainty.");
        SameLineIfFits(32);
        WorkshopInfoHint("Compares presets, saved routes, your draft and single sectors. Community estimates use one reward per stop. Personal estimates use recorded returns where available, including extra hauls. Both pool builds. BEST uses separate Fight Club benchmarks.");
        ImGui.TextWrapped("7-day market demand · NPC fallback · orders unchanged");
        SameLineIfFits(32);
        WorkshopInfoHint("Assumes immediate redeployment. Sales use the local median after fees. Existing stock and other submarines’ projected drops compete for seven days of demand. Remaining units sell to NPCs.");
        ImGui.TreePop();
    }
    private static string ProfitDaily(F.Return row)=>row.Net is double value?$"{value:N0} net/day":$"{row.Score:N0}/day before repairs";
    private static string ProfitKey(F.Plan plan)=>plan.Name+"#"+string.Join(",",plan.Points);

    private void DrawVoyageProfit()
    {
        if(ImGui.SmallButton(profitAll?"Selected sub":"Fleet recommendations"))profitAll=!profitAll;
        ImGui.SameLine();
        if(ImGui.SmallButton("Stored loot"))ShowStored();
        if(!profitAll){
            if(ImGui.RadioButton("Planner parts",!profitEquipped))profitEquipped=false;
            ImGui.SameLine();
            if(ImGui.RadioButton("Equipped",profitEquipped))profitEquipped=true;
        }
        ProfitSettings();
        var r=EconomyReport();
        if(r==null){ImGui.TextDisabled("Calculating fleet estimates…");return;}
        if(profitAll){DrawProfitFleet(r);return;}
        if(r.Input.Preview is not {} b){
            ImGui.TextWrapped("Select a recorded submarine and a valid build. FC unlocks and its home world are needed for recommendations.");
            return;
        }
        ImGui.TextWrapped($"{b.World} · R{b.Rank} · {Policy.Code(b.Parts)} · {b.Unlocked.Count} known sectors");
        PriceControls("Check route prices on this world",RoutePriceItems(r,[b.World]));
        if(r.DraftIssue.Length>0)ImGui.TextWrapped("Draft · "+r.DraftIssue);
        if(r.Preview.Length==0){
            ImGui.TextWrapped("No qualifying route. Check FC unlocks, rank, parts, range and loot thresholds.");
            return;
        }
        var top=r.Preview[0];
        ImGui.TextWrapped($"Best estimate · {top.Trip.Plan.Name} · {ProfitDaily(top)}");
        if(top.Missing>0 || top.Net==null || !r.Input.Prices.Keys.Any(k=>k.World==b.World))
            ImGui.TextWrapped("Partial estimates · missing sales use NPC values. Set kit cost or check prices to fill missing repair costs.");
        var selected=r.Preview.FirstOrDefault(x=>ProfitKey(x.Trip.Plan)==profitSelected)
            ??r.Preview.FirstOrDefault(x=>x.Trip.Plan==r.Input.Draft)??top;
        ImGui.SetNextItemWidth(ImGui.GetContentRegionAvail().X*.54f);
        ImGui.InputTextWithHint("##profit-filter","Find route or item…",ref profitFilter,90);
        ImGui.SameLine();ImGui.SetNextItemWidth(-1);
        ImGui.Combo("##profit-sort",ref profitSort,"Estimated profit\0NPC / day\0Market / day\0Duration\0");
        if(ImGui.BeginListBox("##profit-plans",new System.Numerics.Vector2(-1,ImGui.GetTextLineHeightWithSpacing()*5))){
            IEnumerable<F.Return> ordered=profitSort switch{
                1=>r.Preview.OrderByDescending(t=>t.Npc),
                2=>r.Preview.OrderByDescending(t=>t.Board),
                3=>r.Preview.OrderBy(t=>t.Trip.Seconds),
                _=>r.Preview};
            foreach(var row in ordered){
                var trip=row.Trip;
                if(profitFilter!="" && !trip.Plan.Name.Contains(profitFilter,StringComparison.OrdinalIgnoreCase) &&
                    !trip.Units.Keys.Any(key=>r.Input.Items[key].Name.Contains(profitFilter,StringComparison.OrdinalIgnoreCase)))continue;
                string score=profitSort==1?$"{row.Npc:N0} NPC/day":profitSort==2?$"{row.Board:N0} MB/day":
                    profitSort==3?$"{trip.Seconds/3600}h {trip.Seconds/60%60:00}m":ProfitDaily(row);
                var id=ProfitKey(trip.Plan);
                if(ImGui.Selectable($"{trip.Plan.Name} · {score}##profit{id}",selected==row)){profitSelected=id;selected=row;}
                if(ImGui.IsItemHovered())ImGui.SetTooltip($"NPC {row.Npc:N0}/day · MB {row.Board:N0}/day · {ProfitDaily(row)}\n"+
                    string.Join(" → ",trip.Order.Select(i=>r.Input.Stops[i].Label)));
            }
            ImGui.EndListBox();
        }
        DrawProfitDetail(r,b,selected);
    }

    private void DrawProfitFleet(F.Report r)
    {
        var worlds=SaleWorlds(r);
        PriceControls($"Check all route prices · {worlds.Length} fleet worlds",RoutePriceItems(r,worlds));
        ImGui.TextWrapped("Equipped parts and recorded rank · changing several subs can saturate the same market.");
        SameLineIfFits(32);
        WorkshopInfoHint("Each recommendation changes one submarine while keeping the rest of your fleet unchanged.");
        ImGui.TextWrapped($"{r.Fleet.Length} known builds · {r.Supply.Covered} repeat routes included in supply. Missing prices use NPC values.");
        ImGui.SetNextItemWidth(-1);
        ImGui.InputTextWithHint("##profit-fleet","Submarine, world, FC or route…",ref profitFleetFilter,90);
        foreach(var row in r.Fleet.OrderByDescending(x=>x.Best?.Score)){
            var sub=row.Sub;
            if(!(sub.Label+" "+row.Best?.Trip.Plan.Name).Contains(profitFleetFilter,StringComparison.OrdinalIgnoreCase))continue;
            ImGui.PushID(sub.Key);
            ImGui.Separator();
            ImGui.TextWrapped(sub.Label+" · "+Policy.Code(sub.Parts));
            if(row.Best is {} best){
                ImGui.TextWrapped($"{best.Trip.Plan.Name} · {ProfitDaily(best)}"+(best.Missing>0?" · partial":""));
                if(ImGui.SmallButton("Inspect recommendation") && GetFleetView() is {} view &&
                    RosterSubs(view).FirstOrDefault(s=>s.Key==sub.Key) is {} match){
                    OpenVoyagePlanner(match.Row.Fc,match.Row.Name,match.Row.Rank,match.Parts,match.Saved,match.Observed?.Route);
                    profitEquipped=profitFocus=true;profitAll=false;
                    profitSelected=ProfitKey(best.Trip.Plan);profitFilter="";
                }
            }else ImGui.TextDisabled("No qualifying unlocked route.");
            ImGui.PopID();
        }
    }

    private void DrawProfitDetail(F.Report r,F.Boat b,F.Return row)
    {
        var t=row.Trip;
        ImGui.TextWrapped($"{t.Plan.Name} · {t.Seconds/3600}h {t.Seconds/60%60:00}m · range {t.Range}/{b.Range} · {ProfitDaily(row)}");
        ImGui.TextWrapped(string.Join(" → ",t.Order.Select(x=>r.Input.Stops[x].Label)));
        if(t.Plan!=r.Input.Draft && ImGui.SmallButton("Preview as draft")){
            planMap=Sector(t.Order[0]).Map.RowId;
            planPoints=t.Order.ToList();lootTargets.Clear();
            planName=t.Plan.Name.StartsWith("Saved · ")?t.Plan.Name[8..]:t.Plan.Name;
            RestoreLootTargets(planName);profitSelected="";profitFilter="";
            if(profitEquipped){plannerRank=b.Rank;plannerParts=b.Parts.ToArray();}
        }
        ImGui.TextWrapped($"All NPC · {row.Npc:N0} gil/day");
        ImGui.TextWrapped($"Mixed · MB {row.Board:N0} + NPC {row.Fallback:N0} − fees {row.Fees:N0} gil/day");
        ImGui.TextWrapped($"Fuel · {t.Tanks} tanks/trip · {row.Fuel:N0} gil/day · repairs {row.Kits:N2} kits/day · {row.Repair?.ToString("N0")??"unknown"} gil/day ({row.Learned}/4 parts learned)");
        ImGui.TextWrapped($"Stock and demand limit {row.Limited} drops · {row.Missing} unpriced · uncapped MB {row.Potential:N0}/day");
        if(t.LowRetrieval>0)ImGui.TextWrapped($"Below optimal retrieval for {t.LowRetrieval} stops. Drop estimates are uncertain.");
        ImGui.TextWrapped($"{t.PersonalStops}/{t.Order.Length} stops use your {t.Samples:N0} recorded returns. Other stops use one community reward each.");
        foreach(var point in t.Order){
            var s=r.Input.Stops[point];
            if(!ImGui.TreeNode(s.Label+" · drop rates and quantities##rates"+point))continue;
            foreach(var d in s.Drops.OrderByDescending(d=>d.Item.Vendor*d.Community.Yield)){
                ImGui.PushID((int)d.Item.Id);
                ImGui.TextWrapped(d.Item.Name+" · NPC "+d.Item.Vendor.ToString("N0"));
                ItemRightClick(d.Item.Id);
                void Source(string label,F.Sample sample){
                    if(sample.Count==0)return;
                    ImGui.TextWrapped($"{label} · {sample.Hits:N0}/{sample.Count:N0} ({sample.Frequency:P2}) · {sample.PerHit:N2} per hit · {sample.Yield:N3} avg.");
                }
                Source("Community",d.Community);Source("Yours",d.Personal);
                if(d.Personal.Count==0)ImGui.TextDisabled("No personal observations.");
                if(d.Item.Market){
                    var demand=r.Supply.Get(b.World,d.Item.Id);
                    ImGui.TextWrapped($"Market {demand.Price?.Median.ToString("N0")??"—"} · {SalePace(demand.Price)} · held {demand.Held:N0} · fleet +{demand.DailyFleet:N2}/day");
                    if(ImGui.SmallButton("Compare worlds"))ShowStored(d.Item.Id);
                }
                ImGui.PopID();
            }
            ImGui.TreePop();
        }
    }
}
