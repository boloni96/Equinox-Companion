using System.Numerics;
using System.Text.Json;
using Dalamud.Bindings.ImGui;
using Dalamud.Game.ClientState.Conditions;
using FFXIVClientStructs.FFXIV.Client.Game;

namespace EquinoxCompanion;

public sealed partial class Plugin
{
    // One explicitly requested preparation visit owns exactly one helper run at a time.
    private sealed class VentureQuestVisit
    {
        public uint Quest;
        public string Helper="",Stopped="",EncounterWork="",MapMessage="";
        public bool Fighting,SawFight,AtEncounter,Confirmed,Retry,Skip;
    }

    private VentureQuestVisit? OwnedVentureQuest =>
        ventureRun is {Stage:VStage.Unlock,UnlockVisit:{} visit} run && run.Owner==independentQuestCharacter &&
        visit.Helper!="" && visit.Helper==independentQuestRun && visit.Quest==independentQuestId &&
        VentureUnlockPolicy.Supported(visit.Quest) ? visit : null;

    private bool UnlockCandidate(SharedCharacter c)=>VentureUnlockPolicy.Candidate(
        VS.VentureQuestNeeded.Contains(c.Id),VS.BellResults.ContainsKey(c.Id),VS.Review.Contains(c.Id),
        VSnapshot(c.Id)?.Rows.Length??0);

    private void DrawVentureQuestControls(VentureQuestVisit visit)
    {
        if(!Player.IsLoaded || visit.Quest==0 && visit.Stopped=="")return;
        if(visit.Quest==0 && ImGui.SmallButton("Open unlock quests##paused"))OpenVentureQuestLibrary();
        if(visit.Quest!=0 && ImGui.SmallButton("Map##venture-quest"))
        {
            var row=questCatalogue.FirstOrDefault(q=>q.Id==visit.Quest);
            if(row!=null){UseQuestPoint(row,false);visit.MapMessage=questMapMessage;}
            else visit.MapMessage="Quest catalogue is still loading.";
        }
        bool paused=visit.Stopped!="" && independentQuestId==0;
        if(paused || visit.AtEncounter)
        {
            ImGui.BeginDisabled(Conditions[ConditionFlag.InCombat] || Conditions[ConditionFlag.BetweenAreas] ||
                Conditions[ConditionFlag.BetweenAreas51] || VisibleFollowAddon("SelectYesno"));
            SameLineIfFits(180);
            if(paused)
            {
                if(ImGui.SmallButton("Retry Helper"))visit.Retry=true;
            }
            else if(ImGui.SmallButton("Fight already done"))visit.Confirmed=true;
            SameLineIfFits(130);
            if(ImGui.SmallButton("Skip character"))visit.Skip=true;
            ImGui.EndDisabled();
            MarketHelp("Leave this quest unfinished and continue with the next character. No preparation or purchases for this character.");
        }
        if(visit.MapMessage!="")ImGui.TextWrapped(visit.MapMessage);
    }

    private void BeginVentureUnlock(VRun run,DateTimeOffset now)
    {
        if(run.Owner!=Player.ContentId || VS.Review.Contains(run.Target.Id) ||
            VS.BellResults.ContainsKey(run.Target.Id) || Player.HomeWorld.RowId!=Player.CurrentWorld.RowId)
        {
            SkipVentureStop(run,now,"Check the home World, hired retainers and transaction holds before unlocking");
            return;
        }
        run.UnlockVisit=new();
        run.Go(VStage.Unlock,now,1200);
        ventureStatus=run.Target.Name+" · checking Retainer Ventures";
    }

    private void StopVentureUnlock(VRun run,string reason)
    {
        if(run.UnlockVisit==null)return;
        if(OwnedVentureQuest==run.UnlockVisit)StopIndependentQuest(reason);
        run.UnlockVisit=null;
    }

    private bool VentureCityReady(uint id)=>id switch
    {
        VentureUnlockPolicy.Gridania=>IndependentCrystalUnlocked("Gridania") &&
            IndependentCrystalUnlocked("East Shroud - Hawthorne Hut") &&
            IndependentCrystalUnlocked("[Gridania] Leatherworkers' Guild & Shaded Bower"),
        VentureUnlockPolicy.Limsa=>IndependentCrystalUnlocked("Limsa Lominsa") &&
            IndependentCrystalUnlocked("Western La Noscea - Aleport"),
        VentureUnlockPolicy.Uldah=>IndependentCrystalUnlocked("Ul'dah") &&
            IndependentCrystalUnlocked("Eastern Thanalan - Camp Drybone") &&
            IndependentCrystalUnlocked("[Ul'dah] Sapphire Avenue Exchange"),
        _=>false
    };

