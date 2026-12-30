namespace EquinoxCompanion;

public sealed partial class Plugin
{
    internal enum VStage { Prepare, Switch, Locate, Travel, Walk, Open, List, Posting, Select, Menu, Report, Category, Supply, Explore, Ask, Verify, Close, Leave, Merge, Saddle, Pack, Entrust, Supplies, Gear, Unlock, WaitFleet, Wardrobe, ReadGcTimers }
    internal enum SupplyAction { Normal, Scan, Prepare, Shop, Restock, Delivery, Post, Cleanup, StoreOther, GcRequests }
    internal enum SupplyPhase { Reach, Open, List, Reward, Delivered, Shop, Amount, Exchange, Confirm, Purchased, Exit, StarterShop, StarterReceipt }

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
