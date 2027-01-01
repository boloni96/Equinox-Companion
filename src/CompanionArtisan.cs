using System.Collections;
using System.Reflection;
using Dalamud.Game.ClientState.Conditions;

namespace EquinoxCompanion;

public sealed partial class Plugin
{
    // Artisan clears Processing on logout. StartListById would rewind to item zero.
    // Only restore the running flag of the exact same paused in-memory list.
    // The normal pause, exit-craft and resume actions always go through Artisan IPC.
    private sealed class ArtisanPause(ulong owner,ArtisanTask task,Assembly assembly,DateTimeOffset requested)
    {
        internal readonly ulong Owner=owner;
        internal readonly ArtisanTask Task=task;
        internal readonly Assembly Source=assembly;
        internal readonly DateTimeOffset Requested=requested;
        internal bool CrossedLogin;
        internal bool Confirmed;
        internal PausedWorkshopCraft? Workshop;
        internal DateTimeOffset ReplanDeadline;
        internal DateTimeOffset SourceMissingSince;
        internal int ReturnRetries;
        internal bool KeepPaused;
        internal ArtisanReturn? Return;
        internal string StopReason="Workshop batches stopped.";
        private object? list;
        private ArtisanListMark? mark;
        private ArtisanListMark? quickFinish;
        private int recipe;
        private const BindingFlags Static=BindingFlags.Static|BindingFlags.Public|BindingFlags.NonPublic;
        private Type Ui=>Source.GetType("Artisan.CraftingLists.CraftingListUI",true)!;
        private Type Functions=>Source.GetType("Artisan.CraftingLists.CraftingListFunctions",true)!;
        private int RepeatRecipe=>Convert.ToInt32(Source.GetType("Artisan.Autocraft.Endurance",true)!
            .GetProperty("RecipeID",Static)!.GetValue(null));

        private (object List,ArtisanListMark Mark) ReadList()
        {
            object selected=Ui.GetField("selectedList",Static)!.GetValue(null)!;
            var type=selected.GetType();
            var id=(int)type.GetProperty("ID")!.GetValue(selected)!;
            var index=(int)Functions.GetField("CurrentIndex",Static)!.GetValue(null)!;
            var seq=((IEnumerable<uint>)type.GetProperty("ExpandedList")!.GetValue(selected)!).ToArray();
            var items=(IEnumerable)type.GetProperty("Recipes")!.GetValue(selected)!;
            var recipes=items.Cast<object>().Select(item=>(
                Convert.ToUInt32(item.GetType().GetProperty("ID")!.GetValue(item)),
                Convert.ToInt32(item.GetType().GetProperty("Quantity")!.GetValue(item)))).ToArray();
            return (selected,new(id,index,seq,recipes));
        }

        internal bool Remember()
        {
            if(Task==ArtisanTask.Repeat)return (recipe=RepeatRecipe)>0;
            (list,mark)=ReadList();
            return mark.Index>=0 && mark.Index<mark.Sequence.Length && mark.Recipes.Length>0;
        }

        internal bool QuitSent=>quickFinish!=null;
        internal bool RememberWorkshop(int id)=>Remember() && mark?.Id==id;
        internal bool SamePausedCraft()
        {
            if(Task!=ArtisanTask.List || CrossedLogin || Owner!=Player.ContentId || Source!=ArtisanSource() ||
                list==null || mark==null)return false;
            var current=ReadList();
            return ReferenceEquals(list,current.List) &&
                (mark.Matches(current.Mark) || quickFinish?.Matches(current.Mark)==true);
        }
        internal bool TryQuitQuick(bool recheck=false)
        {
            if(QuitSent||CrossedLogin||Owner==0||Player.ContentId!=Owner)return false;
            ArtisanListMark? finish=null;
            bool Matches(uint id)
            {
                if(Task!=ArtisanTask.List)return Task==ArtisanTask.Repeat && recipe==id;
                if(list==null || mark==null || Ui.GetField("IsStoppingAfterCraft",Static)?.GetValue(null) is not false ||
                    Ui.GetField("CurrentProcessedItem",Static)?.GetValue(null) is not uint item || item!=id ||
                    list.GetType().GetField("RemoveCraftedItems")?.GetValue(list) is not bool remove ||
                    list.GetType().GetProperty("IsPremade")?.GetValue(list) is not bool premade)return false;
                if(recheck){
                    var live=ReadList();
                    if(!ReferenceEquals(list,live.List)||!mark.QuickProgressTo(live.Mark,id,remove && !premade))return false;
                    mark=live.Mark;
                }
                finish=mark.AfterQuickCraft(id,remove && !premade);
                return finish!=null;
            }
            if(!ArtisanQuickButton.Press(Source.GetType("Artisan.GameInterop.Crafting"),
                Source.GetType("Artisan.GameInterop.Operations"),Matches))return false;
            quickFinish=finish;
            return true;
        }

