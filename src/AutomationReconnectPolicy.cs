namespace EquinoxCompanion;

internal enum ReconnectKind { None, Venture, Fleet, FleetTour, Workshop, Transfer, Travel, DailyOrders, Gathering, Crafting, ArtisanReturn }
internal enum ReconnectStep { Live, Grace, Login, Return, Recheck }

internal static class AutomationReconnectPolicy
{
    // A parent workflow retains ownership when it sends the player on a supply
    // trip or starts a child transfer. A visiting fleet can pre-empt a batch.
    internal static ReconnectKind Choose(bool venture,bool forWorkshop,bool fleet,bool tour,bool workshop,
        bool transfer,bool travel,bool daily,bool gathering,bool crafting,bool artisanReturn)
    {
        if(venture && !forWorkshop)return ReconnectKind.Venture;
        if(fleet)return ReconnectKind.Fleet;
        if(tour)return ReconnectKind.FleetTour;
        if(workshop)return ReconnectKind.Workshop;
        if(venture)return ReconnectKind.Venture;
        if(daily)return ReconnectKind.DailyOrders;
        if(artisanReturn)return ReconnectKind.ArtisanReturn;
        if(transfer)return ReconnectKind.Transfer;
        if(travel)return ReconnectKind.Travel;
        if(gathering)return ReconnectKind.Gathering;
        if(crafting)return ReconnectKind.Crafting;
        return ReconnectKind.None;
    }

    internal static bool KeepPin(ulong cid,ulong loaded,bool pairing,TimeSpan elapsed)=>
        pairing && cid!=0 && cid==loaded && elapsed>=TimeSpan.Zero && elapsed<TimeSpan.FromSeconds(8);
    internal static bool Following(bool active,bool moving,bool paused,bool busy,long generation,long original,
        string name,string expected,uint world,uint home)=>
        active && moving && !paused && !busy && generation>0 && generation==original &&
        world!=0 && world==home && !string.IsNullOrWhiteSpace(expected) && name==expected;
    internal static bool Grace(bool loaded,bool intentional,TimeSpan sinceSeen)=>
        !loaded && !intentional && sinceSeen>=TimeSpan.Zero && sinceSeen<TimeSpan.FromSeconds(8);
    internal static bool ValidTarget(ulong cid,uint home,ulong expected,uint world)=>
        cid!=0 && cid==expected && home!=0 && (world==0 || home==world);
    internal static bool CanRestore(bool loginDone,bool correctSlot,bool ready,bool changing,bool inventory)=>
        loginDone && correctSlot && ready && !changing && inventory;
    internal static bool ReturnToWorkshop(bool wasInside,bool nowInside,ReconnectKind kind,bool needsRoom)=>
        wasInside && !nowInside && needsRoom && kind is ReconnectKind.Transfer or ReconnectKind.Workshop or ReconnectKind.Crafting;
    internal static bool Subset(IEnumerable<(uint Recipe,int Crafts)> planned,IEnumerable<(uint Recipe,int Crafts)> remaining)
    {
        var limits=planned.GroupBy(s=>s.Recipe).ToDictionary(s=>s.Key,s=>s.Sum(x=>(long)x.Crafts));
        foreach(var (recipe,count) in remaining)
        {
            if(count<=0 || !limits.TryGetValue(recipe,out var max) || count>max)return false;
            limits[recipe]=max-count;
        }
        return true;
    }
    internal static bool SameOwner(object? owner,object? expected)=>
        owner!=null && ReferenceEquals(owner,expected);
}
