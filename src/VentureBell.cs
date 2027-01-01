using Dalamud.Game.ClientState.Conditions;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.UI;
using FFXIVClientStructs.FFXIV.Client.UI.Agent;
using FFXIVClientStructs.FFXIV.Component.GUI;

namespace EquinoxCompanion;

public sealed partial class Plugin
{
    private string? ventureNoRetainersText, ventureHiringLockedText;
    private VentureBellResult ReadBellNotice(string message)
    {
        if(ventureNoRetainersText==null)
        {
            ventureNoRetainersText=ventureHiringLockedText="";
            try
            {
                var sheet=DataManager.GetExcelSheet<NativeEventQuestText>(name:"custom/000/CmnDefRetainerCall_00010");
                if(sheet.GetRowOrDefault(162) is {} empty && empty.Key=="TEXT_CMNDEFRETAINERCALL_00010_NO_RETAINERS_AVAILABLE")
                    ventureNoRetainersText=empty.Text;
                if(sheet.GetRowOrDefault(161) is {} locked && locked.Key=="TEXT_CMNDEFRETAINERCALL_00010_DEFAULT_TALK")
                    ventureHiringLockedText=locked.Text;
            }
            catch(Exception ex){Log.Debug(ex,"Localized retainer bell messages unavailable");}
        }
        return VentureBellPolicy.Notice(message,ventureNoRetainersText,ventureHiringLockedText);
    }
    private bool IsVentureBellVisit(VRun run) =>
        Player.IsLoaded && VentureBellPolicy.MatchesVisit(run.Owner,Player.ContentId,run.Territory,Client.TerritoryType,
            run.Bell,run.Stage==VStage.Open,VisibleFollowAddon("RetainerList")) && run.Target.ContentId==Player.ContentId.ToString();

    private void ObserveBellMessage(string message)
    {
        ObserveCollectionBellMessage(message);
        if(ventureRun is not {Stage:VStage.Open} run || !IsVentureBellVisit(run))return;
        var notice=ReadBellNotice(message);
        if(notice!=VentureBellResult.Unknown)run.BellNotice=notice;
    }
    private bool OwnsOpeningRetainer(string name)
    {
        var live=ReadSellerRetainers();
        if(live.Length!=0)return live.Any(r=>r.Id!=0 && r.Name==name);
        // The native roster may only become available after the tutorial.
        return CurrentSharedCharacter() is {} owner && owner.ContentId==Player.ContentId.ToString() &&
            VSnapshot(owner.Id)?.Rows.Any(r=>r.Name==name)==true;
    }

    private unsafe bool BellNoticeComplete(DateTimeOffset now,ref VentureBellResult notice,ref DateTimeOffset next,VRun? run=null)
    {
        if(VisibleFollowAddon("SelectYesno") || VisibleFollowAddon("SelectString") || VisibleFollowAddon("SelectIconString"))return false;
        var ok=(AddonSelectOk*)SellerAddon("SelectOk");
        var talk=SellerAddon("Talk");
        if(ok!=null && talk!=null)return false;
        if(ok!=null)
        {
            if(ok->PromptText==null)return false;
            var result=ReadBellNotice(TravelMenuText(ok->PromptText->NodeText.StringPtr)??"");
            if(result!=VentureBellResult.Unknown && VentureClick(&ok->AtkUnitBase,ok->OkButton))
            {notice=result;next=now.AddMilliseconds(750);}
            return false;
        }
        if(talk!=null)
        {
            if(talk->AtkValues==null || talk->AtkValuesCount==0 || ((int)talk->AtkValues[0].Type&15) is not (8 or 10))return false;
            string text=TravelMenuText(talk->AtkValues[0].String.Value)??"";
            var result=ReadBellNotice(text);
            if(result!=VentureBellResult.Unknown && ClickVisibleTalk())
            {notice=result;next=now.AddMilliseconds(750);}
            else if(result==VentureBellResult.Unknown)
            {
                string? speaker=null;
                if(talk->AtkValuesCount>=2)
                {
                    var value=talk->AtkValues[1];
                    int type=(int)value.Type&15;
                    if(type is not (0 or 1 or 8 or 10))return false;
                    if(type is 8 or 10)speaker=TravelMenuText(value.String.Value);
                }
                var labels=RetainerPageText();
                bool intro=talk->AtkValuesCount>=2 && string.IsNullOrWhiteSpace(speaker) &&
                    RetainerMenuPolicy.Introduction(text,labels);
                if(!intro && (!RetainerMenuPolicy.OpeningCompletion(AtSummoningBell,speaker,text,labels,OwnsOpeningRetainer) ||
                    VentureWindows.Any(name=>name!="Talk" && VisibleFollowAddon(name)) || VisibleFollowAddon("Trade")))return false;
                if(ClickVisibleTalk())
                {
                    next=now.AddMilliseconds(900);
                    if(run!=null)run.Deadline=RetainerMenuPolicy.TutorialDeadline(run.Started,run.Deadline,now,run.TutorialPages,text);
                    RecordTravelPrompt("Advanced opening bell dialogue",new{intro,text});
                }
            }
            return false;
        }
        return notice!=VentureBellResult.Unknown && !VisibleFollowAddon("Talk") && !VisibleFollowAddon("SelectOk");
    }

