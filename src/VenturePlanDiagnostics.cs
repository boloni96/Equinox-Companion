namespace EquinoxCompanion;

public sealed partial class Plugin
{
    // Separate the actual cost of ready assignments from the amount
    // needed to refill the reserve after dispatch.
    private static string ReadyVentureFunding(SupplyForecast f,SupplySettings settings,SupplyOwner? owner)
    {
        int reserve=f.For(settings.Reserve);
        int replenish=f.DispatchGap(settings);
        int shortage=Math.Max(0,f.DispatchCost-f.Tokens);
        string result=$"Ready orders cost {f.DispatchCost} Ventures";
        if(!settings.UseReserveForAssignments)
            result+=$" · {reserve} protected · need {replenish} more";
        else
        {
            result+=shortage>0?$" · short {shortage} for dispatch":$" · {f.Tokens-f.DispatchCost} left after dispatch";
            result+=shortage>0?$" · {replenish} more for orders and reserve":$" · {replenish} to restore the reserve";
        }
        if(!settings.Buy)return result+" · purchases off";
        if(owner is {Company:>0,Rank:>0,Max:>0,Seals:>=0} && owner.Seals<=owner.Max)
        {
            long missing=Math.Max(0L,200L*replenish+settings.KeepSeals-owner.Seals);
            if(missing>0)result+=$" · {missing:N0} more seals to cover orders and reserve";
        }
        return result;
    }

    private IEnumerable<object?> CaptureVenturePlans(AutomationReport report,DateTimeOffset now)
    {
        var run=ventureRun;
        var request=run?.Request??ventureRequest;
        var roster=config.SharedRoster;
        var stops=run?.Stops.Select(c=>c.Name+" @ "+c.World).ToArray()??[];
        const string group="Auto Ventures";
        var linked=roster!=null && VoyagesPaired && ventureScope==config.PairingKey;
        report.Add(group,"Venture run",new(new{
            action=run?.Title,stage=run?.Stage.ToString(),alwaysOn=ventureWatcher!="",VentureLiveStatus,VentureWaitStatus,
            linked,ventureSynced,ventureSyncStatus,joint=request?.Joint,atBell=request?.AtBell,requested=request?.Characters.Length,
            remaining=stops,returning=run?.Returning,collected=run?.Collected,sent=run?.Sent,skipped=run?.Skipped,lastSkip=run?.LastSkip,
            verifiedBatch=request?.Batch?.Length,stored=run?.Stored,delivered=run?.TurnedIn,venturesBought=run?.TokensBought,
            checkingStorage=run?.Wardrobe!=null,storageCount=run?.Wardrobe?.Rewards.Length,
            supplyPhase=run?.Visit?.Phase.ToString(),makingRoomFor=run?.Visit?.RoomFor?.Id,offeredSeals=run?.Visit?.RoomFor?.Seals,
            listed=run?.Posted,listingPhase=run?.Posting?.Phase.ToString(),listingItem=run?.Posting?.Piece?.Id,
            listingRetainer=run?.Posting?.Retainer.Name,price=run?.Posting?.Price,lastListing=run?.PostResult,
            activeRetainer=run?.Row?.Name,task=run?.Task?.Name,regularTask=run?.Original?.Name},
            [run==null?(request==null?"No active round":"Preparing a round"):run.Title+" · "+run.Stage+" · "+run.Target.Name,
             VentureLiveStatus,stops.Length>0?"Remaining stops · "+string.Join(" → ",stops):"Always ON · "+(ventureWatcher!=""?"on":"off"),
             "Per-retainer projections use the last recorded balances. The bell rechecks rewards, gear and funds before sending."],
            linked?[]:["A current paired roster is unavailable. Check sync before relying on assignments."]));
        if(!linked || roster==null)yield break;
        var directory=VentureProfiles();
        foreach(var person in roster.People)
        foreach(var c in person.Characters){
            yield return null;
            var label=$"{c.Name} · {c.World} · {person.Name} / {c.Account}";
            report.Capture(group,label,()=>VentureCharacterPlan(c,person.Name,directory.For(c.Id),now));
        }
    }

