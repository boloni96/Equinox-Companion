using F=EquinoxCompanion.SubmarineMilestones;
using L=EquinoxCompanion.SubmarineLevelKits;
using P=EquinoxCompanion.SubmarineProgression;
using X=EquinoxCompanion.SubmarineExchange;

namespace EquinoxCompanion;

public sealed partial class Plugin
{
    // Copy the same evidence that the Details popup uses. Do not change its
    // selected operator, cancel its worker or pool bags across characters.
    private WeeklyForecast CaptureWeeklyForecast(FleetView view,StrategyFleet fleet,RosterSub[] crew,
        P.Choice weekly,long now,RankTables tables)
    {
        string fc=fleet.Id;
        var state=new RankPreview{RecordedStock=[]};
        if(rankPreview.Company==fc && rankPreview.Pairing==config.PairingKey)
            state.Selected=rankPreview.Selected;
        var input=CaptureRanks(view,fc,crew,weekly,now,out string source,tables,state);
        var boats=input.Crew.Select(s=>s.Boat).ToArray();
        int cap=input.Levels.Length-1;
        var anchored=L.Anchor(weekly,boats,cap,input.Preference,
            slot=>input.Crew.First(s=>s.Boat.Slot==slot).Parts,now);
        var rotation=P.PlanFleet(boats,anchored,cap,now);
        var current=P.AfterSharing(boats,rotation);
        var next=P.AfterSharing(boats,P.NextShift(boats,rotation,cap,now));
        bool priority=config.AutoFitSubmarineUpgrades && weekly.ShareParts &&
            input.PrioritizeGil && L.Automatic(input.Preference);
        int forming=priority?P.StartingFarmers(boats,weekly,now):0;
        int following=forming==0?0:P.StartingFarmers(boats,weekly,now+P.Week);
        var sharing=WeeklyPreview(view,crew,now);
        var labels=crew.Select((s,i)=>{
            var step=fleet.Report?.Steps.ElementAtOrDefault(i)??default;
            string detail=step.Action && (!rotation.Active || !s.Gear.NeedsParts || s.Boat.Rank<P.Start)?
                step.Text:sharing?.Hints.GetValueOrDefault(s.Boat.Slot)??"";
            return new WeeklyForecastLabel(s.Row.Name,FcTarget(current,s.Boat,forming),FcTarget(next,s.Boat,following),
                s.Check,s.Gear.NeedsParts,detail);
        }).ToArray();
        var names=Enumerable.Range(1,40).ToDictionary(i=>(ushort)i,i=>FitPart((ushort)i));
        return new(fc,input,labels,priority,source,state.Operator,state.Verified,state.ChestCoverage,
            state.StockSummary,state.Locations,state.RecordedStock!.ToArray(),names);
    }

    private sealed record WeeklyForecastLabel(string Name,string ThisWeek,string NextWeek,string Check,
        bool NeedsParts,string Detail);

