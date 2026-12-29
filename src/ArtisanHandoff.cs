namespace EquinoxCompanion;

internal enum ArtisanTask { None, List, Repeat }
internal enum ArtisanStep { Continue, Wait, Request, Resume, KeepPaused, ReleaseStoppedList }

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

    internal ArtisanStep After(ulong original,ulong current,bool workPending,bool safe,ArtisanTask owned,
        bool unchanged,bool crossedLogin,bool stoppedList=false)
    {
        if(original==0 || current!=original || workPending || !safe)return ArtisanStep.Wait;
        if(!StopRequested || owned==ArtisanTask.None || !unchanged || Repeat ||
            (owned==ArtisanTask.List ? (List?!Paused:!crossedLogin) : List))return ArtisanStep.KeepPaused;
        return stoppedList && owned==ArtisanTask.List?ArtisanStep.ReleaseStoppedList:ArtisanStep.Resume;
    }
}

internal sealed record ArtisanListMark(int Id,int Index,uint[] Sequence,(uint Id,int Quantity)[] Recipes)
{
    internal bool Matches(ArtisanListMark other)=>Id==other.Id && Index==other.Index &&
        Index>=0 && Index<Sequence.Length && Sequence.SequenceEqual(other.Sequence) && Recipes.SequenceEqual(other.Recipes);
}