    private AutomationReport.Row VentureCharacterPlan(SharedCharacter c,string person,IReadOnlyList<VentureProfile> profiles,DateTimeOffset now)
    {
        var cid=c.Id;
        var roster=VSnapshot(cid);
        var run=ventureRun is {} current && current.Target.Id==cid && !current.Returning?current:null;
        var settings=SupplyFor(cid);
        var owner=VS.Owners.GetValueOrDefault(cid);
        var forecast=roster!=null?Forecast(cid,roster):(SupplyForecast?)null;
        bool recovering=VS.Recovering.Contains(cid);
        bool useReserve=settings.Enabled && settings.UseReserveForAssignments;
        var today=SupplyToday(cid);
        var review=VS.ReviewMessage(cid);
        bool unlock=VS.VentureQuestNeeded.Contains(cid);
        var bell=VS.BellResults.GetValueOrDefault(cid);
        long stamp=now.ToUnixTimeSeconds();
        var funding=VenturePlanReport.PreviewReturn(forecast,settings,owner,today,stamp,review!="",
            supplyRetry.GetValueOrDefault(cid).ToUnixTimeSeconds());
        var lines=new List<string>();
        var checks=new List<string>();
        if(review!="")checks.Add(review);
        if(unlock){
            if(profiles.Any(p=>VOrder(VK(cid,p.Row)).Enabled) || run!=null)
                checks.Add("Venture access quest required");
            else lines.Add("Venture access quest required before enabling this character");
        }
        if(ventureRetry.GetValueOrDefault(cid)>now)lines.Add("Retry after "+AutomationReport.At(ventureRetry[cid].ToUnixTimeSeconds()));
        if(roster==null)lines.Add(bell==VentureBellResult.Unknown?"No confirmed bell roster":bell.ToString());
        else{
            lines.Add($"Last record · {AutomationReport.At(roster.Seen)} · {roster.Tokens} Ventures · {roster.Free} free bag slots");
            if(roster.Hired>roster.Rows.Length)checks.Add($"{roster.Hired-roster.Rows.Length} hired but unavailable at the last bell scan");
        }
        if(forecast is {} f && settings.Enabled){
            string scope=useReserve?"available to orders and eligible Quick helpers":"protected";
            lines.Add($"Supply · {f.Time} · reserve {f.For(settings.Reserve)} {scope} · recovery {(f.Recovery(settings,recovering)?"needed":"off")} · resume at {f.For(settings.Resume)}");
            if(f.DispatchGap(settings)>0)lines.Add(ReadyVentureFunding(f,settings,owner));
            if(owner!=null)
            {
                int total=f.PurchaseTotal(settings,owner.Seals,today);
                lines.Add($"GC seals {owner.Seals:N0} · keep {settings.KeepSeals:N0} · purchases today {today}/{settings.Daily} · "+
                    (settings.Buy?$"manual Venture restock capacity {total} · first batch {f.Buy(settings,owner.Seals,today)} · {owner.Seals-200*total:N0} seals left":
                        "Venture purchases off"));
            }
            if(settings.ListRewards)lines.Add($"Venture sales · above {settings.SaleLimit:N0} gil · fewer than 5 bag slots or below {settings.Restock}h · Seller rules");
            if(settings.KeepAppearances)lines.Add("First copies reserved · "+(settings.StoreRewards?
                "visit barracks when low on space or Ventures":"manual storage"));
            if(settings.BuyMaterials)
            {
                string target=f.Known?$"{VentureMaterialPolicy.Target(settings,f):N0} Ventures":"unknown target";
                string source=settings.WorkshopMaterials?"workshop in queue order · personal targets only without a list":"workshop off · active lists hold personal purchases";
                lines.Add($"GC materials · {source} · {target} · {MaterialSealsToday(cid):N0}/{settings.MaterialDailySeals:N0} seals today");
                if(VentureMaterialPolicy.Covered(settings,f,recovering))
                    lines.Add("Venture target covered · keep blocked gear if no material exchange is available");
            }
            else if(settings.Buy && settings.Deliver)lines.Add($"Make room for verified seal offers · buy up to {settings.Batch} Ventures per exchange within reserve and daily limit");
            if(f.Unknown>0)checks.Add("Verify unavailable assignments before spending Ventures");
        }
        var rows=new List<object>();
        int dueCost=0;
        foreach(var profile in profiles){
            var row=profile.Row;
            string key=VK(cid,row);
            var order=VOrder(key);
            var plan=order.Mode==VentureMode.Plan?VPlan(order.Plan):null;
            var progress=VProgress(key);
            var state=profile.State(stamp);
            var task=NextVenture(key,row,order);
            bool selected=run?.Id==key && run.Stage is >=VStage.Select and <=VStage.Close;
            bool helper=run?.Helpers.Contains(row.Id)==true;
            bool done=run?.Done.Contains(row.Id)==true;
            var expected=selected?run!.Task:task;
            if(!selected && helper && order.Enabled && settings.Assist && settings.Deliver && settings.Buy &&
                owner?.Rank>=6 && task!=null && task.Id!=VenturePolicy.Quick && !VS.Locked.Contains(key) &&
                settings.Enabled && task.Block(row)=="" && run?.Forecast is {} active && roster!=null &&
                roster.Tokens<active.For(settings.Resume) && VInfo(VenturePolicy.Quick) is {} quick && quick.Block(row)=="")expected=quick;
            VenturePlanReport.TaskInfo? Info(VentureInfo? t)=>t==null?null:
                new(t.Id,t.Name,t.Cost,SupplyMinutes(key,row,t),t.Block(row));
            var prediction=VenturePlanReport.Predict(profile,stamp,order,plan,progress,Info(expected),AtOwnerCap(key,row),unlock,
                roster?.Free??-1,roster?.Tokens??-1,run?.Forecast??forecast,settings,funding);
            string job=row.Job>0?VentureJob(row.Job)+" "+row.Level:"No class";
            string saved=order.Mode==VentureMode.Plan?order.Plan+" "+prediction.Assigned+"/"+prediction.Length:order.Mode.ToString();
            string when=state==VentureState.Away?"Back "+AutomationReport.At(row.Return):state.ToString();
            string temporary=expected!=null && expected.Id!=task?.Id?" · temporary, saved task "+task?.Name:"";
            string action=done?"Handled in this round":prediction.Action;
            string cost=prediction.Assignment is {} next?$" · {next.Cost} Ventures · {next.Minutes}m":"";
            if(order.Enabled){
                lines.Add($"{row.Name} · {job} · {when} · {saved} → {action}{cost}{temporary}");
                if(prediction.Check!="" && !done && !unlock)checks.Add(row.Name+" · "+prediction.Check);
                bool reserveNotice=prediction.Check.StartsWith("Use Venture reserve",StringComparison.Ordinal) ||
                    prediction.Check.StartsWith("Uses Venture reserve",StringComparison.Ordinal);
                if(!done && (prediction.Check=="" || reserveNotice) && (state is VentureState.Idle or VentureState.Complete))
                    dueCost+=prediction.Assignment?.Cost??0;
            }
            var prior=VS.Overrides.GetValueOrDefault(key);
            rows.Add(new{row.Name,job,row.Level,row.Gear,row.Gathering,row.Perception,
                source=profile.Recorded?"Bell":profile.Source,state=state.ToString(),currentTask=VInfo(row.Task)?.Name,
                currentTaskId=row.Task,returnsAt=row.Return,order.Enabled,mode=order.Mode.ToString(),plan=order.Plan,
                steps=plan?.Steps.Select(s=>new{s.Id,name=VInfo(s.Id)?.Name,s.Runs}).ToArray(),
                lastAssignment=progress?.Last,lastAssignmentReturn=progress?.Timer,regular=Info(task),prediction,
                selected,helper,done,activeAction=action,helperLocked=VS.Locked.Contains(key),
                reserveAllowed=useReserve && order.Enabled && order.Mode!=VentureMode.Collect &&
                    prediction.Assignment is {Cost:>0,Requirement:""},
                recoveryAssignmentInFlight=prior!=null && row.Task==VenturePolicy.Quick && row.Return==prior.Timer,
                classToPrepare=VS.Prepare.GetValueOrDefault(key),ownerLevelCap=VentureSupplyPolicy.Cap(owner,row.Job),
                verifyAfter=ventureVerifyRetry.GetValueOrDefault(key)>now?(DateTimeOffset?)ventureVerifyRetry[key]:null});
        }
        if(roster!=null && dueCost>0 && dueCost>roster.Tokens-(settings.Enabled && !useReserve?forecast?.For(settings.Reserve)??0:0))
            checks.Add($"Due assignments cost {dueCost} Ventures together. Recheck funds at the bell.");
        if(profiles.Count>0 && !profiles.Any(p=>VOrder(VK(cid,p.Row)).Enabled))lines.Add($"{profiles.Count} known · all assignments off");
        return new(new{person,c.Account,c.Name,c.World,seen=roster?.Seen,tokens=roster?.Tokens,free=roster?.Free,
            hired=roster?.Hired,bell=bell.ToString(),questNeeded=unlock,review,rows,dueCost,
            inQueue=ventureRun?.Stops.Any(s=>s.Id==cid)==true,requested=(ventureRun?.Request??ventureRequest)?.Characters.Contains(cid)==true,
            retryAfter=ventureRetry.GetValueOrDefault(cid)>now?(DateTimeOffset?)ventureRetry[cid]:null,
            supply=new{settings,custom=VS.Custom.ContainsKey(cid),seals=owner?.Seals,companyRank=owner?.Rank,boughtToday=today,
                recovering,recoveryProjected=forecast?.Recovery(settings,recovering),hours=forecast is {Known:true} known?known.Hours:(double?)null,
                unknown=forecast?.Unknown,rate=forecast?.Rate,reserve=forecast?.For(settings.Reserve),resume=forecast?.For(settings.Resume),
                dispatchCost=forecast?.DispatchCost,
                shortForDispatch=forecast is {Known:true} ready?Math.Max(0,ready.DispatchCost-ready.Tokens):(int?)null,
                ordersAndReserveGap=settings.Enabled?forecast?.DispatchGap(settings):null,
                nextReturnFunding=funding,
                affordableBatch=owner==null?null:forecast?.Buy(settings,owner.Seals,today),
                affordableTotal=owner==null?null:forecast?.PurchaseTotal(settings,owner.Seals,today),
                needsDelivery=owner==null?null:forecast?.NeedsDeliveryForRestock(settings,owner.Seals,today,recovering)}},
            lines.ToArray(),checks.ToArray());
    }
}
