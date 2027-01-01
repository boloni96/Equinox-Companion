using Dalamud.Game.ClientState.Conditions;

namespace EquinoxCompanion;

public sealed partial class Plugin
{
    private DateTimeOffset nextWorkshopCraftExit;
    private bool SafeWorkshopQuickInput()=>Player.IsLoaded && Player.ContentId!=0 &&
        !Conditions[ConditionFlag.BetweenAreas] && !Conditions[ConditionFlag.BetweenAreas51] &&
        !Conditions[ConditionFlag.LoggingOut] && !Conditions[ConditionFlag.InCombat] &&
        !VisibleFollowAddon("SelectYesno") && !VisibleFollowAddon("Synthesis");

    private void QuitWorkshopQuickOnStop(WorkshopCycle cycle)
    {
        try{
            if(!SafeWorkshopQuickInput() || !VisibleFollowAddon("SynthesisSimple") || artisanPause!=null ||
                !ArtisanInstalled() || !ReadArtisan().PausedWorkshop ||
                !LiveWorkshopList(cycle))return;
            FinishPausedWorkshopInput(cycle.ListId,DateTimeOffset.UtcNow);
        }catch(Exception e){Log.Warning(e,"Could not quit the paused workshop craft");}
    }

    private static bool LiveWorkshopList(WorkshopCycle cycle)=>
        cycle.Stage==BatchStage.Crafting && cycle.Character==Player.ContentId &&
        cycle.World==Player.CurrentWorld.RowId && SameWorkshopArtisanList(cycle.ListId);

    // A reload drops the weak reference to the list. Verify the same checkpoint,
    // recipe order and remaining quantities as Resume, without resuming anything.
    private int? VerifiedPausedWorkshopList()
    {
        if(workshopCycle is {} cycle)return LiveWorkshopList(cycle)?cycle.ListId:null;
        var q=config.WorkshopQueues.FirstOrDefault(x=>x.Character==Player.ContentId);
        if(q==null)return null;
        var world=Player.CurrentWorld.RowId;
        var company=FrameCompany();
        if(world==0 || world!=Player.HomeWorld.RowId || company==0)return null;
        try{
            var saved=q.BatchCheckpoint;
            WorkshopAmounts? full=null;
            if(saved==null)
            {
                // Older stops can leave the generated list detached. Only a
                // user-initiated cleanup on the original character may settle
                // that craft. Never attach a cycle or release the stop here.
                if(ventureRun is not {} run || run.Request.Action!=SupplyAction.Cleanup ||
                    run.Owner!=Player.ContentId || !config.EnableWorkshop || !config.EnableRetriever ||
                    retrievalCatalog==null || !WorkshopResumePolicy.CanRecoverAll(q) ||
                    !OwnFleetWorkshop() || q.House!="" && WorkshopHouse()!=q.House ||
                    ActiveWorkshopList() is not {} active)return null;
                var window=WorkshopBatchPolicy.Window(q,WeeklyItem,ReadWorkshopPhase());
                saved=WorkshopResumePolicy.RecoverActive(q,window,active,world,company,workshopWithdrawQuality,workshopBatchReserve);
                if(!saved.Matches(q,Player.ContentId,world,company))return null;
                var supplies=WorkshopLivePolicy.Supplies(saved.Remaining,saved.End-saved.Start,retrievalCatalog.Projects,null);
                full=WorkshopBatchPolicy.Prepare(supplies.SelectMany(p=>p),saved.Quality,[],[],[],RetrievalRecipes(),true);
            }
            else if(!WorkshopResumePolicy.CanSettlePausedList(q,Player.ContentId,world,company))return null;
            var name=WorkshopResumePolicy.Label(saved.Queue,saved.Start,saved.End,saved.Lists-1);
            var (list,_,_)=ReconnectWorkshopList(saved.ListId,name,saved.Quick,saved.ListPosition,
                actual=>full==null?WorkshopResumePolicy.SameRecipes(saved.RecipeIds,saved.Counts,actual):
                    WorkshopResumePolicy.PossibleRecipes(full.Plan.Steps,actual),verifyPauseOnly:true);
            workshopArtisanList=new(list);
            return saved.ListId;
        }catch(InvalidOperationException){return null;}
    }

    private string FinishPausedWorkshopInput(int id,DateTimeOffset now)
    {
        if(ArtisanSource() is not {} source)return "Waiting for Artisan's workshop list";
        var local=new ArtisanPause(Player.ContentId,ArtisanTask.List,source,now);
        if(!local.RememberWorkshop(id) || !local.TryQuitQuick())return "Waiting for the workshop Quick Synthesis Quit button";
        // A manual Resume can leave Artisan's global stop set. Keep that
        // request intact and pause just this verified list after Quit.
        if(ReadArtisan() is {List:true,Paused:false,Repeat:false,StopRequested:true} &&
            SameWorkshopArtisanList(id))PauseWorkshopArtisanList(id);
        RecordTravelPrompt("Workshop Quick Synthesis Quit pressed",new{listId=id,paused=true});
        return "Quit pressed · finishing the current workshop craft";
    }

    // A global IPC pause normally asks Artisan to exit. Also handle a local
    // pause and verify the window actually closes before handing off movement.
    private bool WaitForPausedRecipe(DateTimeOffset now)
    {
        if(now<nextWorkshopCraftExit)return true;
        try{
            if(!ArtisanInstalled() || ArtisanSource() is not {} source)return false;
            var current=ReadArtisan();
            if(!current.Paused || !current.List || current.Repeat)return false;
            bool owned=artisanPause?.SamePausedCraft()==true;
            bool local=artisanPause==null && VerifiedPausedWorkshopList()!=null;
            var state=source.GetType("Artisan.GameInterop.Crafting")?.GetProperty("CurState",ArtisanBridgeStatic)
                ?.GetValue(null)?.ToString();
            var step=current.RecipeExit(owned,local,state,Conditions[ConditionFlag.Crafting] ||
                Conditions[ConditionFlag.ExecutingCraftingAction]);
            if(step==ArtisanRecipeExit.Ignore)return false;
            nextWorkshopCraftExit=now.AddMilliseconds(500);
            if(!SafeWorkshopQuickInput() || VisibleFollowAddon("SynthesisSimple") ||
                artisanPause is {} pause && now-pause.Requested<TimeSpan.FromSeconds(1))return true;
            if(step==ArtisanRecipeExit.LeaveCraft)
                source.GetType("Artisan.GameInterop.PreCrafting")?.GetMethod("TaskExitCraft",ArtisanBridgeStatic,Type.EmptyTypes)?.Invoke(null,null);
            else if(step==ArtisanRecipeExit.CloseLog)CloseSellerAddon("RecipeNote");
            return true;
        }catch(Exception e){Log.Debug(e,"Could not close the paused workshop recipe window");return true;}
    }
}
