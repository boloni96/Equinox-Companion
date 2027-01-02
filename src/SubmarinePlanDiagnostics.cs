using Lumina.Excel.Sheets;
using A=EquinoxCompanion.SubmarineJobOptimizer;
using L=EquinoxCompanion.SubmarineLevelKits;
using P=EquinoxCompanion.SubmarineProgression;
using X=EquinoxCompanion.SubmarineExchange;

namespace EquinoxCompanion;

public sealed partial class Plugin
{
    // Capture decisions when actual bags and the live workshop have been checked.
    // Only the current pairing's session is included. No keys or mutable run objects leave the plugin.
    private sealed record JobObservation(DateTimeOffset At,string Company,string Farmer,string Leveler,
        int GilRank,int LevelRank,bool FarmerHome,bool LevelerHome,A.Result Result);
    private readonly Queue<JobObservation> jobObservations=[];
    private string jobObservationScope="";
    private void ObserveJobDecision(string fc,DateTimeOffset now,ShiftSub a,ShiftSub b,bool first,bool second,A.Result result)
    {
        if(jobObservationScope!=config.PairingKey){jobObservations.Clear();jobObservationScope=config.PairingKey;}
        if(jobObservations.Count>=64)jobObservations.Dequeue();
        jobObservations.Enqueue(new(now,fc,a.Name,b.Name,a.Boat.Rank,b.Boat.Rank,first,second,result));
    }

    private static object? ExchangeFacts(VoyageExchange? plan)=>plan==null?null:new{
        plan.ReceiverName,plan.DonorName,plan.Refit,automatic=plan.JobStamp!=null,
        startingBuild=P.Code(plan.ReceiverParts),partnerBuild=P.Code(plan.DonorParts),moves=WeeklyPlanReport.Moves(plan.Moves)};

    private static AutomationReport.Row SavedRefitForecast(SubmarineMilestones.Input input,string[] names,
        RankPreview preview,string source,Dictionary<uint,string> itemNames)
    {
        var lines=new List<string>{source,preview.StockSummary,preview.ChestCoverage,
            "Saved target rewards and extra hauls first, then gil, then EXP. Loot is not guaranteed."};
        var forecast=SubmarineMilestones.Project(input,previewUntil:input.Now+2*P.Week);
        string ItemName(A.RewardRate r)=>itemNames.GetValueOrDefault(r.Item)??r.Item.ToString();
        string FormatRates(A.RewardRate[] rates)=>string.Join(" · ",rates.Select(r=>$"{ItemName(r)} {r.PerDay:0.00##}/day"));
        object[] Rates(A.RewardRate[] rates)=>rates.Select(r=>new{r.Item,name=ItemName(r),r.PerDay}).ToArray();
        var totals=SubmarineMilestones.FleetRewards(forecast);
        int estimatedSubs=forecast.Count(r=>r.FirstRewards.Length!=0);
        if(totals.Length>0){
            lines.Add($"Estimated FC yield · {estimatedSubs} with estimates · "+FormatRates(totals));
            lines.Add("Next launch builds, immediate redeployment, observed drop rates and stack midpoints. Extra hauls assume the same average yield.");
        }
        var rows=forecast.Select((r,i)=>{
            var b=r.Initial.Boat;
            var fit=r.Fits.FirstOrDefault();
            string fitted=P.Code(r.Initial.Parts);
            string launch=r.First==null?"Check route":P.Code(r.FirstParts);
            bool exp=P.Leveling(b.Mode);
            string reason=fit!=null && exp?JobSummary(fit.Original,fit.Selected,false):r.Reason;
            lines.Add($"#{b.Slot+1} {names[i]} R{b.Rank} · {b.Mode} · {fitted} → {launch}");
            if(r.FirstRewards.Length>0)lines.Add("  Estimated · "+FormatRates(r.FirstRewards));
            if(r.LootWarning.Length>0)lines.Add("  "+r.LootWarning);
            if(r.First?.Discovery is {} d)lines.Add($"  Plan unreachable · unlock via {d.Stop} for {d.Child} · R{d.NeedRank}");
            if(reason!="")lines.Add("  "+reason);
            if(r.Problem!="")lines.Add("  "+r.Problem);
            return new{slot=b.Slot+1,name=names[i],b.Rank,b.Mode,fitted,launch,
                sectors=r.First?.Points,r.SavedTraining,r.CustomFit,reason,r.Problem,
                r.LootWarning,r.MissingSectors,r.DiscoverySteps,discovery=r.First?.Discovery,
                waitFor=r.FirstWaitFor<0?(int?)null:r.FirstWaitFor+1,returnsAt=r.Initial.Return,
                launchAt=r.First==null?(long?)null:r.FirstDeparture,
                baseExpPerDay=exp && r.First is {Seconds:>0} trip?86400d*r.FirstXP/trip.Seconds:(double?)null,
                targets=r.Initial.Loot,estimatedItemsPerDay=Rates(r.FirstRewards),chest=fit?.Taken};
        }).ToArray();
        return new(new{source,preview.Operator,preview.Verified,preview.ChestCoverage,preview.RecordedStock,
            estimatedSubs,estimatedItemsPerDay=Rates(totals),rows},
            lines.Where(s=>s.Length>0).ToArray(),[]);
    }

