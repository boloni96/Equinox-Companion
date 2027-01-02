using Dalamud.Bindings.ImGui;
using System.Numerics;

namespace EquinoxCompanion;

public sealed partial class Plugin
{
    // UI snapshots are read-only. A frame never prepares a batch, changes a
    // reservation or polls a second copy of the GBR and Artisan timers.
    private sealed class SplitMonitor
    {
        internal bool Options,MissingOnly,Unfinished;
        internal string Note="",Label="";
        internal PreparationPlan? Load,Plan;
        internal WorkshopSplitPurchases? Purchases;
        internal WorkshopSourceLabels? Sources;
        internal DateTimeOffset At;
        internal DateTimeOffset CheckAt;
        internal bool Inspect;
        internal WorkshopSplitProgress.Group[] Groups=[];
        private RetrievalEntry[]? source;
        private int completed=-1;
        internal int Current=-1;

        internal void Observe(SplitWorkshopRun run,SplitRead read)
        {
            Label=run.Group;
            Load=null;
            Plan=read.All.Plan;
            Purchases=read.Purchases;
            Sources=null;
            At=DateTimeOffset.UtcNow;
            Note="";
        }

        internal void UpdateGroups(SplitWorkshopRun run)
        {
            var q=run.Queue;
            if(!ReferenceEquals(source,q.Items) || completed!=q.Completed)
            {
                source=q.Items;
                completed=q.Completed;
                Groups=WorkshopSplitProgress.Groups(q);
            }
            Current=Array.FindIndex(Groups,g=>g.Label==run.Group);
        }
    }

    private void DrawSplitGcSetting(WorkshopQueueSave q)
    {
        bool allow=q.SplitGcVisit;
        ImGui.BeginDisabled(workshopSplit?.Gc.Active==true || !ReferenceEquals(q,WorkshopSaved()));
        if(ImGui.Checkbox("Try GC for missing materials",ref allow))
        {
            q.SplitGcVisit=allow;
            SaveConfiguration();
        }
        ImGui.EndDisabled();
        WorkshopInfoHover("After storing a gathered load, try the current group’s missing GC materials once. Use seals first. "+
            "If Expert Delivery is enabled, eligible verified gear can be turned in permanently. No market listings or automatic gil spending on items. Travel fees may apply.");
        if(allow)ImGui.TextWrapped("GC visits may permanently turn in eligible verified gear.");
    }

    private bool CanInspectSplit(SplitWorkshopRun run)=>
        ReferenceEquals(run,workshopSplit) && Player.IsLoaded && run.Queue.Character==Player.ContentId &&
        ReferenceEquals(run.Queue,WorkshopSaved()) && WorkshopQueueBook.CanSwitch(run.Queue) &&
        workshopJourney==null && workshopReturn==null && splitGatherStorage==null && !organizeRunning &&
        !run.Gc.Active && !VentureBusy && !chestRunning && !retrievalRun.Running && !workshopRunning &&
        !workshopWithdrawalPending && !craftingWithdrawalPending && !WorkflowTravelActive() &&
        !StorageOperationsPending() && FleetBagsLoaded() && retrievalCatalog!=null;

    private void RefreshSplitMonitor(SplitWorkshopRun run)
    {
        var view=run.View;
        try
        {
            if(!CanInspectSplit(run) || retrievalCatalog==null)
                throw new InvalidOperationException("Wait for this character’s inventory to settle.");
            var phase=ReadWorkshopPhase();
            var window=WorkshopBatchPolicy.Window(run.Queue,WeeklyItem,phase);
            if(window.Remaining[0].WorkshopGroup!=run.Group)
                throw new InvalidOperationException("Waiting for the next group.");
            var supplies=WorkshopLivePolicy.Supplies(window.Remaining,window.GroupLength,retrievalCatalog.Projects,phase);
            RefreshRetrievalStock();
            var (stock,sources)=ReadWorkshopMaterialStock();
            var hq=new Dictionary<uint,int>();
            var amounts=WorkshopBatchPolicy.Prepare(supplies.SelectMany(s=>s),workshopWithdrawQuality,
                RetrievalBagTotals(hq),hq,stock,RetrievalRecipes(),retrievalStockComplete);
            view.Purchases=ProjectSplitPurchases(run.Queue,WorkshopSplitScope.Run(window.Remaining,run.Group),
                workshopWithdrawQuality,amounts);
            view.Label=run.Group;
            view.Sources=sources;
            view.Plan=amounts.Plan;
            view.At=DateTimeOffset.UtcNow;
            view.Note="";
        }
        catch(Exception ex){view.Note=ex.Message;}
    }

