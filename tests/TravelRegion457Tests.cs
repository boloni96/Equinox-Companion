using System.Runtime.CompilerServices;
using EquinoxCompanion;
internal static class TravelRegion457Tests
{
    [ModuleInitializer] internal static void Run()
    {
        var allowed=new HashSet<(uint,uint)>{(1,1),(2,2),(3,3),(4,4),(1,4),(2,4),(3,4),(2,3),(3,2)};
        for(uint home=0;home<=5;home++)for(uint destination=0;destination<=5;destination++)
            if(NativeTravelPolicy.RegionReachable(home,destination)!=allowed.Contains((home,destination)))
                throw new Exception($"Incorrect regional travel eligibility {home} -> {destination}");
        // Exercise both home regions through the same lobby decision used by command and shopping travel.
        foreach (var (home, away, homeDc, awayDc, homeRegion, awayRegion) in new (uint,uint,uint,uint,uint,uint)[] {
            (101, 102, 10, 11, 2, 3), (102, 101, 11, 10, 3, 2)
        }) {
            if (NativeTravelPolicy.FromCharacterList(home, home, away, homeDc, homeDc, awayDc, false, homeRegion, homeRegion, awayRegion) != LoginTravelRoute.TransferDc ||
                NativeTravelPolicy.FromCharacterList(away, home, home, awayDc, homeDc, homeDc, false, awayRegion, homeRegion, homeRegion) != LoginTravelRoute.ReturnHome)
                throw new Exception("NA–Europe outbound or home-return route failed.");
        }
        if(!NativeTravelPolicy.RegionReachable(2,2)||!NativeTravelPolicy.RegionReachable(3,3))throw new Exception("Visitors must retain access to their home region.");
        Console.WriteLine("Regional preflight: NA–Europe transfers, Japan restrictions, Materia visits and home returns passed.");
    }
}
