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
        if(q?.BatchCheckpoint is not {} saved || !WorkshopResumePolicy.CanSettlePausedList(
            q,Player.ContentId,Player.CurrentWorld.RowId,FrameCompany()))return null;
        var name=WorkshopResumePolicy.Label(saved.Queue,saved.Start,saved.End,saved.Lists-1);
        try{
            ReconnectWorkshopList(saved.ListId,name,saved.Quick,saved.ListPosition,
                actual=>WorkshopResumePolicy.SameRecipes(saved.RecipeIds,saved.Counts,actual),verifyPauseOnly:true);
            return saved.ListId;
        }catch(InvalidOperationException){return null;}
    }

    private string FinishPausedWorkshopInput(int id,DateTimeOffset now)
    {
        if(ArtisanSource() is not {} source)return "Waiting for Artisan's workshop list";
        var local=new ArtisanPause(Player.ContentId,ArtisanTask.List,source,now);
        if(!local.RememberWorkshop(id) || !local.TryQuitQuick())return "Waiting for the workshop Quick Synthesis Quit button";
        RecordTravelPrompt("Workshop Quick Synthesis Quit pressed",new{listId=id,paused=true});
        return "Quit pressed · finishing the current workshop craft";
    }

    // Artisan.SetListPause doesn't enqueue its exit task. Only close a recipe
    // window after the game returns to IdleBetween, without taking a global stop.
    private void TryExitPausedWorkshop(DateTimeOffset now)
    {
        if(now<nextWorkshopCraftExit)return;
        nextWorkshopCraftExit=now.AddMilliseconds(500);
        try{
            if(!SafeWorkshopQuickInput() || VisibleFollowAddon("SynthesisSimple") || !ArtisanInstalled() ||
                !ReadArtisan().PausedWorkshop || ArtisanSource() is not {} source ||
                source.GetType("Artisan.GameInterop.Crafting")?.GetProperty("CurState",ArtisanBridgeStatic)
                    ?.GetValue(null)?.ToString()!="IdleBetween" || VerifiedPausedWorkshopList()==null)return;
            source.GetType("Artisan.GameInterop.PreCrafting")?.GetMethod("TaskExitCraft",ArtisanBridgeStatic,Type.EmptyTypes)?.Invoke(null,null);
        }catch(Exception e){Log.Debug(e,"Could not close the paused workshop recipe window");}
    }
}