    private static void SplitBar(long done,long total,string label)
    {
        if(total<=0)return;
        done=Math.Clamp(done,0,total);
        ImGui.ProgressBar((float)done/total,new Vector2(-1,ImGui.GetFrameHeight()),
            $"{label} · {done:N0} / {total:N0} · {100d*done/total:0}%");
    }

    private void DrawSplitMonitor(SplitWorkshopRun run)
    {
        var q=run.Queue;
        var view=run.View;
        view.UpdateGroups(run);
        if(view.Options){view.Options=false;ImGui.OpenPopup("Active run settings");}
        if(ImGui.BeginPopup("Active run settings"))
        {
            try
            {
                ImGui.TextUnformatted(q.Name+" · "+(run.Automatic?"Automatic":"Manual"));
                ImGui.TextUnformatted(run.Through==""?"Run through the queue":"Run through "+run.Through);
                ImGui.TextUnformatted($"Reserve · {workshopBatchReserve} slots · {q.MaterialBufferPercent}% material buffer");
                ImGui.TextUnformatted("Quick synthesis · "+(q.QuickSynthesisAll?"on":"off"));
                ImGui.TextUnformatted("Automatic frames · "+(q.AutoFrames?"on":"off"));
                ImGui.TextUnformatted("Finished parts to FC chest · "+(config.WorkshopDepositParts?"on":"off"));
                ImGui.TextUnformatted("Materials to retainers · "+(config.WorkshopEntrustLeftovers?"on":"off"));
                ImGui.TextUnformatted("Other GBR lists · "+(config.KeepEnabledGatherLists?"enabled":"disabled for this run"));
                DrawSplitGcSetting(q);
                ImGui.TextDisabled("Stop the run before editing production settings.");
                if(ImGui.SmallButton("Close"))ImGui.CloseCurrentPopup();
            }
            finally{ImGui.EndPopup();}
        }
        ImGui.Separator();
        if(view.Current>=0)
        {
            var group=view.Groups[view.Current];
            string next=run.Through==run.Group?"Range ends here":run.StopAfter?"Delivery pause":
                view.Current+1<view.Groups.Length?"Next · "+view.Groups[view.Current+1].Label:"Last group";
            ImGui.TextWrapped($"Group {view.Current+1}/{view.Groups.Length} · {group.Done}/{group.Count} parts collected · {next}");
        }
        var now=DateTimeOffset.UtcNow;
        if(now>=view.CheckAt)
        {
            view.Inspect=CanInspectSplit(run);
            view.CheckAt=now.AddMilliseconds(300);
        }
        bool inspect=view.Inspect;
        if(ImGui.BeginTable("SplitTools",2,ImGuiTableFlags.SizingStretchSame))
        {
            ImGui.TableNextColumn();
            ImGui.BeginDisabled(!inspect);
            if(ImGui.Button("Where Is Cheap…",new Vector2(-1,0)))
            {
                try{if(CanInspectSplit(run)){ChooseSplitGroups(q,run);view.Note="";}}
                catch(Exception ex){view.Note=ex.Message;}
            }
            ImGui.EndDisabled();
            WorkshopInfoHover(inspect?"Shop for any batches without changing this run.":"Wait for travel or storage to settle.");
            ImGui.TableNextColumn();
            ImGui.BeginDisabled(!inspect);
            if(ImGui.Button(run.AwaitingPurchases?"Recheck materials":"Refresh stock",new Vector2(-1,0)))
            {
                RefreshSplitMonitor(run);
                if(run.AwaitingPurchases)run.RecheckAt=default;
            }
            ImGui.EndDisabled();
            WorkshopInfoHover("Recount the current group from bags and recorded storage. This does not restart a list.");
            ImGui.EndTable();
        }
        if(view.Note.Length>0)ImGui.TextWrapped(view.Note);
        if(run.Gc.Note.Length>0)ImGui.TextWrapped(run.Gc.Note);
        if(!ImGui.BeginTabBar("BigSplitViews",ImGuiTabBarFlags.FittingPolicyScroll))return;
        try
        {
            Tab("Live load",()=>DrawSplitLiveLoad(run));
            Tab("Materials",()=>DrawSplitStock(run));
            Tab("Batches",()=>DrawSplitGroups(run));
            Tab("Purchases",()=>DrawSplitShoppingRows(run));
        }
        finally{ImGui.EndTabBar();}
        static void Tab(string name,Action body)
        {
            if(!ImGui.BeginTabItem(name))return;
            try
            {
                ImGui.BeginChild("Details##"+name,new Vector2(0,Math.Max(70,ImGui.GetContentRegionAvail().Y)),false);
                try{body();}finally{ImGui.EndChild();}
            }
            finally{ImGui.EndTabItem();}
        }
    }

