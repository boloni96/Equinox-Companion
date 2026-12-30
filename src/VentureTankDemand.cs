using Lumina.Excel.Sheets;

namespace EquinoxCompanion;

public sealed partial class Plugin
{
    private readonly Dictionary<string,(double Daily,int Ships,int Unknown)> ventureTankByFc=[];
    private (double Daily,int Ships,int Unknown) ventureTankTotal;
    private long ventureTankRefresh;
    private int ventureTankRevision;
    private string? ventureTankPairing;

    // Repeat each enabled ship's last recorded route with its recorded build.
    // This is a steady-state replacement rate with no idle time, independent
    // of how many tanks are currently in bags or available for withdrawal.
    private (double Daily,int Ships,int Unknown) VentureTankDemand(string fc,bool all)
    {
        long now=Environment.TickCount64;
        if(now>=ventureTankRefresh || ventureTankRevision!=rosterRevision || ventureTankPairing!=config.PairingKey)
        {
            var view=GetFleetView();
            if(view==null || submarineDisplayCache.Busy)return default;
            var paired=(view.Roster?.People??[]).SelectMany(p=>p.Characters)
                .Where(c=>c.FcMember!=false && c.FcId!="" && c.FcId!="0").Select(c=>c.FcId).ToHashSet();
            var ports=DataManager.GetExcelSheet<SubmarineExploration>().Where(p=>p.StartingPoint)
                .GroupBy(p=>p.Map.RowId).ToDictionary(g=>g.Key,g=>g.First());
            ventureTankByFc.Clear();
            ventureTankTotal=default;
            foreach(var row in BuildFleetTimers(view,DateTimeOffset.UtcNow.ToUnixTimeSeconds()).DistinctBy(r=>(r.Fc,r.Name)))
            {
                string mode=Order(row.Fc,row.Name);
                if(mode=="Off" || string.IsNullOrWhiteSpace(mode))continue;
                double daily;
                try{daily=RecordedTankRate(view.Index,row,ports);}
                catch(Exception){daily=0;} // An unreadable ship is unknown, never a free voyage.
                var total=ventureTankByFc.GetValueOrDefault(row.Fc);
                if(daily>0){total.Daily+=daily;total.Ships++;}
                else total.Unknown++;
                ventureTankByFc[row.Fc]=total;
            }
            foreach(var (id,total) in ventureTankByFc)
            {
                if(view.Roster!=null && !paired.Contains(id))continue;
                ventureTankTotal.Daily+=total.Daily;
                ventureTankTotal.Ships+=total.Ships;
                ventureTankTotal.Unknown+=total.Unknown;
            }
            ventureTankPairing=config.PairingKey;
            ventureTankRevision=rosterRevision;
            ventureTankRefresh=now+45_000;
        }
        return all?ventureTankTotal:ventureTankByFc.GetValueOrDefault(fc);
    }

    private double RecordedTankRate(SubmarineDisplayIndex index,FleetTimerRow row,
        Dictionary<uint,SubmarineExploration> ports)
    {
        var observed=index.Direct.GetValueOrDefault(row.Fc)?.Submarines.FirstOrDefault(s=>s.Name==row.Name);
        var (saved,newer,rank)=index.VesselForReturn(row.Fc,row.Name,row.Return,observed);
        var live=observed?.ReturnTime==row.Return?observed:null;
        uint[] route=newer ? saved?.Route.Where(id=>id!=0).Select(id=>(uint)id).ToArray()??[] :
            live?.Route.Where(id=>id!=0).Select(id=>(uint)id).ToArray()??[];
        if(rank<=0 || !DataManager.GetExcelSheet<SubmarineRank>().TryGetRow((uint)rank,out _) ||
            route.Length is <1 or >5 || !AvailableRoute(route,rank,_=>true))return 0;
        var parts=RecordedParts(live,saved,newer);
        if(parts.Any(id=>id==0 || !DataManager.GetExcelSheet<SubmarinePart>().TryGetRow(id,out _)))return 0;
        var speed=FleetStats((uint)rank,parts).Speed;
        if(speed<=0 || !ports.TryGetValue(Sector(route[0]).Map.RowId,out var prior))return 0;
        // Use the planner's trip duration, retaining the actual stop order.
        int seconds=43_200,tanks=0;
        foreach(var id in route)
        {
            var stop=Sector(id);
            if(stop.CeruleumTankReq<=0)return 0;
            seconds+=FleetLeg(prior,stop,speed).Seconds+(int)(stop.SurveyDurationmin*4200d/speed);
            tanks+=(int)stop.CeruleumTankReq;
            prior=stop;
        }
        return tanks*86_400d/seconds;
    }
}
