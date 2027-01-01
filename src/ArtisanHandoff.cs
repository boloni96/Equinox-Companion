namespace EquinoxCompanion;

internal enum ArtisanTask { None, List, Repeat }
internal enum ArtisanStep { Continue, Wait, Request, Resume, KeepPaused, ReleaseStoppedList }
internal enum ArtisanRecipeExit { Ignore, Wait, LeaveCraft, CloseLog }

// A busy signal by itself includes a list which is already paused.
// Only the pause requested by this client belongs to the current workflow.
internal readonly record struct ArtisanActivity(bool List,bool Paused,bool Repeat,bool StopRequested)
{
    internal ArtisanTask Task=>List && !Paused?ArtisanTask.List:Repeat?ArtisanTask.Repeat:ArtisanTask.None;
    internal ArtisanStep Before(bool synthesis,bool crafting,bool owned)
    {
        if(synthesis)return ArtisanStep.Wait;
        if(owned || StopRequested)return crafting || Task!=ArtisanTask.None?ArtisanStep.Wait:ArtisanStep.Continue;
        if(List && Repeat)return ArtisanStep.Wait;
        if(Task!=ArtisanTask.None)return ArtisanStep.Request;
        return crafting?ArtisanStep.Wait:ArtisanStep.Continue;
    }

    // Manual quick synthesis and existing pauses belong to the player.
    internal bool CanQuitQuick(bool handoff,bool owned)=>handoff && !owned && !StopRequested &&
        !Paused && List!=Repeat;

    // A local pause survives a Companion update. It can still have a live
    // game batch, but is never permission to take over a global stop request.
    internal bool PausedWorkshop=>List && Paused && !Repeat && !StopRequested;
    internal bool CanFinishOwnedQuick(bool handoff)=>handoff && List && Paused && !Repeat && StopRequested;

    // Finishing the current operation never grants permission to release a
    // stop owned by another workflow, or to restart a manually paused list.
    internal bool CanFinishWorkshop(bool handoff,bool owned)=>
        handoff && !owned && List && !Repeat && (Paused || StopRequested);

    // SetStopRequest(false) dispatches to Artisan's last IPC mode. Only
    // Lists clears the pause without enabling a separate repeat craft.
    internal bool CanReleaseWorkshopStop(bool resumeAll,bool verified,string? mode,bool inQueue)=>
        resumeAll && verified && List && StopRequested && !Repeat && mode=="Lists" && !inQueue;

    // A logout can clear Processing while leaving the Lists IPC stop set.
    // Unlike an active-list resume, this may only clear a latch. It must
    // never restart a recipe, an endurance session or a paused list.
    internal bool CanReleaseIdleListStop(bool authorized,bool verifiedQueue,string? mode,string? craft,
        bool inactive,bool busy,bool blocked)=>
        authorized && verifiedQueue && !List && !Paused && !Repeat && StopRequested &&
        mode=="Lists" && craft=="IdleNormal" && inactive && !busy && !blocked;

    // This fallback never reactivates a list. It requires a Companion pause
    // witnessed on the original crafter, followed by an actual character switch.
    internal bool CanReplanWorkshop(ArtisanTask owned,bool confirmed,bool crossedLogin,bool keepPaused,
        bool sameCycle,bool sameSelection,bool queueMatches)=>
        owned==ArtisanTask.List && confirmed && crossedLogin && !keepPaused &&
        sameCycle && sameSelection && queueMatches && StopRequested && !List && !Repeat && !Paused;

    internal bool IdleAfterRelease=>!List && !Paused && !Repeat && !StopRequested;

    internal ArtisanRecipeExit RecipeExit(bool sameHandoff,bool verifiedWorkshop,string? state,bool crafting)
    {
        if(!List || !Paused || Repeat || !(sameHandoff && StopRequested || verifiedWorkshop))
            return ArtisanRecipeExit.Ignore;
        return state switch{
            "IdleBetween"=>ArtisanRecipeExit.LeaveCraft,
            "IdleNormal" when !crafting=>ArtisanRecipeExit.CloseLog,
            _=>ArtisanRecipeExit.Wait
        };
    }

    internal ArtisanStep After(ulong original,ulong current,bool workPending,bool safe,ArtisanTask owned,
        bool unchanged,bool crossedLogin,bool stoppedList=false)
    {
        if(original==0 || current!=original || workPending || !safe)return ArtisanStep.Wait;
        if(!StopRequested || owned==ArtisanTask.None || !unchanged || Repeat ||
            (owned==ArtisanTask.List ? (List?!Paused:!crossedLogin) : List))return ArtisanStep.KeepPaused;
        return stoppedList && owned==ArtisanTask.List?ArtisanStep.ReleaseStoppedList:ArtisanStep.Resume;
    }
}

