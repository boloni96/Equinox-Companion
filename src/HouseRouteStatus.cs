using System.Numerics;
using Dalamud.Bindings.ImGui;

namespace EquinoxCompanion;

public sealed partial class Plugin
{
    private static readonly Vector4 RouteWarningColor=new(1f,.76f,.28f,1f);
    private bool routeWarningsOnly;
    private HouseRouteBook? warningImportBook;
    private Task<HouseRouteReports>? warningImport;
    private string routeWarningStatus="";

    private void TrackHousePath(EstateTrip trip,bool selectingSaved=false)
    {
        bool indoor=trip.Stage==5;
        if(!selectingSaved && trip.Approach?.Indoor==indoor || !HouseRouteBook.UsesLeg(trip.Mode,indoor) ||
           trip.Destination is not {Apartment:false,Ward:>=1 and <=60,Plot:>=1 and <=60} ||
           trip.Stage==2 && trip.Door!=0 && trip.Entry==null || ActiveRoutes() is not {} book)return;
        trip.Approach=new(book,TrailKey(trip.Destination,indoor),indoor);
    }

    private void NoteHousePath(EstateTrip trip,string reason,bool fallback)
    {
        if(trip.Stage is not (1 or 2 or 5) || trip.Approach is not {} path || path.Indoor!=(trip.Stage==5))return;
        if(path.Report(ActiveRoutes(),reason,DateTimeOffset.UtcNow.ToUnixTimeSeconds(),fallback))SaveConfiguration();
    }

    private void ConfirmHousePath(EstateTrip trip,bool indoor)
    {
        if(trip.Approach is not {} path || path.Indoor!=indoor)return;
        if(trip.TriedPath && path.Confirm(ActiveRoutes()))SaveConfiguration();
        trip.TriedPath=false;
        trip.Approach=null;
    }

    private Address? TrailAddress(SharedHouse house)
    {
        if(house.Plot is <1 or >60 || house.Ward is <1 or >60 ||
           NativeHousingPolicy.District(house.District) is not {} district)return null;
        if(!trailWorlds.TryGetValue(house.World,out var world))
            trailWorlds[house.World]=world=(ushort)DataManager.GetExcelSheet<Lumina.Excel.Sheets.World>()
                .FirstOrDefault(w=>w.Name.ToString().Equals(house.World,StringComparison.OrdinalIgnoreCase)).RowId;
        return world==0?null:new Address(house.GameHouseId,world,(ushort)district.Territory,house.Ward,house.Plot,0,false,false);
    }

    private void DrawRouteWarningFilter(HouseRouteBook book,SharedRoster roster)
    {
        // Only scan the local Companion exports folder. Do not load archives
        // into the UI thread or share diagnostic information with Journal.
        if(warningImportBook!=book)
        {
            warningImportBook=book;
            routeWarningsOnly=false;
            routeWarningStatus="";
        }
        if(!book.ImportedWarnings && roster.People.Any(p=>p.Characters.Length>0))
        {
            var stamp=DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            if(warningImport==null)
            {
                string folder=Path.Combine(Pi.GetPluginConfigDirectory(),"exports");
                warningImport=Task.Run(()=>HouseRouteReportReader.Read(folder,stamp));
            }
            if(warningImport.IsCompleted)
            {
                var reports=warningImport.IsCompletedSuccessfully?warningImport.Result:null;
                _=warningImport.Exception;
                warningImport=null;
                var history=config.VentureBooks.GetValueOrDefault(MarketHistorySharing.Hash(config.PairingKey))?.History??[];
                if(book.ImportWarnings(roster.People.SelectMany(p=>p.Characters).ToArray(),
                    history.Concat(reports?.History??[]),stamp,h=>TrailAddress(h) is {} a?TrailKey(a,false):null,reports?.Entries,reports?.Recovered))
                    SaveConfiguration();
                routeWarningStatus=reports==null?"Could not read local reports. Used activity history.":
                    $"Checked {reports.Files} local reports and recent Auto Ventures activity.";
            }
        }
        ImGui.Checkbox("Warnings only",ref routeWarningsOnly);
        SameLineIfFits(125);
        if(warningImport is {IsCompleted:false})ImGui.TextDisabled("Checking older reports…");
        else if(book.Warnings.Count>0)ImGui.TextColored(RouteWarningColor,book.Warnings.Count==1?"! 1 route warning":$"! {book.Warnings.Count} route warnings");
        else ImGui.TextDisabled("No route warnings");
        if(ImGui.IsItemHovered())ImGui.SetTooltip("Amber marks a fallback or failed walk. Red means a recording is missing.\n"+
            "Warnings are local to this client. Recording the affected leg or completing it cleanly clears its warning.\n"+routeWarningStatus);
    }

    private static string RouteFlag(HouseRouteBook book,Address plot)=>
        (book.Warnings.ContainsKey(TrailKey(plot,false)),book.Warnings.ContainsKey(TrailKey(plot,true))) switch
        {
            (true,true)=>"! Both · ", (true,false)=>"! Door · ", (false,true)=>"! Workshop · ", _=>""
        };

    private static string WarningText(HouseRouteWarning note)
    {
        string time=DisplayTime.Local(DateTimeOffset.FromUnixTimeSeconds(note.At));
        string source=note.Fallback?"Fallback":note.Historical?"Past visit":"Walk failed";
        return $"{source} · {note.Reason}\n{time}"+(note.Count>1?$" · {note.Count} visits":"");
    }

    private static void RouteWarningTip(HouseRouteBook book,Address plot)
    {
        ImGui.BeginTooltip();
        foreach(bool indoor in new[]{false,true})
            if(book.Warnings.TryGetValue(TrailKey(plot,indoor),out var note))
            {
                ImGui.TextColored(RouteWarningColor,indoor?"Inside → Workshop":"Plot → Door");
                ImGui.TextUnformatted(WarningText(note));
            }
        ImGui.EndTooltip();
    }

    private void DrawHousePathWarning(HouseRouteBook book,string key,bool saved)
    {
        if(!book.Warnings.TryGetValue(key,out var note))return;
        ImGui.TextColored(RouteWarningColor,saved?"! Check saved route":"! Record this route");
        SameLineIfFits(ButtonWidth("Dismiss"));
        if(ImGui.SmallButton("Dismiss")){book.ClearWarning(key);SaveConfiguration();}
        if(ImGui.IsItemHovered())ImGui.SetTooltip("Clear this warning on this client. Keep saved routes.");
        ImGui.TextWrapped(WarningText(note));
    }
}