        // Accept the original mark or the single predicted result exactly once,
        // before leaving this character. Never infer progress after logging back in.
        internal void SettleQuick(ArtisanActivity current)
        {
            if(quickFinish==null)return;
            var expected=quickFinish;
            quickFinish=null;
            if(CrossedLogin || Player.ContentId!=Owner || !current.StopRequested ||
                !current.List || !current.Paused || current.Repeat || ArtisanSource()!=Source)
            {
                mark=null;
                return;
            }
            var original=mark;
            mark=null;
            var actual=ReadList();
            if(!ReferenceEquals(list,actual.List))return;
            if(expected.Matches(actual.Mark))mark=expected;
            else if(original?.Matches(actual.Mark)==true)mark=original;
        }

        internal bool SameOrClearedSelection()
        {
            if(Workshop==null || list==null)return false;
            var field=Ui.GetField("selectedList",Static);
            if(field==null)return false;
            var selected=field.GetValue(null);
            return selected==null || ReferenceEquals(list,selected) && SameWorkshopArtisanList(Workshop.ListId);
        }

        internal string CheckpointIssue()
        {
            if(Source.GetType("Artisan.IPC.IPC",true)!.GetField("CurrentMode",Static)!.GetValue(null)?.ToString()
                !=(Task==ArtisanTask.List?"Lists":"Endurance"))return "Artisan mode changed";
            if(Task==ArtisanTask.Repeat)return recipe>0 && RepeatRecipe==recipe?"":"Repeat recipe changed";
            if(Functions.GetProperty("Paused",Static)!.GetValue(null) is not true)return "List pause cleared";
            if(mark==null)return "Quick Synthesis result was not verified before departure";
            if(Ui.GetField("selectedList",Static)?.GetValue(null)==null)return "List selection cleared";
            var current=ReadList();
            if(!ReferenceEquals(list,current.List) || current.Mark.Id!=mark.Id)return "Selected list changed";
            if(mark.Index!=current.Mark.Index)return $"List position changed from {mark.Index} to {current.Mark.Index}";
            return mark.Matches(current.Mark)?"":"Recipe sequence or quantities changed";
        }

        internal void Resume(bool running)
        {
            FieldInfo? processing=null;
            if(Task==ArtisanTask.List && !running){
                if(!CrossedLogin || CheckpointIssue().Length!=0)throw new InvalidOperationException("List checkpoint changed");
                processing=Ui.GetField("Processing",BindingFlags.Static|BindingFlags.Public);
                if(processing?.GetValue(null) is not false)throw new InvalidOperationException("List state unavailable");
                processing.SetValue(null,true);
            }
            try{ArtisanStop(false);}
            catch{
                if(processing!=null && Functions.GetProperty("Paused",Static)!.GetValue(null) is true)
                    processing.SetValue(null,false);
                throw;
            }
        }
    }

