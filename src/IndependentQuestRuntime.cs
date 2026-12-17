using System.Numerics;
using System.Text.Json;
using Dalamud.Game.ClientState.Conditions;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.Game.Control;
using FFXIVClientStructs.FFXIV.Client.Game.UI;
namespace EquinoxCompanion;
public sealed partial class Plugin
{
    private Task<IndependentQuestBook>? independentBookTask;
    private IndependentQuestBook? independentBook;
    private IndependentQuestBook.Route? independentRoute;
    private int independentSequence=-1,independentStep,independentEquipPhase;
    private bool independentCancellationSeen,independentSurveySeen;
    private int independentCancelRetries;
    private uint independentQuestId,independentNpc;
    private DateTimeOffset independentStartUntil;
    private ulong independentQuestCharacter;
    private bool independentStepSent,independentScene,independentSceneSeen,independentDeferred,independentTravelSent,independentAethernetSent;
    private DateTimeOffset independentQuestNext,independentStepSince,independentActionAt;
    private string independentQuestRun="",independentQuestSceneIdentity="";
    private string independentQuestBookError="",independentWorkBefore="";
    private bool independentAcceptSent,independentResultSent;
    private bool QuestProviderRunning()=>independentQuestId!=0;
    private void InitializeIndependentQuests(string? directory)
    {
        independentBookTask=Task.Run(()=>{using var stream=File.OpenRead(Path.Combine(directory??"","quest-routes.zip"));return IndependentQuestBook.Load(stream);});
    }
    private unsafe bool StartIndependentQuest(uint id,bool ventureHelper=false)
    {
        try{
            if(independentBook==null)throw new InvalidOperationException(independentQuestBookError.Length>0?independentQuestBookError:"Quest data is still loading.");
            if(!Player.IsLoaded||QuestManager.Instance()==null)throw new InvalidOperationException("Log in first.");
            if(independentQuestId!=0||nativeEventActive||QuestToolsOtherOperation(ventureHelper)||questRecorderActive)throw new InvalidOperationException("Stop the other helper first.");
            if(Conditions[ConditionFlag.BoundByDuty]||Conditions[ConditionFlag.InDutyQueue])throw new InvalidOperationException("Finish the open conversation or duty first.");
            var routes=independentBook.Find(id.ToString());if(routes.Length!=1)throw new InvalidOperationException("Quest route missing or ambiguous.");
            var route=routes[0];if(route.Definition.TryGetProperty("Disabled",out var disabled)&&disabled.ValueKind==JsonValueKind.True)throw new InvalidOperationException("Upstream marks this route disabled.");
            foreach(var property in route.Definition.EnumerateObject())
                if(property.Name is not ("$schema" or "$" or "Author" or "LastChecked" or "Comment" or "Disabled" or "Interruptible" or "QuestSequence")&&IndependentStepPolicy.Meaningful(property.Value))
                    throw new InvalidOperationException("Unknown route condition: "+property.Name);
            independentAcceptSent=independentResultSent=false;questRewardAttempt="";ResetQuestCutscene();independentQuestSceneIdentity="";
            ResetTorgalRecovery();
            independentStartUntil=DateTimeOffset.UtcNow.AddMinutes(2);
            independentRoute=route;independentQuestId=id;independentQuestCharacter=Player.ContentId;independentSequence=-1;independentDeferred=false;independentQuestNext=default;
            independentQuestRun=Guid.NewGuid().ToString("N");TraceKeyboundRun(independentQuestRun,"quest-started",$"Quest {id}","companion-quest",false);
            StopIndependentWalk(resetFailure:true);questToolsStatus="Companion starting: "+QuestTitle(id);return true;
        }catch(Exception e){questToolsStatus="Not started: "+e.Message;return false;}
    }
    private void StopIndependentQuest(string reason,bool deferred=false)
    {
        if(independentQuestId==0)return;
        if(OwnedVentureQuest is {} visit)visit.Stopped=reason;
        TraceKeyboundRun(independentQuestRun,"quest-stopped",$"Quest {independentQuestId}, sequence {independentSequence}, step {independentStep}: {reason}","companion-quest",false);
        ResetQuestCutscene();independentQuestSceneIdentity="";
        infernalDutyPending=infernalDutyEntered=infernalProceedSent=false;
        if(reason.Contains("by you",StringComparison.OrdinalIgnoreCase) && RouteBeingNavigated)
            RememberStoppedRoute(reason);
        questNavigationPoint=null;
        guildContact=null;
        independentQuestId=0;independentRoute=null;independentScene=false;independentDeferred=deferred;
        StopIndependentWalk(reason);CancelIndependentQuestTravel();questToolsStatus=reason;
    }
    private void ResetIndependentStep(DateTimeOffset now,bool preserveScene=false)
    {
        if(OwnedVentureQuest is {} visit)
        {
            visit.Recovery=null;visit.BlockedWalk=visit.RouteFailure="";
            visit.BlockedSequence=-1;visit.WalkInsteadOfShard=false;
        }
        ClearEscortTrail();
        independentCancellationSeen=independentSurveySeen=false;
        independentCancelRetries=0;
        // Acceptance may advance the sequence before its dialogue/cutscene ends.
        var owned=preserveScene&&independentScene;
        var sceneIdentity=independentQuestSceneIdentity;var sceneNpc=independentNpc;var actionAt=independentActionAt;
        if(!owned){ResetQuestCutscene();independentQuestSceneIdentity="";}
        StopIndependentWalk();independentStepSent=independentScene=independentSceneSeen=false;
        independentEquipPhase=0;independentTravelSent=independentAethernetSent=false;independentTravelDestination=0;independentNpc=0;independentStepSince=now;independentActionAt=default;independentWorkBefore="";
        if(owned){independentScene=independentSceneSeen=true;independentQuestSceneIdentity=sceneIdentity;independentNpc=sceneNpc;independentActionAt=actionAt;}
    }
    private unsafe byte[] IndependentWork()
    {
        var qm=QuestManager.Instance();var work=qm==null?null:qm->GetQuestById((ushort)independentQuestId);
        return work==null?new byte[6]:work->Variables.ToArray();
    }
    private void ObserveIndependentQuest(uint eventId,uint npc,short scene)
    {
        if(independentQuestId==0)return;
        if(guildContact is {} contact && contact.Run==independentQuestRun)
        {contact.Event=eventId;contact.Source=npc;}
        independentScene=IndependentDialoguePolicy.OwnedScene(independentQuestId,eventId,npc,independentNpc,independentScene,
            DateTimeOffset.UtcNow-independentActionAt<=TimeSpan.FromSeconds(30),independentScene&&HelperInCutscene());
        independentQuestSceneIdentity=independentScene?eventId+":"+scene:"";
        independentSceneSeen|=independentScene;
    }
    private string QuestCheckpointKey => $"{independentQuestCharacter}/{independentQuestId}";
    private int independentSequenceLength;
    private unsafe void NextIndependentStep(DateTimeOffset now)
    {
        independentStep++;
        if(independentStep<independentSequenceLength && QuestManager.Instance()!=null &&
            QuestManager.Instance()->IsQuestAccepted(independentQuestId) && QuestManager.GetQuestSequence(independentQuestId)==independentSequence){
            config.QuestCheckpoints[QuestCheckpointKey]=new(independentBook!.Revision,independentSequence,independentStep,Convert.ToHexString(IndependentWork()));
            SaveConfiguration();
        }
        ResetIndependentStep(now);
    }
    private void ClearQuestCheckpoint()
    {
        if(config.QuestCheckpoints.Remove(QuestCheckpointKey))SaveConfiguration();
    }
    private unsafe void UpdateIndependentQuest(DateTimeOffset now)
    {
        if(independentBookTask?.IsCompleted==true){
            if(independentBookTask.IsCompletedSuccessfully)independentBook=independentBookTask.Result;
            else{independentQuestBookError="Quest data could not load: "+independentBookTask.Exception?.GetBaseException().Message;}
            independentBookTask=null;
        }
        if(independentQuestId==0||now<independentQuestNext)return;independentQuestNext=now.AddMilliseconds(250);
        try{
            if(NavigationArrivalPending(now)){questToolsStatus=ArrivalWaitStatus;return;}
            if(!Player.IsLoaded||Player.ContentId!=independentQuestCharacter)throw new InvalidOperationException("Character changed or logged out.");
            if(questNavigationPoint is {} point){UpdateQuestNavigation(point,now);return;}
            var ventureQuest=OwnedVentureQuest;
            if(ventureQuest!=null && Conditions[ConditionFlag.InCombat])
            {
                if(!ventureQuest.Fighting)StopIndependentWalk("Combat at the quest step");
                ventureQuest.Fighting=true;
                ventureQuest.RescueQuietSince=default;
                independentStepSince=now;
                if(!HandleRescueEnemies(ventureQuest,now))
                    questToolsStatus="Finish combat manually · waiting for the next quest objective";
                return;
            }
            if(infernalDutyPending && (Conditions[ConditionFlag.BoundByDuty] || Conditions[ConditionFlag.InDutyQueue])){
                infernalDutyEntered=true;independentStepSince=now;
                questToolsStatus="Complete the solo battle. Companion resumes when the quest advances.";return;
            }
            if(infernalDutyEntered){
                if(QuestManager.GetQuestSequence(4798)==1){
                    questToolsStatus="Waiting for solo battle completion. Resume after a failed attempt.";
                    if(now-independentStepSince>TimeSpan.FromSeconds(10))StopIndependentQuest("Solo battle unfinished. Resume The Path Infernal to retry.");
                    return;
                }
                infernalDutyPending=infernalDutyEntered=infernalProceedSent=false;
            }
            if(QuestManualMovementHeld(now)){independentLease.Revoke();independentMoving=false;independentStepSince=now;if(independentActionAt!=default)independentActionAt=now;questToolsStatus="Paused for your movement · resumes when released";return;}
            if(QuestToolsOtherOperation(ventureQuest!=null)||questRecorderActive)throw new InvalidOperationException("Another helper started.");
            if(Conditions[ConditionFlag.BoundByDuty]||Conditions[ConditionFlag.InDutyQueue]||Conditions[ConditionFlag.InCombat]){StopIndependentQuest("Combat / duty left for manual play.",true);return;}
            if(QuestStartPending(ref independentStartUntil,now,ref questToolsStatus))return;
            bool completed=QuestManager.IsQuestComplete(independentQuestId);
            if(ventureQuest is {Guild:>0} && !independentScene && AdvanceGuildPage(ventureQuest,now))return;
            if(completed){
                // Completion can arrive while the guildmaster still has a final page.
                // Keep the exact scene until it closes, without submitting another result.
                if(ventureQuest!=null && independentScene && independentNpc!=0 &&
                    now-independentActionAt<TimeSpan.FromSeconds(30) && VisibleFollowAddon("Talk") &&
                    !VisibleFollowAddon("SelectOk") && !HelperCutsceneReplayPolicy.BlockingAddons.Any(VisibleFollowAddon)){
                    questToolsStatus="Finishing dialogue · "+QuestTitle(independentQuestId);
                    if(now-independentActionAt>=TimeSpan.FromMilliseconds(750) && ClickVisibleTalk())
                        independentActionAt=now;
                    return;
                }
                if(ventureQuest is {Guild:>0} && WaitForGuildClose(now))return;
                ClearQuestCheckpoint();StopIndependentQuest("Quest completion confirmed.");return;
            }
            var journal=QuestManager.Instance();
            if(journal==null)return;
            var sequence=QuestManager.GetQuestSequence(independentQuestId);
            if(independentQuestId==4798&&Client.TerritoryType==145&&sequence is 4 or 5&&CloseFollowingTutorial())return;
            if(sequence!=5)ResetTorgalRecovery();
            if(sequence==0 && journal->IsQuestAccepted(independentQuestId)){
                questToolsStatus="Waiting for the accepted quest objective to load";return;
            }
            bool enteredSequence=sequence!=independentSequence;
            if(enteredSequence){independentSequence=sequence;independentStep=0;ResetIndependentStep(now,HelperInCutscene()||QuestConversationVisible());}
            var sequences=independentRoute!.Definition.GetProperty("QuestSequence").EnumerateArray().Where(s=>IndependentStepPolicy.Number(s,"Sequence",999)==sequence).ToArray();
            if(sequences.Length==0 && now-independentStepSince<TimeSpan.FromSeconds(15)){questToolsStatus="Waiting for the quest journal to settle";return;}
            if(sequences.Length!=1){StopIndependentQuest("No unique route for current quest sequence "+sequence,true);return;}
            if(!sequences[0].TryGetProperty("Steps",out var steps)){StopIndependentQuest("Sequence has no executable steps; continue manually.",true);return;}
            independentSequenceLength=steps.GetArrayLength();
            if(enteredSequence && config.QuestCheckpoints.TryGetValue(QuestCheckpointKey,out var checkpoint)){
                if(QuestManager.Instance()!=null && QuestManager.Instance()->IsQuestAccepted(independentQuestId) &&
                    checkpoint.Matches(independentBook!.Revision,sequence,independentSequenceLength,Convert.ToHexString(IndependentWork())))independentStep=checkpoint.NextStep;
                else ClearQuestCheckpoint();
            }
            if(independentQuestId==437&&VisibleFollowAddon("JournalResult")&&
                HandleQuestJournal(437,false,true,ref independentAcceptSent,ref independentResultSent,
                    ref independentActionAt,ref questToolsStatus,now))return;
            if(independentStep>=independentSequenceLength){
                questToolsStatus="Waiting for the quest journal to advance";
                if(now-independentStepSince>TimeSpan.FromSeconds(30))StopIndependentQuest("Quest journal did not advance after the last step.",true);return;
            }
            var step=steps[independentStep];var kind=IndependentStepPolicy.Text(step,"InteractionType");
            if(step.TryGetProperty("Disabled",out var disabled)&&disabled.ValueKind==JsonValueKind.True){NextIndependentStep(now);return;}
            var eventDuty=independentQuestId==4798 && sequence==1 && kind=="SinglePlayerDuty" &&
                IndependentStepPolicy.Number(step,"DataId")==1046055;
            infernalDutyPending=eventDuty;
            bool ventureEncounter=ventureQuest!=null && VentureUnlockPolicy.City(ventureQuest.Quest) && kind=="Combat";
            var reason=eventDuty || ventureEncounter?"":IndependentStepPolicy.Review(step);if(reason.Length>0){StopIndependentQuest(reason,true);return;}
            // The first Miner/Botanist shortcut is only for players standing near
            // a particular shard. From another city the next step routes from the plaza.
            if(ventureQuest is {Guild:>0,Quest:192 or 193} && kind=="None" && independentStep==0 &&
                Client.TerritoryType!=IndependentStepPolicy.Number(step,"TerritoryId"))
            {NextIndependentStep(now);return;}
            if(IndependentSkip(step,"StepIf")){NextIndependentStep(now);return;}
            if(step.TryGetProperty("CompletionQuestVariablesFlags",out var flags)&&IndependentStepPolicy.CompletedFlags(flags,IndependentWork())){NextIndependentStep(now);return;}
            if(now-independentStepSince>TimeSpan.FromMinutes(15))throw new InvalidOperationException("Quest step timed out: "+questToolsStatus);
            questToolsStatus=$"{QuestTitle(independentQuestId)} · sequence {sequence}, step {independentStep+1}/{steps.GetArrayLength()} · {kind}";
            // Travel owns its menus. Keep arrival/timeout checks running even
            // when those menus mark the character occupied in an event.
            if(independentTravelOwned){IndependentQuestTravel(step,IndependentStepPolicy.Number(step,"TerritoryId"),now);return;}
            if(!independentStepSent && !independentScene && independentNpc==0 && independentActionAt==default &&
               !eventDuty && !WorkflowTravelActive() && !QuestConversationVisible() && !VisibleFollowAddon("SelectYesno") &&
               WorkflowWait(now) is {} stepWait){questToolsStatus+=" · "+stepWait;return;}
            if(kind is "AttuneAetheryte" or "AttuneAethernetShard"){UpdateIndependentAttunement(step,kind,now);return;}
            if(eventDuty && ConfirmInfernalDuty(now))return;
            if(independentQuestId==4796&&Client.TerritoryType==145&&BurningWallSurveyVisible()){
                if(!independentSurveySeen)ResetQuestCutscene();
                independentSurveySeen=true;independentStepSince=independentActionAt=now;
                questToolsStatus="Burning Wall survey · center the Strange Man and click to execute the survey";
                return;
            }
            // Some one-interaction quests show their verified result during AcceptQuest.
            // The Fisher receptionist can present the offer during the preceding
            // conversation. The journal must still name this exact quest.
            bool fisherOffer=ventureQuest is {Guild:18,Quest:1134} && kind=="Interact" && independentNpc==1000859 &&
                independentStep+1<steps.GetArrayLength() && IndependentStepPolicy.Text(steps[independentStep+1],"InteractionType")=="AcceptQuest" &&
                IndependentStepPolicy.Number(steps[independentStep+1],"DataId")==independentNpc;
            if(independentStepSent&&independentNpc!=0&&(kind is "AcceptQuest" or "CompleteQuest" || fisherOffer)&&
                HandleQuestJournal(independentQuestId,kind=="AcceptQuest" || fisherOffer,true,ref independentAcceptSent,
                    ref independentResultSent,ref independentActionAt,ref questToolsStatus,now))return;
            var cliveStop=independentQuestId==4797 && sequence is >=3 and <=6 && kind=="Interact" &&
                IndependentStepPolicy.Number(step,"DataId")==1046048;
            var dialogueStep=step;
            if(torgalRestarting && independentQuestId==4798 && sequence==5 && independentNpc==1046052){
                foreach(var section in independentRoute.Definition.GetProperty("QuestSequence").EnumerateArray()){
                    if(IndependentStepPolicy.Number(section,"Sequence")!=4)continue;
                    foreach(var restart in section.GetProperty("Steps").EnumerateArray())
                        if(IndependentStepPolicy.Number(restart,"DataId")==independentNpc)dialogueStep=restart;
                }
            }
            if(UpdateOwnedQuestCutscene(now,false,()=>IndependentQuestDialogue(dialogueStep,kind,now)))return;
            if(IndependentQuestDialogue(dialogueStep,kind,now))return;
            if(VisibleFollowAddon("TelepotTown")){questToolsStatus+=" · close the open aethernet window to continue";return;}
            if(Conditions[ConditionFlag.OccupiedInEvent]||Conditions[ConditionFlag.OccupiedInQuestEvent]||HelperInCutscene()||Conditions[ConditionFlag.Casting]){questToolsStatus+=" · waiting for the current game interaction / cast";return;}
            var territory=IndependentStepPolicy.Number(step,"TerritoryId");
            if(ventureEncounter)
            {
                NavigateVentureEncounter(ventureQuest!,step,steps,territory,now);
                return;
            }
            if(independentStepSent){
                if(eventDuty){
                    questToolsStatus="Waiting for the event battle. Confirm the duty prompt if needed.";
                    if(now-independentActionAt>TimeSpan.FromMinutes(2))StopIndependentQuest("Solo duty entry was not confirmed. Resume to retry.");
                    return;
                }
                if(kind=="AcceptQuest"){
                    if(journal->IsQuestAccepted(independentQuestId)){NextIndependentStep(now);return;}
                    if(QuestConversationVisible() || VisibleFollowAddon("SelectYesno"))return;
                    if(now-independentActionAt<TimeSpan.FromSeconds(independentAcceptSent?15:6)){
                        questToolsStatus+=" · waiting for the quest offer or journal confirmation";
                        return;
                    }
                    if(independentCancelRetries>=3){
                        StopIndependentQuest("The quest is still unaccepted after three retries. Check the quest giver’s offer.",true);
                        return;
                    }
                    independentCancelRetries++;
                    TraceKeyboundRun(independentQuestRun,"quest-offer-retry",
                        $"Quest {independentQuestId}, NPC {independentNpc}, attempt {independentCancelRetries}, accept sent {independentAcceptSent}","companion-quest",false);
                    independentAcceptSent=independentStepSent=independentScene=independentSceneSeen=false;
                    guildContact=null;
                    independentNpc=0;independentQuestSceneIdentity="";
                    ResetQuestCutscene();
                    questToolsStatus+=$" · approaching the quest giver again ({independentCancelRetries}/3)";
                    return;
                }
                var changed=Convert.ToHexString(IndependentWork())!=independentWorkBefore;
                var surveyMarker=independentQuestId==4796&&sequence==2&&independentNpc==2013582;
                if(!changed&&kind=="Interact"&&(independentCancellationSeen||independentSurveySeen||
                    surveyMarker&&now-independentActionAt>TimeSpan.FromSeconds(30))){
                    if(now-independentActionAt<TimeSpan.FromSeconds(3)){questToolsStatus="Checking quest progress after the event";return;}
                    var retries=independentCancelRetries+1;
                    if(retries>3){StopIndependentQuest("Interaction canceled repeatedly. Resume the quest to try again.",true);return;}
                    var traveled=independentTravelSent;var usedShard=independentAethernetSent;
                    ResetIndependentStep(now);
                    independentTravelSent=traveled;independentAethernetSent=usedShard;
                    independentCancelRetries=retries;independentQuestNext=now.AddSeconds(retries);
                    questToolsStatus=$"Event unfinished · retrying this interaction ({retries}/3)";
                    return;
                }
                if(independentQuestId==4798 && sequence==5 && kind=="Interact" && independentNpc==1046052){
                    if(now-independentActionAt<TimeSpan.FromSeconds(10)){
                        questToolsStatus="Waiting for the quest journal to confirm Clive’s escort dialogue";
                        return;
                    }
                    // Ambient talk can close with the objective still active. Recheck the escort.
                    independentStepSent=false;
                    independentSceneSeen=false;
                    return;
                }
                if(cliveStop){
                    // All four stops have their own journal sequence. Ambient dialogue
                    // and changes to unrelated work bytes are not an arrival receipt.
                    if(now-independentActionAt<TimeSpan.FromSeconds(8)){questToolsStatus+=" · waiting for the next Clive objective";return;}
                    if(independentCancelRetries>=3){StopIndependentQuest("Clive’s objective did not advance after three retries. Resume at this stop.",true);return;}
                    var retry=independentCancelRetries+1;
                    ResetIndependentStep(now);independentCancelRetries=retry;return;
                }
                var targetTerritory=IndependentStepPolicy.Number(step,"TargetTerritoryId");
                if(targetTerritory!=0&&Client.TerritoryType==targetTerritory||changed||kind=="Interact"&&!surveyMarker&&independentSceneSeen&&now-independentActionAt>TimeSpan.FromSeconds(2))NextIndependentStep(now);
                else if(now-independentActionAt>TimeSpan.FromSeconds(30))StopIndependentQuest("Action was sent once but progress was not confirmed. "+kind,true);
                return;
            }
            var id=IndependentStepPolicy.Number(step,"DataId");
            if(ventureQuest!=null && VentureUnlockPolicy.City(ventureQuest.Quest) && sequence==0 && kind=="AcceptQuest")
            {
                ventureQuest.OfferNpc=id;
                ventureQuest.OfferTerritory=territory;
            }
            var npc=id==0?null:Objects.FirstOrDefault(o=>o.BaseId==id&&o.IsTargetable);
            var targetAction=kind is "AcceptQuest" or "CompleteQuest" or "Interact" or "Emote" or "UseItem" or "SinglePlayerDuty";
            if(!IndependentQuestTravel(step,territory,now,targetAction?npc:null))return;
            if(kind=="EquipRecommended"){UpdateIndependentEquipment(now);return;}
            if(step.TryGetProperty("DelaySecondsAtStart",out var delay)&&now-independentStepSince<TimeSpan.FromSeconds(Math.Clamp(delay.GetDouble(),0,120)))return;
            var followingTorgal=independentQuestId==4798 && sequence==5;
            Vector3? position=followingTorgal?null:npc?.Position;
            if(position==null&&step.TryGetProperty("Position",out var p))position=new(p.GetProperty("X").GetSingle(),p.GetProperty("Y").GetSingle(),p.GetProperty("Z").GetSingle());
            if(cliveStop && step.TryGetProperty("Position",out var escort)){
                var marker=new Vector3(escort.GetProperty("X").GetSingle(),escort.GetProperty("Y").GetSingle(),escort.GetProperty("Z").GetSingle());
                if(Objects.LocalPlayer is {} self && Vector3.Distance(self.Position,marker)>1 &&
                    !IndependentWalk(marker,.75f,now,allowFlight:false)){questToolsStatus+=" · walking with Clive";return;}
                if(independentPath!=null || independentSearch!=null)StopIndependentWalk("Reached Clive’s destination");
                npc=Objects.Where(o=>o.BaseId==id && o.IsTargetable && TargetWithinInteractionRange(o))
                    .MinBy(o=>Vector3.DistanceSquared(o.Position,marker));
                if(npc==null){questToolsStatus+=" · waiting for Clive at the destination";return;}
                position=null; // Stay inside the event range while Clive catches up.
            }
            var range=kind=="WalkTo"?.35f:2.5f;
            if(step.TryGetProperty("StopDistance",out var dist))range=Math.Clamp(dist.GetSingle(),.25f,5);
            var allowMount=!step.TryGetProperty("Mount",out var mountPreference)||mountPreference.ValueKind!=JsonValueKind.False;
            var allowFlight=allowMount && (!step.TryGetProperty("Fly",out var flightPreference)||flightPreference.ValueKind!=JsonValueKind.False);
            if(followingTorgal&&position is {} escortMarker&&Objects.LocalPlayer is {} player){
                if(!GameWalkingCollision.Available()){
                    questToolsStatus="Following Torgal · waiting for terrain to load";
                    return;
                }
                var leader=FindTorgal(player.Position);
                
                if(!torgalReachedDestination && RecoverTorgal(leader,now))return;
                var last=steps[steps.GetArrayLength()-1];
                var endPoint=last.GetProperty("Position");
                var end=new Vector3(endPoint.GetProperty("X").GetSingle(),endPoint.GetProperty("Y").GetSingle(),endPoint.GetProperty("Z").GetSingle());
                if(leader!=null && Vector3.Distance(leader.Position,end)<=7 && Vector3.Distance(player.Position,end)<=10)
                    torgalReachedDestination=true;
                if(kind=="WalkTo"){
                    if(torgalReachedDestination || FollowQuestActor(leader,escortMarker,now))NextIndependentStep(now);
                    return;
                }
                if(!torgalReachedDestination){
                    FollowQuestActor(leader,end,now);
                    return;
                }
                if(!torgalPlayerReachedMarker){
                    if(!IndependentWalk(end,.75f,now,allowFlight:false)){
                        questToolsStatus+=" · entering Torgal’s destination marker";
                        return;
                    }
                    torgalPlayerReachedMarker=true;
                }
                var clive=Objects.Where(o=>o.BaseId==IndependentStepPolicy.Number(last,"DataId") && o.IsTargetable &&
                    Vector3.Distance(o.Position,end)<=10).MinBy(o=>Vector3.DistanceSquared(o.Position,end));
                if(clive==null){HoldEscort("Torgal arrived · waiting for Clive at the designated location");return;}
                npc=clive;
                if(!IndependentWalk(clive.Position,InteractionLimit(clive),now,allowFlight:false,interactionTarget:clive,useInteractionRegion:true))return;
            }else if(kind=="WaitForNpcAtPosition"&&id!=0&&step.TryGetProperty("Position",out var waitPoint)&&
                steps.EnumerateArray().Count(s=>IndependentStepPolicy.Text(s,"InteractionType")==kind&&IndependentStepPolicy.Number(s,"DataId")==id)>1){
                var marker=new Vector3(waitPoint.GetProperty("X").GetSingle(),waitPoint.GetProperty("Y").GetSingle(),waitPoint.GetProperty("Z").GetSingle());
                var actor=Objects.FirstOrDefault(o=>o.BaseId==id);
                if(!FollowQuestActor(actor,marker,now))return;
                NextIndependentStep(now);return;
            }else if(position is {} goal&&!IndependentWalk(goal,range,now,allowFlight,
                step.TryGetProperty("Fly",out var requestedFlight)&&requestedFlight.ValueKind==JsonValueKind.True,
                interactionTarget:targetAction?npc:null,useInteractionRegion:npc!=null&&targetAction,
                keepMount:allowMount,questTargetId:targetAction?id:0)){questToolsStatus+=" · "+independentWalkStatus;return;}
            if(kind is "None" or "WalkTo"){NextIndependentStep(now);return;}
            if(kind=="WaitForNpcAtPosition"){if(npc!=null)NextIndependentStep(now);return;}
            if(Conditions[ConditionFlag.MountOrOrnamentTransition] || WaitForGroundDismount(now)){
                questToolsStatus+=" · waiting to dismount at the objective";return;
            }
            if(eventDuty || kind is "AcceptQuest" or "CompleteQuest" or "Interact"){
                if(npc==null){questToolsStatus+=" · waiting for target NPC";return;}
                var system=TargetSystem.Instance();if(system==null)return;
                TraceKeyboundRun(independentQuestRun,"quest-interaction-requested",$"{kind}: NPC {id}, sequence {sequence}, step {independentStep}","companion-quest",false);
                independentNpc=id;Targets.Target=npc;independentActionAt=now;independentStepSent=true;independentWorkBefore=Convert.ToHexString(IndependentWork());
                guildContact=ventureQuest is {Guild:>0}?
                    new GuildContact(independentQuestRun,Client.TerritoryType,npc.GameObjectId,id,npc.Name.TextValue.Trim(),now):null;
                helperReplaying=true;try{system->InteractWithObject((FFXIVClientStructs.FFXIV.Client.Game.Object.GameObject*)npc.Address,false);}finally{helperReplaying=false;}
                return;
            }
            if(id!=0&&npc==null){questToolsStatus+=" · waiting for action target";return;}
            if(npc!=null)Targets.Target=npc;
            independentWorkBefore=Convert.ToHexString(IndependentWork());independentActionAt=now;
            TraceKeyboundRun(independentQuestRun,"quest-action-requested",$"{kind}, sequence {sequence}, step {independentStep}","companion-quest",false);
            if(!DispatchIndependentQuestAction(step,kind,npc?.GameObjectId??0xE0000000))throw new InvalidOperationException("Game refused quest action: "+kind);
            independentStepSent=true;
        }catch(CollisionGeometryLoadingException e){
            StopIndependentWalk(e.Message,true);
            questToolsStatus=e.Message;
        }catch(Exception e){
            if(OwnedVentureQuest is {} visit)
                RecordTravelPrompt("Venture quest exception",new{visit.Quest,independentSequence,independentStep,
                    stage=questToolsStatus,exception=e.GetType().Name,method=e.TargetSite?.Name,
                    frames=new System.Diagnostics.StackTrace(e,false).GetFrames().Take(8).Select(f=>f.GetMethod()?.Name).ToArray()});
            StopIndependentQuest("Stopped: "+e.Message);Log.Warning(e,"Independent quest stopped");
        }
    }
}

