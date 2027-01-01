using System.Numerics;
using Dalamud.Game.ClientState.Conditions;
using FFXIVClientStructs.FFXIV.Client.UI.Info;

namespace EquinoxCompanion;

public sealed partial class Plugin
{
    // This visit owns no inventory operations. Only the caller may decide
    // whether to purchase anything after re-reading the resulting snapshots.
    private sealed class MaterialChestVisit(ulong owner,ulong company,uint world,uint[] pages,DateTimeOffset now)
    {
        internal readonly ulong Owner=owner,Company=company;
        internal readonly uint World=world;
        internal readonly uint[] Pages=pages.Distinct().ToArray();
        internal readonly DateTimeOffset Started=now;
        internal string Status="Checking FC chest access";
        internal readonly ChestSnapshotGate Gate=new();
        internal EstateTrip? Trip;
        internal ulong Target;
        internal uint Territory;
        internal bool Walking,Closing;
        internal int Requests,Index;
        internal nint Addon;
        internal DateTimeOffset Next,Requested,Deadline;
    }

    private unsafe bool MaterialChestOwner(MaterialChestVisit visit)
    {
        if(!Player.IsLoaded || Player.ContentId!=visit.Owner || Player.CurrentWorld.RowId!=visit.World ||
            Player.HomeWorld.RowId!=visit.World || CurrentSharedCharacter() is not {} actor ||
            actor.ContentId!=visit.Owner.ToString() || actor.FcMember==false || actor.FcId!=visit.Company.ToString())
            return false;
        var fc=InfoProxyFreeCompany.Instance();
        return fc!=null && fc->Id==visit.Company && fc->HomeWorldId==visit.World;
    }

    private bool MaterialChestStorageBusy() => chestRunning || localStorageRunning || organizeRunning ||
        retrievalRun.Running || sellerRun.Running || TraderRunning || retainerGilRunning ||
        gearRouting || armoireRunning || craftingWithdrawalPending || ActiveSynthesis();

    private bool MaterialChestWalking(MaterialChestVisit visit) => visit.Walking &&
        independentCharacter==visit.Owner && independentTerritory==visit.Territory &&
        independentInteractionTarget==visit.Target;

    private unsafe void CancelMaterialChestVisit(MaterialChestVisit visit)
    {
        if(visit.Trip!=null && ReferenceEquals(visit.Trip,estateTrip))
            StopEstateTravel("FC chest check cancelled");
        if(MaterialChestWalking(visit))StopIndependentWalk("FC chest check cancelled");
        visit.Walking=false;
        if(visit.Closing || visit.Addon==0 || Conditions[ConditionFlag.LoggingOut] ||
            Conditions[ConditionFlag.BetweenAreas] || Conditions[ConditionFlag.BetweenAreas51] ||
            !MaterialChestOwner(visit) || Client.TerritoryType!=visit.Territory ||
            MaterialChestStorageBusy() || VentureWindows.Any(name=>VisibleFollowAddon(name)) ||
            !ReadyCompanyChestControls(out var company,out var addon,out _) ||
            company!=visit.Company || (nint)addon!=visit.Addon)return;
        visit.Closing=true;
        CloseSellerAddon("FreeCompanyChest");
    }