    // Only immutable captures go into the export worker. Simulate through the
    // second boundary, including both shifts, without projecting to rank cap.
    private sealed record WeeklyForecast(string Fc,F.Input Input,WeeklyForecastLabel[] Labels,bool GilPriority,
        string Source,string Operator,bool Verified,string Coverage,string Summary,string[] Locations,
        object[] RecordedStock,Dictionary<ushort,string> Names)
    {
        internal AutomationReport.Row Render()
        {
            var choice=Input.Strategy!.Value;
            long boundary=choice.WeeklyFrom+(choice.WeekIndex(Input.Now)+1)*P.Week;
            long until=Math.Min(Input.Now+2*P.Week,boundary+P.Week);
            var forecast=F.Project(Input,previewUntil:until);
            var stock=Input.Stock;
            var lines=new List<string>{
                "Estimated from returns, base EXP and available refits. Launch checks use live stock and sectors.",
                Source+(Verified || Summary==""?"":" · unverified stock or access"),
                "Next shift · "+AutomationReport.At(boundary)+(GilPriority?" · gil refits first":""),
                "Submarine | This week | Next week | Next launch | Next refit"
            };
            string Partner(int slot){
                int index=Array.FindIndex(Input.Crew,e=>e.Boat.Slot==slot);
                return slot<0?"":$"#{slot+1}"+(index<0?"":" "+Labels[index].Name);
            }
            string Part(ushort id)=>Names.GetValueOrDefault(id)??P.Code([id]);
            var rows=new List<object>();
            for(int i=0;i<forecast.Length;i++){
                var row=forecast[i];
                var boat=row.Initial.Boat;
                var label=Labels[i];
                var trip=row.First;
                string launch=!P.Enabled(boat)?"Off":trip==null?"Check route":FcLaunchLabel(trip.Label);
                bool gap=label.ThisWeek=="Gil" && !boat.Fit && label.Check.Length>0 && !row.Fits.Any(f=>!f.Next);
                string detail=gap?label.Check:label.Detail.Length>0?label.Detail:row.Reason;
                string refit=row.Fits.Count>0?WeeklyRefitLabel(row):
                    WeeklyFitStatus(boat,gap,label.NeedsParts,detail,Verified,false);
                string wait=Partner(row.FirstWaitFor);
                string? launchBuild=trip==null?null:P.Code(row.FirstParts);
                int? daily=null;
                if(trip!=null && P.Routes.Any(r=>r.Route==trip.Label))
                    daily=P.Routes.First(r=>r.Route==trip.Label).Estimate(trip.Seconds);
                int? slot=boat.Slot is >=0 and <=3?boat.Slot:null;
                lines.Add($"#{(slot+1)?.ToString()??"?"} {label.Name} R{boat.Rank} · {P.Code(row.Initial.Parts)} | "+
                    $"{label.ThisWeek} | {label.NextWeek} | {launch} | {refit}");
                if(trip!=null)lines.Add($"  Launch · {AutomationReport.At(row.FirstDeparture)} · {launchBuild}"+
                    (wait==""?"":" · wait for "+wait)+(daily==null?"":$" · {daily:N0} gil/day"));
                else if(row.Problem!="")lines.Add("  "+row.Problem);
                if(row.Fits.Count==0 && detail.Length>0)lines.Add("  "+detail);
                var fits=row.Fits.Select(fit=>{
                    string partner=Partner(fit.Partner);
                    var temporary=X.Temporary(fit.Moves);
                    lines.Add("  "+(fit.Next?"Next week":"This week")+" · "+AutomationReport.At(fit.When)+
                        " · "+JobSummary(fit.Original,fit.Selected,fit.Gil)+(partner==""?"":" · with "+partner));
                    if(fit.Taken.Length>0)lines.Add("    FC chest · "+string.Join(", ",fit.Taken.Select(Part)));
                    if(temporary.Length>0)lines.Add("    Temporary spares · "+string.Join(", ",temporary.Select(Part)));
                    return new{at=fit.When,nextWeek=fit.Next,partner,before=P.Code(fit.Before),after=P.Code(fit.After),
                        fit.Gil,fit.Selected.Route,fit.Selected.Daily,unit=fit.Gil?"gil/day":"base EXP/day",
                        moves=WeeklyPlanReport.Moves(fit.Moves),chest=fit.Taken,temporary,spareReplacements=fit.Spares};
                }).ToArray();
                rows.Add(new{slot=slot+1,label.Name,boat.Rank,fitted=P.Code(row.Initial.Parts),
                    returnsAt=row.Initial.Return,label.ThisWeek,label.NextWeek,nextLaunch=launch,launchBuild,
                    launchAt=trip==null?(long?)null:row.FirstDeparture,route=trip?.Label,sectors=trip?.Points,
                    seconds=trip?.Seconds,gilPerDay=daily,baseExp=row.FirstXP,waitFor=wait,nextRefit=refit,fits,
                    row.Reason,row.Problem,row.UnknownReturn});
            }
            if(Summary!=""){
                lines.Add(Summary+" · counts include older observations and reserves");
                lines.Add("Only the selected operator’s usable bags and accessible FC stock can supply loose parts.");
            }
            if(Coverage!="")lines.Add(Coverage);
            foreach(var line in Locations)lines.Add("  "+line.Replace("\n"," · "));
            var available=Names.Keys.Where(id=>stock!=null &&
                (stock.Bags[id]>0 || stock.Chest[id]>0 || (stock.Spares?[id]??0)>0)).Select(id=>new{
                    componentId=id,name=Part(id),bags=stock!.Bags[id],chest=stock.Chest[id],
                    localSpare=(stock.LocalSpares&SubmarineJobSpares.Flag(id))!=0,
                    chestSpareOffered=(stock.Spares?[id]??0)>0}).ToArray();
            return new(new{Fc,basis="FC Details · projected launches from observed inventory",Input.Now,
                nextBoundary=boundary,until,GilPriority,Operator,Source,stockVerified=Verified,chestCoverage=Coverage,
                stockSummary=Summary,recordedStock=RecordedStock,available,room=stock?.Room,looseParts=stock?.Loose,
                rows},lines.ToArray(),[]);
        }
    }
}
