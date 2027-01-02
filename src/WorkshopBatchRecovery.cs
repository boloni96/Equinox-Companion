using Dalamud.Bindings.ImGui;
using Dalamud.Game.ClientState.Conditions;

namespace EquinoxCompanion;

public sealed partial class Plugin
{
    private DateTimeOffset workshopLegacyCheck;
    private (int Id,string Name)? workshopLegacyList;

    private void RememberWorkshopBatch(bool reconnect=false)
    {
        // Also called on ordinary stops during crafting and turn-in. Never convert
        // a finished batch into a pending resume or repeat a verified deposit.
        if(workshopCycle is not {} cycle)return;
        try
        {
            var q=cycle.Queue;
            // A storage checkpoint owns the per-quality receipts until the
            // whole load is verified, including while travelling back to it.
            if(q.BatchCheckpoint is {SplitReturning:true})return;
            if(cycle.Stage==BatchStage.TurnIn &&
                (workshopReturn==null && !(reconnect && q.Completed==cycle.End) &&
                    !WorkshopBatchCheckpoint.WaitingForTurnIn(q,cycle.End) ||
                 cycle.Remaining.Length!=q.Items.Sum(e=>e.Quantity)-cycle.Start))
            {
                // A newly inserted frame prerequisite also invalidates this schedule.
                if(q.BatchCheckpoint!=null){q.BatchCheckpoint=null;SaveConfiguration();}
                return;
            }
            var saved=WorkshopBatchCheckpoint.Capture(q,cycle.World,cycle.Company,cycle.Start,cycle.End,
                cycle.Quality,workshopBatchReserve,cycle.Stage.ToString(),cycle.Remaining,cycle.FollowUp);
            saved.SplitRun=workshopSplit is {Automatic:true};
            saved.SplitPreparation=workshopSplit is {Preparing:true};
            if(workshopSplit is {} split){
                saved.SplitStopAfter=split.StopAfter;
                saved.SplitWaves=split.Waves;
                saved.SplitEstimatedLoads=split.Preparing?split.EstimatedLoads:null;
                saved.SplitAheadLoads=split.AheadLoads;
                saved.SplitWaveLimit=split.WaveLimit;
                saved.SplitTurnLimit=split.TurnLimit;
                if(split.Preparing && cycle.Outputs.Length>0){
                    saved.Outputs=cycle.Outputs;
                    if(cycle.Counts.Length>0)saved.SplitWaveLimit=Math.Min(split.WaveLimit,cycle.Counts.Sum());
                    if(split.Returning){
                        saved.SplitReturning=true;
                        saved.SplitReturnStock=WorkshopMaterialReturn.Snapshot(cycle.MaterialFloors,WorkshopReturnBags());
                    }
                }
            }
            saved.MaterialFloors=cycle.MaterialFloors;
            saved.FrameCoverage=new(cycle.FrameCoverage);
            saved.Lists=cycle.Lists;
            saved.LastCrafts=cycle.LastCrafts;
            if(cycle.Stage==BatchStage.Crafting)
            {
                saved.ListId=cycle.ListId;
                saved.SplitLaterCrafts=saved.SplitPreparation?cycle.LaterCrafts:null;
                saved.ListPosition=Math.Max(cycle.LastPosition,WorkshopListPosition(cycle.ListId));
                saved.RecipeIds=cycle.RecipeIds;
                saved.Counts=cycle.Counts;
                saved.Outputs=cycle.Outputs;
            }
            saved.VerifyFrames=frameRun is {Storage:null} job && (job.Parked.Count>0 || job.Pending!=null || job.Sent);
            q.BatchCheckpoint=saved;
            SaveConfiguration();
        }
        catch(Exception e){Log.Warning("Could not save the workshop batch · "+e.Message);}
    }