    private ArtisanPause? artisanPause;
    private string artisanStatus="";
    private DateTimeOffset artisanNext,artisanRestoreAt;
    private ulong artisanSampleOwner;
    private bool artisanSampleQuick;
    private string? artisanWait;
    private static bool ArtisanInstalled()=>Pi.InstalledPlugins.Any(p=>p.IsLoaded && p.InternalName=="Artisan");
    // Still verify the live assembly on every poll, including duplicate and
    // reload checks. Avoid building an AssemblyName for every other plugin.
    private static Assembly? ArtisanSource()=>AppDomain.CurrentDomain.GetAssemblies()
        .SingleOrDefault(a=>(a.FullName is not {} name || name.StartsWith("Artisan",StringComparison.Ordinal)) &&
            a.GetName().Name=="Artisan" && a.GetType("Artisan.IPC.IPC")!=null);
    private static bool ArtisanRead(string name)=>Pi.GetIpcSubscriber<bool>("Artisan."+name).InvokeFunc();
    private static ArtisanActivity ReadArtisan()
    {
        var list=ArtisanRead("IsListRunning");
        return new(list,list && ArtisanRead("IsListPaused"),ArtisanRead("GetEnduranceStatus"),ArtisanRead("GetStopRequest"));
    }
    private static void ArtisanStop(bool stop)=>Pi.GetIpcSubscriber<bool,object>("Artisan.SetStopRequest").InvokeAction(stop);
    // Copy simple values on the game thread. The report writer must never
    // retain a live Artisan object or invoke IPC on its worker thread.
    private object ArtisanHandoffSnapshot()
    {
        bool installed=ArtisanInstalled();
        var state=installed?ReadArtisan():default;
        var active=state.List?ActiveWorkshopList():null;
        var source=installed?ArtisanSource():null;
        var mode=source?.GetType("Artisan.IPC.IPC")?.GetField("CurrentMode",ArtisanBridgeStatic)?.GetValue(null)?.ToString();
        var crafting=source?.GetType("Artisan.GameInterop.Crafting");
        int? index=active!=null && source?.GetType("Artisan.CraftingLists.CraftingListFunctions")
            ?.GetField("CurrentIndex",ArtisanBridgeStatic)?.GetValue(null) is int position ? position : null;
        return new{installed,state.List,state.Paused,state.Repeat,state.StopRequested,mode,listId=active?.Id,
            listName=active?.Name,index,attached=active is {} list && SameWorkshopArtisanList(list.Id),
            craftState=crafting?.GetProperty("CurState",ArtisanBridgeStatic)?.GetValue(null)?.ToString(),
            canQuit=crafting?.GetField("CanCancelQS",ArtisanBridgeStatic)?.GetValue(null) is true,
            quick=VisibleFollowAddon("SynthesisSimple"),synthesis=VisibleFollowAddon("Synthesis"),
            recipeLog=VisibleFollowAddon("RecipeNote"),quitSent=artisanPause?.QuitSent==true,
            handoff=artisanPause!=null,wait=ArtisanFleetOrVenture?artisanWait:null};
    }
    private bool ActiveSynthesis()=>Conditions[ConditionFlag.ExecutingCraftingAction] ||
        VisibleFollowAddon("Synthesis") || VisibleFollowAddon("SynthesisSimple");
    private bool ArtisanFleetOrVenture=>fleetTour!=null || fleetRun!=null || fleetWatch?.Preparing==true ||
        fleetWatch?.Warning.Started==true || VentureBusy;
    private bool ArtisanWorkActive=>ArtisanFleetOrVenture || deliveryRun.Length!=0 || deliveryReturning ||
        retainerAdventure!=null || gardenTendRoute!=null || eventAccountActive || questChainActive ||
        workshopRunning || workshopCombinedStage!=0 || workshopWithdrawalPending || retrievalRun.Running ||
        organizeRunning || localStorageRunning || chestRunning || craftingWithdrawalPending;
    private void ArtisanNotice(string status)
    {
        artisanStatus=status;
        RecordTravelPrompt("Artisan handoff",new{status,mode=artisanPause?.Task.ToString(),crossedLogin=artisanPause?.CrossedLogin});
        PrintEquinox(status);
    }