    private void CheckVentureBellNotice(VRun run,DateTimeOffset now)
    {
        if(!IsVentureBellVisit(run) || !BellNoticeComplete(now,ref run.BellNotice,ref run.Next,run))return;
        var cid=run.Target.Id;
        VS.BellResults[cid]=run.BellNotice;
        VS.GearReports.Remove(cid);
        ventureRevision++;ventureDirty=true;
        ventureRetry.Remove(cid);
        run.CheckedCharacters++;
        if(run.BellNotice==VentureBellResult.NoneHired)run.NoneHired++;
        else run.HiringLocked++;
        string label=VentureBellPolicy.Label(run.BellNotice);
        VentureNote(run.Target.Name,"Bell verified · "+label);
        PrintEquinox(run.Target.Name+" · "+label);
        ReleaseVentureWork(run);
        run.Go(VStage.Leave,now,40);
    }

    private void VentureRetainerTalk(VRun run,ulong id,DateTimeOffset now)
    {
        if(WaitForRetainerDialogue(id))run.Next=now.AddMilliseconds(500);
    }

    private unsafe bool VentureChoice(uint label,bool category=false)
    {
        var menu=SellerAddon("SelectString");
        if(menu==null)return false;
        string text=category?DataManager.GetExcelSheet<NativeEventQuestText>(name:"custom/000/CmnDefRetainerCall_00010").GetRowOrDefault(label)?.Text??"":
            DataManager.GetExcelSheet<Lumina.Excel.Sheets.Addon>().GetRow(label).Text.ExtractText();
        var choices=TransportChoices(menu);
        int index=choices.FindIndex(x=>RetainerMenuPolicy.Matches(x,text));
        if(index<0 || FleetChoiceEnabled(menu,index)==false)return false;
        SelectTravelChoice(menu,index);
        return true;
    }
    private static unsafe bool VentureClick(AtkUnitBase* addon,AtkComponentButton* button)
    {
        if(addon==null || !addon->IsReady || !addon->IsVisible || button==null || !button->IsEnabled ||
            button->OwnerNode==null || !button->OwnerNode->AtkResNode.IsVisible())return false;
        // Use this dialog's typed button. Looking it up again by node ID can resolve a different component.
        var evt=button->OwnerNode->AtkResNode.AtkEventManager.Event;
        for(int i=0;evt!=null && i<32;i++,evt=evt->NextEvent)
        {
            if(evt->State.EventType is not (AtkEventType.ButtonClick or AtkEventType.MouseClick))continue;
            addon->ReceiveEvent(evt->State.EventType,(int)evt->Param,evt);
            return true;
        }
        return false;
    }
    private unsafe bool VentureAskMatches(AddonRetainerTaskAsk* ask,AgentRetainerTask* agent,VentureInfo task)
    {
        if(agent==null || agent->IsLoading)return false;
        var observed=agent->RetainerTaskId;
        if(VenturePolicy.MatchesAsk(task.Id,observed,false,"",""))return true;
        // A new selection can reach Ask before the agent reflects it. Verify the exact
        // localized reward or exploration name on this dialog, never the underlying list.
        string expected="";
        if(task.Item!=0)
            expected=DataManager.GetExcelSheet<Lumina.Excel.Sheets.Item>().GetRowOrDefault(task.Item)?.Name.ExtractText()??"";
        else if(DataManager.GetExcelSheet<Lumina.Excel.Sheets.RetainerTask>().GetRowOrDefault(task.Id) is { IsRandom:true } random)
            expected=DataManager.GetExcelSheet<Lumina.Excel.Sheets.RetainerTaskRandom>().GetRowOrDefault(random.Task.RowId)?.Name.ExtractText()??"";
        return TravelNodeText(&ask->UldManager).Any(text=>VenturePolicy.MatchesAsk(task.Id,observed,false,expected,text));
    }
    private static unsafe void VentureCallback(AtkUnitBase* addon,int action,int value,bool supply)
    {
        var args=stackalloc AtkValue[3];
        args[0]=new(){Type=AtkValueType.Int,Int=action};
        args[1]=new(){Type=AtkValueType.Int,Int=value};
        args[2]=default;
        addon->FireCallback(supply?3u:2u,args,supply);
    }
    private unsafe void PickVentureSupply(VRun run,DateTimeOffset now)
    {
        var list=SellerAddon("RetainerTaskSupply");
        if(list==null||!list->IsReady||list->AtkValues==null||list->AtkValuesCount<=107)return;
        var values=list->AtkValues;
        int count=(int)values[107].UInt;
        if(count is <1 or >65)return;
        for(int i=0;i<count;i++)
        {
            var entry=values[42+i];
            if(entry.Type!=AtkValueType.Pointer||entry.Pointer==null)continue;
            if(*(uint*)entry.Pointer!=run.Task!.Id)continue;
            VentureCallback(list,5,i,true);
            run.Go(VStage.Ask,now);return;
        }
        if(run.Filtered || now-run.Started<TimeSpan.FromSeconds(1))return;
        int index=values[40].Int-1-(run.Task!.Level-1)/5;
        if(index<0 || index>=values[40].Int || values[40].Int>50)return;
        run.Filtered=true;
        VentureCallback(list,4,index,true);
        run.Next=now.AddSeconds(1);
    }
    private bool RecordVentureLoot(VRun run,DateTimeOffset now)
    {
        var after=VentureInventorySettled()?SupplySlots():null;
        // The task state can update before the item reaches inventory. Stay on this
        // retainer for a bounded read-only retry. Never repeat the collection click.
        if(now-run.Started<TimeSpan.FromSeconds(3) && run.BeforeLoot is {} before &&
            run.Rewards.GroupBy(x=>x.Id).Any(g=>
                DataManager.GetExcelSheet<Lumina.Excel.Sheets.Item>().GetRowOrDefault(g.Key) is {} item &&
                item.EquipSlotCategory.RowId!=0 &&
                VentureReceiptPolicy.AwaitingReward(before,after,g.Key,g.Sum(x=>x.Count))))
        {
            ventureStatus=run.Row.Name+" · waiting for venture gear to reach inventory";
            run.Next=now.AddMilliseconds(200);
            return false;
        }
        run.Collected++;
        run.Clock?.Confirm(run.Row.Id,now);
        SupplyLoot(run,after);
        foreach(var (id,count) in run.Rewards)
            VentureNote(run.Target.Name,run.Row.Name+" · "+count+" × "+SearchItemName(id),id,count);
        run.Rewards=[];
        return true;
    }
    private void VentureSkippedOrder(VRun run,VentureRetainer row,string reason)
    {
        if(!run.SkippedOrders.Add(VK(run.Target.Id,row)))return;
        run.Skipped++;
        run.LastSkip=reason;
        VentureNote(run.Target.Name,row.Name+" · skipped assignment · "+reason);
    }
    private unsafe void TickVentureBell(VRun run,DateTimeOffset now)
    {
        if(!Conditions[ConditionFlag.OccupiedSummoningBell] || Client.TerritoryType!=run.Territory ||
            Player.CurrentWorld.RowId!=Player.HomeWorld.RowId || sellerRun.Running || organizeRunning || retainerGilRunning ||
            chestRunning || retrievalRun.Running || TraderRunning)
        {StopVentures("Bell or inventory context changed.",true);return;}
        long stamp=now.ToUnixTimeSeconds();
        var cid=run.Target.Id;
        if(run.Stage==VStage.Posting){TickVenturePosting(run,now);return;}
        if(run.Stage==VStage.List)
        {
            if(SellerAddon("RetainerList")==null||ReadSellerRetainers().Length==0||CaptureVentures(run.Target,now) is not {} data)return;
            if(run.InterruptedAssignment.Length>0)
            {
                var interrupted=run.InterruptedAssignment;
                run.InterruptedAssignment="";
                if(interrupted==cid && run.Task is {} expectedTask && run.Row!=null)
                {
                    var live=data.Rows.FirstOrDefault(r=>r.Id==run.Row.Id);
                    if(live!=null && RoutineReconnectPolicy.Assigned(expectedTask.Id,run.Row.Return,live.Task,live.Return,stamp))
                        ConfirmVentureDispatch(run,expectedTask,live.Return,stamp,now);
                    else
                    {
                        ventureVerifyRetry[run.Id]=now.AddHours(1);
                        VentureSkippedOrder(run,run.Row,"Disconnected during Assign · timer unconfirmed, check before retrying");
                    }
                    run.Task=run.Original=null;
                }
            }
            if(run.Request.Action is SupplyAction.Post or SupplyAction.Cleanup)
            {
                if(!BeginVenturePosting(run,now))
                {
                    // A single-item Post never grants permission for a turn-in.
                    run.SupplyAfterPost=run.Request.Action==SupplyAction.Cleanup;
                    ReleaseVentureWork(run);
                    if(!run.Request.AtBell)CloseSellerAddon("RetainerList");
                    run.Go(VStage.Leave,now,40);
                }
                return;
            }
            if(!run.Gear.Started && WaitForVentureAccess(run,now,true))return;
            if(run.Request.Action==SupplyAction.Prepare && (run.StarterOnly || run.RecheckingStarter))
            {
                // Recovery never enters the shop or the full gear batch.
                if(run.StarterOnly && run.StarterVerified && !run.RecheckingStarter)
                    SupplyPrepareList(run,now,data);
                else ReopenStarter(run,data,now);
                return;
            }
            if(!run.Gear.Started && run.Request.Unlock)
            {
                var owner=VS.Owners.GetValueOrDefault(cid);
                var ready=run.ClassPlan;
                if(!run.UnlockVerified || VS.Review.Contains(cid) ||
                    !VentureSupplyPolicy.ChoicesMatch(VS,cid,data.Rows,run.ClassPlan) ||
                    ready.Any(c=>VentureSupplyPolicy.Cap(owner,c.Job)<1))
                {StopVentures("Retainers, class levels or choices changed. Review Unlock & prepare before shopping.");return;}
                ApplyStarterSuggestions(ready.Where(c=>c.Suggested).Select(c=>(c.Key,c.Job)));
                run.SavedChoices=VentureSupplyPolicy.SavedAtBell(run.ClassPlan,[]);
            }
            // Recheck only on first arrival. A missing receipt during active work must still stop the run.
            if(run.Request.Action==SupplyAction.Prepare && !run.Gear.Started && VS.Review.Contains(cid) &&
                !(VS.CanFitOwned(cid) && HasIdleGearTarget(run.Target)))
            {
                run.ReviewHolds.Add(run.Target.Name);
                NotePreparationHold(run.Target);
                ReleaseVentureWork(run);
                if(!run.Request.AtBell)CloseSellerAddon("RetainerList");
                run.Go(VStage.Leave,now,40);return;
            }
            if(BeginGearBatch(run,data,now))return;
            if(run.Gear.Started && !run.Gear.Checked && run.Gear.Phase==VentureGearPhase.Return)
            {
                CheckGearOrders(run);StartFitting(run,now);return;
            }
            if(run.Request.Action is SupplyAction.Scan or SupplyAction.Prepare){SupplyPrepareList(run,now,data);return;}
            if(run.Verify.Remove(cid,out var pending))
            {
                foreach(var expected in pending)
                {
                    var key=VK(cid,expected);
                    if(!VOrder(key).Enabled)continue;
                    var observed=data.Rows.FirstOrDefault(r=>r.Id==expected.Id);
                    if(observed==null || observed.Task>0 && observed.Return<=0)
                    {
                        ventureVerifyRetry[key]=now.AddHours(1);
                        VentureSkippedOrder(run,expected,observed==null?"Unavailable at the bell":"Return time unavailable");
                        continue;
                    }
                    ventureVerifyRetry.Remove(key);
                    if(observed.Job==0)VentureSkippedOrder(run,observed,"No class · check Preparation");
                    else if(observed.Task>0 && observed.Return>stamp)
                        VentureNote(run.Target.Name,observed.Name+" · already away · timer verified");
                    else VentureNote(run.Target.Name,observed.Name+" · verified at the bell");
                }
            }
            PrepareSupplyRound(run,data);
            var eligible=data.Rows.Where(x=>x.Job>0 && !run.Done.Contains(x.Id) && (x.Task==0 || x.Return>0 && x.Return<=stamp))
                .Select(row=>(Row:row,Order:VOrder(VK(cid,row)))).Where(x=>x.Order.Enabled)
                .OrderBy(x=>x.Row.Task==0).ThenBy(x=>x.Row.Return);
            var work=new List<(VentureRetainer Row,VentureOrder Order)>();
            foreach(var candidate in eligible)
            {
                var (row,order)=candidate;
                if(row.Task==0)
                {
                    var next=NextVenture(VK(cid,row),row,order);
                    if(next==null)
                    {
                        if(order.Mode==VentureMode.Repeat)VentureSkippedOrder(run,row,"No previous venture · choose an assignment");
                        else if(order.Mode==VentureMode.Plan && VPlan(order.Plan)==null)VentureSkippedOrder(run,row,"Choose a saved plan");
                        else if(order.Mode==VentureMode.Level)VentureSkippedOrder(run,row,AtOwnerCap(VK(cid,row),row)?
                            OwnerCapMessage(run,row)+" · choose another assignment":"No eligible level-up venture");
                        continue;
                    }
                    var reason=next.Block(row);
                    if(reason=="")reason=SupplyBlock(run,data.Tokens,next.Cost,row);
                    if(reason!=""){VentureSkippedOrder(run,row,reason);continue;}
                }
                work.Add(candidate);
            }
            if(run.Clock is {} clock)run.BellTotal=clock.Confirmed+work.Count;
            if(work.Count==0 && run.Done.Count>0)ventureRetry.Remove(cid);
            var priority=run.Done.Count==0 || work.Count==0?
                false:VisitFleetPriority(run,now);
            var continuation=VentureBellPolicy.NextCharacter(work.Count,priority);
            if(continuation==VentureContinuation.Wait && now-run.Started<TimeSpan.FromSeconds(15))
            {
                ventureStatus=$"{run.Target.Name} · checking submarine timers · {work.Count} retainers ready";
                return;
            }
            if(continuation==VentureContinuation.Wait)
                VentureNote(run.Target.Name,"Submarine timers unavailable · remaining retainers deferred");
            if(!run.Request.Joint && (work.Count==0 || VentureRewardPolicy.LowSpace(data.Free)) &&
                (work.Count==0 || continuation==VentureContinuation.Continue) && VisitFleetPriority(run,now)==false)
            {
                var cfg=SupplyFor(cid);
                run.CleanupSpace|=cfg.Enabled && VentureRewardPolicy.LowSpace(data.Free);
                run.CleanupDue|=VentureVisitCleanup(cid,cfg,Forecast(cid,data),data.Free,now);
                // The last collection can be the one that causes bag pressure.
                // Check newly arrived appearances before trying to sell or pack.
                if(run.CleanupDue && !run.Request.AtBell && run.PendingDelivery && config.EnableRetriever &&
                    cfg.Enabled && cfg.KeepAppearances && cfg.StoreRewards && !VS.Review.Contains(cid) &&
                    ventureCleanupRetry.GetValueOrDefault(cid)<=now &&
                    SupplyPreview(cid).Any(x=>x.Verified && x.StoreReward))
                {
                    ReleaseVentureWork(run);CloseSellerAddon("RetainerList");
                    run.Supplied=run.WardrobeChecked=false;run.Location=0;run.Bell=0;
                    run.Go(VStage.Prepare,now,120);return;
                }
                if(run.CleanupDue && cfg.Enabled && cfg.ListRewards && BeginVenturePosting(run,now))return;
            }
            if(work.Count==0 || continuation!=VentureContinuation.Continue)
            {
                run.BellComplete=work.Count==0;
                run.BellCheckedAt=stamp;
                run.BellInterrupted=work.Count>0 && continuation!=VentureContinuation.Continue;
                ReleaseVentureWork(run);
                if(!run.Request.AtBell)CloseSellerAddon("RetainerList");
                run.Go(VStage.Leave,now,40);return;
            }
            if(data.Free<5 && !run.SpaceTried && Objects.LocalPlayer is {} player && VentureBell(player.Position,run.Bell) is {} nearby && TargetWithinInteractionRange(nearby))
            {
                run.Bell=nearby.GameObjectId;
                ReleaseVentureWork(run);CloseSellerAddon("RetainerList");
                run.Reopened=true;
                BeginVenturePacking(run,now);return;
            }
            if(data.Free<5 && !run.EntrustTried && TryVentureEntrust(run,now))return;
            if(data.Free<2 && work[0].Row.Task!=0)
            {
                if(!run.Request.AtBell && !run.Request.Joint && run.PendingDelivery && SupplyFor(cid) is {Enabled:true,Deliver:true}
                    && !VS.Review.Contains(cid) && SupplyPreview(cid).Any(x=>x.Automatic || x.Verified && x.PriceCandidate))
                {
                    ReleaseVentureWork(run);CloseSellerAddon("RetainerList");
                    run.Supplied=false;run.Bell=0;run.Location=0;
                    run.Go(VStage.Prepare,now,120);
                    return;
                }
                SkipVentureStop(run,now,"Not enough reward space. Gear and protected items kept.");return;
            }
            run.Port??=new(this){Character=Player.ContentId,World=Player.CurrentWorld.RowId};
            if(!run.Port.Prepare())return;
            (run.Row,run.Order)=work[0];
            run.Id=VK(cid,run.Row);
            run.Retainer=ulong.Parse(run.Row.Id);
            run.Filtered=false;
            run.Plan=run.Order.Mode==VentureMode.Plan?VPlan(run.Order.Plan):null;
            run.Task=SupplyAssignment(run,run.Row);
            ventureStatus=run.Target.Name+" · "+run.Row.Name;
            run.Go(VStage.Select,now);return;
        }
        var pause=run.Port!.Pause.Check(now);
        if(pause.Error.Length>0)throw new InvalidOperationException(pause.Error);
        if(!pause.Ready)return;
        if(run.Stage==VStage.Select)
        {
            if(!run.Port.Select(run.Retainer))return;
            run.Go(VStage.Menu,now);return;
        }
        if(run.Stage==VStage.Close)
        {
            if(SellerAddon("RetainerList")==null)
            {
                var closingPage=run.Request.Action==SupplyAction.Prepare?RetainerMenuPolicy.PreparationPage(run.PrepStage):
                    run.Task!=null?RetainerPage.VentureSent:RetainerPage.VentureReturn;
                if(WaitForRetainerDialogue(run.Retainer,closingPage,run.PrepJob,closing:true) || !run.Port.Close(run.Retainer))return;
            }
            if(run.EndStarterVisit){LeaveStarterCheck(run,now);return;}
            if(!run.RefreshStarter)run.Done.Add(run.Row.Id);
            run.RefreshStarter=false;
            run.Go(VStage.List,now);return;
        }
        var manager=RetainerManager.Instance();
        if(manager==null||!manager->IsReady||manager->LastSelectedRetainerId!=run.Retainer)return;
        var active=manager->GetActiveRetainer();
        if(active==null || active->RetainerId!=run.Retainer)return;
        if(run.Request.Action==SupplyAction.Prepare){SupplyPrepareMenu(run,now,active->ClassJob,active->VentureId);return;}
        if(run.Stage!=VStage.Verify && (VOrder(run.Id)!=run.Order ||
            (run.Plan!=null && VPlan(run.Order.Plan)?.Version!=run.Plan.Version)))
        {StopVentures("Plan edited during a visit. Review the current retainer before continuing.",true);return;}
        if(VisibleFollowAddon("Talk") || VisibleFollowAddon("SelectOk"))
        {
            var page=run.Stage switch
            {
                VStage.Verify=>RetainerPage.VentureSent,
                VStage.Report=>RetainerPage.VentureReturn,
                VStage.Category or VStage.Ask when run.Row.Task!=0=>RetainerPage.VentureReturn,
                VStage.Category or VStage.Supply or VStage.Explore or VStage.Ask=>RetainerPage.VentureMenu,
                _=>RetainerPage.Menu
            };
            if(WaitForRetainerDialogue(run.Retainer,page,run.Row.Job))return;
        }
        if(run.Stage==VStage.Menu)
        {
            if(SellerAddon("SelectString")==null)return;
            if(!RetrieverActive(run.Retainer))return;
            var roster=CaptureVentures(run.Target,now);
            var row=roster?.Rows.FirstOrDefault(x=>x.Id==run.Row.Id);
            if(row==null||row.Task!=run.Row.Task||row.Return!=run.Row.Return)return;
            // Quick Exploration has a different hourly token cost. Recalculate
            // the normal reserve before spending on the first Quick venture.
            if(run.Order.RecheckAfterReward(run.Row.Level) && row.Level>=10 && roster!=null)
                run.Forecast=Forecast(run.Target.Id,roster);
            if(row.Task==0 && run.Gear.Jobs.ContainsKey(row.Id))
            {
                if(!FitGear(run,row,now))return;
                run.Deadline=now.AddSeconds(30);
                return;
            }
            run.Row=row;
            if(row.Task!=0 || run.Order.Mode!=VentureMode.Repeat || run.Task==null)
                run.Task=SupplyAssignment(run,row);
            if(run.Task is {} next)
            {
                string reason=next.Block(row);
                if(reason=="")reason=SupplyBlock(run,VentureTokens(),next.Cost,row);
                if(reason!="")
                {
                    VentureSkippedOrder(run,row,reason);run.Task=null;
                }
            }
            if(row.Task!=0)
            {
                if(row.Return>stamp || row.Return<=0){run.Go(VStage.Close,now);return;}
                // Opening the result can put the reward in a bag before the
                // report is visible. Bind the pre-click view to this return.
                var before=VentureInventorySettled()?SupplySlots():null;
                if(before==null && now-run.Started<TimeSpan.FromSeconds(3)){
                    ventureStatus=run.Row.Name+" · waiting for inventory before collection";
                    run.Next=now.AddMilliseconds(200);
                    return;
                }
                if(before!=null && VS.Loot.GetValueOrDefault(run.Target.Id) is {} previous)
                    RefreshReceipts(previous,before,stamp);
                if(VentureChoice(2385)){
                    run.BeforeLoot=before;
                    run.Go(VStage.Report,now);
                }
            }
            else if(run.Task==null)run.Go(VStage.Close,now);
            else if(active->VentureId==0 && (VentureChoice(2386)||VentureChoice(2387)))run.Go(VStage.Category,now);
            return;
        }
        var agent=AgentRetainerTask.Instance();
        if(run.Stage==VStage.Report)
        {
            var result=(AddonRetainerTaskResult*)SellerAddon("RetainerTaskResult");
            if(result==null || agent==null || agent->IsLoading || agent->RetainerData.RewardRetainerTaskId!=run.Row.Task)return;
            var rewards=new List<(uint,int)>();
            for(int i=0;i<2;i++)
            {
                var item=agent->RetainerData.RewardItemIds[i]%1_000_000;
                int count=(int)agent->RetainerData.RewardItemCount[i];
                if(item!=0&&count>0)rewards.Add((item,count));
            }
            run.Rewards=rewards.ToArray();
            // A result may grant several levels. Collect first, then let the menu
            // read the retainer's new level before choosing the next venture.
            bool same=!run.Order.RecheckAfterReward(run.Row.Level) && run.Task!=null && run.Task.Id==run.Row.Task &&
                VentureTokens()>=run.Task.Cost && !run.Gear.Jobs.ContainsKey(run.Row.Id);
            if(!VentureClick(&result->AtkUnitBase,same?result->ReassignButton:result->ConfirmButton))return;
            run.Go(same?VStage.Ask:VStage.Category,now);return;
        }
        if(run.Stage==VStage.Category && run.Row.Task!=0)
        {
            if(SellerAddon("RetainerTaskResult")!=null || active->VentureId!=0 || !RetrieverActive(run.Retainer))return;
            if(!RecordVentureLoot(run,now))return;
            if(run.Order.Mode==VentureMode.Repeat && run.Row.Task!=0 && (run.Row.Task!=VenturePolicy.Quick ||
                VS.Overrides.GetValueOrDefault(run.Id)?.Timer!=run.Row.Return))
            {
                // Keep a manually started Repeat target across collection, including reserve holds.
                VentureSet("r/"+run.Id,new VentureProgress("",0,run.Row.Task,run.Row.Return));
            }
            run.Row=run.Row with{Task=0,Return=0};
            if(run.Task==null && !run.Order.RecheckAfterReward(run.Row.Level) && !run.Gear.Jobs.ContainsKey(run.Row.Id))
            {run.Go(VStage.Close,now);return;}
            run.Go(VStage.Menu,now);return;
        }
        if(run.Task is not {} task)throw new InvalidOperationException("Missing assignment.");
        switch(run.Stage)
        {
            case VStage.Category:
                uint category=task.Id==VenturePolicy.Quick?402u:(uint)((task.Category switch{17=>197,18=>199,19=>201,_=>195})+(task.Minutes==1080?1:0));
                if(VentureChoice(category,true))
                    run.Go(task.Id==VenturePolicy.Quick?VStage.Ask:task.Minutes==1080?VStage.Explore:VStage.Supply,now);
                break;
            case VStage.Supply:PickVentureSupply(run,now);break;
            case VStage.Explore:
                var list=SellerAddon("RetainerTaskList");
                if(list==null||!list->IsReady)return;
                VentureCallback(list,11,(int)task.Id,false);
                run.Go(VStage.Ask,now);break;
            case VStage.Ask:
                var ask=(AddonRetainerTaskAsk*)SellerAddon("RetainerTaskAsk");
                if(ask==null){ventureStatus="Waiting for assignment · "+task.Name;return;}
                int balance=VentureTokens();
                if(balance<0){ventureStatus="Checking Venture balance";return;}
                if(SupplyBlock(run,balance,task.Cost) is {Length:>0} blocked)throw new InvalidOperationException(blocked);
                if(!VentureAskMatches(ask,agent,task))
                {
                    var status=agent==null?"menu unavailable":agent->IsLoading?"menu loading":$"expected task {task.Id}, menu reports {agent->RetainerTaskId}";
                    ventureStatus="Checking assignment · "+task.Name+" · "+status;return;
                }
                ventureStatus=$"{run.Row.Name} · waiting for Assign · {task.Name} · cost {task.Cost}, have {balance}";
                if(!VentureClick(&ask->AtkUnitBase,ask->AssignButton))return;
                run.AssigningFromReserve=run.Forecast is {} budget &&
                    (budget with{Tokens=balance}).UsesReserve(SupplyFor(run.Target.Id),task.Cost);
                ventureStatus=run.Row.Name+" · checking the return timer for "+task.Name;
                run.Go(VStage.Verify,now);break;
            case VStage.Verify:
                if(active->VentureId!=task.Id || active->VentureComplete<=stamp || active->VentureComplete==run.Row.Return)return;
                if(run.Row.Task!=0 && !RecordVentureLoot(run,now))return;
                ConfirmVentureDispatch(run,task,active->VentureComplete,stamp,now);
                CaptureVentures(run.Target,now);
                run.Go(VStage.Close,now);break;
        }
    }