    // The first upgrade from .996–.998 has no saved ID. Only offer the active
    // automatic list, never a historical list found by searching saved names.
    private (int Id,string Name)? LegacyWorkshopBatch(WorkshopQueueSave q,int total)
    {
        if(config.WorkshopBatchTracked || q.BatchCheckpoint!=null || q.SplitPause!=null || WorkshopUiBusy ||
            q.Completed>=total || !WorkshopQueueBook.CanSwitch(q))return null;
        var now=DateTimeOffset.UtcNow;
        if(now>=workshopLegacyCheck)
        {
            workshopLegacyCheck=now.AddSeconds(2);
            workshopLegacyList=ActiveWorkshopList();
        }
        return workshopLegacyList is {} list &&
            WorkshopResumePolicy.TryRead(list.Name,q.Name,q.Completed,total,out _,out _)?list:null;
    }

    private void DrawWorkshopRecovery(WorkshopQueueSave q,(int Id,string Name)? legacy)
    {
        var saved=q.BatchCheckpoint;
        if(workshopCycle!=null)return;
        if(q.SplitPause is {} pause && (saved==null || pause.Deferred))
        {
            DrawPausedSplit(q,pause,false);
            return;
        }
        if(saved==null && legacy==null)
        {
            if(!WorkshopUiBusy && WorkshopResumePolicy.CanRecoverAll(q))
            {
                ImGui.BeginDisabled(VentureBusy);
                bool grouped=WorkshopDeliveryBoundary.Split(q);
                string range=grouped && !string.IsNullOrEmpty(q.SplitThroughGroup)?
                    "through "+q.SplitThroughGroup:$"{q.Completed+1}–{q.Items.Sum(e=>e.Quantity)}";
                if(ImGui.Button((grouped?"Resume Big Split Batches":"Resume all batches")+" · "+range))
                {
                    try{if(grouped)StartSavedSplit(q);else ResumeWorkshopBatch(q,null,null,recoverAll:true,userStart:true);}
                    catch(Exception ex){workshopStatus="Resume · "+ex.Message;}
                }
                ImGui.EndDisabled();
                if(ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))ImGui.SetTooltip(
                    (grouped?"Recheck non-gatherable purchases through the selected end group.\n":"")+
                    "Return to your home world and FC workshop if away. Teleport fees may apply.\n"+
                    "Reconnect to this queue’s active Artisan list, or replan from current stock if Artisan is idle.\n"+
                    "Can clear an idle Artisan list stop or resume a verified workshop list.\n"+
                    "Craft, turn in and store finished parts through the chosen batches.");
            }
            if(!WorkshopUiBusy && (q.Completed>0 || !WorkshopQueueBook.CanSwitch(q)) &&
                (q.PendingDeposit!=0 || WorkshopPolicy.Next(q)!=null))
                DrawPreparedTurnIn(q);
            return;
        }
        ImGui.BeginDisabled(WorkshopUiBusy || VentureBusy);
        if(saved is {VerifyFrames:true})
        {
            ImGui.TextWrapped("Check the frame exchange and any protected parts parked on retainers before continuing.");
            if(ImGui.SmallButton("I verified the parts")){saved.VerifyFrames=false;SaveConfiguration();}
        }
        else
        {
            string title=saved switch
            {
                {SplitReturning:true}=>"finish storing crafted materials",
                {Stage:"TurnIn",Left:0}=>"finish storage",
                {Stage:"TurnIn"}=>$"{q.Completed+1}–{saved.End} · {saved.Left} left",
                {}=>$"{saved.Start+1}–{saved.End} · {saved.Stage}",
                _=>legacy!.Value.Name
            };
            if(saved is {Stage:"TurnIn"})
                ImGui.TextWrapped(saved.FollowUp switch {
                    WorkshopBatchFollowUp.Stop=>"This batch only",
                    WorkshopBatchFollowUp.Withdraw=>"Store this batch and withdraw the next",
                    _=>"Continue automatic Artisan batches"
                });
            if(saved is {} split && (split.SplitRun || split.SplitPreparation) &&
                split.Remaining.FirstOrDefault()?.WorkshopGroup is {Length:>0} group)
            {
                var load=split.SplitPreparation && split.SplitWaves>0
                    ?" · "+WorkshopLoadForecast.Label(split.SplitWaves,split.SplitEstimatedLoads):"";
                var limit=split.SplitStopAfter?" · pause after group":split.SplitThroughGroup.Length>0?" · through "+split.SplitThroughGroup:"";
                ImGui.TextWrapped(group+load+limit);
            }
            bool automatic=saved==null || saved.FollowUp==WorkshopBatchFollowUp.Artisan;
            if(ImGui.Button((saved is {SplitPreparation:true,SplitRun:false}?"Resume split load · ":
                saved is {SplitRun:true}?"Resume Big Split · ":automatic?"Resume all batches · ":"Resume batch · ")+title))
            {
                try{ResumeWorkshopBatch(q,saved,legacy,userStart:true);}
                catch(Exception ex){workshopStatus="Resume · "+ex.Message;}
            }
            if(ImGui.IsItemHovered())ImGui.SetTooltip(saved==null?
                "Confirm this is your previous automatic list on the original character. Uses the current quality and slot settings.":
                "Return home and enter your FC workshop if away. Teleport fees may apply.\n"+
                "Honor the saved batch limit and verify pending receipts before continuing."+
                (automatic?"\nCan clear an idle Artisan list stop or resume a verified workshop list.":""));
            if(saved is {Stage:"TurnIn",FollowUp:not WorkshopBatchFollowUp.Stop} && ImGui.SmallButton("This batch only"))
            {
                try{ResumeWorkshopBatch(q,saved,null,stopAtEnd:true);}
                catch(Exception ex){workshopStatus="Resume · "+ex.Message;}
            }
        }
        if(workshopCycle==null)
        {
            SameLineIfFits(ButtonWidth("Forget batch"));
            if(ImGui.SmallButton("Forget batch"))
            {
                q.BatchCheckpoint=null;q.SplitPause=null;
                config.WorkshopBatchTracked=true;
                SaveConfiguration();
                workshopStatus="Resume cleared. Queue, receipts and Artisan lists kept.";
            }
            if(ImGui.IsItemHovered())ImGui.SetTooltip("Clear the resume reminder. Keep all projects, items and Artisan lists.");
        }
        ImGui.EndDisabled();
    }

    private int preparedTurnInEnd,preparedTurnInStart,preparedTurnInCount,preparedTurnInLimit;
    private RetrievalEntry[] preparedTurnInOrder=[];

    private void DrawPreparedTurnIn(WorkshopQueueSave q)
    {
        const string dialog="Finish prepared batch";
        if(ImGui.Button("Finish prepared batch…"))
        {
            try
            {
                if(retrievalCatalog==null || !FleetBagsLoaded() || StorageOperationsPending())
                    throw new InvalidOperationException("Wait for inventory and workshop recipes to load.");
                if(q.DepositInFlight!=0)
                    throw new InvalidOperationException("Verify the previous transfer in Workshop options first.");
                var phase=ReadWorkshopPhase();
                var window=WorkshopBatchPolicy.TurnInWindow(q,WeeklyItem,phase);
                preparedTurnInOrder=window.Remaining;
                preparedTurnInStart=q.Completed;
                preparedTurnInLimit=q.Completed+window.Length;
                int collecting=q.PendingCollection!=0 || q.ReadyToCollect!=0?1:0;
                var hq=new Dictionary<uint,int>();
                var bags=RetrievalBagTotals(hq);
                var supplies=window.Length==0?[]:WorkshopLivePolicy.Supplies(window.Remaining,window.Length,
                    retrievalCatalog.Projects,phase);
                preparedTurnInCount=collecting+WorkshopBatchPolicy.PreparedProjects(supplies.Skip(collecting),
                    workshopWithdrawQuality,bags,hq);
                preparedTurnInEnd=q.Completed+preparedTurnInCount;
                ImGui.OpenPopup(dialog);
            }
            catch(Exception ex){workshopStatus=ex.Message;}
        }
        if(ImGui.IsItemHovered())ImGui.SetTooltip("Recover a turn-in without a saved batch limit. Check the suggested end before starting.");
        ImGui.SetNextWindowSizeConstraints(new(315,0),new(460,440));
        if(!ImGui.BeginPopup(dialog))return;
        try
        {
            ImGui.TextWrapped($"Queue · {q.Completed} collected. Complete sets in bags cover the next {preparedTurnInCount} projects.");
            if(q.PendingDeposit!=0)
                ImGui.TextWrapped("Store first · "+SearchItemName(q.PendingDeposit));
            ImGui.TextWrapped("Turn-ins only. No later batch will start.");
            if(WorkshopResumePolicy.CanRecoverAll(q))
                ImGui.TextWrapped("For crafting and later batches, cancel and choose Resume all batches.");
            if(preparedTurnInLimit>q.Completed)
            {
                ImGui.SetNextItemWidth(120);
                ImGui.InputInt("Last project #",ref preparedTurnInEnd);
                ImGui.TextDisabled($"This stage ends at #{preparedTurnInLimit}.");
            }
            bool depositOnly=preparedTurnInEnd==q.Completed && q.PendingDeposit!=0;
            bool valid=preparedTurnInStart==q.Completed && (depositOnly ||
                preparedTurnInEnd>q.Completed && preparedTurnInEnd<=preparedTurnInLimit);
            if(preparedTurnInEnd>q.Completed+preparedTurnInCount)
                ImGui.TextWrapped("Beyond the bag estimate. Normal material and withdrawal checks still apply.");
            ImGui.BeginDisabled(!valid || VentureBusy);
            bool start=ImGui.Button(depositOnly?"Store part only":valid?
                $"This batch only · {q.Completed+1}–{preparedTurnInEnd}":"Choose a valid end");
            ImGui.EndDisabled();
            if(!depositOnly && q.PendingDeposit!=0 && !VentureBusy && ImGui.Button("Store part only"))
            {
                preparedTurnInEnd=q.Completed;
                start=true;
            }
            if(start)
            {
                try{StartBoundedTurnIn(q,preparedTurnInOrder,preparedTurnInEnd,WorkshopBatchFollowUp.Stop);}
                catch(Exception ex){workshopStatus=ex.Message;}
                ImGui.CloseCurrentPopup();
            }
            SameLineIfFits(ButtonWidth("Cancel"));
            if(ImGui.Button("Cancel"))ImGui.CloseCurrentPopup();
        }
        finally{ImGui.EndPopup();}
    }

    private void StartBoundedTurnIn(WorkshopQueueSave q,RetrievalEntry[] remaining,int end,WorkshopBatchFollowUp followUp,
        WorkshopAmounts? materials=null)
    {
        if(q.BatchCheckpoint!=null || end<q.Completed || end>q.Completed+remaining.Length ||
            end==q.Completed && !WorkshopPolicy.CanDeposit(q,config.WorkshopDepositParts))
            throw new InvalidOperationException("Check the batch limit or resume the saved batch.");
        var saved=WorkshopBatchCheckpoint.Capture(q,Player.HomeWorld.RowId,FrameCompany(),q.Completed,end,
            workshopWithdrawQuality,workshopBatchReserve,nameof(BatchStage.TurnIn),remaining,followUp);
        if(config.WorkshopEntrustLeftovers && followUp==WorkshopBatchFollowUp.Withdraw && materials!=null)
            saved.MaterialFloors=WorkshopMaterialReturn.Reserve([],WorkshopReturnBags(),materials,true);
        ResumeWorkshopBatch(q,saved,null);
    }

    // Capture the cause at click time. A transient confirmation or travel
    // operation will often be gone by the time the report is exported.
    private string? WorkshopResumeBlocker()
    {
        if(VisibleFollowAddon("SelectYesno"))return "Answer the game's Yes/No confirmation, then retry.";
        if(VisibleFollowAddon("Request"))return "Finish or close the item hand-in window, then retry.";
        if(VisibleFollowAddon("FreeCompanyChest"))return "Close the company chest and retry.";
        if(Conditions[ConditionFlag.OccupiedSummoningBell])return "Exit the summoning bell and retry.";
        if(Conditions[ConditionFlag.LoggingOut])return "Logging out. Retry on the original character.";
        if(Conditions[ConditionFlag.BetweenAreas] || Conditions[ConditionFlag.BetweenAreas51])return "Wait for the area to load.";
        if(Conditions[ConditionFlag.InCombat])return "Wait for combat to end.";
        if(Conditions[ConditionFlag.BoundByDuty])return "Leave the duty before resuming.";
        if(assignedLogin!=null)return "Wait for the character switch to finish.";
        if(WorkflowTravelActive())return "Wait for travel to finish, including Lifestream.";
        if(VentureBusy)return "Wait for Auto Ventures or gear cleanup to finish.";
        if(ArtisanFleetOrVenture)return "Wait for the submarine run or departure countdown to finish.";
        if(TraderRunning)return "Finish the current trade.";
        if(sellerRun.Running)return "Wait for the market operation to finish.";
        if(retainerGilRunning)return "Finish the retainer gil transfer.";
        if(deliveryRun.Length!=0 || deliveryReturning)return "Wait for Item Delivery to finish and return.";
        if(gardenCareRun?.Running==true || gardenAutoPlantPlan!=null || gardenTendRoute!=null)
            return "Wait for gardening to finish.";
        if(retainerAdventure!=null)return "Finish the retainer route.";
        if(eventAccountActive || questChainActive)return "Finish the quest or event route.";
        if(workshopCycle!=null || WorkshopInProgress)return "Another FC workshop step is active.";
        if(WorkshopUiBusy || localStorageRunning)return "Finish the Organizer or storage operation.";
        if(FrameConflict() || ArtisanWorkActive)return "Another operation took control. Retry when it finishes.";
        return null;
    }

    private void ResumeWorkshopBatch(WorkshopQueueSave q,WorkshopBatchCheckpoint? saved,(int Id,string Name)? legacy,
        bool stopAtEnd=false,bool recoverAll=false,bool userStart=false)
    {
        try{ResumeCheckedWorkshopBatch(q,saved,legacy,stopAtEnd,recoverAll,userStart);}
        catch(Exception ex)
        {
            NoteWorkshopResumeFailure(q,saved,ex.Message,userStart?"Resume":"Recovery",recoverAll,stopAtEnd);
            throw;
        }
    }

    private void ResumeCheckedWorkshopBatch(WorkshopQueueSave q,WorkshopBatchCheckpoint? saved,(int Id,string Name)? legacy,
        bool stopAtEnd,bool recoverAll,bool userStart)
    {
        if(!Player.IsLoaded || Player.ContentId==0 || Player.ContentId!=q.Character || !ReferenceEquals(WorkshopSaved(),q) ||
            retrievalCatalog==null || !FleetBagsLoaded() || StorageOperationsPending())
            throw new InvalidOperationException("Wait for the original character, inventory and recipes to load.");
        var world=Player.CurrentWorld.RowId;
        var company=FrameCompany();
        var home=Player.HomeWorld.RowId;
        if(world==0 || home==0 || q.World!=0 && q.World!=home || world==home &&
            (company==0 || WorkshopHouse().Length!=0 && (!OwnFleetWorkshop() || q.House!="" && WorkshopHouse()!=q.House)))
            throw new InvalidOperationException("Return to your own FC on the original home world.");
        var followUp=stopAtEnd?WorkshopBatchFollowUp.Stop:saved?.FollowUp??WorkshopBatchFollowUp.Artisan;
        if(!config.EnableWorkshop || !config.EnableRetriever)
            throw new InvalidOperationException("Enable Organizer and workshop automation.");
        if(!config.WorkshopDepositParts && (followUp!=WorkshopBatchFollowUp.Stop || q.PendingDeposit!=0))
            throw new InvalidOperationException("Enable finished part storage before resuming.");
        if(saved is {SplitReturning:true} && !config.WorkshopEntrustLeftovers)
            throw new InvalidOperationException("Enable leftover storage before resuming the crafted load.");
        if(followUp==WorkshopBatchFollowUp.Artisan && !WorkshopArtisanAvailable())
            throw new InvalidOperationException("Enable Artisan to resume automatic batches.");
        if(artisanPause!=null)
            throw new InvalidOperationException("Waiting for Companion to return control of Artisan to the original character.");
        if(WorkshopResumeBlocker() is {} blocked)throw new InvalidOperationException(blocked);
        // A crafting or turn-in checkpoint has no gathering session to adopt.
        // Matching active loads use StartSavedSplit and FollowSplitGather instead.
        if(userStart && GatherBuddyLoaded() && AutoGatherEnabled())
            throw new InvalidOperationException("GBR is still running. Pause it after the current node before resuming this crafting or turn-in batch.");
        if(q.DepositInFlight!=0)
            throw new InvalidOperationException("Verify the previous part transfer in Workshop options first.");
        var state=ArtisanInstalled()?ReadArtisan():default;
        if(state.Repeat)throw new InvalidOperationException("Turn off Artisan repeat crafting before resuming a workshop list.");
        if(state.StopRequested && (followUp!=WorkshopBatchFollowUp.Artisan || !state.List && (!userStart || world!=home)))
            throw new InvalidOperationException("Artisan has a pending stop. Use Resume on the original crafter's home world when Artisan is idle.");
        if(world!=home)
        {
            // Never switch worlds while an unrelated list or synthesis owns this character.
            if(state.List || ActiveSynthesis() || Conditions[ConditionFlag.Crafting] || ArtisanInstalled() && ArtisanRead("IsBusy"))
                throw new InvalidOperationException("Finish crafting before travelling home to resume the workshop.");
            if(saved==null && (!recoverAll || !WorkshopResumePolicy.CanRecoverAll(q)))
                throw new InvalidOperationException("Check the active queue before travelling home.");
            if(company==0 && CurrentSharedCharacter() is {FcMember:not false} actor &&
               actor.ContentId==Player.ContentId.ToString())ulong.TryParse(actor.FcId,out company);
            if(company==0 && saved is {Company:>0})company=saved.Company;
            BeginWorkshopHome(q,saved,home,company,stopAtEnd,recoverAll);
            return;
        }
        if(saved==null)
        {
            if(recoverAll)
            {
                if(!WorkshopResumePolicy.CanRecoverAll(q))
                    throw new InvalidOperationException("Check the unfinished queue and any pending collection or deposit.");
                if(!state.List)
                {
                    // The old list may have finished and deleted itself. Plan
                    // from actual bags and storage, never from the old list.
                    if(ActiveSynthesis() || Conditions[ConditionFlag.Crafting] || ArtisanRead("IsBusy"))
                        throw new InvalidOperationException("Wait for the current synthesis to finish.");
                    var next=ReadWorkshopBatch(int.MaxValue);
                    if(state.StopRequested)WorkshopStartArtisan(q,userStart);
                    SelectWorkshopBatch(next);
                    BeginWorkshopCycle(next);
                    return;
                }
                legacy=ActiveWorkshopList();
            }
            if(!state.List || legacy is not {} active || config.WorkshopBatchTracked && !recoverAll)
                throw new InvalidOperationException("Cannot verify the active Artisan list for this queue.");
            var window=WorkshopBatchPolicy.Window(q,WeeklyItem,ReadWorkshopPhase());
            saved=WorkshopResumePolicy.RecoverActive(q,window,active,world,company,workshopWithdrawQuality,workshopBatchReserve);
        }
        if(!saved.Matches(q,Player.ContentId,world,company) || saved.VerifyFrames ||
            saved.Remaining.Length!=q.Items.Sum(e=>e.Quantity)-saved.Start)
            throw new InvalidOperationException("The character, FC, projects or batch settings changed. Review the queue.");
        if((saved.SplitRun || saved.SplitPreparation) && saved.SplitThroughGroup!=q.SplitThroughGroup)
            throw new InvalidOperationException("The saved Big Split range changed. Choose batches again.");
        var cycle=new WorkshopCycle(q,saved.Start,saved.End,saved.Remaining,world,company,saved.Quality)
            {Lists=saved.Lists,LastCrafts=saved.LastCrafts,FollowUp=followUp,MaterialFloors=saved.MaterialFloors??[],
                FrameCoverage=new(saved.FrameCoverage??[])};
        bool turnIn=saved.Stage==nameof(BatchStage.TurnIn);
        if(!turnIn)
        {
            var window=WorkshopBatchPolicy.Window(q,WeeklyItem,ReadWorkshopPhase());
            if(window.Length<cycle.Count || !window.Remaining.SequenceEqual(saved.Remaining))
                throw new InvalidOperationException("The order of the workshop projects changed. Replan the batch.");
        }
        else if(q.Completed<cycle.End)
        {
            var window=WorkshopBatchPolicy.TurnInWindow(q,WeeklyItem,ReadWorkshopPhase());
            if(!window.Remaining.SequenceEqual(saved.Remaining.Skip(q.Completed-saved.Start)))
                throw new InvalidOperationException("Workshop order changed. Review the remaining projects.");
        }
        bool pausedManual=turnIn && followUp!=WorkshopBatchFollowUp.Artisan && state is {List:true,Paused:true};
        if(state.List && !pausedManual)
        {
            if(saved.Stage!=nameof(BatchStage.Crafting) || saved.Lists is <1 or >3)
                throw new InvalidOperationException("Finish the other Artisan list first.");
            AttachWorkshopCrafts(cycle,saved,legacy!=null,userStart);
        }
        else
        {
            if(state.StopRequested)state=WorkshopStartArtisan(q,userStart);
            if(ActiveSynthesis() || Conditions[ConditionFlag.Crafting] || !pausedManual && ArtisanInstalled() && ArtisanRead("IsBusy"))
                throw new InvalidOperationException("Wait for Artisan and the current synthesis to finish.");
            // Explicit resume after a logout may find no running list and
            // zero crafts made. Allow one fresh inventory plan. The normal
            // progress and top-up limits still apply to the new run.
            // Artisan may have finished and deleted a split list while the
            // client was away. Store its verified outputs before replanning.
            if(saved.SplitReturning){
                // Never fall through to crafting if a receipt is missing.
                WorkshopMaterialReturn.ResumeDeposits(saved,WorkshopReturnBags());
                cycle.Lists=Math.Max(1,saved.Lists);
                cycle.Outputs=saved.Outputs;
            }
            else if(saved.SplitPreparation && saved.Outputs is {Length:>0} && !turnIn &&
                WorkshopBatchPolicy.OutputsPresent(saved.Outputs,RetrievalBagTotals()))
            {
                cycle.Lists=Math.Max(1,saved.Lists);
                cycle.Outputs=saved.Outputs;
            }
            else if(saved.Stage==nameof(BatchStage.Crafting))
            {
                cycle.Lists=0;
                cycle.LastCrafts=long.MaxValue;
            }
            // Preserve any in-flight list, confirmed outputs and pending
            // receipts. Recheck before starting fresh work from a checkpoint.
            if((saved.SplitRun || saved.SplitPreparation) && !turnIn && !saved.SplitReturning &&
                cycle.Outputs.Length==0 && followUp==WorkshopBatchFollowUp.Artisan)
            {
                var check=ReadSplitPurchases(q,saved.Quality,currentOnly:true);
                if(check.BlockingTypes>0 && saved.SplitRun && saved.ListId==0 && saved.Lists==0 &&
                    saved.Outputs.Length==0 && !saved.VerifyFrames && config.WorkshopEntrustLeftovers &&
                    ReferenceEquals(q.BatchCheckpoint,saved))
                {
                    // The checkpoint remains authoritative throughout gathering.
                    // An existing list or a pending receipt never takes this path.
                    workshopWithdrawQuality=saved.Quality;
                    workshopBatchReserve=saved.Reserve;
                    workshopSplit=new(q,company,world,true){Deferred=saved,StopAfter=saved.SplitStopAfter,
                        Waves=saved.SplitWaves,AheadLoads=saved.SplitAheadLoads,
                        Waiting=true,Ready=DateTimeOffset.UtcNow.AddSeconds(1)};
                    return;
                }
                if(!SplitStockReady(q,check,open:true))return;
            }
            // A completed automatic list can already be deleted. Review live
            // inventory and full quality sets before issuing any new work.
            cycle.Recovery=saved;
            cycle.Stage=turnIn?BatchStage.TurnIn:BatchStage.Travel;
            if(WorkshopHouse().Length==0)BeginWorkshopJourney(q,saved.End-q.Completed);
            else if(!turnIn)
            {
                cycle.Review(DateTimeOffset.UtcNow);
                workshopStatus="Resuming batch · checking inventory and complete quality sets";
            }
        }
        ResetWorkshopMaterialPreviews();
        workshopBatchOwner=q.Character;
        workshopBatchStart=cycle.Start;
        workshopBatchAutoFrames=cycle.Automatic;
        workshopPinnedCount=cycle.Count;
        workshopWithdrawQuality=cycle.Quality;
        workshopBatchReserve=saved.Reserve;
        if((saved.SplitRun || saved.SplitPreparation) && followUp==WorkshopBatchFollowUp.Artisan){
            workshopSplit=new(q,company,world,saved.SplitRun){
                Group=saved.Remaining.FirstOrDefault()?.WorkshopGroup??"",
                Waves=saved.SplitWaves,AheadLoads=saved.SplitAheadLoads,
                StopAfter=saved.SplitStopAfter,WaveLimit=saved.SplitWaveLimit,TurnLimit=saved.SplitTurnLimit,
                EstimatedLoads=saved.SplitPreparation && !turnIn?saved.SplitEstimatedLoads:null,
                Preparing=saved.SplitPreparation && !turnIn,Gathered=true,Coverage=cycle.FrameCoverage};
        }
        workshopCycle=cycle;
        config.WorkshopBatchTracked=true;
        q.BatchCheckpoint=saved.SplitReturning?saved:null;
        if(turnIn)
        {
            var future=cycle.Remaining.Skip(cycle.Count).ToArray();
            workshopAdvance=followUp!=WorkshopBatchFollowUp.Stop && future.Length>0
                ?new(q,cycle.End,future,world,cycle.Quality):null;
            workshopBatchThrough=cycle.End;
            if(workshopJourney==null)ContinueWorkshopTurnIn(cycle);
            else RememberWorkshopBatch();
        }
        SaveConfiguration();
    }

    private void ContinueWorkshopTurnIn(WorkshopCycle cycle)
    {
        var q=cycle.Queue;
        if(q.Completed==cycle.End && WorkshopQueueBook.CanSwitch(q))
        {
            cycle.Recovery=null;
            FinishWorkshopBatch(q);
            return;
        }
        // Let the station and deposit handlers read the live phase and saved
        // receipts. A partially delivered project must not be costed from zero.
        StartWorkshop(true,batchCount:cycle.End-q.Completed);
        cycle.Recovery=null;
    }

    private void AttachWorkshopCrafts(WorkshopCycle cycle,WorkshopBatchCheckpoint saved,bool legacy,bool userStart)
    {
        var name=WorkshopResumePolicy.Label(saved.Queue,cycle.Start,cycle.End,saved.Lists-1);
        WorkshopAmounts? full=null;
        if(legacy)
        {
            var supplies=cycle.Remaining.Take(cycle.Count)
                .SelectMany(e=>retrievalCatalog!.Projects[e.ItemId].Phases.SelectMany(p=>p));
            full=WorkshopBatchPolicy.Prepare(supplies,cycle.Quality,[],[],[],RetrievalRecipes(),true);
        }
        bool Accept(uint[] actual)=>full==null?
            WorkshopResumePolicy.SameRecipes(saved.RecipeIds,saved.Counts,actual):
            WorkshopResumePolicy.PossibleRecipes(full.Plan.Steps,actual);
        var (list,expanded,index)=ReconnectWorkshopList(saved.ListId,name,saved.Quick,saved.ListPosition,Accept,
            resumeAll:cycle.FollowUp==WorkshopBatchFollowUp.Artisan,
            restart:userStart && !legacy && cycle.FollowUp==WorkshopBatchFollowUp.Artisan?saved:null);
        cycle.Stage=BatchStage.Crafting;
        cycle.Created=list;
        cycle.ListId=saved.ListId;
        cycle.LastPosition=index;
        cycle.Outputs=full?.Outputs??saved.Outputs;
        cycle.LastCrafts=legacy?expanded.Length:Math.Max(expanded.Length,saved.Counts.Sum(c=>(long)c));
        (cycle.RecipeIds,cycle.Counts)=WorkshopResumePolicy.RecipeRuns(expanded);
        cycle.LaterCrafts=saved.SplitPreparation?saved.SplitLaterCrafts:null;
        workshopStatus="Reconnected · "+name;
        RecordTravelPrompt("Workshop Artisan reconnected",new{cycle.ListId,name,cycle.Start,cycle.End,legacy,
            position=WorkshopListPosition(cycle.ListId),total=expanded.Length});
    }
}