    private void DrawSplitLiveLoad(SplitWorkshopRun run)
    {
        var q=run.Queue;
        var view=run.View;
        if(run.Gc.Active)
        {
            ImGui.TextWrapped("Next · return to the FC workshop and recheck purchases.");
            DrawSplitShoppingRows(run);
            return;
        }
        if(run.Gathering)
        {
            DrawSplitLiveGather(run);
            return;
        }
        if(splitGatherStorage is {} storage)
        {
            long need=storage.Deposit.Normal.Values.Sum(n=>(long)n)+storage.Deposit.High.Values.Sum(n=>(long)n);
            long moved=storage.Pass>0?storage.Deposit.Normal.Values.Sum(n=>(long)n):0;
            if(storage.Pass>1)moved=need;
            else if(storage.Port!=null && storage.Port==organizePort)moved+=organizerEntrusted.Values.Sum(n=>(long)n);
            SplitBar(moved,need,"Retainers · confirmed");
            ImGui.TextWrapped("Next · check purchases and remaining gathering targets.");
            foreach(var start in storage.Deposit.Start)
                DrawItemLine(start.Item,$"{SearchItemName(start.Item)} · {storage.Deposit.Normal.GetValueOrDefault(start.Item):N0} NQ · {storage.Deposit.High.GetValueOrDefault(start.Item):N0} HQ planned");
            return;
        }
        if(run.AwaitingPurchases)
        {
            int left=(int)Math.Max(0,Math.Ceiling((run.RecheckAt-DateTimeOffset.UtcNow).TotalSeconds));
            ImGui.TextWrapped($"Next stock check in {left}s · bags, recorded retainers and FC chest. No automatic market purchases.");
            DrawSplitShoppingRows(run);
            return;
        }
        if(workshopReturn is {} ret)
        {
            long sent=ret.Confirmed.Values.Sum(n=>(long)n);
            if(ret.Port!=null && ret.Port==organizePort)sent+=organizerEntrusted.Values.Sum(n=>(long)n);
            ImGui.TextWrapped($"Returning materials · {sent:N0} confirmed · {(ret.Pass==0?"NQ":"HQ")}");
        }
        else if(workshopCycle is {Stage:BatchStage.Crafting} cycle)
        {
            if(run.Preparing)
            {
                ImGui.TextWrapped(run.LoadLabel);
                WorkshopInfoHover("Estimated Artisan loads in this group. Recalculated for each load using remaining recipes, bag space and crystal limits. Actual yields and stored items can change the total.");
            }
            var progress=WorkshopSplitProgress.Artisan(cycle.ListId,cycle.Counts,workshopClock,q.Character);
            if(progress is {} crafts)
            {
                SplitBar(crafts.Done,crafts.Total,"Artisan · processed");
                if(WorkshopIndicator() is {} estimate)
                {
                    ImGui.TextWrapped(estimate.Units+" · "+estimate.Time);
                    WorkshopInfoHover(estimate.Detail);
                    if(ReadWorkshopTime() is {All:not null} timing)
                    {
                        ImGui.TextWrapped(WorkshopGroupLine(timing));
                        WorkshopInfoHover(estimate.Detail);
                    }
                    else if(run.Preparing && cycle.LaterCrafts==null)
                        ImGui.TextWrapped(run.Group+" · all loads · waiting for the next group calculation");
                }
            }
            else ImGui.TextWrapped($"Artisan list {cycle.ListId} · waiting for verified progress");
            ImGui.TextWrapped("Next · verify output quantities and store crafted materials.");
        }
        else if(workshopCycle is {Stage:BatchStage.TurnIn} turn)
        {
            SplitBar(q.Completed-turn.Start,turn.End-turn.Start,"Collected this batch");
            if(q.PendingDeposit!=0)DrawItemLine(q.PendingDeposit,"Storing · "+SearchItemName(q.PendingDeposit));
            else if(WorkshopPolicy.Next(q) is {} next)DrawItemLine(next.ItemId,"Next part · "+next.Name);
        }
        else if(workshopJourney!=null)ImGui.TextWrapped("Next · enter the FC workshop and verify inventory.");
        else if(workshopCycle is {Stage:BatchStage.Storage})ImGui.TextWrapped("Withdrawing this load · quantities are checked before crafting.");
        else ImGui.TextWrapped("Checking the next load against stock and free bag slots.");
        if(view.Label==run.Group && view.Load is {} load)
        {
            if(load.Steps.Length>0)
            {
                ImGui.TextUnformatted($"Load plan · {load.Steps.Length} recipes · {load.Steps.Sum(s=>(long)s.Crafts):N0} crafts");
                foreach(var step in load.Steps)DrawItemLine(step.ItemId,$"{step.Name} · {step.Crafts:N0} crafts");
            }
            if(load.Withdraw.Length>0 && ImGui.CollapsingHeader("Planned withdrawals"))
                foreach(var row in load.Withdraw)DrawItemLine(row.ItemId,$"{row.Quantity:N0} × {row.Name}");
        }
        else if(view.Current>=0)DrawSplitGroupParts(view.Groups[view.Current]);
    }