    private unsafe bool TickMaterialChestVisit(MaterialChestVisit visit,DateTimeOffset now)
    {
        if(visit.Owner==0 || visit.Company==0 || visit.World==0 || visit.Pages.Length==0 ||
            visit.Pages.Any(p=>p is <20000 or >20004))
            throw new InvalidOperationException("Invalid FC chest owner or item tab.");
        if(now-visit.Started>=TimeSpan.FromMinutes(6) || visit.Deadline!=default && now>=visit.Deadline)
            throw new InvalidOperationException("FC chest check timed out · "+visit.Status);
        if(now<visit.Next)return false;
        visit.Next=now.AddMilliseconds(200);
        if(Conditions[ConditionFlag.LoggingOut] || Player.IsLoaded && Player.ContentId!=visit.Owner)
            throw new InvalidOperationException("Character changed during the FC chest check.");
        if(Conditions[ConditionFlag.BetweenAreas] || Conditions[ConditionFlag.BetweenAreas51] || !Player.IsLoaded)
        {
            visit.Gate.Reset();
            visit.Status="Waiting for the FC chest area to load";
            return false;
        }
        if(!MaterialChestOwner(visit))
            throw new InvalidOperationException("Could not verify your character, home world and live FC for the chest check.");
        if(MaterialChestStorageBusy() || Conditions[ConditionFlag.InCombat] || Conditions[ConditionFlag.BoundByDuty])
            throw new InvalidOperationException("Another activity interrupted the FC chest check.");
        if(visit.Trip!=null && ReferenceEquals(visit.Trip,estateTrip))
        {
            visit.Status="FC chest · "+estateTravelStatus;
            return false;
        }
        if(estateTrip!=null || !MaterialChestWalking(visit) && WorkflowTravelActive())
            throw new InvalidOperationException("Another trip interrupted the FC chest check.");
        if(VentureWindows.Any(name=>VisibleFollowAddon(name)))
            throw new InvalidOperationException("An open dialog interrupted the FC chest check.");

        var addon=SellerAddon("FreeCompanyChest");
        if(visit.Closing)
        {
            if(addon!=null || StorageOperationsPending() || WorkflowTransitionBusy(now))return false;
            visit.Status="FC chest checked · rechecking material needs";
            return true;
        }
        if(addon==null)
        {
            if(visit.Addon!=0)throw new InvalidOperationException("FC chest closed before all requested tabs were checked.");
            ApproachMaterialChest(visit,now);
            return false;
        }
        if(visit.Requests==0 || Client.TerritoryType!=visit.Territory ||
            visit.Addon!=0 && visit.Addon!=(nint)addon)
            throw new InvalidOperationException("Another FC chest window is open. Close it before starting the check.");
        if(visit.Addon==0)
        {
            visit.Addon=(nint)addon;
            visit.Deadline=now.AddSeconds(20);
            chestTabRetryAt=chestTabMissingSince=default;
        }
        visit.Status="Waiting for FC chest controls";
        if(!ReadyCompanyChestControls(out var company,out _,out _))
        {
            visit.Gate.Reset();
            return false;
        }
        if(company!=visit.Company)throw new InvalidOperationException("Unexpected FC chest.");
        if(visit.Index==visit.Pages.Length)
        {
            visit.Status="Closing the FC chest";
            visit.Closing=true;
            visit.Deadline=now.AddSeconds(12);
            CloseSellerAddon("FreeCompanyChest");
            return false;
        }

        var page=visit.Pages[visit.Index];
        visit.Status=$"Checking FC chest tab {page-19999} · {visit.Index+1}/{visit.Pages.Length}";
        // Even a view-only tab contains stock. Never infer zero from a
        // disabled tab, a previous selection, or a partially loaded page.
        if(ChestAccess(page)<=0 || !CollectionTabSelectable(page))
        {
            visit.Gate.Reset();
            visit.Status=$"Waiting for access to FC chest tab {page-19999}";
            return false;
        }
        if(!ChestPageSelected(page,now) || !TryReadReadyCompanyChest(out company,out var selected,out var slots) ||
            company!=visit.Company || selected!=page || slots.Length!=50 ||
            slots.Any(s=>s.Container!=page || s.Item!=0 && s.Quantity<=0))
        {
            visit.Gate.Reset();
            return false;
        }
        if(!visit.Gate.Observe(visit.Owner,company,visit.World,page,slots,now))return false;
        RememberCompanyPage(now,company,page,slots);
        if(!liveChestRecords.TryGetValue((visit.Owner,company,visit.World,page),out var saved) ||
            !MaterialChestPolicy.Valid(saved.At,saved.Stacks,now))
            throw new InvalidOperationException($"FC chest tab {page-19999} could not be recorded.");
        visit.Gate.Reset();
        visit.Index++;
        visit.Deadline=now.AddSeconds(20);
        return false;
    }