    private unsafe void StartVentureHelper(VRun run,VentureQuestVisit visit,DateTimeOffset now)
    {
        var journal=QuestManager.Instance();
        if(journal==null || Objects.LocalPlayer is not {} self)return;
        if(independentBook==null)
        {
            if(independentBookTask!=null){ventureStatus="Loading Quest Helper routes…";return;}
            visit.Stopped="Quest routes unavailable. Check the quest library.";
            return;
        }
        visit.Quest=VentureUnlockPolicy.Choose(Client.TerritoryType,
            id=>QuestManager.Instance()->IsQuestAccepted(id),VentureCityReady);
        if(visit.Quest==0)
        {
            visit.Stopped="No verified city route. Accept a city version manually, then retry Helper.";
            return;
        }
        if(!journal->IsQuestAccepted(visit.Quest) && journal->NumAcceptedQuests>=30)
        {visit.Stopped="Free a quest journal slot, then retry Helper.";return;}
        if(self.Level<17 || self.ClassJob.RowId is 0 or >=8 and <=18)
        {visit.Stopped="Switch to a level 17 or higher combat class and retry Helper.";return;}
        // Run just this route. Never inherit the user's quest leveling or follow-up options.
        if(!StartIndependentQuest(visit.Quest,ventureHelper:true)){visit.Stopped=questToolsStatus;return;}
        visit.Helper=independentQuestRun;
        run.Deadline=now.AddMinutes(20);
        VentureNote(run.Target.Name,"Quest Helper · "+VentureBellPolicy.UnlockQuest+" · "+
            (visit.Quest==VentureUnlockPolicy.Gridania?"Gridania":visit.Quest==VentureUnlockPolicy.Limsa?"Limsa Lominsa":"Ul'dah"));
    }

    private bool VentureUnlockBusy()=>VentureDuty() || QuestConversationVisible() || VisibleFollowAddon("SelectYesno") ||
        Conditions[ConditionFlag.Casting] || Conditions[ConditionFlag.OccupiedInEvent] ||
        Conditions[ConditionFlag.OccupiedInQuestEvent] || Conditions[ConditionFlag.MountOrOrnamentTransition] ||
        Conditions[ConditionFlag.OccupiedSummoningBell] || WorkflowTravelActive();

