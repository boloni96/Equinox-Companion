using System.Numerics;
using Dalamud.Bindings.ImGui;
namespace EquinoxCompanion;
public sealed partial class Plugin
{
    private string workshopSearch="";private int workshopAddQuantity=1;
    private PreparationPlan? workshopPreparation,workshopArtisanPreview;
    private WorkshopHelpRow[] workshopHelpPreview=[];
    private string workshopHelpPreviewKey="";
    private RetrievalEntry[] workshopPreparationOutputs=[];
    private string workshopArtisanNotice="";
    private WorkshopSourceLabels? workshopMaterialSources;
    private Dictionary<(uint Item,int Set),Queue<bool>> workshopPreparedQualities=[];
    private RetrievalEntry[] workshopNqWithdraw=[],workshopHqWithdraw=[];
    private string workshopPreparationNotice="";
    private WorkshopQueueSave WorkshopSaved()=>WorkshopQueueBook.Active(config,Player.ContentId);
    private void AddWorkshopProjects(RetrievalEntry[] entries)
    {
        if(!Player.IsLoaded)throw new InvalidOperationException("Log in to create this character’s queue.");
        var q=WorkshopSaved();
        if(q.BatchCheckpoint!=null)throw new InvalidOperationException("Resume or forget the saved batch before adding projects.");
        if(entries.Any(e=>retrievalCatalog==null||!retrievalCatalog.Projects.ContainsKey(e.ItemId)))throw new InvalidOperationException("Queue requires finished workshop projects, not their ingredient list. Add projects below.");
        // Preserve completed prefix and ordering when appending more copies.
        if(q.Items.Sum(e=>e.Quantity)+entries.Sum(e=>e.Quantity)>999)throw new InvalidOperationException("Queue is limited to 999 projects.");
        q.Items=q.Items.Concat(entries).ToArray();SaveConfiguration();
        ResetWorkshopMaterialPreviews();
        workshopStatus=$"Added {entries.Sum(e=>e.Quantity)} projects to {q.Name}.";
    }
    private void PrepareWorkshopMaterials(int maxProjects=int.MaxValue,bool currentPhaseOnly=false,bool displayOnly=false)
    {
        ResetWorkshopGatherPreview();
        workshopHelpPreviewKey="";
        workshopArtisanPreview=null;workshopArtisanNotice="";workshopPreparationOutputs=[];workshopNqWithdraw=[];workshopHqWithdraw=[];
        try{
            if(retrievalCatalog==null)return;
            if(!displayOnly || !RecentRetrievalDisplay)RefreshRetrievalStock();
            var q=WorkshopSaved();var live=ReadWorkshopPhase();
            var parts=q.Items.SelectMany(e=>Enumerable.Repeat(e with{Quantity=1},e.Quantity)).Skip(q.Completed).ToArray();
            if(q.PendingCollection!=0&&parts.Length>0)parts=parts.Skip(1).ToArray();
            if(parts.Length!=0 && !string.IsNullOrEmpty(parts[0].WorkshopGroup))
                parts=parts.Take(WorkshopPartPlan.GroupLength(parts,0)).ToArray();
            parts=parts.Take(Math.Max(1,maxProjects)).ToArray();
            var supplies=new List<WorkshopSupply>();
            for(var i=0;i<parts.Length;i++){
                if(!retrievalCatalog.Projects.TryGetValue(parts[i].ItemId,out var project))throw new InvalidOperationException("Queued project is no longer available.");
                var same=i==0&&live?.ItemId==project.ItemId;
                if(same){supplies.AddRange(live!.Rows);if(!currentPhaseOnly)supplies.AddRange(project.Phases.Skip(live.Phase+1).SelectMany(p=>p));}
                else supplies.AddRange(project.Phases.SelectMany(p=>p));
            }
            if(parts.Length==0&&live!=null)supplies.AddRange(live.Rows.Where(r=>workshopSelection.Contains(r.ItemId)));
            var (stock,sources)=ReadWorkshopMaterialStock();
            workshopMaterialSources=sources;
            var hqBags=new Dictionary<uint,int>();
            var allBags=RetrievalBagTotals(hqBags);
            var totals=new WorkshopBatchPolicy.StockTotals(stock);
            var a=WorkshopBatchPolicy.PrepareIndexed(supplies,workshopWithdrawQuality,allBags,hqBags,totals,RetrievalRecipes(),retrievalStockComplete);
            if(maxProjects==int.MaxValue && !currentPhaseOnly){
                workshopHelpPreview=WorkshopHelpPlan.Needs(a,q.MaterialBufferPercent,allBags);
                workshopHelpPreviewKey=WorkshopHelpPlan.Key(q);
                PreviewWorkshopSpace(q,parts.Length,a,live,allBags,hqBags,stock,totals);
            }
            else {workshopQueueSpace=null;workshopSpaceIssue="";workshopSuggestedCount=0;}
            workshopPreparation=a.Plan;
            workshopPreparationScope=new { q.Character,q.Name,group=parts.FirstOrDefault()?.WorkshopGroup,count=parts.Length,q.Completed,at=DateTimeOffset.UtcNow };
            workshopPreparedQualities=a.Qualities;
            if(maxProjects==int.MaxValue&&!currentPhaseOnly)workshopSeenStock=retrievalStock;
            workshopPreparationOutputs=a.Outputs;
            workshopNqWithdraw=a.Nq;workshopHqWithdraw=a.Hq;
            workshopPreparationNotice=a.Notes.Length>0?string.Join('\n',a.Notes):"Complete NQ/HQ sets are available in recorded stock.";
            if(!retrievalStockComplete)workshopPreparationNotice+="\nRetainer records are incomplete; refresh before crafting to avoid extras.";
        }catch(Exception e){workshopPreparation=null;workshopPreparationNotice=e.Message;}
    }
    private int workshopView,workshopWithdrawQuality,workshopMaterialView;
    private bool workshopExportMissing=true;
    private bool workshopArtisanSkipsStock=true;
    private bool workshopClearRequested,workshopOptionsRequested;
    private bool WorkshopUiBusy=>workshopCycle!=null||WorkshopInProgress||retrievalRun.Running||craftingWithdrawalPending||organizeRunning||chestRunning||gearRouting||armoireRunning;
    private void ClearCompletedWorkshopProjects(WorkshopQueueSave q,int? row=null)
    {
        if(WorkshopUiBusy || q.BatchCheckpoint!=null || !Player.IsLoaded || q.Character!=Player.ContentId)return;
        var removed=WorkshopPolicy.ClearCompleted(q,row);
        if(removed==0)return;
        ResetWorkshopMaterialPreviews();
        workshopStatus=removed==1?"Cleared 1 completed project.":$"Cleared {removed} completed projects.";
        SaveConfiguration();
    }
    private void ClearWorkshopQueue(WorkshopQueueSave q)
    {
        WorkshopPolicy.Clear(q,0,"");
        ResetQueueSelection();
        workshopStatus="Queue cleared. The in-game project is unchanged.";SaveConfiguration();
    }
    private bool DrawWorkshopDepositSetting()
    {
        var deposit=config.WorkshopDepositParts;
        bool changed=ImGui.Checkbox("Entrust finished parts to FC chest",ref deposit);
        if(changed){
            config.WorkshopDepositParts=deposit;
            if(WorkshopQueueBook.ReleaseDisabledDeposits(config))
                workshopStatus="Unsent deposits cancelled. Finished parts stay in bags.";
            workshopPreparation=null;
            SaveConfiguration();
        }
        if(ImGui.IsItemHovered())ImGui.SetTooltip("Workshop setting for all queues. Off keeps finished parts in bags and cancels unsent deposits. Material withdrawals are separate.");
        var leftovers=config.WorkshopEntrustLeftovers;
        if(ImGui.Checkbox("Entrust unused batch materials to retainers",ref leftovers))
        {
            config.WorkshopEntrustLeftovers=leftovers;
            SaveConfiguration();
        }
        if(ImGui.IsItemHovered())ImGui.SetTooltip("Return spare NQ and HQ materials using your Organizer assignments when enabled. Recount bag space and withdraw the next batch at the same bell. Applies to automatic batches including the last one, and Turn in + store + withdraw next.");
        return changed;
    }
    private void DrawWorkshop()
    {
        if(!Player.IsLoaded || Player.ContentId==0){ImGui.TextWrapped("Log in to view this character's queues.");return;}
        if(workshopSplit is {} other && other.Queue.Character!=Player.ContentId)
        {
            ImGui.TextWrapped($"Big Split · {other.Group} · waiting for the original crafter");
            ImGui.TextWrapped(workshopStatus);
            if(ImGui.Button("Stop split batches"))StopSplitRun();
            return;
        }
        DrawPlanLibraryButton("queue");
        var q=WorkshopSaved();
        if(workshopDisplayedQueue!=q){
            if(workshopDisplayedQueue!=null && !WorkshopInProgress && workshopCycle==null){
                ResetQueueSelection();
                workshopStatus=$"Selected {q.Name}.";
            }
            workshopDisplayedQueue=q;
        }
        // Different queues must not share active inputs or confirmations.
        ImGui.PushID(System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(q));
        try{
            if(workshopSplit!=null || !DrawWorkshopQueuePicker(q))DrawSelectedWorkshop(q);
            DrawSplitPicker(q);
        }finally{ImGui.PopID();}
    }
    private void DrawSelectedWorkshop(WorkshopQueueSave q)
    {
        var total=q.Items.Sum(e=>e.Quantity);
        ImGui.TextUnformatted($"Queue · {q.Completed}/{total} collected · {Math.Max(0,total-q.Completed)} remaining");
        if(workshopCycle is {Stage:BatchStage.TurnIn} run && run.Queue==q)
        {
            var after=run.FollowUp switch {
                WorkshopBatchFollowUp.Stop=>"stop after storage",
                WorkshopBatchFollowUp.Withdraw=>"withdraw next",
                _=>"automatic batches"
            };
            ImGui.TextWrapped($"Batch · through #{run.End} · {Math.Max(0,run.End-q.Completed)} left · {after}");
        }
        if(q.Completed>0 && workshopSplit==null){
            SameLineIfFits(ButtonWidth("Clear completed"));
            ImGui.BeginDisabled(WorkshopUiBusy || q.BatchCheckpoint!=null);
            if(ImGui.SmallButton("Clear completed")){
                ClearCompletedWorkshopProjects(q);
                total=q.Items.Sum(e=>e.Quantity);
            }
            if(ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))ImGui.SetTooltip(WorkshopUiBusy || q.BatchCheckpoint!=null?
                "Finish the active task or resolve the saved batch first.":
                "Remove collected copies from this character's queue. Keep unfinished copies and pending transfers.");
            ImGui.EndDisabled();
        }
        DrawWorkshopHelp(q);
        if(workshopSplit==null && workshopCycle==null && WorkshopDeliveryBoundary.Split(q))
        {
            ImGui.BeginDisabled(WorkshopUiBusy || VentureBusy || !WorkshopQueueBook.CanSwitch(q));
            if(ImGui.SmallButton("Choose batches…"))
            {
                try{ChooseSplitGroups(q);}catch(Exception ex){workshopStatus=ex.Message;}
            }
            ImGui.EndDisabled();
            WorkshopInfoHover("Choose which batches to shop for. An optional stop can limit the run.");
            ImGui.SameLine();
            ImGui.TextWrapped(string.IsNullOrEmpty(q.SplitThroughGroup)?"Big Split · all remaining":"Run through "+q.SplitThroughGroup);
            DrawSplitGcSetting(q);
        }
        if(workshopSplit is {} split){
            ImGui.TextWrapped(SplitProgress(split));
            if(split.PurchaseNote.Length>0)ImGui.TextWrapped(split.PurchaseNote);
            if(split.Automatic && ImGui.Checkbox("Pause after this group for delivery",ref split.StopAfter)){
                splitPause=split.StopAfter;
                split.AheadRemaining=long.MaxValue;
                if(split.Queue.BatchCheckpoint is {} checkpoint)checkpoint.SplitStopAfter=split.StopAfter;
                if(split.Queue.SplitPause is {Tracking:true} activeGather)activeGather.StopAfter=split.StopAfter;
                SaveConfiguration();
            }
        }
        var status=workshopStatus.Length>85?workshopStatus[..82]+"…":workshopStatus;
        ImGui.TextUnformatted(status);if(ImGui.IsItemHovered())ImGui.SetTooltip(workshopStatus);
        var legacy=LegacyWorkshopBatch(q,total);
        bool resume=workshopSplit==null && !WorkshopUiBusy && (q.SplitPause!=null || q.BatchCheckpoint!=null ||
            legacy!=null || WorkshopResumePolicy.CanRecoverAll(q));
        if(workshopSplit==null)DrawWorkshopRecovery(q,legacy);
        // Fixed controls stay outside the scrolling content and confirmation is rendered outside disabled scopes.
        // Full-width buttons need stretch columns. Auto-fit would size each cell from the button that fills it.
        if(ImGui.BeginTable("WorkshopToolbar", 2, ImGuiTableFlags.SizingStretchSame)){
            ImGui.TableNextColumn();
            if(workshopRejoin is {} recovery){
                if(ImGui.Button("Stop reconnect",new Vector2(-1,0)))StopDisconnectedWorkshop(recovery.Guard.Queue,"Workshop stopped · queue preserved");
            }
            else if(workshopSplit!=null){
                if(ImGui.Button("Stop split batches",new Vector2(-1,0)))StopSplitRun();
            }
            else if(workshopCycle!=null){
                bool turnIn=workshopCycle.Stage==BatchStage.TurnIn;
                if(ImGui.Button(turnIn?"Stop batch":"Stop Artisan batches",new Vector2(-1,0))){
                    // A manual stop can happen while a different character is
                    // logged in. Save the cycle's original queue, not the visible one.
                    if(!turnIn && workshopCycle.Stage!=BatchStage.Crafting && workshopCycle.Recovery==null &&
                        workshopSplit is not {Returning:true})
                        RememberWorkshopBatch();
                    StopWorkshop(turnIn?"Turn-ins stopped. Review the saved batch before resuming.":
                        "Batches stopped. Resume on the original character in FC workshop.");
                    workshopSplit=null;
                }
            }
            else if(workshopCombinedStage!=0){if(ImGui.Button("Stop withdraw + turn in",new Vector2(-1,0)))StopWorkshop("Stopped by you. Queue preserved.");}
            else if(workshopWithdrawalPending){if(ImGui.Button("Stop withdrawal",new Vector2(-1,0)))CancelWorkshopWithdrawal();}
            else if(workshopRunning){if(ImGui.Button("Stop workshop",new Vector2(-1,0)))StopWorkshop("Stopped by you. Queue preserved.");}
            else if(resume){
                ImGui.TextDisabled("Queue paused · progress saved");
            }
            else if(WorkshopDeliveryBoundary.Split(q) && WorkshopQueueBook.CanSwitch(q) && total>q.Completed){
                ImGui.BeginDisabled(WorkshopUiBusy || VentureBusy);
                if(ImGui.Button("Start / resume Big Split",new Vector2(-1,0)))RetrievalTry(()=>StartSavedSplit(q));
                ImGui.EndDisabled();
                WorkshopInfoHover("Follow a matching GBR load in place or gather the remaining shortages in smaller loads. Clear an idle Artisan list stop if needed, then return to the workshop to craft and turn in.");
            }
            else {
                ImGui.BeginDisabled(WorkshopUiBusy||q.BatchCheckpoint!=null||legacy!=null||!config.EnableWorkshop||total<=q.Completed&&q.PendingDeposit==0);
                if(ImGui.Button("Run full queue",new Vector2(-1,0)))StartWorkshop(true);
                ImGui.EndDisabled();
                if(ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))ImGui.SetTooltip(q.BatchCheckpoint!=null||legacy!=null
                    ?"Resume or forget the saved batch above first.":!config.EnableWorkshop
                    ?"Enable workshop automation in Workshop options."
                    :"Run this queue at the fabrication station. Walk into your FC workshop or use the FC teleport if needed. Teleport fees may apply.");
            }
            ImGui.TableNextColumn();
            if(workshopSplit is {} currentRun)
            {
                if(ImGui.Button("Run settings…",new Vector2(-1,0)))currentRun.View.Options=true;
            }
            else if(ImGui.Button("Workshop options…",new Vector2(-1,0)))workshopOptionsRequested=true;
            ImGui.EndTable();
        }
        if(workshopSplit is {} activeRun)
        {
            DrawSplitMonitor(activeRun);
            return;
        }
        bool projects=false,deliveries=false,missing=false,upgrades=false,spares=false;
        if(ImGui.BeginTable("WorkshopActions",2,ImGuiTableFlags.SizingStretchSame)){
            ImGui.TableNextColumn();
            ImGui.BeginDisabled(WorkshopUiBusy || q.BatchCheckpoint!=null);
            projects=ImGui.Button("Add projects…",new Vector2(-1,0));
            WorkshopInfoHover("Missing submarines, upgrades and weekly 2+2 spares.");
            ImGui.EndDisabled();
            ImGui.TableNextColumn();
            ImGui.BeginDisabled(WorkshopUiBusy);
            deliveries=ImGui.Button("Deliveries…",new Vector2(-1,0));
            WorkshopInfoHover("Send kits, credits, upgrades or spares to Item Delivery.");
            ImGui.EndDisabled();
            ImGui.EndTable();
        }
        if(projects)ImGui.OpenPopup("Workshop additions");
        if(ImGui.BeginPopup("Workshop additions")){
            missing=ImGui.MenuItem("Missing submarines…");
            upgrades=ImGui.MenuItem($"Submarine upgrades · R{SubmarineProgression.Start}+ / R{SubmarineProgression.MarketRank}…");
            spares=ImGui.MenuItem("Check weekly 2+2 spares…");
            ImGui.EndPopup();
        }
        if(deliveries)ImGui.OpenPopup("Workshop deliveries");
        if(ImGui.BeginPopup("Workshop deliveries")){
            DrawPreparedDeliveryButton(q);
            ImGui.BeginDisabled(!CanOpenKitDelivery || spareDraft!=null);
            if(ImGui.MenuItem("New submarines · Item Delivery…"))OpenKitDelivery(true);
            ImGui.EndDisabled();
            ImGui.EndPopup();
        }
        using(TimeStage("Workshop: submarine kits"))DrawWorkshopKits(q,missing);
        using(TimeStage("Workshop: weekly spares"))DrawSpareCheckButton(true,spares);
        using(TimeStage("Workshop: upgrade review"))DrawPartWorkshop(q,upgrades);
        using(TimeStage("Workshop: frame and spare requests")){
            DrawSpareFrames(q);
            DrawSpareRequests(q);
        }
        if(workshopOptionsRequested){ImGui.OpenPopup("Workshop options");workshopOptionsRequested=false;}
        if(ImGui.BeginPopup("Workshop options")){
            var enabled=config.EnableWorkshop;if(ImGui.Checkbox("Enable workshop automation",ref enabled)){config.EnableWorkshop=enabled;SaveConfiguration();if(!enabled)StopWorkshop("Workshop tool disabled.");}
            ImGui.BeginDisabled(WorkshopUiBusy);
            var combined=config.WorkshopWithdrawAndDeliver;
            if(ImGui.Checkbox("Withdraw + turn in",ref combined)){config.WorkshopWithdrawAndDeliver=combined;SaveConfiguration();}
            if(ImGui.IsItemHovered())ImGui.SetTooltip("Review the whole remaining queue and withdraw its turn-ins from recorded retainer / FC chest sources before delivering. Smaller batches only when bag capacity requires it. Uses the Materials quality filter. Home world required.");
            DrawWorkshopDepositSetting();
            var tab=Math.Clamp(config.WorkshopChestTab,1,5)-1;
            if(ImGui.Combo("First FC tab",ref tab,"Tab 1\0Tab 2\0Tab 3\0Tab 4\0Tab 5\0")){config.WorkshopChestTab=tab+1;SaveConfiguration();}
            WorkshopInfoHover("Auto Submarines also starts here when returning replaced parts with voyage loot. It tries the next available tab if this one is full and wraps from Tab 5 to Tab 1.");
            var overflow=config.WorkshopRetainerOverflow;
            if(ImGui.Checkbox("Use retainers when FC tabs are full",ref overflow)){config.WorkshopRetainerOverflow=overflow;SaveConfiguration();}
            WorkshopInfoHover("Finished submarine parts try your first tab, then every other tab with deposit and withdrawal rights. Overflow uses your own retainers.");
            if(resume || WorkshopDeliveryBoundary.Split(q)){
                ImGui.BeginDisabled(WorkshopUiBusy || legacy!=null || q.BatchCheckpoint!=null || !enabled || total<=q.Completed);
                if(ImGui.MenuItem("Run full queue…"))StartWorkshop(true);
                ImGui.EndDisabled();
                WorkshopInfoHover("Run workshop turn-ins directly. Resume saved batches from the main controls first.");
            }
            ImGui.EndDisabled();
            if(q.DepositInFlight>0 && q.PendingDeposit!=0 && !WorkshopUiBusy){
                DrawItemLine(q.PendingDeposit,"Unconfirmed transfer · "+SearchItemName(q.PendingDeposit)+". Check bags and storage before choosing.");
                if(ImGui.SmallButton("I verified it was stored")){q.PendingDeposit=0;q.DepositInFlight=0;SaveConfiguration();}
                if(ImGui.SmallButton("I verified it is still in bags")){q.DepositInFlight=0;WorkshopPolicy.ReleaseDisabledDeposit(q,config.WorkshopDepositParts);SaveConfiguration();}
            }
            var manual=config.WorkshopManualDelivery;
            if(ImGui.Checkbox("Complete turn-ins I click in game",ref manual)){config.WorkshopManualDelivery=manual;if(manual)config.EnableWorkshop=true;SaveConfiguration();if(!manual){if(workshopRunning&&workshopSingleDelivery)StopWorkshop("Manual assistance disabled.");else if(!workshopRunning)PauseWorkshop(false);}}
            WorkshopInfoHover("Click a material in the game to deliver one full NQ or HQ set, including its confirmations. No queue required.");
            ImGui.BeginDisabled(WorkshopUiBusy||WorkshopQueueBook.Empty(q)||q.DepositInFlight!=0);
            if(ImGui.MenuItem("Clear queue…"))workshopClearRequested=true;
            ImGui.EndDisabled();
            if(q.DepositInFlight!=0 && ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
                ImGui.SetTooltip("Verify the last transfer above before clearing this queue.");
            ImGui.EndPopup();
        }
        if(!config.EnableWorkshop)ImGui.TextDisabled("Automation off · enable in Options");
        if(workshopClearRequested){ImGui.OpenPopup("Clear workshop queue");workshopClearRequested=false;}
        if(ImGui.BeginPopupModal("Clear workshop queue",ImGuiWindowFlags.AlwaysAutoResize)){
            ImGui.TextUnformatted($"Clear {q.Name}, including its progress and saved upgrade assignments?");
            ImGui.TextUnformatted("The current in-game project will remain active.");
            ImGui.BeginDisabled(WorkshopUiBusy||q.DepositInFlight!=0);
            if(ImGui.Button("Clear queue")){ClearWorkshopQueue(q);ImGui.CloseCurrentPopup();}
            ImGui.EndDisabled();ImGui.SameLine();if(ImGui.Button("Cancel"))ImGui.CloseCurrentPopup();
            ImGui.EndPopup();
        }
        ImGui.SetNextItemWidth(-1);ImGui.Combo("##WorkshopView",ref workshopView,"Project queue\0Current delivery\0Materials / Artisan / GatherBuddy\0");
        if(!ImGui.BeginChild("WorkshopContent",new Vector2(0,Math.Max(60,ImGui.GetContentRegionAvail().Y)),false)){ImGui.EndChild();return;}
        if(workshopView==2 && workshopCycle is {Stage:BatchStage.Crafting} cycle)
            DrawLiveWorkshopMaterials(q,cycle);
        else
        {
            if(workshopView==0 && q.BatchCheckpoint!=null && !WorkshopUiBusy)
                ImGui.TextWrapped("Resume or forget the saved batch before editing projects.");
            ImGui.BeginDisabled(WorkshopUiBusy || workshopView==0 && q.BatchCheckpoint!=null);
            if(workshopView==0){using(TimeStage("Workshop: project queue"))DrawWorkshopQueue(q);}
            else if(workshopView==1){using(TimeStage("Workshop: delivery"))DrawWorkshopDelivery();}
            else {using(TimeStage("Workshop: material view"))DrawWorkshopMaterials();}
            ImGui.EndDisabled();
        }
        ImGui.EndChild();
    }
    private void DrawWorkshopQueue(WorkshopQueueSave q)
    {
        ImGui.SetNextItemWidth(100);ImGui.InputInt("Copies",ref workshopAddQuantity);workshopAddQuantity=Math.Clamp(workshopAddQuantity,1,99);
        if(ImGui.BeginTable("WorkshopAddActions", 2, ImGuiTableFlags.SizingStretchSame)){
            ImGui.TableNextColumn();if(ImGui.Button("Add current list",new Vector2(-1,0)))RetrievalTry(()=>AddWorkshopProjects(RetainerRetrieval.Requested(retrievalItems,retrievalMultiplier,false,RetrievalRecipes())));
            if(ImGui.IsItemHovered())ImGui.SetTooltip("Add the Organizer list's finished projects, using that list's quantities and multiplier.");
            ImGui.TableNextColumn();if(ImGui.Button("Add Shark set",new Vector2(-1,0)))RetrievalTry(()=>AddWorkshopProjects(retrievalCatalog!.Projects.Values.Where(p=>p.Name.StartsWith("Shark-class ",StringComparison.OrdinalIgnoreCase)).Select(p=>new RetrievalEntry(p.ItemId,p.Name,workshopAddQuantity)).ToArray()));
            if(ImGui.IsItemHovered())ImGui.SetTooltip($"Add {workshopAddQuantity} complete submarine(s): {workshopAddQuantity*4} parts. Copies also applies to search results.");
            ImGui.EndTable();
        }
        ImGui.SetNextItemWidth(-1);ImGui.InputTextWithHint("##WorkshopSearch","Search FC projects…",ref workshopSearch,100);
        if(workshopSearch.Length>0&&retrievalCatalog!=null){
            ImGui.BeginChild("WorkshopSearchResults",new Vector2(0,100),true);
            foreach(var project in retrievalCatalog.Projects.Values.Where(p=>p.Name.Contains(workshopSearch,StringComparison.OrdinalIgnoreCase)).OrderBy(p=>p.Name).Take(100)){
                DrawItemRowIcon(project.ItemId,compact:true);
                if(ImGui.Selectable(project.Name+"##"+project.Sequence))RetrievalTry(()=>AddWorkshopProjects([new(project.ItemId,project.Name,workshopAddQuantity)]));
            }
            ImGui.EndChild();
        }
        if(q.Items.Length==0){
            ImGui.TextDisabled(q.PendingDeposit!=0?"Finished part awaiting FC chest deposit.":"Queue empty · add a set, list, or search result.");
            return;
        }
        if(ImGui.BeginTable("WorkshopQueueRows", 4, ImGuiTableFlags.SizingFixedFit | ImGuiTableFlags.RowBg | ImGuiTableFlags.BordersInnerV)){
            ImGui.TableSetupColumn("Project");ImGui.TableSetupColumn("Done");ImGui.TableSetupColumn("Left");ImGui.TableSetupColumn("##Remove");ImGui.TableHeadersRow();
            var previous=0;var edited=-1;var requested=0;var clearRow=-1;
            for(var i=0;i<q.Items.Length;i++){
                var entry=q.Items[i];var done=Math.Clamp(q.Completed-previous,0,entry.Quantity);previous+=entry.Quantity;
                var left=entry.Quantity-done;var minimum=WorkshopPolicy.MinimumRemaining(q,i);
                ImGui.PushID(i);ImGui.TableNextRow();ImGui.TableNextColumn();DrawOrganizerItemName(entry.ItemId, entry.Name);if(ImGui.IsItemHovered())ImGui.SetTooltip("Left-click to copy · Right-click for item options");
                if(entry.Purpose!=WorkshopPurpose.General){
                    ImGui.SameLine();
                    ImGui.TextDisabled(entry.Purpose switch{
                        WorkshopPurpose.FrameOriginal=>"· Frame",WorkshopPurpose.Registration=>"· New sub",
                        WorkshopPurpose.WeeklySpare=>"· Spare",_=>"· Upgrade"});
                }
                ImGui.TableNextColumn();ImGui.TextUnformatted(done.ToString());ImGui.TableNextColumn();ImGui.SetNextItemWidth(ImGui.GetFontSize()*7);
                if(ImGui.InputInt("##Remaining",ref left,0,0,"%d",ImGuiInputTextFlags.EnterReturnsTrue)){edited=i;requested=Math.Max(minimum,left);}
                if(ImGui.IsItemHovered())ImGui.SetTooltip("Remaining copies · type a quantity and press Enter. Completed copies are kept.");
                ImGui.TableNextColumn();ImGui.BeginDisabled(minimum>0);
                if(ImGui.SmallButton("X")){
                    if(entry.Quantity==done)clearRow=i;
                    else{edited=i;requested=0;}
                }
                if(ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))ImGui.SetTooltip(minimum>0?"Collect the pending part first.":
                    entry.Quantity==done?"Clear this completed row.":"Remove remaining copies of this part. Completed copies are kept.");
                ImGui.EndDisabled();ImGui.PopID();
            }
            ImGui.EndTable();
            if(clearRow>=0)ClearCompletedWorkshopProjects(q,clearRow);
            else if(edited>=0)RetrievalTry(()=>{
                WorkshopPolicy.EditRemaining(q,edited,requested);SaveConfiguration();
                ResetWorkshopMaterialPreviews();
                workshopStatus="Queue updated. The in-game project is unchanged.";
            });
        }
    }
    private void DrawWorkshopDelivery()
    {
        var live=ReadWorkshopPhase();
        // Keep the action visible even before the game opens Material Delivery.
        ImGui.BeginDisabled(!config.EnableWorkshop||live==null||workshopSelection.Count==0);
        if(ImGui.Button("Deliver selected",new Vector2(-1,0)))StartWorkshop(false);ImGui.EndDisabled();
        if(live==null){ImGui.TextWrapped("Open Material Delivery at the fabrication station to select materials here.");return;}
        ImGui.TextUnformatted($"Phase {live.Phase+1}/{live.TotalPhases}");
        if(ImGui.SmallButton("Select all"))workshopSelection=live.Rows.Where(r=>r.RemainingSets>0).Select(r=>r.ItemId).ToHashSet();ImGui.SameLine();if(ImGui.SmallButton("Clear selection"))workshopSelection.Clear();
        foreach(var row in live.Rows){
            var selected=workshopSelection.Contains(row.ItemId);ImGui.BeginDisabled(row.RemainingSets==0);
            DrawItemRowIcon(row.ItemId);
            if(ImGui.Checkbox($"{row.Name} · {row.SetsDelivered}/{row.SetsRequired}##Workshop{row.ItemId}",ref selected)){if(selected)workshopSelection.Add(row.ItemId);else workshopSelection.Remove(row.ItemId);}ImGui.EndDisabled();
            if(ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled)){
                var nq=RetrievalHeld(row.ItemId,RetrievalQuality.NqOnly);var hq=RetrievalHeld(row.ItemId,RetrievalQuality.HqOnly);var supplement=WorkshopPolicy.Supplements(nq,hq,row.SetSize,row.RemainingSets);
                ImGui.SetTooltip($"{row.SetSize} per set · bags: {nq} NQ + {hq} HQ\n{WorkshopPolicy.CompleteSets(nq,hq,row.SetSize)} full sets available\nAdd {supplement.Nq} NQ OR {supplement.Hq} HQ for this row.");
            }
        }
    }
    private void CopyWorkshopArtisanList()
    {
        PrepareWorkshopMaterials();
        if(workshopPreparation is not {} current||retrievalCatalog==null)throw new InvalidOperationException(workshopPreparationNotice);
        var export=CraftingPreparation.ArtisanPlan(current,workshopPreparationOutputs,RetrievalRecipes(),workshopExportMissing);
        var skipStock=!workshopExportMissing||workshopArtisanSkipsStock;
        if(workshopExportMissing&&skipStock)
            export=export with{Steps=CraftingPreparation.ArtisanTargets(current)};
        var text=RetainerRetrieval.ExportArtisan(workshopExportMissing?"Workshop missing materials":"Workshop full requirements",export.Steps,skipIfEnough:skipStock,quick:WorkshopSaved().QuickSynthesisAll);
        ImGui.SetClipboardText(text);workshopArtisanPreview=export;
        workshopArtisanNotice=$"Copied {export.Steps.Length} recipes · {export.Steps.Sum(s=>(long)s.Crafts):N0} crafts. "+
            (skipStock?"Inventory targets copied. Withdraw allocated turn-ins and ingredients before crafting. Use Companion for net shopping quantities.":"Exact craft counts copied for Artisan with stock skipping off.");
    }
    private void CopyWorkshopRaw()
    {
        PrepareWorkshopMaterials();
        if(workshopPreparation is not {} current || retrievalCatalog==null)
            throw new InvalidOperationException(workshopPreparationNotice);
        var missing=WorkshopGatherList.WithBuffer(current,WorkshopSaved().MaterialBufferPercent).Missing;
        if(missing.Length==0){workshopStatus="Raw materials covered. Clipboard unchanged.";return;}
        ImGui.SetClipboardText(string.Join('\n',missing.Select(e=>$"{e.Quantity} x {e.Name}")));
        workshopStatus=$"Copied {missing.Length} raw material types for this queue.";
    }
    private PreparationPlan? workshopSupplySource,workshopSupplyPreview;
    private int workshopPreviewPercent;
    private PreparationPlan? DrawWorkshopBuffer(PreparationPlan? plan)
    {
        var queue=WorkshopSaved();
        int percent=Math.Clamp(queue.MaterialBufferPercent,0,100);
        ImGui.SetNextItemWidth(100);
        if(ImGui.InputInt("Buffer %",ref percent)){
            percent=Math.Clamp(percent,0,100);
            queue.MaterialBufferPercent=percent;workshopChestRefreshDue=DateTimeOffset.UtcNow;
            ResetWorkshopGatherPreview();
            SaveConfiguration();
        }
        if(ImGui.IsItemHovered())ImGui.SetTooltip("Raw materials for the entire remaining queue, including later batches. Set 0 to disable the buffer.\n5% of 2,000 ore adds 100. Recorded surplus counts toward that target.\nThe table, withdrawals and Artisan recipes keep exact requirements.");
        if(plan==null)return null;
        if(!ReferenceEquals(workshopSupplySource,plan) || percent!=workshopPreviewPercent){
            workshopSupplySource=plan;
            workshopPreviewPercent=percent;
            workshopSupplyPreview=WorkshopGatherList.WithBuffer(plan,percent);
        }
        if(workshopSupplyPreview is {} supply){
            ImGui.TextDisabled($"To source · {supply.Missing.Length} types incl. buffer");
            if(ImGui.IsItemHovered() && supply.Missing.Length>0)
                ImGui.SetTooltip(string.Join('\n',supply.Missing.Select(e=>$"{e.Quantity:N0} × {e.Name}")));
        }
        return workshopSupplyPreview;
    }
    private PreparationRow[]? workshopSortSource;
    private PreparationRow[] workshopSortedRows=[];
    private int workshopSortColumn=-1;
    private bool workshopSortDescending;

    private unsafe PreparationRow[] SortedWorkshopRows(PreparationRow[] rows)
    {
        var specs=ImGui.TableGetSortSpecs();
        if(specs.SpecsCount==0)return rows;
        var column=specs.Specs.ColumnIndex;
        var descending=specs.Specs.SortDirection==ImGuiSortDirection.Descending;
        if(ReferenceEquals(rows,workshopSortSource)&&column==workshopSortColumn&&descending==workshopSortDescending)
            return workshopSortedRows;

        var names=StringComparer.OrdinalIgnoreCase;
        if(column==0){
            workshopSortedRows=(descending?rows.OrderByDescending(r=>r.Name,names):rows.OrderBy(r=>r.Name,names)).ToArray();
        }else{
            // A named ingredient shortage sorts between a numeric shortage and a covered row.
            (int,int) Quantity(PreparationRow r)=>column switch{
                1=>(0,r.Required),2=>(0,r.Bags),3=>(0,r.Retainers),4=>(0,r.CraftQuantity),
                _=>(r.Missing>0?2:r.MissingIngredients.Length>0?1:0,r.Missing)};
            var sorted=descending?rows.OrderByDescending(Quantity):rows.OrderBy(Quantity);
            workshopSortedRows=sorted.ThenBy(r=>r.Name,names).ToArray();
        }
        workshopSortSource=rows;workshopSortColumn=column;workshopSortDescending=descending;
        return workshopSortedRows;
    }

    private int workshopInventoryRevision, workshopSeenRevision;
    private ulong workshopMaterialsOwner;
    private RetrieverStock[]? workshopSeenStock;
    private DateTimeOffset workshopRetryAt;
    private void WorkshopInventoryChanged(IReadOnlyCollection<Dalamud.Game.Inventory.InventoryEventArgTypes.InventoryEventArgs> changes)
    {
        if(changes.Count==0)return;
        Interlocked.Increment(ref workshopInventoryRevision);
        ObserveRewardChanges(changes);
    }
    private void DrawWorkshopMaterials()
    {
        var now=DateTimeOffset.UtcNow;
        var revision=Volatile.Read(ref workshopInventoryRevision);
        if(workshopMaterialsOwner!=Player.ContentId){
            workshopMaterialsOwner=Player.ContentId;workshopPreparation=null;workshopRetryAt=default;
        }
        if(revision!=workshopSeenRevision||workshopSeenStock!=retrievalStock){
            workshopSeenRevision=revision;workshopSeenStock=retrievalStock;
            if(workshopChestRefreshDue==default)workshopChestRefreshDue=now.AddMilliseconds(500);
        }
        if(!WorkshopUiBusy&&!organizerResizeGate.Active&&now>=workshopRetryAt&&
            (workshopChestRefreshDue==default?workshopPreparation==null:now>=workshopChestRefreshDue)){
            if(!RecentRetrievalDisplay&&Player.IsLoaded&&retrievalDisplayPass==null)
                RetrievalTry(StepRetrievalDisplay);
            if(RecentRetrievalDisplay){
                workshopChestRefreshDue=default;
                PrepareWorkshopMaterials(displayOnly:true);
                workshopSeenStock=retrievalStock;
                workshopRetryAt=workshopPreparation==null?now.AddSeconds(5):default;
            }
            else if(retrievalDisplayPass==null)workshopRetryAt=now.AddSeconds(5);
        }
        // Draw the same queue while the incremental stock pass is running. Old
        // totals are labelled and cannot be used for withdrawals or exports.
        var p=workshopPreparation;
        var updating=p!=null&&(workshopChestRefreshDue!=default||retrievalDisplayPass!=null||
            retrievalRefreshPending||now<workshopRetryAt);
        if(p!=null && !WorkshopUiBusy)DrawWorkshopSpace();
        ImGui.BeginDisabled(updating);
        if(ImGui.BeginTable("WorkshopMaterialActions", 3, ImGuiTableFlags.SizingStretchSame)){
            ImGui.TableNextColumn();ImGui.BeginDisabled(p==null);
            bool split=WorkshopBatchPinned || workshopQueueSpace is {Fits:false} || workshopSpaceIssue!="";
            if(split){
                int count=WorkshopNextCount;
                if(WorkshopBatchPinned && count!=workshopPinnedCount)count=0;
                if(ImGui.Button(count>0?$"Withdraw batch ({count})":"Check space…",new Vector2(-1,0))){
                    if(count>0){
                        PlanWorkshopBatch(count);
                        if(workshopArtisanBatch is {Space.Fits:true} fit && fit.Count==count)RunWorkshopBatch("withdraw");
                        else workshopStatus="Space changed. Review the updated batch before withdrawing.";
                    }
                    else workshopOpenBatch=true;
                }
                if(ImGui.IsItemHovered())ImGui.SetTooltip("Withdraw only this batch, then use Current Artisan batch to copy its recipes.");
            }else{
                if(ImGui.Button("Withdraw all",new Vector2(-1,0)))RetrievalTry(()=>BeginWorkshopPreparationWithdrawal(true,true));
                if(ImGui.IsItemHovered())ImGui.SetTooltip("Recheck bag space, then withdraw turn-ins and ingredients still needed from recorded storage.");
            }
            ImGui.TableNextColumn();
            if(ImGui.Button("Turn-ins only",new Vector2(-1,0)))RetrievalTry(()=>BeginWorkshopPreparationWithdrawal(true,false));
            ImGui.EndDisabled();ImGui.TableNextColumn();
            if(ImGui.Button("More…",new Vector2(-1,0)))ImGui.OpenPopup("Material options");
            if(ImGui.BeginPopup("Material options")){
                DrawWorkshopQuickSynthesis();
                if(ImGui.Checkbox("Export missing only",ref workshopExportMissing)){workshopArtisanPreview=null;workshopArtisanNotice="";ResetWorkshopGatherPreview();}
                if(ImGui.IsItemHovered())ImGui.SetTooltip("Apply recorded bags, retainers and FC chest stock to Artisan recipes and GatherBuddy materials. Uncheck for the full remaining queue.");
                if(workshopExportMissing){
                    if(ImGui.Checkbox("Artisan skips owned stock",ref workshopArtisanSkipsStock)){workshopArtisanPreview=null;workshopArtisanNotice="";}
                    if(ImGui.IsItemHovered())ImGui.SetTooltip("Match your Artisan list settings here. With both Skip Crafting Unnecessary Materials and Skip Up To List Amount enabled, export inventory targets for the remaining recipes. Fully stocked recipes are excluded.");
                }
                ImGui.SetNextItemWidth(220);if(ImGui.Combo("##WorkshopWithdrawQuality",ref workshopWithdrawQuality,"Quality: Both (NQ + HQ)\0Quality: NQ only\0Quality: HQ only\0")){PrepareWorkshopMaterials();p=workshopPreparation;}
                if(ImGui.IsItemHovered())ImGui.SetTooltip("Filter the NQ/HQ turn-ins allocated by the materials review. Both withdraws each quality separately, preserving complete sets.");
                ImGui.BeginDisabled(p==null);
                if(ImGui.MenuItem("Withdraw ingredients only"))RetrievalTry(()=>BeginWorkshopPreparationWithdrawal(false,true));
                bool batchCopy=WorkshopBatchPinned && workshopExportMissing;
                ImGui.BeginDisabled(p==null||workshopExportMissing&&p.Steps.Length==0);
                if(ImGui.Button(batchCopy?"Copy Artisan batch":"Copy Artisan list",new Vector2(-1,0))){
                    if(batchCopy){PlanWorkshopBatch();if(workshopArtisanBatch!=null)RunWorkshopBatch("copy");workshopStatus=workshopBatchMessage;}
                    else RetrievalTry(CopyWorkshopArtisanList);
                }
                ImGui.EndDisabled();
                if(ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))ImGui.SetTooltip(batchCopy?
                    "Copy only the selected batch. Replan to change the project count.":"Copies every recipe in the chosen export mode, ingredients before outputs. Check stock skipping after import.");
                ImGui.BeginDisabled(!Pi.InstalledPlugins.Any(x=>x.InternalName=="Artisan"&&x.IsLoaded));if(ImGui.Button("Open Artisan",new Vector2(-1,0)))Commands.ProcessCommand("/artisan lists");ImGui.EndDisabled();
                ImGui.Separator();
                var supply=DrawWorkshopBuffer(p);
                DrawWorkshopGatherButton(supply);
                ImGui.BeginDisabled(supply==null||supply.Missing.Length==0);
                if(ImGui.Button("Copy missing raw",new Vector2(-1,0)))RetrievalTry(CopyWorkshopRaw);
                ImGui.EndDisabled();
                ImGui.Separator();
                DrawMaterialShoppingButtons(supply, workshop:true);
                ImGui.EndDisabled();
                ImGui.EndPopup();
            }
            ImGui.EndTable();
        }
        if(p!=null){
            DrawStartWorkshopGathering();
            DrawWorkshopBatchButton();
            DrawWorkshopGatherPreview();
        }
        ImGui.EndDisabled();
        if(p==null)
        {
            ImGui.TextWrapped(workshopPreparationNotice.Length>0?workshopPreparationNotice:
                WorkshopUiBusy?"Waiting for the current operation to finish before checking materials.":"Updating workshop materials…");
            return;
        }
        if(workshopArtisanNotice.Length>0)ImGui.TextWrapped(workshopArtisanNotice);
        if(workshopArtisanPreview is {} exported&&ImGui.CollapsingHeader($"Copied Artisan recipes ({exported.Steps.Length})")){
            ImGui.TextDisabled("Artisan · craft counts  (?)");
            WorkshopInfoHover("Artisan applies its default settings on import. Keep the exported subcraft counts unchanged to avoid duplicates.");
            foreach(var step in exported.Steps){DrawOrganizerItemName(step.ItemId, step.Name);ImGui.SameLine();ImGui.TextUnformatted($"· {step.Crafts:N0} crafts → {(long)step.Crafts*step.Yield:N0} items");}
            ImGui.TextWrapped($"{exported.Missing.Length} raw/non-craftable ingredient types are not recipes. Use Materials for current shortages.");
        }
        var notice=!updating?"":now<workshopRetryAt?"Last count · retrying stock read · ":"Last count · refreshing · ";
        ImGui.TextUnformatted($"{notice}{p.Steps.Length} recipes · {p.Missing.Length} raw shortage{(p.Missing.Length==1?"":"s")}");
        if(ImGui.IsItemHovered())ImGui.SetTooltip(workshopPreparationNotice+"\nIngredient names in the Missing column identify shortages shared across the queue.");
        if(ImGui.CollapsingHeader("Details / quality notes"))ImGui.TextWrapped(workshopPreparationNotice);
        ImGui.SetNextItemWidth(-1);ImGui.Combo("##WorkshopMaterialView",ref workshopMaterialView,"All materials (turn-ins + ingredients)\0Turn-ins only\0Ingredients only (subcrafts + raw)\0");
        if(ImGui.IsItemHovered())ImGui.SetTooltip("Filters this table only. An item needed both as a turn-in and an ingredient appears in both views; its totals stay shared across the queue.");
        DrawWorkshopMaterialRows(p.Rows,workshopMaterialSources,live:false);
    }

    private void DrawWorkshopMaterialRows(PreparationRow[] rows,WorkshopSourceLabels? sources,bool live)
    {
        if(ImGui.BeginTable("WorkshopMaterialRows", 6, ImGuiTableFlags.SizingFixedFit | ImGuiTableFlags.Sortable | ImGuiTableFlags.SortTristate | ImGuiTableFlags.RowBg | ImGuiTableFlags.BordersInnerV | ImGuiTableFlags.ScrollY | ImGuiTableFlags.ScrollX, new Vector2(0,Math.Max(100,ImGui.GetContentRegionAvail().Y)))){
            ImGui.TableSetupColumn("Item");
            foreach(var name in new[]{"Need","Bags","Stored","Craft","Missing"})ImGui.TableSetupColumn(name, ImGuiTableColumnFlags.PreferSortDescending);
            ImGui.TableSetupScrollFreeze(1,1);ImGui.TableHeadersRow();
            foreach(var r in SortedWorkshopRows(rows))
            {
                if(!live && !r.MatchesView(workshopMaterialView))continue;
                ImGui.TableNextRow();OrganizerMaterialRow(r.Coverage);ImGui.TableNextColumn();
                if(live)
                {
                    DrawItemRowIcon(r.ItemId,compact:true);
                    ImGui.TextUnformatted(r.Name);
                }
                else DrawOrganizerItemName(r.ItemId,r.Name);
                if(ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
                    ImGui.SetTooltip(OrganizerMaterialDetails(r)+"\n\nRecorded storage:\n"+(sources?.For(r.ItemId)??"No recorded storage location"));
                ImGui.TableNextColumn();ImGui.TextUnformatted(r.Required.ToString("N0"));
                ImGui.TableNextColumn();ImGui.TextUnformatted(r.Bags.ToString("N0"));
                ImGui.TableNextColumn();ImGui.TextUnformatted(r.Retainers.ToString("N0"));
                ImGui.TableNextColumn();ImGui.TextUnformatted(r.CraftQuantity.ToString("N0"));
                ImGui.TableNextColumn();DrawOrganizerMissing(r);
            }
            ImGui.EndTable();
        }
    }
}
