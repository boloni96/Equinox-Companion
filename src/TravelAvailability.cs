using System.Net.Http;
using Dalamud.Bindings.ImGui;

namespace EquinoxCompanion;

public sealed partial class Plugin
{
    private readonly HttpClient availabilityClient=new(){Timeout=TimeSpan.FromSeconds(12)};
    private Task<WorldAvailability>? availabilityRequest;
    private DateTimeOffset nextAvailability;
    private WorldAvailability? availability;
    private MaintenanceNotice[] travelNotices=[];
    private DateTimeOffset checkedTravelNotices;
    private void UpdateTravelAvailability(DateTimeOffset now)
    {
        if(availabilityRequest?.IsCompleted==true)
        {
            if(availabilityRequest.IsCompletedSuccessfully)
            {
                availability=availabilityRequest.Result;
                // Refresh before this snapshot expires, even when it arrived almost stale.
                var remaining=availability.Updated.AddMinutes(3)-now;
                nextAvailability=now.AddSeconds(Math.Clamp(remaining.TotalSeconds-20,5,60));
            }
            else
            {
                _=availabilityRequest.Exception;
                nextAvailability=now.AddSeconds(8);
            }
            availabilityRequest=null;
        }
        if(availabilityRequest!=null||now<nextAvailability)return;
        availabilityRequest=WorldAvailability.Read(availabilityClient,maintenanceStop.Token);
    }
    private string WorldStatusWait(DateTimeOffset now)=>availabilityRequest!=null
        ?"Checking current World status…"
        :$"Waiting for fresh World status · retry in {Math.Max(1,(int)Math.Ceiling((nextAvailability-now).TotalSeconds))}s";
    private bool HasRecentWorldStatus(DateTimeOffset now)=>availability?.IsFresh(now)==true;
    private static string AutomationRegion(int id)=>id switch {1=>"Japan",2=>"North America",3=>"Europe",4=>"Oceania",_=>""};

    private string? WorldRestriction(string world)=>WorldRestriction(world,null);
    private string? WorldRestriction(string world,AssignedLogin? login,NativeWorldTrip? trip=null)
    {
        EnsureBidWorlds();
        var row=bidWorlds!.FirstOrDefault(w=>string.Equals(w.Name,world,StringComparison.OrdinalIgnoreCase));
        if(row.Id==0)return "Unknown destination World: "+world;
        foreach(var scope in new[]{row.Name,row.Dc,AutomationRegion(row.Region)})
            if(config.ExcludedTravelScopes.Contains(scope))return $"{row.Name} is excluded from automation ({scope}).";
        var now=DateTimeOffset.UtcNow;
        if(travelNotices.Any(n=>n.Start<=now&&n.Scheduled(now)&&n.Relevant(row.Name,row.Dc)))return row.Name+" is within its scheduled maintenance window.";
        var status=availability;
        if(fleetTour is {} tour)
            status=tour.WorldStatus=WorldAvailability.ForTour(tour.WorldStatus,status,now);
        else if(login!=null)
            status=login.VerifiedWorldStatus=WorldAvailability.ForLogin(login.VerifiedWorldStatus,status,now,login.Deadline);
        else if(trip!=null)
            status=trip.VerifiedWorldStatus=WorldAvailability.ForLogin(trip.VerifiedWorldStatus,status,now,trip.Deadline);
        else if(status?.IsFresh(now)!=true)status=null;
        if(status==null)return "Waiting for current World status before travelling to "+row.Name+".";
        return status.Worlds.GetValueOrDefault(row.Name)?null:row.Name+" is offline or its availability is unconfirmed.";
    }
    private string? LoginRestriction(SharedCharacter target)
    {
        var reason=WorldRestriction(target.World);
        if(reason!=null)return reason;
        var visiting=LastObservedLoginWorld(target);
        return string.IsNullOrEmpty(visiting)||visiting==target.World?null:WorldRestriction(visiting);
    }
    private string? WorkshopReturnRestriction(string home,string? visiting)
    {
        var restriction=WorldRestriction(home);
        if(restriction!=null || string.IsNullOrWhiteSpace(visiting) || visiting.Equals(home,StringComparison.OrdinalIgnoreCase))return restriction;
        restriction=WorldRestriction(visiting);
        if(restriction!=null)return restriction;
        var source=bidWorlds!.First(w=>w.Name.Equals(visiting,StringComparison.OrdinalIgnoreCase));
        var destination=bidWorlds!.First(w=>w.Name.Equals(home,StringComparison.OrdinalIgnoreCase));
        return UsesWorldVisit(source.Id,destination.Id)?null:DcTravelRestriction();
    }
    private string? TripRestriction(NativeWorldTrip trip)
    {
        // Capture a fresh check before departure, including character-list travel.
        // A refresh gap must not orphan a transfer between the game and login.
        var reason=WorldRestriction(WorldName(trip.Destination)??"",null,trip);
        if(reason==null&&trip.Leg!=trip.Destination)reason=WorldRestriction(WorldName(trip.Leg)??"",null,trip);
        if(reason!=null || UsesWorldVisit(trip.Source,trip.Leg) && UsesWorldVisit(trip.Leg,trip.Destination))return reason;
        return DcTravelRestriction();
    }
    private string? DcTravelRestriction()
    {
        var now=DateTimeOffset.UtcNow;
        if(travelNotices.Any(n=>!n.Completed&&n.TravelSuspensionStart<=now&&now<n.End))return "Data Center Travel is suspended by the official maintenance notice.";
        return checkedTravelNotices<now.AddMinutes(-30)?"Waiting for a current Data Center Travel maintenance check.":null;
    }
    private void DrawTravelExclusions()
    {
        if(!ImGui.TreeNode("World and data center exclusions"))return;
        ImGui.TextWrapped("Checked destinations stay excluded until cleared.");
        SameLineIfFits(32);
        WorkshopInfoHint("Exclude a region, data center or individual World. Companion automatically skips offline Worlds.");
        EnsureBidWorlds();
        foreach(var region in bidWorlds!.GroupBy(w=>w.Region).OrderBy(g=>g.Key))
        {
            string label=AutomationRegion(region.Key); Toggle(label);
            if(!ImGui.TreeNode("Data centers##"+label))continue;
            foreach(var dc in region.GroupBy(w=>w.Dc).OrderBy(g=>g.Key))
            {
                Toggle(dc.Key);
                if(!ImGui.TreeNode("Worlds##"+dc.Key))continue;
                foreach(var w in dc)Toggle(w.Name);
                ImGui.TreePop();
            }
            ImGui.TreePop();
        }
        ImGui.TreePop();
        void Toggle(string name)
        {
            bool excluded=config.ExcludedTravelScopes.Contains(name);
            if(!ImGui.Checkbox(name,ref excluded))return;
            if(excluded)config.ExcludedTravelScopes.Add(name);else config.ExcludedTravelScopes.Remove(name);
            SaveConfiguration();
        }
    }
}
