namespace EquinoxCompanion;

internal sealed record WorkshopGear(int Slot,uint Job,int Level,int ItemLevel,bool HasTool);
internal enum WorkshopGearStep { Wait, Ready, Stop }

internal static class WorkshopCrafterPolicy
{
    internal static bool Crafting(uint job)=>job is >=8 and <=15;

    internal static int UniqueOption(IReadOnlyList<string> choices,string option)
    {
        int found=-1;
        for(int i=0;i<choices.Count;i++)
        {
            if(choices[i]!=option)continue;
            if(found>=0)return -1;
            found=i;
        }
        return found;
    }

    internal static WorkshopGear? Choose(IEnumerable<WorkshopGear> sets)=>sets
        .Where(s=>s.Slot>=0 && Crafting(s.Job) && s.Level>0 && s.HasTool)
        .OrderByDescending(s=>s.Level).ThenByDescending(s=>s.Job==8)
        .ThenByDescending(s=>s.ItemLevel).ThenBy(s=>s.Slot).FirstOrDefault();

    // The gearset request can return before the character changes. Require
    // both loaded job readings to agree after the change has settled.
    internal static WorkshopGearStep Verify(uint requested,uint actor,uint state,TimeSpan elapsed)
    {
        if(!Crafting(requested) || elapsed<TimeSpan.Zero)return WorkshopGearStep.Stop;
        if(elapsed>=TimeSpan.FromMilliseconds(750) && requested==actor && actor==state)
            return WorkshopGearStep.Ready;
        return elapsed>=TimeSpan.FromSeconds(8)?WorkshopGearStep.Stop:WorkshopGearStep.Wait;
    }
}
