using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Colors;
using F=EquinoxCompanion.SubmarineForecast;
using I=EquinoxCompanion.SubmarineIncome;
using P=EquinoxCompanion.SubmarineProgression;

namespace EquinoxCompanion;

public sealed partial class Plugin
{
    private bool incomeOpen,incomeCalendar;
    private int incomeGroup;
    private sealed class IncomeState(string stamp,FleetView view,RosterSub[][] groups,RankTables tables,DateTimeOffset start)
    {
        internal readonly string Stamp=stamp;
        internal readonly FleetView View=view;
        internal readonly RosterSub[][] Groups=groups;
        internal readonly RankTables Tables=tables;
        internal readonly DateTimeOffset Start=start;
        internal readonly List<I.Company> Companies=[];
        internal readonly CancellationTokenSource Stop=new();
        internal int Scanned,Skipped;
        internal Task<I.Result>? Work;
        internal I.Result? Ready;
        internal string Error="";
        internal long Next;
    }
    private IncomeState? incomeState;
    private void StopIncome()
    {
        if(incomeState is not {} state)return;
        state.Stop.Cancel();state.Stop.Dispose();
        if(state.Work?.IsFaulted==true)_=state.Work.Exception;
        incomeState=null;
    }

    // Capture one workshop per frame. Game sheets, inventory, character
    // permissions and configuration never leave the game thread as services.
    private IncomeState? IncomeUpdate(F.Report report,bool refresh)
    {
        if(returnHistory is not {} history || !ReferenceEquals(history.LocalItems,report.Input.Items))return null;
        var ticks=Environment.TickCount64;
        string stamp=$"{rosterRevision}/{haulOlder}/{incomeCalendar}/{config.AutoFitSubmarineUpgrades}/"+
            $"{config.RestockSubmarinesFromChest}/{report.Input.Cost}/{history.Stamp}";
        if(refresh || incomeState?.Stamp!=stamp || incomeState is {Next:>0} old && ticks>=old.Next)StopIncome();
        if(incomeState==null){
            if(GetFleetView() is not {} view)return null;
            var groups=RosterSubs(view).GroupBy(s=>s.Row.Fc).Select(g=>g.DistinctBy(s=>s.Key).ToArray()).ToArray();
            incomeState=new(stamp,view,groups,CaptureRankTables(),DateTimeOffset.Now);
        }
        var state=incomeState;
        if(state.Ready!=null || state.Error!="")return state;
        if(state.Scanned<state.Groups.Length){
            var crew=state.Groups[state.Scanned++];
            var first=crew[0];string fc=first.Row.Fc;
            try{
                var data=CaptureRanks(state.View,fc,crew,Handoff(fc),state.Start.ToUnixTimeSeconds(),out var source,state.Tables);
                var members=(state.View.Roster?.People??[]).SelectMany(p=>p.Characters)
                    .Where(c=>c.FcId==fc && c.FcMember!=false).Select(c=>c.Name);
                state.Companies.Add(new(fc,first.Row.Company,first.Person,first.Row.World,
                    crew.Select(s=>s.Row.Name).ToArray(),data){Source=source,Operators=string.Join(" ",members)});
            }catch(Exception){state.Skipped+=crew.Length;}
            return state;
        }
        if(state.Work==null){
            // Merged receipts provide pickup times and identify paid voyages.
            // Only matching local reports supply actual route and sector data.
            var input=new I.Input(state.Start.ToUnixTimeSeconds(),I.Windows(state.Start,incomeCalendar),
                report.Input with{Items=history.Items},state.Companies.ToArray(),history.Hauls,config.VoyageLootReports.ToArray(),haulOlder);
            var token=state.Stop.Token;
            state.Work=Task.Run(()=>I.Calculate(input,token),token);
        }else if(state.Work.IsCompleted){
            try{state.Ready=state.Work.GetAwaiter().GetResult();}
            catch(Exception ex){state.Error="Unable to estimate this fleet · "+ex.Message;}
            state.Next=ticks+120_000;
        }
        return state;
    }