    private void ConfirmVentureDispatch(VRun run,VentureInfo task,long timer,long stamp,DateTimeOffset now)
    {
        SupplyDispatch(run,task,timer,stamp);
        if(run.FundingHolds.Remove(run.Row.Id) && run.SkippedOrders.Remove(run.Id))
        {
            run.Skipped--;
            if(run.Skipped==0)run.LastSkip="";
        }
        if(run.Original==null && run.Order==VOrder(run.Id) && (run.Plan==null || VPlan(run.Order.Plan)?.Version==run.Plan.Version))
        {
            var progress=run.Plan==null?new VentureProgress("",0,task.Id,timer):
                VenturePolicy.Advance(run.Plan,run.Order,VProgress(run.Id),task.Id,timer);
            VentureSet("r/"+run.Id,progress);
            if(run.Order is {Mode:VentureMode.Level,QuickAtTen:true} && task.Id==VenturePolicy.Quick && run.Row.Level>=10)
                VentureSet("o/"+run.Id,run.Order with{Mode=VentureMode.Quick,QuickAtTen=false});
        }
        run.Sent++;
        run.Clock?.Confirm(run.Row.Id,now);
        VentureNote(run.Target.Name,run.Row.Name+(run.Original==null?" · sent for ":" · temporary recovery instead of "+run.Original.Name+" · ")+task.Name+" · "+VoyageTimer(timer));
    }
}
