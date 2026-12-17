using System.Numerics;
using System.Text.Json;
using Dalamud.Bindings.ImGui;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Game.Text.SeStringHandling.Payloads;
using Dalamud.IoC;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.Game;
using Lumina.Excel.Sheets;

namespace EquinoxCompanion;

public sealed partial class Plugin
{
    [PluginService] internal static IGameGui QuestGameGui {get;private set;}=null!;
    private QuestPoint? questNavigationPoint;
    private string navigationQuestWork="";
    private readonly Dictionary<uint,IndependentQuestBook.Route[]> libraryRoutes=[];

    private unsafe QuestPoint[] ReadQuestPoints(uint id,out IndependentQuestBook.Route route,out string workKey)
    {
        var book=independentBook??throw new InvalidOperationException("Quest routes are still loading.");
        var journal=QuestManager.Instance();
        if(!Player.IsLoaded || Player.ContentId==0 || journal==null || Objects.LocalPlayer is not {} player)
            throw new InvalidOperationException("Log in to check your current quest step.");
        if(!libraryRoutes.TryGetValue(id,out var routes))libraryRoutes[id]=routes=book.Find(id.ToString());
        if(routes.Length!=1)throw new InvalidOperationException("No unique route for this quest. Check the journal map.");
        route=routes[0];
        bool accepted=journal->IsQuestAccepted(id);
        if(!accepted && QuestManager.IsQuestComplete(id))throw new InvalidOperationException("This character has already completed the quest.");
        int sequence=accepted?QuestManager.GetQuestSequence(id):0;
        if(accepted && sequence==0)throw new InvalidOperationException("Waiting for the accepted quest step to load.");
        var entry=journal->GetQuestById((ushort)id);
        byte[] work=entry==null?new byte[6]:entry->Variables.ToArray();
        workKey=Convert.ToHexString(work);
        int first=0;
        if(independentQuestId==id && independentQuestCharacter==Player.ContentId && independentSequence==sequence)
            first=independentStep;
        else if(accepted && config.QuestCheckpoints.TryGetValue($"{Player.ContentId}/{id}",out var checkpoint))
        {
            foreach(var seq in route.Definition.GetProperty("QuestSequence").EnumerateArray())
                if(IndependentStepPolicy.Number(seq,"Sequence",999)==sequence && seq.TryGetProperty("Steps",out var steps) &&
                    checkpoint.Matches(book.Revision,sequence,steps.GetArrayLength(),workKey))first=checkpoint.NextStep;
        }
        bool entryAvailable=entry!=null;
        bool Skip(JsonElement step)
        {
            if(accepted && entryAvailable && step.TryGetProperty("CompletionQuestVariablesFlags",out var flags) &&
                IndependentStepPolicy.CompletedFlags(flags,work))return true;
            return IndependentSkipPolicy.Matches(step,"StepIf",Client.TerritoryType,player.Position,work,
                q=>QuestManager.Instance()!=null && QuestManager.Instance()->IsQuestAccepted(q),
                q=>QuestManager.IsQuestComplete(q),IndependentCrystalUnlocked);
        }
        var points=QuestPoint.Read(route.Definition,sequence,first,Skip);
        if(points.Length==0)throw new InvalidOperationException("No mapped position for this step. Check the quest journal.");
        return points;
    }