    private string? ArtisanDepartureWait(DateTimeOffset now)
    {
        if(!Player.IsLoaded || Player.ContentId==0)return null;
        bool crafting=Conditions[ConditionFlag.Crafting];
        bool quick=VisibleFollowAddon("SynthesisSimple");
        if(VisibleFollowAddon("Synthesis"))
            return artisanWait="Waiting for the current craft to finish";
        if(!quick && ArtisanFleetOrVenture && VisibleFollowAddon("RecipeNote") && WaitForPausedRecipe(now))
            return artisanWait="Closing the paused Artisan crafting log";
        // ExecutingCraftingAction can stay set after Quick Synthesis has closed.
        if(!quick && Conditions[ConditionFlag.ExecutingCraftingAction]){
            return artisanWait="Waiting for the current craft to finish";
        }
        if(quick && (artisanPause?.QuitSent==true || !ArtisanFleetOrVenture || !SafeWorkshopQuickInput()))
            return artisanWait=artisanPause==null?"Waiting for Quick Synthesis":"Waiting for Quick Synthesis to close after the current craft";
        // Never carry an idle result into the window or a pending Quit past it.
        if(artisanSampleOwner==Player.ContentId && quick==artisanSampleQuick && now<artisanNext && (quick || !crafting) &&
            (artisanWait!=null || !VentureBusy))
            return artisanWait;
        artisanSampleOwner=Player.ContentId;
        artisanSampleQuick=quick;
        artisanNext=now.AddMilliseconds(300);
        return artisanWait=CheckArtisan(now,crafting || quick,quick);
    }
    private string? CheckArtisan(DateTimeOffset now,bool crafting,bool quick)
    {
        try{
            if(!ArtisanInstalled())return crafting?"Waiting for crafting to finish":null;
            if(artisanPause==null && !crafting && !ArtisanRead("IsBusy"))return null;
            var current=ReadArtisan();
            if(artisanPause is {} away && away.Owner!=Player.ContentId)
                return crafting || current.Task!=ArtisanTask.None ?
                    "Waiting for crafting on the visiting character":null;
            if(quick && current.CanFinishWorkshop(ArtisanFleetOrVenture,artisanPause!=null) &&
                VerifiedPausedWorkshopList() is int id)return FinishPausedWorkshopInput(id,now);
            if(quick && !current.CanQuitQuick(ArtisanFleetOrVenture,artisanPause!=null)){
                if(artisanPause is {Task:ArtisanTask.List,CrossedLogin:false,QuitSent:false} pending &&
                    current.CanFinishOwnedQuick(ArtisanFleetOrVenture) && pending.Owner==Player.ContentId &&
                    pending.Source==ArtisanSource()){
                    if(!pending.TryQuitQuick(recheck:true))return "Waiting for Artisan's Quick Synthesis Quit button";
                    ArtisanNotice("Quick Synthesis · Quit pressed on the paused list.");
                    return "Quit pressed · finishing the current craft";
                }
                if(current.StopRequested)return "Waiting for Quick Synthesis · another Artisan stop is active";
                if(current.Paused)return "Waiting for Quick Synthesis · paused list could not be verified";
                return "Waiting for Quick Synthesis · no matching active Artisan task";
            }
            var step=current.Before(false,crafting,artisanPause!=null);
            if(step==ArtisanStep.Request){
                if(ArtisanSource() is not {} source)return "Waiting for a compatible Artisan instance";
                var pause=new ArtisanPause(Player.ContentId,current.Task,source,now);
                if(!pause.Remember())return "Waiting for the current Artisan recipe";
                if(quick)
                {
                    if(!Pi.GetIpcSubscriber<bool,object>("Artisan.SetStopRequest").HasAction || !pause.TryQuitQuick())
                        return "Waiting for Artisan's Quick Synthesis Quit button";
                    // Fixed-count repeats only credit the last item while enabled.
                    // Take their normal pause as soon as SynthesisSimple closes.
                    if(current.Task==ArtisanTask.Repeat)return "Quit pressed · finishing the current repeat craft";
                }
                if(ArtisanFleetOrVenture)
                {
                    if(current.Task==ArtisanTask.List && workshopCycle is {UserPaused:false,ListId:>0} cycle &&
                        LiveWorkshopList(cycle) && cycle.Created!=null && cycle.Company!=0 &&
                        cycle.FollowUp==WorkshopBatchFollowUp.Artisan)
                        pause.Workshop=new(cycle,workshopSplit,cycle.ListId,new(cycle.Queue,cycle.World,cycle.Company),
                            cycle.Queue.BatchCheckpoint,workshopBatchReserve);
                    ArtisanOrigin? origin=null;
                    try{origin=ReadArtisanOrigin();}
                    catch(Exception e){RecordTravelPrompt("Crafting spot unavailable",new{e.Message});}
                    pause.Return=new(origin);
                }
                // Keep the exact recipe checkpoint even when the IPC reply
                // fails after Artisan has accepted the stop request.
                artisanPause=pause;
                artisanRestoreAt=now.AddSeconds(1);
                ArtisanStop(true);
                ArtisanNotice(quick?"Quick Synthesis · Quit pressed. Waiting for the current craft to finish.":
                    "Pausing Artisan · waiting for crafting to finish.");
                return quick?"Quit pressed · finishing the current craft":"Confirming the Artisan pause";
            }
            if(artisanPause!=null){
                if(!current.StopRequested){
                    EndArtisanMovement(artisanPause,"Artisan pause released externally");
                    artisanPause=null;
                    ArtisanNotice("Artisan pause released externally · resume left to Artisan.");
                    return "Checking Artisan again";
                }
                if(current.Task!=ArtisanTask.None)return "Waiting for Artisan to pause";
                if(now-artisanPause.Requested<TimeSpan.FromSeconds(1))return "Waiting for Artisan to finish closing the crafting window";
                if(!crafting)
                {
                    artisanPause.Confirmed=true;
                    artisanPause.SettleQuick(current);
                    artisanStatus="Artisan paused for Companion";
                }
            }
            return step==ArtisanStep.Wait?"Waiting for Artisan or the current craft to finish":null;
        }catch(Exception e){
            return "Waiting to check Artisan · "+e.GetType().Name;
        }
    }

