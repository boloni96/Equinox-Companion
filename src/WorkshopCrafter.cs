using Dalamud.Game.ClientState.Conditions;
using FFXIVClientStructs.FFXIV.Client.Game.UI;
using FFXIVClientStructs.FFXIV.Client.UI.Misc;
using FFXIVClientStructs.FFXIV.Component.GUI;

namespace EquinoxCompanion;

public sealed partial class Plugin
{
    private sealed record WorkshopEquip(WorkshopQueueSave Queue,int Completed,uint Project,WorkshopGear Set,DateTimeOffset At);
    private WorkshopEquip? workshopEquip;
    private WorkshopProductionScene? workshopJobReturn;
    private bool workshopLeavingStation,workshopLeftForGear;

    private void ResetWorkshopJob()
    {
        workshopEquip=null;
        workshopJobReturn=null;
        workshopLeavingStation=workshopLeftForGear=false;
    }

    private static unsafe uint WorkshopCurrentJob()
    {
        var state=PlayerState.Instance();
        uint actor=Objects.LocalPlayer?.ClassJob.RowId??0;
        return state!=null && state->IsLoaded && state->CurrentClassJobId==actor?actor:0;
    }

    private static unsafe WorkshopGear? WorkshopGearChoice(RaptureGearsetModule* module,PlayerState* state)
    {
        var choices=new List<WorkshopGear>();
        for(int i=0;i<module->Entries.Length;i++)
        {
            ref var entry=ref module->Entries[i];
            if(!WorkshopCrafterPolicy.Crafting(entry.ClassJob) ||
               (entry.Flags&RaptureGearsetModule.GearsetFlag.Exists)==0 || !module->IsValidGearset(i))continue;
            ref var tool=ref entry.Items[0];
            bool usable=tool.ItemId!=0 && (entry.Flags&RaptureGearsetModule.GearsetFlag.MainHandMissing)==0 &&
                (tool.Flags&RaptureGearsetModule.GearsetItemFlag.ItemMissing)==0;
            choices.Add(new(i,entry.ClassJob,state->GetClassJobLevel(entry.ClassJob,false),entry.ItemLevel,usable));
        }
        return WorkshopCrafterPolicy.Choose(choices);
    }

    // Called only in the automatic queue at the station, with no open menu,
    // material request, or outstanding contribution/collection receipt.
    private unsafe bool ReadyForWorkshopStation(uint project,DateTimeOffset now)
    {
        if(!workshopQueueRun || workshopActive is not {} q)return false;
        var job=WorkshopCurrentJob();
        if(WorkshopCrafterPolicy.Crafting(job))return true;
        if(job==0){workshopStatus="Waiting for the current job";return false;}
        if(Conditions[ConditionFlag.LoggingOut] || Conditions[ConditionFlag.BoundByDuty] ||
           Conditions[ConditionFlag.Occupied] || Conditions[ConditionFlag.OccupiedInEvent] ||
           Conditions[ConditionFlag.OccupiedInQuestEvent] || Conditions[ConditionFlag.OccupiedSummoningBell] ||
           Conditions[ConditionFlag.Casting] || Conditions[ConditionFlag.Crafting] || ActiveSynthesis() ||
           VisibleFollowAddon("Request") || VisibleFollowAddon("SelectYesno") || VisibleFollowAddon("SelectString") ||
           VisibleFollowAddon("SubmarinePartsMenu") || VisibleFollowAddon("FreeCompanyChest") ||
           VisibleFollowAddon("RetainerList") || VisibleFollowAddon("Trade") || VisibleFollowAddon("Talk") ||
           StorageOperationsPending() || TraderRunning || sellerRun.Running)
        {workshopStatus="Waiting for the workshop interaction to close before changing jobs";return false;}

        var state=PlayerState.Instance();
        var module=RaptureGearsetModule.Instance();
        if(module==null || state==null || !state->IsLoaded)return false;
        if(WorkshopGearChoice(module,state) is not {} gear)
        {
            StopWorkshop("Equip a crafting job or save a crafter gearset with its main tool, then resume.");
            return false;
        }
        workshopEquip=new(q,q.Completed,project,gear,now);
        workshopStatus=$"Switching to crafting gearset {gear.Slot+1} · waiting for the job change";
        int result=module->EquipGearset(gear.Slot);
        RecordTravelPrompt("Workshop gearset requested",new{project,from=job,to=gear.Job,gear.Level,slot=gear.Slot+1,result});
        if(result<0)StopWorkshop($"Could not equip crafting gearset {gear.Slot+1}. Check its main tool and resume.");
        return false;
    }

    // A class rejection closes SelectString without producing the normal
    // cutscene. Reopen only the completed phase whose command was rejected.
    private unsafe bool WaitForWorkshopJob(WorkshopPhase? live,AtkUnitBase* menu,DateTimeOffset now)
    {
        if(workshopStage==WorkshopStage.MenuTransition && workshopProductionScene is {JobRejected:true} rejected &&
           !workshopSceneReturn.Seen)
        {
            if(live!=null)return false; // A real phase change wins over a delayed toast.
            if(rejected.Retried){StopWorkshop("Crafting job still rejected. Check the equipped tool and resume.");return true;}
            workshopJobReturn=rejected;
            ResetWorkshopCutscene();
            workshopInteraction=default;
            workshopMenuBefore="";
            WorkshopTransition(WorkshopStage.Browse,"Crafting job required · checking the same production step",now);
            workshopNext=now.AddMilliseconds(750);
            return true;
        }
        if(workshopJobReturn==null && workshopEquip==null)return false;
        if(!workshopQueueRun || workshopActive is not {} q || live!=null ||
           VisibleFollowAddon("SubmarinePartsMenu") || VisibleFollowAddon("Request") ||
           VisibleFollowAddon("CompanyCraftRecipeNoteBook") ||
           workshopJobReturn is {} paused && !paused.Matches(q,workshopBefore,Client.TerritoryType))
        {StopWorkshop("Workshop project or dialog changed during the job switch. Check the queue.");return true;}
        if(workshopLeavingStation)
        {
            if(menu!=null)return true;
            workshopLeavingStation=false;
        }
        if(workshopEquip is not {} change)return false;
        if(!ReferenceEquals(q,change.Queue) || q.Completed!=change.Completed ||
           WorkshopPolicy.Next(q)?.ItemId!=change.Project || menu!=null)
        {StopWorkshop("Workshop changed while equipping the crafting job. Queue preserved.");return true;}
        var state=PlayerState.Instance();
        uint actor=Objects.LocalPlayer?.ClassJob.RowId??0;
        uint current=state!=null && state->IsLoaded?state->CurrentClassJobId:0u;
        switch(WorkshopCrafterPolicy.Verify(change.Set.Job,actor,current,now-change.At))
        {
            case WorkshopGearStep.Ready:
                workshopEquip=null;
                RecordTravelPrompt("Workshop crafting job verified",new{job=current,change.Project,slot=change.Set.Slot+1});
                workshopStatus="Crafting job confirmed · opening the fabrication station";
                return false;
            case WorkshopGearStep.Stop:
                StopWorkshop($"Gearset {change.Set.Slot+1} did not confirm a crafting job. Check your gear and resume.");
                break;
        }
        return true;
    }
}