    private IEnumerable<object?> CaptureFleetPlans(AutomationReport report,long now)
    {
        const string group="Submarines";
        var view=GetFleetView();
        var run=fleetRun;
        var tour=fleetTour;
        var stops=tour?.Stops.Select(c=>c.Name+" @ "+c.World).ToArray()??[];
        string[] missing=view==null?["Fleet records unavailable. Refresh the workshop or paired roster."]:
            submarineDisplayCache.Busy || submarineDisplayCache.Error!=""?["Fleet records are refreshing. Verify the timestamps."]:[];
        var recent=jobObservationScope==config.PairingKey?jobObservations.ToArray():Array.Empty<JobObservation>();
        var fleets=view==null?Array.Empty<StrategyFleet>():StrategyFleets(view);
        report.Add(group,"Fleet run",new(new{
            companies=fleets.Length,submarines=fleets.Sum(f=>f.Subs),enabled=fleets.Sum(f=>f.Enabled),
            alwaysOn=fleetWatch!=null,watch=fleetWatch?.Status,fleetMessage,voyageSharingStatus,
            config.AutoFitSubmarineUpgrades,config.RestockSubmarinesFromChest,config.AutoRegisterSubmarines,
            stops,returning=tour?.Returning,stage=run?.Step.ToString(),company=run?.Fc,sub=run?.Vessel,
            order=run?.Order,points=run?.Points.ToArray(),summary=run?.RouteSummary,
            collected=run?.Collected.ToArray(),attempted=run?.Attempted.ToArray(),awaitingReports=run?.WeeklyReports.ToArray(),
            checkingStock=run?.Upgrades?.Scanning,optimizerBusy=run?.Jobs.Search is {IsCompleted:false},
            proposal=ExchangeFacts(run?.ProposedExchange),lastRequestedMoveIndex=run?.ExchangeSent,
            restock=run?.RestockGoals.ToArray(),unavailable=run?.RestockUnavailable.ToArray(),
            completedFits=run?.Upgraded.ToArray(),recentComparisons=recent.Select(d=>new{
                d.At,d.Company,d.Farmer,d.Leveler,d.GilRank,d.LevelRank,d.FarmerHome,d.LevelerHome,
                beforeGil=d.Result.Gil,beforeLevel=d.Result.Level,proposedGil=d.Result.Pick?.Gil,
                proposedLevel=d.Result.Pick?.Level,linked=d.Result.Pick?.Linked,
                moves=d.Result.Pick is {} pick?WeeklyPlanReport.Moves(pick.Moves):[],
                d.Result.Note}).ToArray()},
            [$"{fleets.Length} FCs · {fleets.Sum(f=>f.Subs)} subs · {fleets.Sum(f=>f.Enabled)} enabled",
             "Always ON · "+(fleetWatch?.Status??"off")+" · "+(run?.Step.ToString()??"No active workshop visit"),
             "Auto-fit · "+(config.AutoFitSubmarineUpgrades?"on":"off")+" · FC chest restock · "+(config.RestockSubmarinesFromChest?"on":"off"),
             stops.Length>0?"Remaining stops · "+string.Join(" → ",stops):fleetMessage,
             "Dispatch shows current equipment. A scheduled handoff depends on both returns, stock and launch checks."],missing));
        if(view==null)yield break;
        yield return null;
        var subs=RosterSubs(view).ToLookup(s=>s.Row.Fc);
        RankTables? tables=null;
        foreach(var fleet in fleets.OrderByDescending(f=>f.Report!=null)){
            yield return null;
            var crew=subs[fleet.Id].OrderBy(s=>s.Boat.Slot).ToArray();
            var label=$"{fleet.Company} · {fleet.World} · {fleet.Master} · {fleet.Person} / {fleet.Account}";
            report.Capture(group,label,()=>FleetPlanDetails(view,fleet,crew,now,recent.LastOrDefault(r=>r.Company==fleet.Id)));
            if(Handoff(fleet.Id)==null && crew.Any(s=>s.Boat.Mode.StartsWith(CustomPlanPrefix,StringComparison.Ordinal))){
                yield return null;
                string savedSection=label+" · Saved rewards and EXP refits";
                try{
                    tables??=CaptureRankTables();
                    var preview=new RankPreview{RecordedStock=[]};
                    if(rankPreview.Company==fleet.Id && rankPreview.Pairing==config.PairingKey)
                        preview.Selected=rankPreview.Selected;
                    var input=CaptureRanks(view,fleet.Id,crew,null,now,out string source,tables,preview);
                    var names=crew.Select(s=>s.Row.Name).ToArray();
                    var itemNames=input.Crew.SelectMany(e=>e.Loot??[]).SelectMany(g=>g.Rewards)
                        .Select(m=>m.Item).Distinct().ToDictionary(id=>id,id=>SearchItemName(id));
                    report.Forecast(group,savedSection,()=>SavedRefitForecast(input,names,preview,source,itemNames));
                }catch(Exception ex){
                    report.Add(group,savedSection,new(new{unavailable=ex.GetType().Name},[],
                        ["Check the saved routes, reward data and stock observations."]));
                }
            }
            // The fitted-only comparison below requires an active exchange. The
            // schedule also covers startup FCs whose gil kits are still in bags.
            if(crew.Length==4 && Handoff(fleet.Id) is {Weekly:true} weekly){
                yield return null;
                string section=label+" · Launch and refit forecast";
                try{
                    tables??=CaptureRankTables();
                    var forecast=CaptureWeeklyForecast(view,fleet,crew,weekly,now,tables);
                    report.Forecast(group,section,forecast.Render);
                }catch(Exception ex){
                    report.Add(group,section,new(new{unavailable=ex.GetType().Name},[],
                        ["Check workshop and stock observations for the launch forecast."]));
                }
            }
            if(!L.Automatic(LevelPreference(fleet.Id)) || crew.Length!=4 ||
                crew.FirstOrDefault()?.Rotation is not {Active:true,Work:not null} plan ||
                crew.Any(s=>!X.Valid(s.Parts)))continue;
            try{
                var ships=crew.Select(s=>new ShiftSub(s.Row.Name,s.Boat,s.Parts,s.Row.Return)).ToArray();
                var requests=JobPreviewRequests(fleet.Id,ships,plan.Settings,now,crew[0].Sectors.ToHashSet());
                var sectors=requests.SelectMany(r=>r.Data.Sites).Where(s=>s.XP>0).Select(s=>s.Id).Distinct()
                    .ToDictionary(id=>id,id=>Sector(id).Location.ToString());
                var names=ships.Select(s=>s.Name).ToArray();
                int[]? bags=null;
                string? operatorName=null;
                if(Player.IsLoaded && CurrentSharedCharacter() is {FcMember:not false} actor && actor.FcId==fleet.Id &&
                    actor.ContentId==Player.ContentId.ToString() && FleetBagsLoaded() && !StorageOperationsPending()){
                    bags=JobBagStock().Bags;
                    operatorName=actor.Name;
                }
                bool borrow=config.RestockSubmarinesFromChest;
                report.Forecast(group,label+" · Best by job",()=>WeeklyPlanReport.Compare(requests,names,sectors,bags,operatorName,borrow));
            }catch(Exception ex){
                report.Add(group,label+" · Best by job",new(new{unavailable=ex.GetType().Name},[],
                    ["Could not prepare the two shifts. Check the workshop observations."]));
            }
        }
    }

