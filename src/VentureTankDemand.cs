using Lumina.Excel.Sheets;
using static EquinoxCompanion.VentureFuelPolicy;
using V=EquinoxCompanion.SubmarineVoyagePolicy;

namespace EquinoxCompanion;

public sealed partial class Plugin
{
    private BackgroundDisplayProjection<TankForecast> ventureTankCache=new(keepVisibleDuringRefresh:true);
    private string? ventureTankPairing;
    private bool VentureTankDemandPending=>submarineDisplayCache.Busy || ventureTankCache.Busy;

    // Compute the entire fleet together so changing the budget scope is just a lookup.
    // Results assume continuous dispatches, independent of available fuel or storage.
    private (double Daily,int Ships,int Unknown,int Estimated) VentureTankDemand(string fc,bool all)
    {
        if(ventureTankPairing!=config.PairingKey)
        {
            ventureTankPairing=config.PairingKey;
            ventureTankCache=new(keepVisibleDuringRefresh:true);
        }
        var view=GetFleetView();
        if(view==null)return default;
        var forecast=ventureTankCache.Get(this,$"{rosterRevision}:{Environment.TickCount64/45_000}",
            ()=>CaptureTankForecast(view));
        if(forecast==null)return default;
        return all?forecast.Total:forecast.ByFc.GetValueOrDefault(fc);
    }

    private Func<TankForecast> CaptureTankForecast(FleetView view)
    {
        var tables=CaptureRankTables();
        var fuel=DataManager.GetExcelSheet<SubmarineExploration>().Where(s=>s.CeruleumTankReq>0)
            .ToDictionary(s=>s.RowId,s=>(int)s.CeruleumTankReq);
        var ships=RosterSubs(view).DistinctBy(s=>s.Key).Select(s=>
        {
            var direct=s.Observed?.Route.Where(i=>i>0).Select(i=>(uint)i).ToArray()??[];
            var cached=s.Saved?.Route.Where(i=>i>0).Select(i=>(uint)i).ToArray()??[];
            bool freshDirect=direct.Length>0 && s.Observed is {} live && live.ReturnTime==s.Row.Return && live.Rank==s.Boat.Rank;
            bool freshSaved=cached.Length>0 && s.Saved is {} saved && saved.ReturnTime==s.Row.Return && saved.Rank==s.Boat.Rank;
            bool useSaved=freshSaved && (s.CachedFirst || !freshDirect) ||
                !freshDirect && !freshSaved && (s.CachedFirst || direct.Length==0);
            int slots=view.Index.RegistrationSlots(s.Row.Fc).Slots;
            byte milestone=slots is >=1 and <=3?V.SlotSectors[slots-1]:(byte)0;
            return new TankVessel(s.Row.Fc,s.Boat,s.Parts.ToArray(),s.Effective,ResolveVoyagePlan(s.Effective).ToArray(),
                V.ForecastSectors([],s.Sectors),milestone,useSaved?cached:direct,useSaved?direct:cached,freshDirect || freshSaved);
        }).ToArray();
        var input=new VentureFuelPolicy.Tables(tables.Levels,tables.Chart,fuel);
        return ()=>VentureFuelPolicy.Compute(input,ships);
    }
}
