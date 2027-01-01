using System.Numerics;
using Dalamud.Game.ClientState.Objects.Enums;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.Game.Control;
using FFXIVClientStructs.FFXIV.Client.UI;
using FFXIVClientStructs.FFXIV.Component.GUI;

namespace EquinoxCompanion;

public sealed partial class Plugin
{
    private sealed class WardrobeVisit(int company,SupplyPiece[] rewards)
    {
        public readonly int Company=company;
        public readonly SupplyPiece[] Rewards=rewards;
        public bool Teleported,Shard,OwnsStorage,Leaving,Confirmed;
        public ulong Door,ApproachTarget;
        public DateTimeOffset ApproachLost;
        public DateTimeOffset Asked,Missing;
    }

    // Armoire chooses by item ID. Check all copies before filtering to a
    // reviewed batch. GearFindCopy rechecks the equipped slots at storage.
    private static IEnumerable<SupplyPiece> SingleStoragePieces(IEnumerable<SupplyPiece> preview)=>
        preview.GroupBy(p=>p.Id).Where(g=>g.Count()==1).Select(g=>g.Single())
            .Where(p=>p.VerifiedLocations is not {Length:>1});

    private void StartVentureStorage(SupplyPiece[] ready)
    {
        if(ready.Length==0)throw new InvalidOperationException("The selected gear changed. Check the remaining copies.");
        var reviewed=ready.ToDictionary(p=>p.Id);
        bool manual=ventureRun?.Request.Action==SupplyAction.StoreOther;
        StartGearStorage(reviewed.Keys,false,manual && ready.Any(p=>p.GearState.Hq)?
            RetrievalQuality.Any:RetrievalQuality.NqOnly,respectPlan:true);
        ventureStorageSelection=reviewed;
    }

    private unsafe bool BeginVentureWardrobe(VRun run,DateTimeOffset now)
    {
        run.WardrobeChecked=true;
        string cid=run.Target.Id;
        var cfg=SupplyFor(cid);
        bool manual=run.Request.Action==SupplyAction.Cleanup;
        bool other=run.Request.Action==SupplyAction.StoreOther;
        if(!other && (!VentureRewardPolicy.StoreFirst(cfg,manual) || !manual && ventureCleanupRetry.GetValueOrDefault(cid)>now) ||
            VS.Review.Contains(cid) ||
            Player.HomeWorld.RowId!=Player.CurrentWorld.RowId)return false;
        var ready=SingleStoragePieces(SupplyPreview(cid,manualStorage:other)).Where(p=>other?VentureRewardPolicy.SelectedStorageMatch(p,run.Request.Batch):
            p.StoreReward && VentureRewardPolicy.InRun(p,run.Request.Batch)).ToArray();
        if(ready.Length==0)return false;
        if(!other)ventureCleanupRetry[cid]=now.AddMinutes(20);
        var funds=SupplyFunds();
        bool local=GearObject(false)!=null;
        var route=VentureRewardPolicy.Barracks(funds.Company);
        string why=!config.EnableRetriever?"enable Organizer":
            !local && (route==null || funds.Rank<9 || QuestManager.Instance()==null ||
                !QuestManager.IsQuestComplete(route.Quest))?"unlock your squadron barracks or start near a dresser":"";
        if(why!="")
        {
            VentureNote(run.Target.Name,$"Keeping {ready.Length} pieces · "+why);
            return false;
        }
        run.Wardrobe=new(funds.Company,ready);
        run.Go(VStage.Wardrobe,now,300);
        VentureNote(run.Target.Name,$"Checking {ready.Length} selected pieces · "+(local?"nearby dresser":route!.Name));
        return true;
    }

    private void ReleaseVentureWardrobe(VRun run)
    {
        if(run.Wardrobe is not {} v)return;
        if(v.OwnsStorage && gearRouting && ventureStorageSelection!=null)StopGearStorage("Venture cleanup stopped");
        if(v.Shard && nativeAethernetTrip!=null)StopNativeAethernet("Barracks travel stopped");
        if(run.Walking){StopIndependentWalk("Barracks travel ended");run.Walking=false;}
        run.Wardrobe=null;
    }

