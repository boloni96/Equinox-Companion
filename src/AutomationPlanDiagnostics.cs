using System.Diagnostics;

namespace EquinoxCompanion;

public sealed partial class Plugin
{
    // A report can be the first fleet reader after login. Let the normal index
    // finish on its worker without blocking a frame or requiring an open window.
    private long exportReadyBy;
    private sealed class ExportCapture(string pairing,ulong owner)
    {
        internal readonly string Pairing=pairing;
        internal readonly ulong Owner=owner;
        internal readonly DiagnosticSlices Slices=new();
        internal AutomationReport? Plans;
        internal object Supply=new{};
        internal bool Ready;
    }
    private ExportCapture? exportCapture;
    private void PrepareDiagnosticExport()
    {
        var state=exportCapture;
        if(state==null){exportReadyBy=0;return;}
        try{
            // Do not join diagnostics from different characters or pairings.
            if(state.Pairing!=config.PairingKey || state.Owner!=Player.ContentId){
                diagnosticExportError="Character or pairing changed during capture. Export again on the intended character.";
            }else if(state.Plans==null){
                try{
                    var view=GetFleetView();
                    if((submarineDisplayCache.Busy || view==null && submarineDisplayCache.Error=="") &&
                        Environment.TickCount64<exportReadyBy)return;
                }catch(Exception){/* The section below will report the unavailable view. */}
                BeginPlanCapture(state,DateTimeOffset.UtcNow);
                return;
            }else if(!state.Ready){
                var started=Stopwatch.GetTimestamp();
                state.Ready=state.Slices.Advance(
                    (label,read)=>CaptureDiagnosticState(label,read),
                    (label,ex)=>state.Plans.Add(label,label,new(new{unavailable=ex.GetType().Name},[],
                        ["Unable to read this section. Check the latest sync."])),
                    ()=>Stopwatch.GetElapsedTime(started).TotalMilliseconds>=3);
                return;
            }else WriteDiagnosticExport(state.Plans,state.Supply);
        }catch(Exception ex){
            diagnosticExportError="Export failed ("+ex.GetType().Name+"). Try again or open the logs folder.";
            Log.Error(ex,"Equinox diagnostic capture failed");
        }
        state.Slices.Dispose();
        exportCapture=null;
        exportReadyBy=0;
    }

    private void BeginPlanCapture(ExportCapture state,DateTimeOffset now)
    {
        var report=state.Plans=new AutomationReport(now);
        state.Slices.Add("Submarines",CaptureFleetPlans(report,now.ToUnixTimeSeconds()));
        state.Slices.Add("Submarines",CaptureSwapStock(report));
        state.Slices.Add("Auto Ventures",CaptureVenturePlans(report,now));
        state.Slices.Once("FC workshop",()=>CaptureWorkshopPlans(report));
        state.Slices.Once("Organizer",()=>report.Capture("Other activity","Organizer",OrganizerPlanDetails));
        state.Slices.Once("Item Delivery",()=>report.Capture("Other activity","Item Delivery",DeliveryPlanDetails));
        state.Slices.Once("Adventure",()=>report.Capture("Other activity","Adventure and house entries",()=>AdventurePlanDetails(now)));
        state.Slices.Once("venture supply",()=>state.Supply=SupplyDiagnostic()??new{});
    }

