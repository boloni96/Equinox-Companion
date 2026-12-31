using FFXIVClientStructs.FFXIV.Client.Game;
using K=EquinoxCompanion.SubmarineKits;

namespace EquinoxCompanion;

public sealed partial class Plugin
{
    private sealed class RegistrationPickup(int cost)
    {
        internal readonly int Cost=cost;
        internal readonly List<ChestStack> Stock=[];
        internal bool Scanning=true;
        internal int Mask=-1,Read,Expected;
        internal DateTimeOffset Changed;

        // The access bits can still be zero on the first frame of an open chest.
        internal bool Ready(int mask,DateTimeOffset now)
        {
            if(Mask!=mask){Mask=mask;Changed=now;return false;}
            return now-Changed>=TimeSpan.FromMilliseconds(mask==0?3500:750);
        }
    }

    private bool RegistrationPickupAllowed(FleetRun run)=>
        RegistrationVisit && config.AutoRegisterSubmarines && config.RestockSubmarinesFromChest &&
        run.Only==null && !run.RegistrationBlocked && Player.IsLoaded && Player.ContentId==run.Owner &&
        CurrentSharedCharacter() is {} actor && actor.FcId==run.Fc && actor.FcMember!=false &&
        FleetOperator(actor).Registration && OwnFleetWorkshop();

    // Called only after the live registration offer matched the workshop's count.
    // The game may disable the entry until the supplies are actually in bags.
    private bool BeginRegistrationPickup(FleetRun run,int cost,DateTimeOffset now,out string? skipped)
    {
        skipped=null;
        if(!RegistrationPickupAllowed(run) || run.Depositing || run.SpareTrip!=null ||
            run.Upgrades!=null || !run.RegistrationChestChecks.Add(cost))return false;
        var known=KnownUpgradeParts(run,now);
        if(known!=null)
        {
            if(known.Mask==0){skipped="No FC chest withdrawal access · no trip";return false;}
            var missing=known.RegistrationShortage(cost,CanReuseRegistrationBridge(run,cost,now),
                item=>RetrievalHeld(item,RetrievalQuality.NqOnly),fleetPartItems.Value);
            if(missing.Count>0)
            {
                skipped=$"No trip · slot {(cost+1)/2} · bags and {known.Tabs} saved FC tab(s) short · "+
                    string.Join(", ",missing.Select(e=>e.Key==K.Credit?$"{e.Value} Dive Credit(s)":KitPart(e.Key)));
                return false;
            }
        }
        run.RegistrationTrip=new(cost);
        run.RestockGoals=K.RegistrationGoals(cost);
        run.Step=FleetStep.Restock;
        run.Deadline=now.AddMinutes(5);
        fleetMessage=$"Checking FC chest · registration slot {(cost+1)/2} · SSSS + {cost} Dive Credit(s)";
        LogVoyage("",fleetMessage+(known==null?" · stock or access needs verification":" · verifying possible pickup"));
        return true;
    }

    private unsafe bool CanReuseRegistrationBridge(FleetRun run,int cost,DateTimeOffset now)
    {
        if(!config.AutoUpgradeSharkBridge || cost<3 || RetrievalHeld(K.Unkiu)==0 ||
            RetrievalHeld(K.Shark)!=0 || !RegistrationPickupAllowed(run))return false;
        foreach(ref var s in HousingManager.Instance()->WorkshopTerritory->Submersible.Data){
            if(s.RegisterTime==0 || s.ReturnTime>now.ToUnixTimeSeconds() || !BridgeFits(s.RankId) ||
                !K.AllShark(s.HullId,s.SternId,s.BowId,s.BridgeId))continue;
            if(Order(run.Fc,s.NameString)!="Off" && !run.Attempted.Contains(s.NameString))return true;
        }
        return false;
    }

    private void StartRegistrationWithdrawal(FleetRun run,RegistrationPickup pickup,DateTimeOffset now)
    {
        if(!RegistrationPickupAllowed(run) || !FleetBagsLoaded()){
            StopChest("Registration changed · no withdrawal");return;
        }
        run.Jobs.Parts.Finish(now,pickup.Read,pickup.Stock.Select(s=>s.Item),WeeklyItem);
        if(pickup.Read==0){StopChest("No accessible registration tabs finished loading");return;}
        var bags=FrameBags();
        var goals=K.RegistrationGoals(pickup.Cost);
        if(CanReuseRegistrationBridge(run,pickup.Cost,now) &&
            (CanSupplyUpgrade(pickup.Cost) || !pickup.Stock.Any(s=>!s.Hq && s.Item==K.Shark))){
            goals=K.RegistrationGoals(pickup.Cost,true);
            goals[K.Unkiu]=1;
        }
        int room=bags.Count(s=>s.Item==0);
        int missingParts=goals.Keys.Count(id=>id!=K.Credit && !bags.Any(s=>s.Item==id && !s.Hq));
        int creditSlot=bags.Where(s=>s.Item==K.Credit && !s.Hq).Sum(s=>s.Limit)<pickup.Cost?1:0;
        SubmarinePartCopies.PreferBound(goals,goals,bags,pickup.Stock,room-missingParts-creditSlot);
        if(!K.CanCollect(goals,pickup.Stock,bags,out var pages,out var missing)){
            StopChest(missing.Count==0?"Not enough bag space for the full registration kit":
                "Short in bags and accessible FC tabs · "+string.Join(", ",missing.Select(pair=>
                    pair.Key==K.Credit?$"{pair.Value} Dive Credit(s)":KitPart(pair.Key))));
            return;
        }
        if(pages.Length==0){StopChest("Registration supplies already in bags");return;}
        pickup.Scanning=false;
        chestGoals=new(goals);run.RestockGoals=new(goals);
        BeginPartWithdrawal(run,pickup.Stock,bags,now);
    }

    private void FinishRegistrationPickup(FleetRun run,RegistrationPickup pickup,DateTimeOffset now,string reason)
    {
        ReleaseFleetChest(run);
        run.RegistrationTrip=null;
        run.RestockGoals=[];
        kitRefresh=default;
        bool ready=FleetBagsLoaded() && !StorageOperationsPending() &&
            (MissingRegistrationSupplies(pickup.Cost)==null || CanSupplyUpgrade(pickup.Cost));
        if(!ready)run.RegistrationBlocked=true;
        var label=ready?"Registration kit verified":"Skipped registration";
        string coverage=pickup.Expected>0?$"{pickup.Read}/{pickup.Expected} accessible tabs read":"No accessible tabs read";
        LogVoyage("",$"{label} · slot {(pickup.Cost+1)/2} · FC chest · {coverage} · {reason}");
        run.Step=FleetStep.Panel;run.Deadline=now.AddSeconds(50);
        fleetNext=now.AddSeconds(1);
        fleetMessage="Returning to the voyage control panel";
    }
}