    private void ApproachMaterialChest(MaterialChestVisit visit,DateTimeOffset now)
    {
        if(visit.Requests>0 && now-visit.Requested<TimeSpan.FromSeconds(3))return;
        if(visit.Requests>=2)
        {
            if(now-visit.Requested>=TimeSpan.FromSeconds(10))
                throw new InvalidOperationException("FC chest did not open after two attempts.");
            return;
        }
        if(Objects.LocalPlayer is not {} player || WorkflowTransitionBusy(now) ||
            Conditions[ConditionFlag.OccupiedSummoningBell] || VisibleFollowAddon("RetainerList") ||
            StorageOperationsPending())
        {
            visit.Status="Waiting to approach the FC chest";
            return;
        }
        if(!MaterialChestWalking(visit) && (independentMoving || independentSearch!=null || independentPath!=null))
            throw new InvalidOperationException("Another walk is active. FC chest check interrupted.");
        if(!FollowStopTextEntryActive() && FollowMovementKeysHeld())
        {
            if(MaterialChestWalking(visit))StopIndependentWalk("Manual movement during FC chest check");
            visit.Walking=false;
            visit.Status="FC chest check paused for your movement";
            return;
        }
        var workshop=OwnFleetWorkshop();
        var chest=FindWorkshopChest(player.Position);
        if(visit.Target!=0 && (chest==null || chest.GameObjectId!=visit.Target || Client.TerritoryType!=visit.Territory))
            throw new InvalidOperationException("The selected FC chest is no longer nearby.");
        bool city=Client.TerritoryType is 128 or 129 or 130 or 131 or 132 or 133;
        if(chest!=null && (workshop || TargetWithinInteractionRange(chest) ||
            city && Vector3.DistanceSquared(player.Position,chest.Position)<=60*60))
        {
            if(visit.Target==0)
            {
                visit.Target=chest.GameObjectId;
                visit.Territory=Client.TerritoryType;
                visit.Deadline=now.AddMinutes(2);
            }
            if(!TargetWithinInteractionRange(chest))
            {
                visit.Walking=true;
                IndependentWalk(chest.Position,InteractionLimit(chest),now,allowFlight:false,
                    geometryOnly:workshop,interactionTarget:chest,useInteractionRegion:true);
                visit.Status="Walking to FC chest · "+independentWalkStatus;
                return;
            }
            if(MaterialChestWalking(visit))StopIndependentWalk("FC chest reached");
            visit.Walking=false;
            visit.Status="Opening the FC chest";
            if(HousingInteract(chest))
            {
                visit.Requests++;
                visit.Requested=now;
            }
            return;
        }
        if(visit.Deadline==default)visit.Deadline=now.AddSeconds(15);
        if(workshop || visit.Trip!=null)
        {
            visit.Status=workshop?"Looking for the workshop FC chest":"Waiting for the FC workshop · "+estateTravelStatus;
            return;
        }
        // Give the local object list a chance to load before using a teleport.
        if(now-visit.Started<TimeSpan.FromSeconds(2))return;
        var destination=EstateTravelCommand.Parse("ws")!.Value;
        if(AddressOf(EstateDestinationHouse(destination.Property)) is not {Apartment:false} plot || plot.WorldId!=visit.World)
            throw new InvalidOperationException("No reachable FC chest or verified FC workshop. Start near a company chest.");
        // Keep one exact trip reference, including when already in the ward.
        StartEstateTravelCommand(destination,refreshYard:true,checkNearbyDoor:false);
        visit.Trip=estateTrip ?? throw new InvalidOperationException("FC workshop unavailable · "+estateTravelStatus);
        visit.Deadline=default;
        visit.Status="Going to the FC workshop to check materials";
    }
}