    private unsafe void TickVentureWardrobe(VRun run,DateTimeOffset now)
    {
        var v=run.Wardrobe!;
        var route=VentureRewardPolicy.Barracks(v.Company);
        var cid=run.Target.Id;
        var cfg=SupplyFor(cid);
        var zone=Client.TerritoryType;
        bool inside=route!=null && zone==route.Interior;
        void Done(string message)
        {
            VentureNote(run.Target.Name,message);
            ReleaseVentureWardrobe(run);
            previewRefresh=0;
            run.Go(VStage.Prepare,now,150);
        }
        var company=SupplyFunds().Company;
        if(company==0 && v.Company!=0 && !v.OwnsStorage)
        {ventureStatus="Waiting for Grand Company data after travel";return;}
        bool other=run.Request.Action==SupplyAction.StoreOther;
        if(!other && !VentureRewardPolicy.StoreFirst(cfg,run.Request.Action==SupplyAction.Cleanup) ||
            !config.EnableRetriever || company!=v.Company)
        {StopVentures("Storage stopped · company or permissions changed",true);return;}
        // The player can finish the approach and use the door themselves.
        // Drop the old city's route before looking for objects in the new zone.
        if(run.Walking && independentTerritory!=zone)
        {
            StopIndependentWalk("Barracks area changed");
            run.Walking=false;
            v.Missing=v.ApproachLost=default;
            v.ApproachTarget=0;
        }
        if(v.OwnsStorage)
        {
            ventureStatus=run.Target.Name+" · "+gearStatus;
            if(gearRouting){run.Deadline=now.AddSeconds(120);return;}
            if(!gearStatus.StartsWith("Finished",StringComparison.Ordinal) || VisibleFollowAddon("SelectYesno"))
            {StopVentures("Storage stopped · "+gearStatus,true);return;}
            if(!VentureInventorySettled())return;
            armoireCaptureNext=default;CaptureOrganizerDresser(now);
            run.Stored+=gearStored;
            v.OwnsStorage=false;
            v.Leaving=true;
            v.Missing=default;
            VentureNote(run.Target.Name,gearStatus);
            run.Deadline=now.AddSeconds(90);
            return;
        }
        if(v.Leaving && ArmoireDresserReady())
        {
            CloseSellerAddon("MiragePrismPrismBoxCrystallize");
            CloseSellerAddon("MiragePrismPrismBox");
            run.Next=now.AddSeconds(1);
            return;
        }
        if(v.Shard)
        {
            if(nativeAethernetTrip!=null){ventureStatus=nativeAethernetStatus;return;}
            v.Shard=false;
            if(!nativeAethernetSucceeded){Done("Barracks travel failed · "+nativeAethernetStatus);return;}
        }

        if(v.Door!=0 && route!=null)
        {
            uint destination=v.Leaving?route.City:route.Interior;
            if(zone==destination)
            {
                v.Door=0;v.Missing=default;v.Confirmed=false;
                if(v.Leaving){Done("Left "+route.Name);return;}
            }
            else
            {
                if(now-v.Asked>TimeSpan.FromSeconds(30))
                {StopVentures("Barracks door unconfirmed · check the game window",true);return;}
                if(v.Confirmed || FollowMovementKeysHeld())return;
                var prompt=(AddonSelectYesno*)SellerAddon("SelectYesno");
                if(prompt==null || prompt->PromptText==null || prompt->YesButton==null || !prompt->YesButton->IsEnabled)return;
                string expected=v.Leaving?
                    DataManager.GetExcelSheet<Lumina.Excel.Sheets.Warp>().GetRowOrDefault(route.ExitWarp)?.Question.ToString()??"":
                    DataManager.GetExcelSheet<NativeEventQuestText>(name:"custom/003/ComArmGcArmyEnterLobby_00325").GetRowOrDefault(0)?.Text??"";
                if(zone!=(v.Leaving?route.Interior:route.City) || Targets.Target?.GameObjectId!=v.Door ||
                    string.IsNullOrWhiteSpace(expected) ||
                    !NativeEventPolicy.Prompt(expected,TravelMenuText(prompt->PromptText->NodeText.StringPtr)??""))
                {StopVentures("Unexpected barracks prompt · nothing confirmed",true);return;}
                if(NativeEventButton((AtkUnitBase*)prompt,prompt->YesButton))v.Confirmed=true;
                return;
            }
        }
        if(VisibleFollowAddon("SelectYesno") || WorkflowTravelActive() || WorkflowWait(now)!=null ||
            Objects.LocalPlayer is not {} self)return;
        if(v.Leaving && !inside){Done("Dresser visit finished");return;}

        if(!v.Leaving && GearObject(false) is {} dresser)
        {
            ventureStatus="Checking Armoire and Glamour Dresser";
            if(Vector3.Distance(self.Position,dresser.Position)>3.7f)
            {
                run.Walking=true;
                IndependentWalk(dresser.Position,3,now,allowFlight:false,geometryOnly:true);
                return;
            }
            if(run.Walking){StopIndependentWalk("At the Glamour Dresser");run.Walking=false;return;}
            if(!VentureInventorySettled() || SupplySlots()==null)return;
            var ready=SingleStoragePieces(SupplyPreview(cid,manualStorage:other)).Where(p=>other?VentureRewardPolicy.SelectedStorageMatch(p,v.Rewards):
                p.StoreReward && VentureRewardPolicy.InRun(p,v.Rewards)).ToArray();
            if(ready.Length>0)
            {
                try
                {
                    StartVentureStorage(ready);
                    v.OwnsStorage=true;
                    VentureNote(run.Target.Name,$"At the Glamour Dresser · checking storage for {ready.Length} pieces");
                    return;
                }
                catch(InvalidOperationException e){VentureNote(run.Target.Name,"Appearance kept · "+e.Message);}
            }
            v.Leaving=true;v.Missing=default;return;
        }
        if(route==null){Done("No dresser in reach · missing appearances kept");return;}
        if(inside && !v.Leaving)
        {
            if(v.Missing==default)v.Missing=now;
            if(now-v.Missing>TimeSpan.FromSeconds(12))
            {VentureNote(run.Target.Name,"Dresser unavailable · first copies kept");v.Leaving=true;v.Missing=default;}
            return;
        }
        if(!inside && zone!=route.City)
        {
            if(v.Teleported)return;
            v.Teleported=true;
            if(route.Crystal is 26 or 41)
            {
                if(!BeginNativeAethernet(route.Crystal,out var why)){Done("Keeping appearances · "+why);return;}
                v.Shard=true;
            }
            else if(!RequestNativePublicTeleport(route.Crystal)){Done("GC travel unavailable · first copies kept");return;}
            run.Next=now.AddSeconds(2);return;
        }
        uint id=v.Leaving?route.Exit:route.Entrance;
        var door=Objects.FirstOrDefault(x=>x.Address!=0 && x.ObjectKind==ObjectKind.EventObj && x.BaseId==id && x.IsTargetable);
        ventureStatus=(v.Leaving?"Leaving ":"Entering ")+route.Name;
        if(door==null)
        {
            if(!inside && !v.Leaving && run.Walking && independentTerritory==zone &&
                independentCharacter==Player.ContentId && (independentPath!=null || independentSearch!=null) &&
                independentInteractionRegion && v.ApproachTarget!=0)
            {
                if(v.ApproachLost==default)v.ApproachLost=now;
                if(route.KeepApproach(zone,v.ApproachTarget,independentInteractionTarget,now-v.ApproachLost))
                {
                    ventureStatus="Approaching "+route.Name+" · waiting for the entrance to reappear";
                    return;
                }
            }
            if(!inside && Vector3.Distance(self.Position,route.Officer)>8)
            {
                run.Walking=true;
                IndependentWalk(route.Officer,5,now,allowFlight:false,geometryOnly:true);
                return;
            }
            if(v.Missing==default)v.Missing=now;
            if(now-v.Missing>TimeSpan.FromSeconds(10))
            {
                if(inside)StopVentures("Barracks exit unavailable · check your position",true);
                else Done("Barracks unavailable · first copies kept");
            }
            return;
        }
        v.ApproachLost=v.Missing=default;
        if(!TargetWithinInteractionRange(door))
        {
            v.ApproachTarget=door.GameObjectId;
            run.Walking=true;
            IndependentWalk(door.Position,InteractionLimit(door),now,allowFlight:false,interactionTarget:door,useInteractionRegion:true);
            return;
        }
        if(run.Walking){StopIndependentWalk("At barracks door");run.Walking=false;return;}
        if(Targets.Target?.GameObjectId!=door.GameObjectId){Targets.Target=door;return;}
        v.Door=door.GameObjectId;v.Asked=now;
        TargetSystem.Instance()->InteractWithObject((FFXIVClientStructs.FFXIV.Client.Game.Object.GameObject*)door.Address,false);
    }
}
