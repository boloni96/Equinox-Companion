namespace EquinoxCompanion;

public sealed partial class Plugin
{
    internal enum VStage { Prepare, Switch, Locate, Travel, Walk, Open, List, Posting, Select, Menu, Report, Category, Supply, Explore, Ask, Verify, Close, Leave, Merge, Saddle, Pack, Entrust, Supplies, Gear, Unlock, WaitFleet, Wardrobe, ReadGcTimers, ParkGc }
    internal enum SupplyAction { Normal, Scan, Prepare, Shop, Restock, Delivery, Post, Cleanup, StoreOther, GcRequests }
    internal enum SupplyPhase { Reach, Open, List, Reward, Delivered, Shop, Amount, Exchange, Confirm, Purchased, Exit, StarterShop, StarterReceipt }

    internal enum GcParkingStep { Wait, Arrived, Teleport, Unavailable }
    // Hall, private chambers and workshop can have different room or house
    // IDs. Match the live estate coordinates instead. Null means still loading.
    internal static bool? GcAtFcInterior(Address owned,Address? inside,uint world)
    {
        if(inside==null || world==0 || inside.WorldId==0 || inside.TerritoryTypeId==0)return null;
        return !owned.Apartment && !inside.Apartment && owned.WorldId==world && inside.WorldId==world &&
            owned.TerritoryTypeId==inside.TerritoryTypeId && owned.Ward is >=1 and <=30 &&
            owned.Plot is >=1 and <=60 && owned.Ward==inside.Ward && owned.Plot==inside.Plot;
    }

    // Unknown during a load is not permission to teleport. Once an attempt
    // finishes, require a positive location check and never pay a second time.
    internal static GcParkingStep GcParkingDecision(bool? atEstate,bool attempted,bool? available)=>
        atEstate==true ? GcParkingStep.Arrived :
        atEstate==null ? GcParkingStep.Wait :
        attempted || available==false ? GcParkingStep.Unavailable :
        available==true ? GcParkingStep.Teleport : GcParkingStep.Wait;

    // Navigation is released while steering. The same leg must still be
    // eligible on the tick that resumes it, even though Walking is now false.
    internal static bool CanGuideVentureLeg(VStage stage,SupplyAction action,SupplyPhase? phase,
        bool shard,bool walking,bool paused) => (walking || paused) && (stage switch
    {
        VStage.Walk => action==SupplyAction.Normal,
        VStage.Supplies => phase==SupplyPhase.Reach && !shard &&
            action is SupplyAction.Normal or SupplyAction.Restock or SupplyAction.Delivery,
        _ => false
    });

    internal static bool OwnsVentureLeg(string? walkRun,string navigationRun,ulong owner,ulong character)=>
        !string.IsNullOrEmpty(walkRun) && walkRun==navigationRun && owner!=0 && owner==character;
}
