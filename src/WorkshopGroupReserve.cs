using W=EquinoxCompanion.WeeklySparePlan;
using X=EquinoxCompanion.SubmarineExchange;

namespace EquinoxCompanion;
public sealed partial class Plugin
{
    // Only external demands pay for the home reserve. The home boats can
    // still consume it themselves, even between two unfinished craft runs.
    private Dictionary<uint,int> WorkshopHomeReserve(string fc)
    {
        if(string.IsNullOrEmpty(fc)||fc=="0")return [];
        var reserve=new Dictionary<uint,int>();
        foreach(var item in config.LocalVoyageSpares.GetValueOrDefault(fc)??[])reserve[item]=1;
        if(Handoff(fc) is not {Weekly:true,ShareParts:true})return reserve;
        var view=GetFleetView()??throw new InvalidOperationException("Wait for the home workshop records.");
        var subs=RosterSubs(view).Where(s=>s.Row.Fc==fc).OrderBy(s=>s.Boat.Slot).ToArray();
        if(subs.Length!=4 || !subs.All(s=>X.Valid(s.Parts)) || subs.Select(s=>s.Boat.Slot).Distinct().Count()!=4){
            // With no reliable workshop observation, don't promise the two
            // farming sets to another FC.
            var preference=LevelPreference(fc);
            var level=preference!=null && SubmarineLevelKits.Normal(preference)?
                preference:SubmarineLevelKits.ReuseBridge();
            foreach(var id in SubmarineProgression.GilKit().Concat(level)){
                uint item=WeeklyItem(id);
                reserve[item]=reserve.GetValueOrDefault(item)+2;
            }
            return reserve;
        }
        var target=subs.Select(s=>WorkshopTarget(fc,s.Boat)?.Parts??s.Parts).ToArray();
        var need=WorkshopHomeStock.Reserve(subs.Select(s=>s.Parts).ToArray(),LevelPreference(fc),target);
        for(ushort id=1;id<=40;id++)if(need[id]>0){
            uint item=WeeklyItem(id);
            reserve[item]=reserve.GetValueOrDefault(item)+need[id];
        }
        return reserve;
    }
}
