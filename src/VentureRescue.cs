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

    private sealed record RescueRequest(uint Action,DateTimeOffset At,Dictionary<ulong,uint> Remaining)
    {
        internal bool InvalidTarget;
    }

    private bool PendingRescueResponse(VentureQuestVisit visit,DateTimeOffset now)
    {
        if(visit.PendingStrike is not {} pending)return false;
        // One cast may affect multiple actors with the same enemy row. Never
        // infer a second hit or a retry from what happened to the first actor.
        foreach(var (id,hp) in pending.Remaining.ToArray())
        {
            var actor=Objects.OfType<IBattleNpc>().FirstOrDefault(e=>e.GameObjectId==id && e.BaseId==visit.Enemy);
            var requests=visit.Requests.GetValueOrDefault(id);
            var result=VentureUnlockPolicy.Receipt(now-pending.At,pending.InvalidTarget,actor!=null,actor?.IsDead==true,
                hp,actor?.CurrentHp??0,requests);
            if(result==RescueReceipt.Wait)continue;
            pending.Remaining.Remove(id);
            if(result==RescueReceipt.Gone || result==RescueReceipt.Damaged)visit.Struck.Add(id);
            else if(result==RescueReceipt.Unconfirmed)visit.Unconfirmed.Add(id);
            RecordTravelPrompt("Venture rescue result",new{visit.Quest,visit.Enemy,pending.Action,id,requests,
                pending.InvalidTarget,result=result.ToString(),before=hp,after=actor?.CurrentHp});
        }
        if(pending.Remaining.Count!=0)
        {
            questToolsStatus="Rescue · checking the ranged attack result";
            return true;
        }
        visit.PendingStrike=null;
        return false;
    }

    private bool RescueSight(Vector3 from,Vector3 to)
    {
        if(!GameWalkingCollision.Available())return false;
        try{return independentCollision.InteractionVisible(from,to+Vector3.UnitY);}
        catch(CollisionGeometryLoadingException){return false;}
    }

    private sealed record RescueAdjustment(ulong Enemy,Vector3[] Path,DateTimeOffset Until);
    private RescueAdjustment? rescueAdjustment;

    // Combat still cancels ordinary navigation. Only this short checked path
    // to the selected rescue actor can run, and only while the quest owns it.
    private bool ValidRescueAdjustment(RescueAdjustment move,DateTimeOffset now)=>
        now<move.Until && independentDirectOnly && independentPath==move.Path && independentSearch==null &&
        independentEntranceForward==null && Conditions[ConditionFlag.InCombat] && !Conditions[ConditionFlag.Mounted] &&
        !Conditions[ConditionFlag.Casting] && !Conditions[ConditionFlag.InDutyQueue] &&
        !Conditions[ConditionFlag.Unconscious] && !FollowStopTextEntryActive() && !QuestManualMovementHeld(now) &&
        ventureRun is {Request.RescueAttacks:true} run && !VS.Review.Contains(run.Target.Id) &&
        OwnedVentureQuest is {Fighting:true,Confirmed:false,PendingStrike:null} visit && RescueJournalMatches(visit) &&
        Objects.LocalPlayer is {IsDead:false} self && Vector3.DistanceSquared(self.Position,move.Path[0])<4 &&
        Targets.Target is IBattleNpc enemy && enemy.GameObjectId==move.Enemy && RescueTarget(visit,enemy,self);

    private bool TryRescueAdjustment(VentureQuestVisit visit,IBattleNpc enemy,Vector3 from,uint range,DateTimeOffset now)
    {
        ulong id=enemy.GameObjectId;
        if(!visit.Fighting || !Conditions[ConditionFlag.InCombat] || visit.RescueSteps.Count>=2 ||
            visit.RescueSteps.Contains(id) || independentPath!=null || independentSearch!=null || FlightActive ||
            !GameWalkingCollision.Available() || Targets.Target?.GameObjectId!=id ||
            VentureUnlockPolicy.RescueStep(from,enemy.Position,visit.Marker,range) is not {} step)return false;
        try
        {
            if(VerifiedWalkingOpening.ShortDirect(independentCollision,from,step).Length<2)return false;
            visit.RescueSteps.Add(id);
            IndependentWalk(step,.35f,now,allowFlight:false,directOnly:true,geometryOnly:true);
            if(independentPath is not {Length:>1} path || !independentDirectOnly ||
                path.Any(p=>Vector3.DistanceSquared(p,from)>4))
            {
                StopIndependentWalk("No short rescue approach available",true);
                return false;
            }
            rescueAdjustment=new(id,path,now.AddSeconds(1.5));
            questToolsStatus="Rescue · stepping closer for a clear shot";
            RecordTravelPrompt("Venture rescue short approach",new{visit.Quest,visit.Enemy,id,range});
            return true;
        }
        catch(InvalidOperationException)
        {
            if(independentDirectOnly)StopIndependentWalk("Rescue step unavailable",true);
            return false;
        }
    }

    private unsafe bool TryRescueRain(VentureQuestVisit visit,IBattleNpc center,IGameObject self,
        int level,DateTimeOffset now,ActionManager* actions)
    {
        const uint action=VentureUnlockPolicy.RainOfDeath;
        var id=center.GameObjectId;
        if(visit.RainTried || level<45 || visit.Requests.ContainsKey(id) ||
            actions->GetAdjustedActionId(action)!=action ||
            actions->GetActionStatus(ActionType.Action,action,id)!=0 ||
            !ActionManager.CanUseActionOnTarget(action,(NativeObject*)center.Address))return false;
        var range=ActionManager.GetActionInRangeOrLoS(action,(NativeObject*)self.Address,(NativeObject*)center.Address);
        if(!VentureUnlockPolicy.RescueReady(23,action,range,0,actions->IsActionTargetInRange(ActionType.Action,action),
            RescueSight(self.Position,center.Position),Vector3.Distance(self.Position,center.Position)))return false;
        var units=new List<RescueUnit>();
        foreach(var unit in Objects.OfType<IBattleNpc>())
        {
            if(unit.IsDead || unit.CurrentHp==0)continue;
            var distance=CollisionRouteSearch.Horizontal(unit.Position,center.Position);
            if(distance>9+unit.HitboxRadius)continue;
            var fresh=RescueTarget(visit,unit,self) && !visit.Requests.ContainsKey(unit.GameObjectId) &&
                !visit.Struck.Contains(unit.GameObjectId) && !visit.Unconfirmed.Contains(unit.GameObjectId) &&
                Vector3.DistanceSquared(unit.Position,center.Position)<=7.5f*7.5f;
            units.Add(new(unit.GameObjectId,unit.CurrentHp,distance,unit.HitboxRadius,fresh));
        }
        var group=VentureUnlockPolicy.RainTargets(23,level,true,visit.RainTried,id,units);
        if(group.Length==0 || Targets.Target?.GameObjectId!=id || !RescueJournalMatches(visit) ||
            !RescueTarget(visit,center,self))return false;
        visit.RainTried=true;
        visit.NextStrike=now.AddSeconds(1);
        visit.PendingStrike=new(action,now,group.ToDictionary(x=>x.Id,x=>x.Hp));
        foreach(var unit in group)visit.Requests[unit.Id]=1;
        if(!actions->UseAction(ActionType.Action,action,id))
        {
            visit.PendingStrike=null;
            foreach(var unit in group)visit.Requests.Remove(unit.Id);
            questToolsStatus="Rescue · Rain of Death unavailable · checking individual shots";
            RecordTravelPrompt("Venture rescue Rain of Death declined",new{visit.Quest,visit.Enemy,action});
            return true;
        }
        questToolsStatus=$"Rescue · Rain of Death · checking {group.Length} enemies";
        RecordTravelPrompt("Venture rescue Rain of Death",new{visit.Quest,visit.Enemy,action,targets=group.Length,range});
        return true;
    }

    // Keep approaching until the game confirms range and line of sight.
    // Every request and retry uses the exact live quest actor and journal.
    private unsafe bool HandleRescueEnemies(VentureQuestVisit visit,DateTimeOffset now)
    {
        if(!RescueJournalMatches(visit) || Objects.LocalPlayer is not {} self || self.Address==0 ||
            Vector3.DistanceSquared(self.Position,visit.Marker)>25*25)return false;
        if(rescueAdjustment!=null || PendingRescueResponse(visit,now))return true;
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
        var selected=Targets.Target?.GameObjectId;
        string blocked="No eligible action for this job";
        // Only a quest-scoped attack can take over a target. Do not try to
        // select an enemy from outside the encounter while still approaching.
        if(!visit.Fighting && !visit.AtEncounter && Vector3.DistanceSquared(self.Position,visit.Marker)>16 &&
            !enemies.Any(e=>Vector3.DistanceSquared(e.Position,self.Position)<=15*15))return false;
        foreach(var enemy in enemies.OrderByDescending(e=>e.GameObjectId==selected)
            .ThenBy(e=>Vector3.DistanceSquared(e.Position,self.Position)))
        {
            ulong id=enemy.GameObjectId;
            if(visit.Unconfirmed.Contains(id) || visit.Requests.GetValueOrDefault(id)>=2 ||
                !VentureUnlockPolicy.CanStrike(run.Request.RescueAttacks,id,visit.Struck,job,action) ||
                !RescueTarget(visit,enemy,self))continue;
            var target=(NativeObject*)enemy.Address;
            float distance=Vector3.Distance(enemy.Position,self.Position);
            if(!visit.Fighting && !visit.AtEncounter && distance>15)continue;
            if(!RescueJournalMatches(visit) || id!=enemy.GameObjectId || !RescueTarget(visit,enemy,self))return true;
            var attempt=visit.Requests.GetValueOrDefault(id)+1;
            if(VentureUnlockPolicy.SelectForStrike(id,Targets.Target?.GameObjectId,attempt,visit.Selected))
            {
                if(!visit.AtEncounter)StopIndependentWalk("Verified rescue target in range");
                visit.AtEncounter=true;
                Targets.Target=enemy;
                visit.NextStrike=now.AddMilliseconds(250);
                questToolsStatus="Rescue · checking the selected quest enemy";
                RecordTravelPrompt("Venture rescue target selected",new{visit.Quest,visit.Enemy,job,action,attempt,
                    candidates=enemies.Length,completed=visit.Struck.Count,distance=Vector3.Distance(enemy.Position,self.Position)});
                return true;
            }
            if(Targets.Target?.GameObjectId!=id){blocked="Target selection changed";continue;}
            if(job==23 && run.Request.RainOfDeath && enemies.Length>=2 &&
                TryRescueRain(visit,enemy,self,self.Level,now,actions))return true;
            if(!ActionManager.CanUseActionOnTarget(action,target)){blocked="The game cannot target this enemy";continue;}
            var range=ActionManager.GetActionInRangeOrLoS(action,(NativeObject*)self.Address,target);
            if(range is 565 or 566 && visit.Faced.Add((id,attempt)))
            {
                // Respect the game's auto-face setting. Check the live enemy
                // again on the next tick before considering an action.
                var position=enemy.Position;
                actions->AutoFaceTargetPosition(&position,id);
                visit.NextStrike=now.AddMilliseconds(250);
                questToolsStatus="Rescue · rechecking the selected enemy's range";
                return true;
            }
            var status=actions->GetActionStatus(ActionType.Action,action,id);
            bool inRange=range is 565 or 566 && actions->IsActionTargetInRange(ActionType.Action,action);
            bool sight=inRange && status==0 && distance<=15 && RescueSight(self.Position,enemy.Position);
            if(!VentureUnlockPolicy.RescueReady(job,action,range,status,inRange,sight,distance))
            {
                blocked=range==0?$"Action unavailable ({status})":
                    $"{(range==562?"Line of sight":"Range")} · {distance:F1} yalms · check {range} · action {status} · in range {inRange} · visible {sight}";
                if(status is 0 or 562 or 565 or 566 && TryRescueAdjustment(visit,enemy,self.Position,range,now))
                    return true;
                if(range==0 || inRange && status!=0)break;
                continue;
            }
            if(Targets.Target?.GameObjectId!=id || !RescueJournalMatches(visit) ||
                id!=enemy.GameObjectId || !RescueTarget(visit,enemy,self))return true;
            if(!visit.AtEncounter)StopIndependentWalk("Verified rescue target in range");
            visit.AtEncounter=true;
            // The local client accepting UseAction is not a hit receipt.
            // Resolve the request on a subsequent tick before any other cast.
            visit.NextStrike=now.AddSeconds(1);
            visit.PendingStrike=new(action,now,new Dictionary<ulong,uint>{{id,enemy.CurrentHp}});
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
                distance,range,status,inRange,sight});
            return true;
        }
        questToolsStatus="Rescue · "+blocked;
        if(now>=visit.NextRescueDiagnostic)
        {
            visit.NextRescueDiagnostic=now.AddSeconds(3);
            RecordTravelPrompt("Venture rescue action waiting",new{visit.Quest,visit.Enemy,job,action,blocked,
                eligible=enemies.Length,completed=visit.Struck.Count,unconfirmed=visit.Unconfirmed.Count});
        }
        return visit.AtEncounter || visit.Fighting;
    }
}