    private void TickVentureUnlock(VRun run,DateTimeOffset now)
    {
        var visit=run.UnlockVisit!;
        var target=run.Target;
        if(now>run.Deadline){StopVentures("Quest timed out on "+target.Name+" · "+ventureStatus);return;}
        if(Conditions[ConditionFlag.LoggingOut] || Player.IsLoaded && Player.ContentId!=run.Owner)
        {StopVentures("Character changed during the unlock.");return;}
        if(!Player.IsLoaded || Conditions[ConditionFlag.BetweenAreas] || Conditions[ConditionFlag.BetweenAreas51])return;
        if(CurrentSharedCharacter()?.Id!=target.Id || Player.ContentId.ToString()!=target.ContentId ||
            Player.CurrentWorld.RowId!=Player.HomeWorld.RowId || VS.Review.Contains(target.Id))
        {StopVentures("Character, home World or transaction status changed during the unlock.");return;}
        if((independentQuestId!=0 && OwnedVentureQuest!=visit) || questChainActive || nativeEventActive ||
            eventAccountActive || questRecorderActive || assignedLogin!=null)
        {StopVentures("Another task started during the unlock.");return;}
        if(visit.Stopped.Contains("by you",StringComparison.OrdinalIgnoreCase))
        {StopVentures("Unlock & prepare stopped by you.");return;}
        if(visit.Skip && !VentureUnlockBusy())
        {
            StopVentureUnlock(run,"Skipping this unlock.");
            run.UnlockNeeded.Add(target.Name);
            SkipVentureStop(run,now,"Unlock skipped by you");
            return;
        }
        if(OwnedVentureQuest==visit)
        {
            if(visit.AtEncounter || Conditions[ConditionFlag.InCombat])run.Deadline=now.AddMinutes(20);
            ventureStatus=target.Name+" · "+questToolsStatus;
            return;
        }
        var access=ObserveVentureAccess(target,now);
        var next=VentureUnlockPolicy.Next(access,VentureUnlockBusy(),visit.Stopped!="" || visit.Helper!="",visit.Retry);
        if(next==VentureUnlockNext.Wait)
        {
            ventureStatus=target.Name+(access==VentureAccess.Unknown?" · waiting for the quest journal":
                " · finish the current interaction to continue");
            return;
        }
        if(next==VentureUnlockNext.Prepare)
        {
            bool already=visit.Helper=="" && visit.Stopped=="";
            if(already)run.AlreadyUnlocked++;else run.Unlocked++;
            run.UnlockVerified=true;
            run.UnlockVisit=null;
            VentureNote(target.Name,(already?"Already unlocked":"Retainer Ventures unlocked")+" · continuing preparation");
            run.Go(VStage.Prepare,now,120);
            return;
        }
        if(visit.Retry)
        {
            run.UnlockVisit=visit=new();
            run.Deadline=now.AddMinutes(20);
        }
        if(next==VentureUnlockNext.Pause)
        {
            run.Deadline=now.AddMinutes(20);
            ventureStatus=target.Name+" · Helper paused · "+(visit.Stopped!=""?visit.Stopped:"Check your quest journal");
            return;
        }
        StartVentureHelper(run,visit,now);
    }

    // Only the three known approach markers are routed. All combat is manual.
    private void NavigateVentureEncounter(VentureQuestVisit visit,JsonElement step,JsonElement steps,uint territory,DateTimeOffset now)
    {
        if(independentStep+1>=steps.GetArrayLength() || IndependentStepPolicy.Text(step,"EnemySpawnType")!="AutoOnEnterArea" ||
            !step.TryGetProperty("Position",out var pos))
        {StopIndependentQuest("Unknown encounter location. Continue manually.",true);return;}
        var after=steps[independentStep+1];
        uint npc=IndependentStepPolicy.Number(after,"DataId");
        if(!VentureUnlockPolicy.Encounter(visit.Quest,independentSequence,territory,npc) ||
            IndependentStepPolicy.Text(after,"InteractionType")!="Interact" ||
            IndependentStepPolicy.Number(after,"TerritoryId")!=territory)
        {StopIndependentQuest("Encounter route changed. Check the next journal step.",true);return;}
        var marker=new Vector3(pos.GetProperty("X").GetSingle(),pos.GetProperty("Y").GetSingle(),pos.GetProperty("Z").GetSingle());
        string work=Convert.ToHexString(IndependentWork());
        if(visit.EncounterWork=="")visit.EncounterWork=work;
        if(visit.Fighting)
        {
            visit.Fighting=false;
            if(Client.TerritoryType==territory && Objects.LocalPlayer is {} player &&
                Vector3.DistanceSquared(player.Position,marker)<60*60)visit.SawFight=true;
        }
        bool present=Client.TerritoryType==territory && Objects.Any(o=>o.BaseId==npc && o.IsTargetable &&
            Vector3.DistanceSquared(o.Position,marker)<25*25);
        if(VentureUnlockPolicy.CanResume(Conditions[ConditionFlag.InCombat],present,visit.SawFight,
            visit.EncounterWork!=work,visit.Confirmed))
        {
            visit.AtEncounter=false;
            visit.Confirmed=visit.SawFight=false;
            NextIndependentStep(now);
            return;
        }
        if(!visit.AtEncounter)
        {
            questToolsStatus="Navigator · approaching the manual fight";
            if(!IndependentQuestTravel(step,territory,now) || Client.TerritoryType!=territory)return;
            if(!IndependentWalk(marker,.6f,now,allowFlight:false))return;
            StopIndependentWalk("Reached the manual fight");
            visit.AtEncounter=true;
        }
        independentStepSince=now;
        questToolsStatus=visit.SawFight || visit.Confirmed ?
            "Waiting for the rescued NPC or a journal update" :
            "Fight manually here · Helper resumes when the rescued NPC is available";
    }
}
