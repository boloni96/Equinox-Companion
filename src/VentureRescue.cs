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

    private sealed record RescueRequest(ulong Id,uint Hp,uint Action,DateTimeOffset At)
    {
        internal bool InvalidTarget;
    }

    private bool PendingRescueResponse(VentureQuestVisit visit,DateTimeOffset now)
    {
        if(visit.PendingStrike is not {} pending)return false;
        var actor=Objects.OfType<IBattleNpc>().FirstOrDefault(e=>e.GameObjectId==pending.Id && e.BaseId==visit.Enemy);
        var requests=visit.Requests.GetValueOrDefault(pending.Id);
        var result=VentureUnlockPolicy.Receipt(now-pending.At,pending.InvalidTarget,actor!=null,actor?.IsDead==true,
            pending.Hp,actor?.CurrentHp??0,requests);
        if(result==RescueReceipt.Wait){
            questToolsStatus="Rescue · checking the ranged attack result";
            return true;
        }
        visit.PendingStrike=null;
        if(result==RescueReceipt.Gone || result==RescueReceipt.Damaged)visit.Struck.Add(pending.Id);
        else if(result==RescueReceipt.Unconfirmed)visit.Unconfirmed.Add(pending.Id);
        RecordTravelPrompt("Venture rescue result",new{visit.Quest,visit.Enemy,pending.Action,requests,
            pending.InvalidTarget,result=result.ToString(),before=pending.Hp,after=actor?.CurrentHp});
        return false;
    }

    // Keep approaching until the game confirms range and line of sight.
    // Every request and retry uses the exact live quest actor and journal.
    private unsafe bool HandleRescueEnemies(VentureQuestVisit visit,DateTimeOffset now)
    {
        if(!RescueJournalMatches(visit) || Objects.LocalPlayer is not {} self || self.Address==0 ||
            Vector3.DistanceSquared(self.Position,visit.Marker)>25*25)return false;
        if(PendingRescueResponse(visit,now))return true;
        var enemies=Objects.OfType<IBattleNpc>().Where(e=>RescueTarget(visit,e,self)).ToArray();
        if(enemies.Length==0)
        {
            if(visit.Struck.Count>0 && !Objects.OfType<IBattleNpc>().Any(e=>
                visit.Struck.Contains(e.GameObjectId) && !e.IsDead && e.CurrentHp>0))
                visit.SawFight=true;
            return false;
        }
        visit.RescueQuietSince=default;
        questToolsStatus="Finish the rescue manually · Helper will talk to the NPC";
        if(ventureRun is not {Request.RescueAttacks:true} run || visit.Confirmed ||
            CurrentSharedCharacter()?.Id!=run.Target.Id || VS.Review.Contains(run.Target.Id))
            return visit.AtEncounter || visit.Fighting;

        uint job=self.ClassJob.RowId, basic=VentureUnlockPolicy.RescueAction(job);
        if(basic==0 || enemies.All(e=>visit.Struck.Contains(e.GameObjectId) || visit.Unconfirmed.Contains(e.GameObjectId)))
            return visit.AtEncounter || visit.Fighting;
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
            if(visit.Unconfirmed.Contains(id) || visit.Requests.GetValueOrDefault(id)>=2 ||
                !VentureUnlockPolicy.CanStrike(run.Request.RescueAttacks,id,visit.Struck,job,action) ||
                !RescueTarget(visit,enemy,self))continue;
            var target=(NativeObject*)enemy.Address;
            if(!ActionManager.CanUseActionOnTarget(action,target) ||
                ActionManager.GetActionInRangeOrLoS(action,(NativeObject*)self.Address,target)!=0 ||
                actions->GetActionStatus(ActionType.Action,action,id)!=0)continue;
            if(!RescueJournalMatches(visit) || id!=enemy.GameObjectId || !RescueTarget(visit,enemy,self))return true;
            if(!visit.AtEncounter)StopIndependentWalk("Verified rescue target in range");
            visit.AtEncounter=true;
            // The local client accepting UseAction is not a hit receipt.
            // Resolve the request on a subsequent tick before any other cast.
            var attempt=visit.Requests.GetValueOrDefault(id)+1;
            if(attempt>1 && Targets.Target?.GameObjectId!=id){
                if(!visit.Retargeted.Add(id)){visit.Unconfirmed.Add(id);continue;}
                Targets.Target=enemy;
                visit.NextStrike=now.AddMilliseconds(350);
                questToolsStatus="Rescue · rechecking the rejected quest target";
                return true;
            }
            visit.NextStrike=now.AddSeconds(1);
            visit.PendingStrike=new(id,enemy.CurrentHp,action,now);
            visit.Requests[id]=attempt;
            if(!actions->UseAction(ActionType.Action,action,id)){
                visit.PendingStrike=null;
                if(attempt>=2)visit.Unconfirmed.Add(id);
                questToolsStatus="Rescue · action refused by the game";
                RecordTravelPrompt("Venture rescue action refused",new{visit.Quest,visit.Enemy,job,action,attempt});
                return true;
            }
            questToolsStatus="Rescue · ranged attack requested · checking result";
            RecordTravelPrompt("Venture rescue ranged action",new{visit.Quest,visit.Enemy,job,action,attempt,
                distance=Vector3.Distance(enemy.Position,self.Position)});
            return true;
        }
        questToolsStatus="Rescue · waiting for range or cooldown";
        return visit.AtEncounter || visit.Fighting;
    }
}