    private void CaptureWorkshopPlans(AutomationReport report)
    {
        const string group="FC workshop";
        var people=(config.SharedRoster?.People??[]).SelectMany(p=>p.Characters).ToLookup(c=>c.ContentId);
        var queues=config.WorkshopQueues.Where(q=>(q.Character==Player.ContentId || people.Contains(q.Character.ToString())) &&
            (q.Items.Length>0 || q.PendingDeposit!=0 || q.PendingCollection!=0 || q.ReadyToCollect!=0)).ToArray();
        report.Add(group,"Workshop run",new(new{workshopStatus,running=WorkshopInProgress || workshopSplit!=null,stage=workshopSplit is {} split?SplitProgress(split):workshopStage.ToString(),
            config.WorkshopDepositParts,config.WorkshopChestTab,queues=queues.Length,frameStage=frameRun?.Step.ToString(),
            framesReceived=frameRun?.Received.ToArray(),remainingExchanges=frameRun?.Costs.Count,protectedParts=frameRun?.Parked.Count},
            [workshopStatus,$"{queues.Length} recorded queues"+(frameRun==null?"":" · Frames · "+frameRun.Step)],[]));
        foreach(var q in queues){
            var owner=people[q.Character.ToString()].FirstOrDefault();
            var label=owner==null?"Current character":owner.Name+" · "+owner.World+" · "+owner.Account;
            report.Capture(group,label,()=>{
                int total=q.Items.Sum(x=>x.Quantity);
                var next=WorkshopPolicy.Next(q);
                string action=q.PendingDeposit!=0?"Check FC chest deposit · "+SearchItemName(q.PendingDeposit):
                    q.PendingCollection!=0?"Verify collection · "+SearchItemName(q.PendingCollection):
                    q.ReadyToCollect!=0?"Collect · "+SearchItemName(q.ReadyToCollect):
                    next==null?"Queue complete":"Next project · "+next.Name;
                var lines=new List<string>{$"{q.Completed}/{total} · {action} · automatic frames {(q.AutoFrames?"on":"off")}"};
                if(workshopSplit is {} current && current.Queue==q)
                    lines.Add("Big Split · "+SplitProgress(current)+(config.FleetGatherResumeCharacter==q.Character?" · gathering paused for another routine":""));
                else if(q.SplitPause is {} paused)
                    lines.Add($"Resume Big Split · {paused.Group} · {paused.Stage} · load {paused.Load}");
                var checkpoint=q.BatchCheckpoint;
                bool active=workshopCycle?.Queue==q;
                var end=active?workshopCycle!.End:checkpoint?.End;
                var stage=active?workshopCycle!.Stage.ToString():checkpoint?.Stage;
                var followUp=active?workshopCycle!.FollowUp.ToString():checkpoint?.FollowUp.ToString();
                if(end is {} limit)lines.Add($"Batch · {stage} · through #{limit} · {Math.Max(0,limit-q.Completed)} left · {followUp}");
                else if(workshopQueueRun && workshopActive==q)lines.Add("Full queue · no batch limit");
                if(q.UpgradeBatches.Length==0)lines.Add("No recorded fleet allocation. Review selected upgrades to verify swap coverage and delivery.");
                foreach(var batch in q.UpgradeBatches){
                    lines.Add($"Review · {AutomationReport.At(batch.At.ToUnixTimeSeconds())} · {batch.Fits.Length} subs · added {batch.Originals.Sum(e=>e.Quantity)} originals + {batch.Upgrades.Sum(e=>e.Quantity)} upgrades + {batch.Spares.Sum(e=>e.Quantity)} spares");
                    foreach(var item in batch.Spares)lines.Add($"Spare project · {item.Quantity} × {item.Name}");
                    foreach(var company in batch.Companies.Where(c=>c.Need.Length>0))
                        lines.Add($"{company.Company} · {company.Operator} · "+(company.Included?"included":"excluded")+
                            (company.Estimate?" estimate":"")+" · "+string.Join(", ",company.Need.Select(i=>SearchItemName(i))));
                }
                return new(new{q.World,q.Completed,total,q.AutoFrames,q.FrameBases,action,q.ReadyToCollect,q.PendingCollection,
                    q.PendingDeposit,q.DepositInFlight,q.MaterialBufferPercent,q.SplitThroughGroup,q.SplitGcVisit,splitPause=SplitPauseReport(q),batchEnd=end,stage,followUp,
                    items=q.Items.ToArray(),upgradeBatches=q.UpgradeBatches.ToArray()},lines.ToArray(),[]);
            });
        }
    }

    private AutomationReport.Row OrganizerPlanDetails()
    {
        var remaining=(organizeRunning?organizeMoves.Skip(organizeMoveIndex):Enumerable.Empty<RoutedMove>())
            .Select(m=>new{m.Move.Source.Item,m.Move.Source.Hq,m.Move.Quantity,
                direction=m.Internal?"Internal":m.Withdraw?"Withdraw":"Entrust"}).ToArray();
        return new(new{organizeRunning,organizeStatus,organizeTransferred,organizerDeferred,organizerUnassigned,
            retrieval=retrievalRun.Status,remaining},[organizeStatus,retrievalRun.Status],
            organizerDeferred>0?[$"{organizerDeferred} item types deferred after unconfirmed moves"]:[]);
    }