    private void RestoreArtisan(DateTimeOffset now,bool shutdown=false)
    {
        if(artisanPause is not {} pause)return;
        if(shutdown && pause.Return!=null)
        {
            pause.KeepPaused=true;
            pause.StopReason="Companion closed before the return.";
            EndArtisanMovement(pause,pause.StopReason);
        }
        if(pause.Return is {Active:true} trip)
        {
            if(Player.IsLoaded && Player.ContentId!=0 && Player.ContentId!=pause.Owner)
                StopArtisanReturn("The character changed during the crafting return.");
            else if(trip.Expired(now))
            {
                SkipArtisanReturn(pause,"Return to the crafting spot timed out.",now);
                return;
            }
        }
        if(!Player.IsLoaded || Player.ContentId!=pause.Owner){pause.CrossedLogin=true;return;}
        if(!shutdown && (ArtisanWorkActive || now<artisanRestoreAt || assignedLogin!=null ||
            character!=pause.Owner || now<characterReadyAt))return;
        // Check that the pause is still ours during estate travel too. Travel
        // can take several minutes and its own dialogs must finish before resume.
        bool waiting=!shutdown && (WorkflowTravelActive() || FollowTransitionBusy() || TraderRunning ||
            VisibleFollowAddon("SelectYesno") || VisibleFollowAddon("RetainerList"));
        if(waiting && !ArtisanReturnActive)return;
        if(Conditions[ConditionFlag.BoundByDuty] || Conditions[ConditionFlag.InDutyQueue] ||
            Conditions[ConditionFlag.OccupiedSummoningBell] || Conditions[ConditionFlag.InCombat] ||
            Conditions[ConditionFlag.LoggingOut] || Conditions[ConditionFlag.BetweenAreas] ||
            Conditions[ConditionFlag.BetweenAreas51] || Conditions[ConditionFlag.Crafting] || ActiveSynthesis())return;
        artisanRestoreAt=now.AddSeconds(2);
        try{
            var source=ArtisanInstalled()?ArtisanSource():null;
            if(source==null && !shutdown){
                if(pause.SourceMissingSince==default)pause.SourceMissingSince=now;
                if(now-pause.SourceMissingSince<TimeSpan.FromSeconds(45)){
                    artisanStatus="Waiting for Artisan on the original character";
                    return;
                }
            }
            if(source!=pause.Source){
                EndArtisanMovement(pause,"Artisan changed");
                artisanPause=null;ArtisanNotice("Artisan changed or unloaded. Check your craft before resuming.");return;
            }
            pause.SourceMissingSince=default;
            var current=ReadArtisan();
            pause.SettleQuick(current);
            string issue=pause.CheckpointIssue();
            var step=current.After(pause.Owner,Player.ContentId,!shutdown && ArtisanWorkActive,true,
                pause.Task,issue.Length==0,pause.CrossedLogin,pause.KeepPaused);
            if(step==ArtisanStep.Wait)return;
            if(step==ArtisanStep.KeepPaused){
                if(!shutdown && TryReplanWorkshopHandoff(pause,current,now,issue,waiting))return;
                if(issue.Length==0)issue=!current.StopRequested?"Artisan stop cleared":"Artisan task changed";
                RecordTravelPrompt("Artisan checkpoint rejected",new{issue,pause.CrossedLogin,pause.Confirmed,
                    pause.KeepPaused,listId=pause.Workshop?.ListId,current.List,current.Paused,current.Repeat,current.StopRequested});
                if(!shutdown && !pause.KeepPaused && pause.Workshop is {} held && ReferenceEquals(workshopCycle,held.Cycle))
                    NoteWorkshopResumeFailure(held.Cycle.Queue,held.Cycle.Queue.BatchCheckpoint,issue,"Artisan return");
                EndArtisanMovement(pause,"Artisan state changed");
                artisanPause=null;
                ArtisanNotice("Artisan state changed · check the saved recipe position and resume manually.");
                return;
            }
            if(waiting)return;
            if(step==ArtisanStep.ReleaseStoppedList || pause.KeepPaused){
                // Stop was clicked during our handoff. Drop only our stop request
                // and put the same running list back on local pause in this tick.
                // If logout cleared Processing, leave it stopped.
                EndArtisanMovement(pause,pause.StopReason);
                bool repeat=pause.Task==ArtisanTask.Repeat;
                var localPause=Pi.GetIpcSubscriber<bool,object>(repeat?"Artisan.SetEnduranceStatus":"Artisan.SetListPause");
                if((current.List || repeat) && !localPause.HasAction)throw new InvalidOperationException("Cannot keep Artisan paused.");
                ArtisanStop(false);
                if(current.List || repeat)localPause.InvokeAction(!repeat);
                artisanPause=null;artisanNext=default;
                var savedBatch=config.WorkshopQueues.FirstOrDefault(q=>q.Character==pause.Owner)?.BatchCheckpoint;
                ArtisanNotice(pause.StopReason+(savedBatch is {Stage:"Crafting"}?
                    " Choose Resume all batches in FC workshop.":" Resume unfinished crafts manually in Artisan."));
                return;
            }
            if(pause.Return is {Origin:{} spot} route)
            {
                try{
                    if(!BackAtArtisanSpot(route,spot,now))return;
                    EndArtisanMovement(pause,"Returned to the crafting spot");
                }catch(Exception e){
                    SkipArtisanReturn(pause,e.Message,now);
                    return;
                }
            }
            if(pause.Return is {Origin:null} && !ReadyToCraftHere(now))return;
            pause.Resume(current.List);
            artisanPause=null;artisanNext=default;
            ArtisanNotice(ReadArtisan().Task==pause.Task?
                (pause.Return switch {
                    null=>"Artisan resumed on your original character.",
                    {Origin:null}=>"Original spot unavailable · Artisan resumed here.",
                    _=>"Artisan resumed at your crafting spot."
                }):
                "Artisan did not confirm resuming · check your craft.");
        }catch(Exception e){
            if(!artisanStatus.StartsWith("Waiting to restore Artisan",StringComparison.Ordinal))
                ArtisanNotice("Waiting to restore Artisan · "+e.GetType().Name);
        }
    }
}