// Resolve the live Artisan recipe and its enabled Quit operation as a pair.
// Artisan invalidates CanCancelQS after a successful click.
internal static class ArtisanQuickButton
{
    private const System.Reflection.BindingFlags Static=System.Reflection.BindingFlags.Static |
        System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic;

    internal static bool Press(Type? craft,Type? operations,Func<uint,bool> matches)
    {
        var quit=operations?.GetMethod("CloseQuickSynthWindow",Static,Type.EmptyTypes);
        if(quit?.ReturnType!=typeof(bool) || craft==null ||
            craft.GetProperty("CurState",Static)?.GetValue(null)?.ToString()!="QuickCraft" ||
            craft.GetField("CanCancelQS",Static)?.GetValue(null) is not true ||
            craft.GetProperty("CurRecipe",Static)?.GetValue(null) is not {} active ||
            active.GetType().GetProperty("RowId")?.GetValue(active) is not uint id ||
            id==0 || !matches(id))return false;
        return quit.Invoke(null,null) is true;
    }
}

internal sealed record ArtisanListMark(int Id,int Index,uint[] Sequence,(uint Id,int Quantity)[] Recipes)
{
    // If the Quick window opens after our pause, Artisan can already have
    // counted some of this run. Only accept that same contiguous recipe.
    internal bool QuickProgressTo(ArtisanListMark live,uint recipe,bool removeCrafted)
    {
        if(Id!=live.Id||Index<0||live.Index<Index||live.Index>=Sequence.Length||
            live.Index-Index>=99||recipe==0||Sequence[live.Index]!=recipe)return false;
        var expected=this;
        while(expected.Index<live.Index){
            if(expected.AfterQuickCraft(recipe,removeCrafted) is not {} next)return false;
            expected=next;
        }
        return expected.Matches(live);
    }

    // Quit can finish the one item already in progress. Artisan leaves the
    // expanded run intact and optionally consumes the first matching recipe row.
    internal ArtisanListMark? AfterQuickCraft(uint recipe,bool removeCrafted)
    {
        if(recipe==0 || Index<0 || Index>=Sequence.Length || Sequence[Index]!=recipe)return null;
        int row=Array.FindIndex(Recipes,x=>x.Id==recipe && x.Quantity>0);
        if(row<0)return null;
        if(!removeCrafted)return this with{Index=Index+1};
        var remaining=Recipes.ToList();
        if(Recipes[row].Quantity==1)remaining.RemoveAt(row);
        else remaining[row]=(recipe,Recipes[row].Quantity-1);
        return this with{Index=Index+1,Recipes=remaining.ToArray()};
    }

    // The final index lets Artisan finish cleaning up an exhausted list.
    internal bool Matches(ArtisanListMark other)=>Id==other.Id && Index==other.Index &&
        Index>=0 && Index<=Sequence.Length && Sequence.Length>0 &&
        Sequence.SequenceEqual(other.Sequence) && Recipes.SequenceEqual(other.Recipes);
}