    private void DrawSplitLiveGather(SplitWorkshopRun run)
    {
        var sample=ReadSplitLiveCounts();
        if(sample==null)
        {
            if(splitGatherSession is {RecoveryStatus.Length:>0} recovering)
                ImGui.TextWrapped(recovering.RecoveryStatus);
            string hint=workshopClock is {Kind:"GBR",Pause.Length:>0} clock?clock.Pause:
                splitGatherSession?.StoppedAt!=default(DateTimeOffset)?"Verifying the final node":"Waiting for live GBR counts";
            ImGui.TextWrapped(hint+" · requested quantities");
            if(splitGatherSession?.List is {} list)
                foreach(var entry in list.Materials)DrawItemLine(entry.Source.ItemId,$"{entry.Source.Name} · {entry.Source.Quantity:N0}");
            return;
        }
        SplitBar(sample.Requested-sample.RequestLeft,sample.Requested,sample.BagsOnly?"Bag gains":"Gathered this load");
        var time=sample.ActiveEta is {} seconds?"~"+WorkshopEstimate.Duration(seconds,true)+" active":sample.Learning;
        ImGui.TextWrapped($"{sample.RequestLeft:N0} left · {time}"+(sample.Combined && !sample.BagsOnly?" · ETA includes other lists":""));
        if(sample.BagsOnly)ImGui.TextWrapped("Estimated from bags. Materials moved to retainers may be missing from this count.");
        WorkshopInfoHover("Progress counts new material toward the requested amount. GBR may include existing bags and retainer stock in its target. Timing needs at least three gains and two active minutes.");
        ImGui.TextWrapped(!run.Automatic?"Next · return to the FC workshop for manual preparation.":
            run.Ahead?"Next · store this load at the workshop and check purchases.":"Next · return to the workshop and check the crafting load.");
        ImGui.Checkbox("Only unfinished",ref run.View.Unfinished);
        ImGui.SameLine();
        ImGui.TextDisabled($"{sample.Rows.Count(r=>r.RequestLeft==0)}/{sample.Rows.Length} materials covered");
        if(!ImGui.BeginTable("Gathered",4,ImGuiTableFlags.RowBg|ImGuiTableFlags.BordersInnerV|
            ImGuiTableFlags.ScrollY|ImGuiTableFlags.SizingStretchProp,new Vector2(0,Math.Max(90,ImGui.GetContentRegionAvail().Y))))return;
        try
        {
            ImGui.TableSetupColumn("Material",ImGuiTableColumnFlags.WidthStretch,2.5f);
            ImGui.TableSetupColumn("Need",ImGuiTableColumnFlags.WidthStretch,1);
            ImGui.TableSetupColumn("Gathered",ImGuiTableColumnFlags.WidthStretch,1.1f);
            ImGui.TableSetupColumn("Left",ImGuiTableColumnFlags.WidthStretch,1);
            ImGui.TableSetupScrollFreeze(0,1);
            ImGui.TableHeadersRow();
            foreach(var row in sample.Rows)
            {
                if(run.View.Unfinished && row.RequestLeft==0)continue;
                ImGui.TableNextRow();ImGui.TableNextColumn();
                DrawItemRowIcon(row.Item,compact:true);ImGui.TextUnformatted(row.Name);
                WorkshopInfoHover($"{row.Name} · {(sample.BagsOnly?"Bags":"GBR counts")} {row.Have:N0} / {row.Goal:N0} including existing stock.");
                ImGui.TableNextColumn();ImGui.TextUnformatted(row.Requested.ToString("N0"));
                ImGui.TableNextColumn();ImGui.TextUnformatted((row.Requested-row.RequestLeft).ToString("N0"));
                ImGui.TableNextColumn();ImGui.TextUnformatted(row.RequestLeft==0?"Done":row.RequestLeft.ToString("N0"));
            }
        }
        finally{ImGui.EndTable();}
    }