    private static string QuestPointLabel(QuestPoint point)
    {
        var area=DataManager.GetExcelSheet<TerritoryType>().GetRowOrDefault(point.Territory);
        string name=area?.PlaceName.Value.Name.ExtractText()??"";
        return $"Step {point.Index+1} · {point.Action} · "+(name.Length==0?$"Territory {point.Territory}":name);
    }
    private void DrawQuestPoints(QuestCatalogueRow q)
    {
        try
        {
            foreach(var point in ReadQuestPoints(q.Id,out _,out _))
            {
                ImGui.PushID(point.Index);
                ImGui.BeginDisabled(QuestActionBusy);
                if(ImGui.SmallButton("Navigate"))UseQuestPoint(q,true,point);
                ImGui.EndDisabled();
                ImGui.SameLine();
                if(ImGui.SmallButton("Map"))UseQuestPoint(q,false,point);
                SameLineIfFits(180);
                ImGui.TextWrapped(QuestPointLabel(point));
                ImGui.PopID();
            }
        }
        catch(Exception ex){ImGui.TextWrapped(ex.Message);}
    }
    private void UseQuestPoint(QuestCatalogueRow q,bool navigate,QuestPoint? requested=null)
    {
        try
        {
            var points=ReadQuestPoints(q.Id,out var route,out var work);
            var point=requested==null?points[0]:points.FirstOrDefault(p=>p.Sequence==requested.Sequence && p.Index==requested.Index)
                ??throw new InvalidOperationException("The quest step changed. Choose the new step.");
            if(!navigate)
            {
                uint map=DataManager.GetExcelSheet<TerritoryType>().GetRowOrDefault(point.Territory)?.Map.RowId??0;
                if(map==0 || !QuestGameGui.OpenMapWithMapLink(new MapLinkPayload(point.Territory,map,point.MapX,point.MapY)))
                    throw new InvalidOperationException("The game could not open a map for this step.");
                questMapMessage=q.Name+" · "+QuestPointLabel(point);
                return;
            }
            if(QuestActionBusy || QuestToolsOtherOperation() || CurrentIndicatorWork(false)!=null || WorkflowTravelActive() ||
                Conditions[ConditionFlag.BoundByDuty] || Conditions[ConditionFlag.InDutyQueue] || Conditions[ConditionFlag.InCombat] ||
                HelperInCutscene() || QuestConversationVisible() || VisibleFollowAddon("SelectYesno"))
                throw new InvalidOperationException("Finish the active task, duty or conversation before navigating.");
            if(route.Definition.TryGetProperty("Disabled",out var disabled)&&disabled.ValueKind==JsonValueKind.True)
                throw new InvalidOperationException("Navigation is disabled for this route. Use Map for manual directions.");
            var now=DateTimeOffset.UtcNow;
            ResetIndependentStep(now);
            StopIndependentWalk(resetFailure:true);
            independentStartUntil=now.AddMinutes(2);
            independentQuestRun=Guid.NewGuid().ToString("N");
            independentQuestCharacter=Player.ContentId;
            independentRoute=route;
            independentSequence=point.Sequence;independentStep=point.Index;
            independentDeferred=false;independentQuestNext=default;
            independentAcceptSent=independentResultSent=false;
            navigationQuestWork=work;questNavigationPoint=point;independentQuestId=q.Id;
            questToolsStatus="Navigating · "+q.Name+" · "+QuestPointLabel(point);
            questMapMessage="";
        }
        catch(Exception ex){questMapMessage=q.Name+" · "+ex.Message;}
    }

    // A navigation-only request owns the movement lease but never enters the quest interaction runner.
    private unsafe void UpdateQuestNavigation(QuestPoint point,DateTimeOffset now)
    {
        if(QuestToolsOtherOperation() || questRecorderActive || Conditions[ConditionFlag.BoundByDuty] ||
            Conditions[ConditionFlag.InDutyQueue] || Conditions[ConditionFlag.InCombat] ||
            HelperInCutscene() || QuestConversationVisible() && !independentTravelOwned)
        {StopIndependentQuest("Navigation stopped for manual play.");return;}
        if(QuestManualMovementHeld(now)){independentLease.Revoke();independentMoving=false;questToolsStatus="Navigation paused for your movement";return;}
        if(QuestStartPending(ref independentStartUntil,now,ref questToolsStatus))return;
        var journal=QuestManager.Instance();
        if(journal==null || Objects.LocalPlayer is not {} player)return;
        if(now-independentStepSince>TimeSpan.FromMinutes(10)){StopIndependentQuest("Navigation timed out.");return;}
        bool accepted=journal->IsQuestAccepted(independentQuestId);
        if(accepted!=(point.Sequence!=0) || (!accepted && QuestManager.IsQuestComplete(independentQuestId)) ||
            accepted && (QuestManager.GetQuestSequence(independentQuestId)!=point.Sequence || Convert.ToHexString(IndependentWork())!=navigationQuestWork))
        {StopIndependentQuest("Quest progress changed. Select the current step.");return;}
        string name=QuestTitle(independentQuestId);
        questToolsStatus="Navigating · "+name+" · "+QuestPointLabel(point);
        if(independentTravelOwned){IndependentQuestTravel(point.Step,point.Territory,now);return;}
        if(WorkflowTravelActive() || Conditions[ConditionFlag.Casting] || VisibleFollowAddon("SelectYesno") || WorkflowWait(now)!=null)return;
        uint id=IndependentStepPolicy.Number(point.Step,"DataId");
        var target=Client.TerritoryType!=point.Territory || id==0?null:Objects.FirstOrDefault(o=>o.IsTargetable &&
            o.BaseId==id && Vector3.DistanceSquared(o.Position,point.Position)<625);
        Vector3 where=target?.Position??point.Position;
        float range=target!=null?InteractionLimit(target):point.Action=="WalkTo"?1f:2.5f;
        if(Client.TerritoryType!=point.Territory || Vector3.Distance(player.Position,where)>range)
        {
            if(!IndependentQuestTravel(point.Step,point.Territory,now,target) || Client.TerritoryType!=point.Territory)return;
            bool flight=(!point.Step.TryGetProperty("Mount",out var mount)||mount.ValueKind!=JsonValueKind.False) &&
                (!point.Step.TryGetProperty("Fly",out var fly)||fly.ValueKind!=JsonValueKind.False);
            if(!IndependentWalk(where,range,now,allowFlight:flight,interactionTarget:target,useInteractionRegion:target!=null,
                keepMount:mount.ValueKind!=JsonValueKind.False,questTargetId:id))return;
        }
        StopIndependentQuest("Arrived · "+name+" · continue manually.");
    }
}
