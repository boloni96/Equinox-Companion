using System.Numerics;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Game.ClientState.Objects.Types;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.Game.UI;
using NativeObject=FFXIVClientStructs.FFXIV.Client.Game.Object.GameObject;

namespace EquinoxCompanion;

public sealed partial class Plugin
{
    private unsafe bool RescueJournalMatches(VentureQuestVisit visit)
    {
        if(visit!=OwnedVentureQuest || visit.RescueStep<0 || visit.RescueStep!=independentStep ||
            !Player.IsLoaded || Player.ContentId!=independentQuestCharacter || visit.Skip ||
            Client.TerritoryType!=visit.RescueTerritory || Player.CurrentWorld.RowId!=Player.HomeWorld.RowId ||
            !VentureUnlockPolicy.Rescue(visit.Quest,independentSequence,visit.RescueTerritory,visit.RescueNpc,
                visit.Enemy,visit.Marker))return false;
        var journal=QuestManager.Instance();
        return journal!=null && journal->IsQuestAccepted(visit.Quest) &&
            !QuestManager.IsQuestComplete(visit.Quest) && QuestManager.GetQuestSequence(visit.Quest)==1;
    }

    private unsafe bool RescueTarget(VentureQuestVisit visit,IBattleNpc enemy,IGameObject player)
    {
        if(enemy.BaseId!=visit.Enemy || !enemy.IsTargetable || enemy.IsDead || enemy.CurrentHp==0 ||
            enemy.Address==0 || enemy.GameObjectId is 0 or 0xE0000000)return false;
        var target=enemy.TargetObjectId;
        bool other=target is not (0 or 0xE0000000) && target!=player.GameObjectId &&
            !Objects.Any(x=>x.GameObjectId==target && x.BaseId==visit.RescueNpc);
        var native=(NativeObject*)enemy.Address;
        return VentureUnlockPolicy.RescueEnemy(visit.Quest,visit.Enemy,enemy.BaseId,native->FateId,
            native->NamePlateIconId,native->EventId.Id,other,Vector3.Distance(enemy.Position,visit.Marker),
            Vector3.Distance(enemy.Position,player.Position));
    }

    // The combat branch runs before normal quest travel, which is suspended in
    // combat. This method never targets by name, changes the selected target,
    // queues another action or drives the NPC interaction itself.
    private unsafe bool HandleRescueEnemies(VentureQuestVisit visit,DateTimeOffset now)
    {
        if(!RescueJournalMatches(visit) || Objects.LocalPlayer is not {} self || self.Address==0 ||
            Vector3.DistanceSquared(self.Position,visit.Marker)>25*25)return false;
        var enemies=Objects.OfType<IBattleNpc>().Where(e=>RescueTarget(visit,e,self)).ToArray();
        if(enemies.Length==0)
        {
            if(visit.Struck.Count>0 && !Objects.OfType<IBattleNpc>().Any(e=>
                visit.Struck.Contains(e.GameObjectId) && !e.IsDead && e.CurrentHp>0))
                visit.SawFight=true;
            return false;
        }
        visit.RescueQuietSince=default;
        if(!visit.AtEncounter)StopIndependentWalk("Rescue enemies in range");
        visit.AtEncounter=true;
        questToolsStatus="Finish the rescue manually · Helper will talk to the NPC";
        if(ventureRun is not {Request.RescueAttacks:true} run || visit.Confirmed ||
            CurrentSharedCharacter()?.Id!=run.Target.Id || VS.Review.Contains(run.Target.Id))return true;

        uint job=self.ClassJob.RowId, basic=VentureUnlockPolicy.RescueAction(job);
        if(basic==0 || enemies.All(e=>visit.Struck.Contains(e.GameObjectId)))return true;
        questToolsStatus="Rescue · waiting for a clear ranged attack";
        if(now<visit.NextStrike || self.IsDead || self.CurrentHp==0 || Conditions[ConditionFlag.Unconscious] ||
            Conditions[ConditionFlag.BoundByDuty] || Conditions[ConditionFlag.InDutyQueue] ||
            Conditions[ConditionFlag.BetweenAreas] || Conditions[ConditionFlag.BetweenAreas51] ||
            Conditions[ConditionFlag.Mounted] || Conditions[ConditionFlag.InFlight] || Conditions[ConditionFlag.Casting] ||
            Conditions[ConditionFlag.OccupiedInEvent] || Conditions[ConditionFlag.OccupiedInQuestEvent] ||
            Conditions[ConditionFlag.TradeOpen] || Conditions[ConditionFlag.LoggingOut] ||
            FollowStopTextEntryActive() || QuestManualMovementHeld(now) || HelperInCutscene() ||
            IndependentMovementWindow() || VisibleFollowAddon("SelectOk") || QuestToolsOtherOperation(true) ||
            questRecorderActive || WorkflowTravelActive())return true;

        var actions=ActionManager.Instance();
        if(actions==null || actions->ActionQueued || actions->AnimationLock>0)return true;
        uint action=actions->GetAdjustedActionId(basic);
        foreach(var enemy in enemies.OrderBy(e=>Vector3.DistanceSquared(e.Position,self.Position)))
        {
            ulong id=enemy.GameObjectId;
            if(!VentureUnlockPolicy.CanStrike(run.Request.RescueAttacks,id,visit.Struck,job,action) ||
                !RescueTarget(visit,enemy,self))continue;
            var target=(NativeObject*)enemy.Address;
            if(!ActionManager.CanUseActionOnTarget(action,target) ||
                ActionManager.GetActionInRangeOrLoS(action,(NativeObject*)self.Address,target)!=0 ||
                actions->GetActionStatus(ActionType.Action,action,id)!=0)continue;
            if(!RescueJournalMatches(visit) || id!=enemy.GameObjectId)return true;
            visit.NextStrike=now.AddSeconds(1);
            if(!actions->UseAction(ActionType.Action,action,id))return true;
            visit.Struck.Add(id);
            questToolsStatus=$"Rescue · ranged attack sent to {visit.Struck.Count} enemies";
            RecordTravelPrompt("Venture rescue ranged action",new{visit.Quest,visit.Enemy,job,action,count=visit.Struck.Count});
            return true;
        }
        questToolsStatus="Rescue · waiting for range or cooldown · finish manually if needed";
        return true;
    }
}