    private void DrawSplitStock(SplitWorkshopRun run)
    {
        var v=run.View;
        if(workshopCycle is {Stage:BatchStage.Crafting} cycle)
        {
            DrawLiveWorkshopMaterials(run.Queue,cycle);
            return;
        }
        if(v.Plan==null || v.Label!=run.Group)
        {
            ImGui.TextWrapped("Refresh stock to see this group’s material requirements.");
            return;
        }
        ImGui.TextWrapped($"{run.Group} · stock at {v.At.ToLocalTime():HH:mm:ss} · {v.Plan.Missing.Length} raw shortages");
        if(!retrievalStockComplete)ImGui.TextWrapped("Some retainer records are incomplete.");
        ImGui.Checkbox("Only missing materials",ref v.MissingOnly);
        var rows=v.MissingOnly?v.Plan.Rows.Where(r=>r.Missing>0).ToArray():v.Plan.Rows;
        if(rows.Length>0)DrawWorkshopMaterialRows(rows,v.Sources,true);
        else ImGui.TextWrapped("No shortages in this snapshot.");
    }

    private void DrawSplitGroups(SplitWorkshopRun run)
    {
        var view=run.View;
        bool later=false;
        for(int i=0;i<view.Groups.Length;i++)
        {
            var g=view.Groups[i];
            string state=i==view.Current?"Current":g.Done==g.Count?"Collected":later?"Outside range":
                i==view.Current+1?"Next":"Queued";
            ImGui.PushID(i);
            if(ImGui.CollapsingHeader($"{(g.Label==""?"Ungrouped":g.Label)} · {g.Done}/{g.Count} collected · {state}###Group"))
                DrawSplitGroupParts(g);
            ImGui.PopID();
            if((run.Through.Length>0 && g.Label==run.Through) || (run.StopAfter && i==view.Current))later=true;
        }
    }

    private void DrawSplitGroupParts(WorkshopSplitProgress.Group group)
    {
        ImGui.TextDisabled($"Projects {group.Start+1}–{group.Start+group.Count} · {group.Count-group.Done} left");
        foreach(var row in group.Parts.GroupBy(p=>p.ItemId))
            DrawItemLine(row.Key,$"{row.Sum(p=>p.Quantity)} × {row.First().Name}");
    }

    private void DrawSplitShoppingRows(SplitWorkshopRun run)
    {
        var v=run.View;
        if(v.Purchases is not {} plan || run.Group!=v.Label)
        {
            ImGui.TextWrapped("Refresh stock to check outstanding purchases for this group.");
            return;
        }
        ImGui.TextWrapped($"{run.Group} · {v.At.ToLocalTime():HH:mm:ss} · {SplitPurchaseStatus(plan)}");
        if(plan.Lines.Length==0){ImGui.TextWrapped("Non-gatherable materials are covered.");return;}
        long cost=plan.Lines.Sum(r=>(long)WorkshopSplitGcPolicy.Required(r)*VentureMaterialPolicy.UnitSeals(r.Item));
        if(cost>0)
        {
            ImGui.TextWrapped($"GC · {cost:N0} seals for required items at exchange prices");
            WorkshopInfoHover("Excludes optional reserve, HQ, and incoming helper materials. Rank, actual inventory and daily limits are checked at the counter.");
        }
        ImGui.TextDisabled("To buy includes the reserve. Hover for details.");
        foreach(var line in plan.Lines)
        {
            int seals=VentureMaterialPolicy.UnitSeals(line.Item);
            DrawItemLine(line.Item,$"{line.Name} · {line.Required:N0} required"+
                (line.Hq>0?$" ({line.Hq:N0} HQ)":"")+$" · {line.Buy:N0} to buy"+
                (seals>0 && WorkshopSplitGcPolicy.Required(line)>0?" · GC":""));
            WorkshopInfoHover($"{line.WithBuffer-line.Required:N0} reserve · {line.Incoming:N0} incoming · {line.Hq:N0} HQ"+
                (seals>0?$" · {seals:N0} seals each for NQ":" · source separately"));
        }
    }
}