    private sealed record IncomeLine(string Label,I.Amount[] Values,string Detail);
    private sealed record IncomeView(I.Amount[] Total,IncomeLine[] Lines,int Companies,int Active,int Off,int Blocked,int UnknownXp);
    private readonly UiProjectionCache<IncomeView> incomeViews=new(0);
    private IncomeView FilterIncome(I.Result result)
    {
        var key=$"{incomeGroup}/{haulPerson}/{haulWorld}/{haulQuery}";
        return incomeViews.Get(result,key,Environment.TickCount64,()=>{
            var query=haulQuery.Trim();
            var chosen=result.Ships.Where(s=>(haulPerson==""||s.Company.Person==haulPerson) &&
                (haulWorld==""||s.Company.World==haulWorld) && (query==""||
                 $"{s.Company.Name} {s.Name} {s.Company.World} {s.Company.Operators}".Contains(query,StringComparison.OrdinalIgnoreCase))).ToArray();
            // Always simulate the full workshop before filtering. Hiding a
            // partner in the table cannot give a ship a different weekly role.
            var active=chosen.Where(s=>s.Enabled).ToArray();
            var total=I.Sum(active,result.Windows.Length);
            var lines=new List<IncomeLine>();
            if(incomeGroup!=0){
                foreach(var group in active.GroupBy(s=>incomeGroup==1?s.Company.Fc:s.Company.Fc+"/"+s.Name)){
                    var first=group.First();
                    var company=first.Company;
                    string title=company.Name+" · "+company.World;
                    var amounts=I.Sum(group,result.Windows.Length);
                    string policy=company.Data.Strategy switch{null=>"Saved orders",{Weekly:true}=>"Weekly 2+2",_=>"3+1"};
                    var info=new List<string>{title+" · "+company.Person+" · "+policy,
                        $"Typical pickup delay · {first.Delay/60d:N0} min · {company.Source}"};
                    foreach(var s in group){
                        info.Add($"{s.Name} · R{s.Initial.Boat.Rank} → {string.Join(" / ",s.Ranks.Take(3).Select(r=>"R"+r))} (week / month / year)");
                        info.Add($"  {s.Initial.Boat.Mode} · {P.Code(s.Initial.Parts)} · {s.FirstRoute} → {s.LastRoute[2]}");
                        if(s.Problem.Length>0)info.Add("  "+s.Problem);
                    }
                    if(incomeGroup==2)title=first.Name+" · "+title;
                    lines.Add(new(title,amounts,string.Join("\n",info)));
                }
            }
            return new(total,lines.OrderByDescending(l=>l.Values[2].Npc).ToArray(),
                active.Select(s=>s.Company.Fc).Distinct().Count(),active.Length,chosen.Length-active.Length,
                active.Count(s=>s.Problem!=""),active.Count(s=>s.Initial.Experience==null &&
                    s.Initial.Boat.Rank<s.Company.Data.Levels.Length-1));
        });
    }

    private static string IncomeValue(I.Amount amount)=>amount.Returns>0 && amount.Missing==amount.Returns?
        "Unknown":$"{amount.Npc:N0}"+(amount.Missing>0?"*":"");
    private static string IncomeDetail(I.Window window,I.Amount a)
    {
        var from=DateTimeOffset.FromUnixTimeSeconds(window.From).LocalDateTime;
        var to=DateTimeOffset.FromUnixTimeSeconds(window.Until).LocalDateTime;
        var net=a.Net is double amount?$"{amount:N0} gil":"unknown · missing price or trip data";
        return $"{from:g} to {to:g} (end excluded)\n"+
            $"{a.Returns:N0} returns · {a.Farm:N0} qualified Fight Club · {a.Personal:N0} use past drops\n"+
            $"{a.New77} reach R77 · {a.NewCap} reach the rank cap · {a.Missing} unpriced voyages\n"+
            $"{a.Tanks:N0} tanks · ~{a.Kits:N0} kits · after supplies {net}";
    }