    private AutomationReport.Row DeliveryPlanDetails()
    {
        var sessions=deliverySessions.Where(s=>s.Id==deliveryRun || s.Id==menuDelivery?.Session ||
            s.Id==roundBoard || s.Id==deliverySelected).ToArray();
        var lines=new List<string>{deliveryNotice};
        var checks=new List<string>();
        var characters=(config.SharedRoster?.People??[]).SelectMany(p=>p.Characters).ToLookup(c=>c.Id);
        string Who(string id)=>characters[id].FirstOrDefault() is {} c?c.Name+" @ "+c.World:"Unverified";
        var details=sessions.Select(s=>{
            var legs=s.Plan.Legs.Select((leg,i)=>new{number=i+1,from=Who(leg.From),to=Who(leg.To),
                handoff=s.Plan.Relay && i==s.Plan.HandoffIndex,leg.Started,leg.Attempt,leg.Outcome,
                leg.Checked,leg.TopUp,leg.CheckEstate,items=leg.Items.ToArray()}).ToArray();
            var current=legs.ElementAtOrDefault(s.Index);
            if(current!=null)lines.Add($"Leg {s.Index+1}/{legs.Length} · {current.from} → {current.to} · {s.Status}");
            if(s.Paused)checks.Add("Paused · "+s.Reason);
            return new{selected=s.Id==deliverySelected,running=s.Id==deliveryRun,s.Status,s.Paused,s.Stopped,s.Reason,
                s.Plan.Supply,s.Plan.Relay,activeLeg=current?.number,legs};
        }).ToArray();
        return new(new{deliveryNotice,details},lines.ToArray(),checks.ToArray());
    }

    private AutomationReport.Row AdventurePlanDetails(DateTimeOffset now)
    {
        var run=houseEntryRun;
        var source=adventureBoards.FirstOrDefault(b=>b.Id==(run?.Board??adventureSelected));
        var lines=new List<string>();
        var checks=new List<string>();
        var queue=run?.Queue.Select(s=>s.Character.Name+" · "+HouseEntryPolicy.Label(s.House)).ToArray()??[];
        if(run!=null)lines.Add($"{run.Phase} · {run.Summary} · {houseEntryStatus}");
        object? selected=null;
        if(source!=null){
            var board=FilterAdventure(source);
            var progress=AdventureProgress.Count(board);
            lines.Add($"{board.Title} · {progress.Done}/{progress.Total} done · {AdventureFilterSummary()}");
            if(!adventureFresh)checks.Add("Cached Adventure · refresh the paired board before starting");
            HouseEntryPlan? visits=null;
            if(board.Stops.Any(s=>s.Tasks.Any(AdventurePolicy.IsHouseVisit))){
                visits=PlanHouseEntries(board,CurrentSharedCharacter()?.Id??"",now);
                lines.Add($"House visits · {visits.Stops.Length} due and reachable · {visits.Recent} recent · {visits.Skipped.Length} skipped");
                foreach(var stop in visits.Stops)lines.Add(stop.Character.Name+" · "+HouseEntryPolicy.Label(stop.House));
                foreach(var skipped in visits.Skipped)lines.Add("Skipped · "+skipped);
            }
            selected=new{board.Title,board.Kind,board.Revision,progress.Done,progress.Total,scope=AdventureFilterSummary(),
                currentStop=board.Stops.ElementAtOrDefault(board.Index)?.Title,
                visits=visits?.Stops.Select(s=>new{s.Character.Name,s.Character.Account,house=HouseEntryPolicy.Label(s.House),s.House.LastEntry}).ToArray(),
                recent=visits?.Recent,skipped=visits?.Skipped};
        }else lines.Add("No adventure selected");
        return new(new{selected,adventureFresh,adventureFetched,phase=run?.Phase.ToString(),queue,houseEntryStatus,
            lastRun=houseEntryReport.TakeLast(100).ToArray(),gardenTendStatus},lines.ToArray(),checks.ToArray());
    }
}