    private AutomationReport.Row FleetPlanDetails(FleetView view,StrategyFleet fleet,RosterSub[] crew,long now,JobObservation? last)
    {
        string fc=fleet.Id;
        int cap=CurrentSubCap();
        var saved=Handoff(fc);
        var boats=crew.Select(s=>s.Boat).ToArray();
        var plan=crew.FirstOrDefault()?.Rotation??P.PlanFleet(boats,saved,cap,now);
        var settings=plan.Settings;
        var readiness=fleet.Report;
        bool weekly=settings.Weekly;
        long boundary=weekly?settings.WeeklyFrom+(settings.WeekIndex(now)+1)*P.Week:0;
        var next=weekly?P.PlanFleet(boats,settings,cap,boundary):plan;
        string mode=saved==null?"Off":weekly?"2+2 weekly":"3+1";
        var preference=LevelPreference(fc);
        bool? gilPriority=weekly && settings.ShareParts && L.Automatic(preference)?PrioritizeGil(fc):null;
        int forming=gilPriority==true && config.AutoFitSubmarineUpgrades?P.StartingFarmers(boats,settings,now):0;
        string partsMode=!weekly || !settings.ShareParts?"No sharing":preference==null?"Off · original swaps":
            L.Automatic(preference)?"Automatic · Best by job":preference.Length==0?"Keep normal sets":P.Code(preference);
        var sharing=WeeklyPreview(view,crew,now);
        var pending=config.PendingVoyageExchanges.GetValueOrDefault(fc);
        var wait=weeklyReturns.Where(p=>p.Key.Fc==fc && p.Value.Until>now && p.Value.Anchor==settings.WeeklyFrom &&
            p.Value.Level==LevelSetting(fc) && p.Value.Mask==settings.WaitKey(now) && settings.ShareParts)
            .Select(p=>new{p.Key.Name,p.Value.Partner,p.Value.Until}).ToArray();
        var lines=new List<string>{mode+" · "+(readiness?.Status??"Saved voyages")};
        var checks=new List<string>();
        if(saved!=null){
            lines.Add((settings.BestGil?"BEST gil/day":"Fixed OJ")+" · "+(settings.OneUnlocker?"One unlocker":"Saved unlock preference"));
            if(weekly)lines.Add(partsMode+" · Week "+(settings.WeekIndex(now)+1)+(plan.Swaps?" · Next shift "+AutomationReport.At(boundary):""));
            if(gilPriority is {} first)lines.Add(first?"Refits · gil/day first":"Refits · balance gil/day and EXP/day");
            if(forming!=0)lines.Add("Pending gil targets · "+X.Labels(forming)+" · verify parts on return");
            if(readiness is {Attention:true})checks.Add(readiness.Detail.Length>0?readiness.Detail:readiness.Status);
        }
        var loans=Loans(fc).Select(l=>new{part=SearchItemName(l.Item),tab=l.Page-19999,state=l.State}).ToArray();
        var craftSpares=config.MissingVoyageSpares.GetValueOrDefault(fc)??[];
        foreach(var l in loans)checks.Add($"2+2 · FC chest tab {l.tab} · {l.part} · {l.state} · return pending");
        if(craftSpares.Length>0)checks.Add(SpareRequest(craftSpares));
        if(sharing!=null)lines.Add(sharing.Schedule);
        if(pending!=null)checks.Add("Pending part change for "+pending.ReceiverName+". Verify the workshop before resuming.");
        foreach(var w in wait)lines.Add(w.Name+" waiting for "+w.Partner+" until "+AutomationReport.At(w.Until));
        if(last!=null)lines.Add("Last live comparison · "+last.Farmer+" + "+last.Leveler+" · "+
            (last.Result.Pick is {} change?P.Code(change.Gil.Parts)+" + "+P.Code(change.Level.Parts)+" proposed":last.Result.Note));
        if(weeklyPartNotes.TryGetValue(fc,out var note))lines.Add("Last workshop note · "+note);
        var rows=new List<object>();
        for(int i=0;i<crew.Length;i++){
            var sub=crew[i];
            var b=sub.Boat;
            var fit=AutoFitStatus(sub);
            var pinned=WorkshopTarget(fc,b);
            var role=plan.Order(b);
            var order=sub.Effective;
            var points=ResolveVoyagePlan(order).ToArray();
            var recordedRoute=sub.Row.Return>0?RecordedVoyagePath(sub):Array.Empty<uint>();
            var routes=b.Rank>=P.Start && X.Valid(sub.Parts) && DataManager.GetExcelSheet<SubmarineRank>().TryGetRow((uint)b.Rank,out var rank)
                ?RankGilPlans(rank,fc,sub.Parts):Array.Empty<GilPlan>();
            var comparisons=routes.Select(r=>new{route=r.Route.Route,r.Mode,r.Daily,seconds=r.Choice.Build?.Seconds,
                recorded=r.Points.All(id=>sub.Sectors.Contains((int)id)),r.Choice.Reason}).ToArray();
            var estimate=comparisons.FirstOrDefault(r=>r.Mode==order && r.recorded && r.Daily>0);
            var step=readiness?.Steps[i].Text;
            string name=sub.Row.Name;
            var hint=sharing?.Hints.GetValueOrDefault(b.Slot);
            string timer=sub.Row.Return<0?"Unknown timer":sub.Row.Return==0?"Idle":
                sub.Row.Return<=now?"Due":"Back "+AutomationReport.At(sub.Row.Return);
            string pay=estimate==null?"":$" · {estimate.Daily:N0} gil/day";
            lines.Add($"#{(b.Slot<0?"?":(b.Slot+1).ToString())} {name} R{b.Rank} · {P.Code(sub.Parts)} · {timer}");
            if(recordedRoute.Length>0)lines.Add("  Recorded voyage sectors · "+string.Join(" → ",recordedRoute));
            lines.Add($"  Saved {b.Mode} → With fitted parts {order}{pay}"+(plan.Applies(b)?" · FC strategy":""));
            if(hint!=null)lines.Add("  "+hint);
            if(weekly)lines.Add("  Next week with fitted parts · "+(sub.AfterExchange!=""?sub.AfterExchange+" after swap · until then ":"")+sub.NextWeek);
            if(fit.Length>0)lines.Add("  "+(forming!=0 && (forming&(1<<b.Slot))!=0?
                "Pending gil refit · saved fallback · ":"")+fit);
            if(order==P.Best)checks.Add(name+" · BEST unresolved · "+(sub.Check!=""?sub.Check:"verify unlocked routes"));
            else if(order.StartsWith("Plan · ") && points.Length==0)checks.Add(name+" · saved plan unavailable");
            else if(!plan.Active && saved!=null && P.Enabled(b) && sub.Check!="")lines.Add("  "+sub.Check);
            var ignored=view.Index.CompanyCaches.GetValueOrDefault(fc)?.Data.Submarines.FirstOrDefault(v=>v.Name==name);
            bool different=ignored!=null && ignored.ReturnTime!=sub.Row.Return;
            if(different && ignored!.Rank!=b.Rank)lines.Add($"  Ignored R{ignored.Rank} from a different voyage.");
            rows.Add(new{slot=b.Slot<0?(int?)null:b.Slot+1,name,b.Rank,b.Experience,source=sub.CachedFirst?"Cache":"Workshop",
                ignoredImport=different?new{rank=ignored!.Rank,returnsAt=ignored.ReturnTime}:null,
                fitted=P.Code(sub.Parts),components=sub.Parts.ToArray(),returnsAt=sub.Row.Return,timer,recordedRoute,
                saved=b.Mode,savedSectors=ResolveVoyagePlan(b.Mode).ToArray(),strategyApplies=plan.Applies(b),
                role,dispatchWithFittedParts=order,points,nextWeekWithFittedParts=weekly?next.Order(b):null,
                nextDispatchWithFittedParts=order,nextWeekDispatchWithFittedParts=weekly?sub.NextWeek:null,
                nextWeekAfterSwap=weekly && sub.AfterExchange!=""?sub.AfterExchange:null,
                gilReady=P.Eligible(b),eligibility=sub.Check,sub.Advice,step,sub.Upgrade,fit,
                pinned=pinned==null?null:new{pinned.Rank,parts=P.Code(pinned.Parts)},sharingHint=hint,
                gilPerDay=estimate?.Daily,seconds=estimate?.seconds,comparisons});
        }
        var registration=view.Index.RegistrationSlots(fc);
        if(crew.Length==0)lines.Add(registration.Slots>0?"First registration available · check Dive Credits and SSSS parts":"No confirmed workshop slots");
        return new(new{fc,fleet.Company,fleet.World,fleet.Master,fleet.Person,fleet.Account,
            workshopAt=view.Index.Direct.GetValueOrDefault(fc)?.At,cacheAt=view.Index.CompanyCaches.GetValueOrDefault(fc)?.ImportedAt,
            slots=registration.Slots,registration.Registered,mode,partsMode,gilPriority,plan.Active,hold=plan.Reason.ToString(),
            plan.Participants,plan.Ready,plan.Capped,settings.BestGil,settings.OneUnlocker,settings.ShareParts,
            week=weekly?settings.WeekIndex(now)+1:0,nextBoundary=boundary,schedule=sharing?.Schedule,
            firstGilSlots=X.Indices(saved?.FirstPair??0).Select(slot=>slot+1).ToArray(),
            pendingGilSlots=X.Indices(forming).Select(slot=>slot+1).ToArray(),
            nextShift=plan.Swaps,readiness=readiness?.Status,reason=readiness?.Detail,wait,note,
            spareLoans=loans,craftSpares=craftSpares.Select(id=>SearchItemName(WeeklyItem(id))).ToArray(),
            pending=ExchangeFacts(pending),recordedSectors=crew.FirstOrDefault()?.Sectors.Order().ToArray(),rows},
            lines.ToArray(),checks.ToArray());
    }
}