    private void DrawIncome(F.Report report)
    {
        ImGui.SetNextItemWidth(ImGui.GetFontSize()*8);
        if(ImGui.BeginCombo("##income-window",incomeCalendar?"Next calendar":"From now")){
            if(ImGui.Selectable("From now",!incomeCalendar))incomeCalendar=false;
            if(ImGui.Selectable("Next calendar",incomeCalendar))incomeCalendar=true;
            ImGui.EndCombo();
        }
        SameLineIfFits(ButtonWidth("Refresh forecast"));
        bool refresh=ImGui.SmallButton("Refresh forecast");
        SameLineIfFits(ImGui.GetFontSize()*11);
        ImGui.Checkbox("Include old reports",ref haulOlder);
        var state=IncomeUpdate(report,refresh);
        if(state==null){ImGui.TextDisabled("Reading fleet records…");return;}
        if(state.Error!=""){ImGui.TextWrapped(state.Error);return;}
        if(state.Ready is not {} result){
            ImGui.TextWrapped(state.Work==null?$"Reading workshops · {state.Scanned}/{state.Groups.Length}":
                "Simulating voyages, rank gains and farming rotations…");
            return;
        }
        var view=FilterIncome(result);
        ImGui.TextWrapped($"{view.Active} enabled subs · {view.Companies} FCs · {view.Off} off · as of {state.Start:t}");
        if(state.Skipped+view.Blocked>0 || view.Total.Any(a=>a.Missing>0))
            ImGui.TextColored(ImGuiColors.ParsedGold,$"Partial · {state.Skipped} unread · {view.Blocked} stopped early · * unpriced returns excluded");
        if(view.Active==0){ImGui.TextWrapped("No enabled submarines match. Check the filters and saved voyage orders.");return;}
        if(ImGui.BeginTable("income-periods",3,ImGuiTableFlags.SizingStretchSame|ImGuiTableFlags.BordersInnerV)){
            for(int i=0;i<3;i++){
                var window=result.Windows[i];var a=view.Total[i];
                ImGui.TableNextColumn();ImGui.BeginGroup();
                ImGui.TextUnformatted(window.Label);
                ImGui.TextColored(ImGuiColors.ParsedGold,IncomeValue(a)+" gil");
                if(a.Returns==0 || a.Missing<a.Returns){
                    ImGui.TextUnformatted($"~{a.Npc/window.Days:N0} / day");
                    ImGui.TextDisabled($"End ~{a.LastWeek/7:N0} / day");
                }
                ImGui.TextUnformatted($"{a.Returns:N0} returns");
                ImGui.EndGroup();
                if(ImGui.IsItemHovered())ImGui.SetTooltip(IncomeDetail(window,a));
            }
            ImGui.EndTable();
        }
        var week=view.Total[0];var year=view.Total[2];
        if(week.Missing==0 && year.Missing==0 && week.Returns>0 && year.Returns>0){
            double delta=year.LastWeek/7-week.Npc/result.Windows[0].Days;
            ImGui.TextWrapped($"Year-end pace vs next week · {delta:+#,0;-#,0;0} gil/day");
        }
        ImGui.TextWrapped("NPC gil before costs · End = final 7-day average");
        WorkshopInfoHover("Hover over a total for the forecast dates and costs.");
        if(ImGui.CollapsingHeader("How the fleet grows")){
            ImGui.TextWrapped($"Last 8 weeks · {result.Samples} hauls matched to local route reports ({result.Older} older) · {result.Timed} confirmed pickup times across the fleet.");
            ImGui.TextWrapped("Paired collections help estimate pickup delays and prevent counting a voyage twice. Personal drop rates use only hauls that match route reports on this client.");
            ImGui.TextWrapped("Each return adds route EXP before the next job. Saved orders, BEST, unlocks and FC rotations are checked again. Automatic refits use recorded stock for two shifts at the start, at R77, at cap and when a part reaches its required rank.");
            ImGui.TextWrapped("Recent route or sector drops are blended with Fight Club or catalog estimates. Pickup uses the FC median with at least three samples, otherwise the fleet median or immediate pickup.");
            ImGui.TextWrapped($"Assumes continued dispatch, supplies, successful targeted discoveries and no new subs. {view.UnknownXp} unknown EXP bars start at zero. Actual drops and delays vary. Market Board sales excluded.");
        }
        ImGui.SetNextItemWidth(ImGui.GetFontSize()*10);
        ImGui.Combo("##income-breakdown",ref incomeGroup,"Year by month\0Free companies\0Submarines\0");
        SameLineIfFits(140);
        ImGui.TextDisabled(incomeGroup==0?"Rank milestones count new arrivals":"Hover names for ranks and routes");
        view=FilterIncome(result);
        if(incomeGroup==0){
            if(!BeginStockTable("income-months",[new(incomeCalendar?"Month":"From",6),new("NPC gil",7),new("Gil/day",6),
                new("Farm trips",5),new("+R77",3),new("+R"+CurrentSubCap(),3)],0))return;
            for(int i=3;i<result.Windows.Length;i++){
                var a=view.Total[i];var w=result.Windows[i];
                ImGui.TableNextRow();StockCell(w.Label);
                if(ImGui.IsItemHovered())ImGui.SetTooltip(IncomeDetail(w,a));
                StockCell(IncomeValue(a),true);
                StockCell(a.Missing>0 && a.Returns==a.Missing?"—":$"{a.Npc/w.Days:N0}",true);
                StockNumber(a.Farm);StockNumber(a.New77);StockNumber(a.NewCap);
            }
        }else{
            if(!BeginStockTable("income-companies-"+incomeGroup,[new(incomeGroup==1?"FC":"Submarine",11),
                new("Week",6.5f),new("Month",7),new("Year",8)],0))return;
            foreach(var line in view.Lines){
                ImGui.TableNextRow();StockCell(line.Label);
                if(ImGui.IsItemHovered())ImGui.SetTooltip(line.Detail);
                for(int i=0;i<3;i++){
                    StockCell(IncomeValue(line.Values[i]),true);
                    if(ImGui.IsItemHovered())ImGui.SetTooltip(IncomeDetail(result.Windows[i],line.Values[i]));
                }
            }
        }
        ImGui.EndTable();
    }
}
