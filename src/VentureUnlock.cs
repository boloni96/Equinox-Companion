using System.Numerics;
using System.Text.Json;
using Dalamud.Bindings.ImGui;
using Dalamud.Game.ClientState.Conditions;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.Game.UI;
using FFXIVClientStructs.FFXIV.Client.Game.Control;

namespace EquinoxCompanion;

public sealed partial class Plugin
{
    // One explicitly requested preparation visit owns exactly one helper run at a time.
    private sealed class VentureQuestVisit
    {
        public uint Quest;
        public int Guild;
        public string RouteFailure="";
        public int BlockedSequence=-1;
        public string BlockedWalk="";
        public uint OfferNpc,OfferTerritory;
        public DateTimeOffset ResumeReadySince;
        public VentureRouteRecovery? Recovery;
        public bool WalkInsteadOfShard;
        public DateTimeOffset WaitingForLevel;
        public string Helper="",Stopped="",EncounterWork="",MapMessage="";
        public bool Fighting,SawFight,AtEncounter,Confirmed,Retry,Skip;
        public int RescueStep=-1;
        public uint RescueTerritory,RescueNpc,Enemy;
        public Vector3 Marker;
        public bool PlazaJumpSent,HawthorneDropStarted,MountedFlightTried;
        public readonly HashSet<ulong> Struck=[];
        public readonly HashSet<ulong> Unconfirmed=[];
        public readonly HashSet<(ulong Id,int Attempt)> Selected=[],Faced=[];
        public readonly Dictionary<ulong,int> Requests=[];
        public bool RainTried;
        public readonly HashSet<ulong> RescueSteps=[];
        public RescueRequest? PendingStrike;
        public DateTimeOffset NextStrike,RescueQuietSince,NextRescueDiagnostic;
    }

    private VentureQuestVisit? OwnedVentureQuest =>
        ventureRun is {Stage:VStage.Unlock,UnlockVisit:{} visit} run && run.Owner==independentQuestCharacter &&
        visit.Helper!="" && visit.Helper==independentQuestRun && visit.Quest==independentQuestId &&
        VentureUnlockPolicy.Supported(visit.Quest) ? visit : null;

    private bool UnlockCandidate(SharedCharacter c)
    {
        var rows=VSnapshot(c.Id)?.Rows;
        if(CanCheckStarter(c))return true;
        return VentureUnlockPolicy.Candidate(VS.VentureQuestNeeded.Contains(c.Id) ||
            rows!=null && VS.Owners.ContainsKey(c.Id) &&
            rows.Any(r=>r.Job==0 && r.Task==0 && !VS.HeldStarters.ContainsKey(VK(c.Id,r))),
            VS.BellResults.ContainsKey(c.Id),VS.Review.Contains(c.Id),rows?.Length??0);
    }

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

    private unsafe void StartVentureHelper(VRun run,VentureQuestVisit visit,DateTimeOffset now,uint guildQuest=0)
    {
        var journal=QuestManager.Instance();
        if(journal==null || Objects.LocalPlayer is not {} self)return;
        if(independentBook==null)
        {
            if(independentBookTask!=null){ventureStatus="Loading Quest Helper routes…";return;}
            visit.Stopped="Quest routes unavailable. Check the quest library.";
            return;
        }
        visit.Quest=guildQuest!=0?guildQuest:VentureUnlockPolicy.Choose(Client.TerritoryType,
            id=>QuestManager.Instance()->IsQuestAccepted(id),VentureCityReady);
        if(visit.Quest==0)
        {
            visit.Stopped="No verified city route. Accept a city version manually, then retry Helper.";
            return;
        }
        if(!journal->IsQuestAccepted(visit.Quest) && journal->NumAcceptedQuests>=30)
        {visit.Stopped="Free a quest journal slot, then retry Helper.";return;}
        if(!VentureUnlockPolicy.Supported(visit.Quest) || guildQuest!=0 &&
            guildQuest!=VentureUnlockPolicy.Guild(visit.Guild).Intro && guildQuest!=VentureUnlockPolicy.Guild(visit.Guild).Join)
        {visit.Stopped="This quest is outside the selected retainer classes.";return;}
        if(guildQuest==0 && (self.Level<17 || self.ClassJob.RowId is 0 or >=8 and <=18))
        {visit.Stopped="Switch to a level 17 or higher combat class and retry Helper.";return;}
        if(guildQuest!=0 && VentureSpace()<1)
        {visit.Stopped="Free space for the guild reward and retry Helper.";return;}
        // Run just this route. Never inherit the user's quest leveling or follow-up options.
        if(!StartIndependentQuest(visit.Quest,ventureHelper:true)){visit.Stopped=questToolsStatus;return;}
        visit.Helper=independentQuestRun;
        run.Deadline=now.AddMinutes(20);
        VentureNote(run.Target.Name,"Quest Helper · "+QuestTitle(visit.Quest)+" · "+
            (guildQuest!=0?VentureJob(visit.Guild):visit.Quest==VentureUnlockPolicy.Gridania?"Gridania":
                visit.Quest==VentureUnlockPolicy.Limsa?"Limsa Lominsa":"Ul'dah"));
    }

    // The two guild quests can finish independently. Re-read the journal and the
    // character's actual class levels between each route, including after a retry.
    private unsafe void ContinueVentureClasses(VRun run,VentureQuestVisit visit,DateTimeOffset now)
    {
        var target=run.Target;
        var state=PlayerState.Instance();
        if(state==null || !state->IsLoaded || QuestManager.Instance()==null)return;
        if(VSnapshot(target.Id) is not {} roster || !VentureSupplyPolicy.ChoicesMatch(VS,target.Id,roster.Rows,run.ClassPlan))
        {StopVentures("Class choices changed. Review Unlock & prepare again.");return;}
        SupplyObserve(target.Id);
        var owner=VS.Owners.GetValueOrDefault(target.Id);
        if(owner==null)return;
        if(visit.Guild!=0 && visit.Quest!=0 && QuestManager.IsQuestComplete(visit.Quest))
        {
            if(visit.Quest==VentureUnlockPolicy.Guild(visit.Guild).Join)
            {
                run.GuildsUnlocked++;
                VentureNote(target.Name,QuestTitle(visit.Quest)+" · guild quest complete");
            }
            run.UnlockVisit=visit=new();
        }
        if(visit.Retry){run.UnlockVisit=visit=new();run.Deadline=now.AddMinutes(20);}
        foreach(int job in run.ClassPlan.Select(c=>c.Job).Distinct())
        {
            int level=VentureSupplyPolicy.Cap(owner,job);
            if(level>0)continue;
            uint next=VentureUnlockPolicy.NextGuildQuest(job,level,
                id=>QuestManager.Instance()->IsQuestAccepted(id),QuestManager.IsQuestComplete);
            visit.Guild=job;
            if(next==0)
            {
                if(visit.WaitingForLevel==default)visit.WaitingForLevel=now;
                ventureStatus=target.Name+" · verifying "+VentureJob(job)+" level";
                if(now-visit.WaitingForLevel<TimeSpan.FromSeconds(8))return;
                visit.Stopped="Check that "+VentureJob(job)+" is unlocked on this character and retry Helper.";
            }
            if(visit.Stopped!="" || visit.Helper!="")
            {
                run.Deadline=now.AddMinutes(20);
                ventureStatus=target.Name+" · "+VentureJob(job)+" · Helper paused · "+
                    (visit.Stopped!=""?visit.Stopped:"Check the guild quest in your journal.");
                return;
            }
            StartVentureHelper(run,visit,now,next);
            return;
        }
        run.UnlockVerified=true;
        run.UnlockVisit=null;
        VentureNote(target.Name,"Class checks complete · continuing preparation at the bell");
        run.Go(VStage.Prepare,now,120);
    }

    private bool VentureUnlockBusy()=>VentureDuty() || QuestConversationVisible() || VisibleFollowAddon("SelectYesno") || VisibleFollowAddon("SelectOk") ||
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
            if(visit.AtEncounter || visit.Recovery!=null || Conditions[ConditionFlag.InCombat])run.Deadline=now.AddMinutes(20);
            ventureStatus=target.Name+" · "+(visit.Recovery is {} recovery?$"Route {recovery.Attempts+1} · ":"")+questToolsStatus;
            return;
        }
        var access=ObserveVentureAccess(target,now);
        bool busy=VentureUnlockBusy();
        if(!visit.Retry && !visit.Skip && access==VentureAccess.Locked && visit.BlockedSequence>=0 &&
            VentureUnlockPolicy.City(visit.Quest) && ResumeVentureRoute(visit,busy,now))
        {
            visit.Retry=true;
            VentureNote(target.Name,"Unlock route resumed · verified quest progress or quest giver in reach");
        }
        var next=VentureUnlockPolicy.Next(access,busy,visit.Stopped!="" || visit.Helper!="",visit.Retry);
        if(next==VentureUnlockNext.Wait)
        {
            ventureStatus=target.Name+(access==VentureAccess.Unknown?" · waiting for the quest journal":
                " · finish the current interaction to continue");
            return;
        }
        if(next==VentureUnlockNext.Prepare)
        {
            if(!run.AccessCounted)
            {
                bool already=visit.Helper=="" && visit.Stopped=="";
                if(already)run.AlreadyUnlocked++;else run.Unlocked++;
                run.AccessCounted=true;
                VentureNote(target.Name,(already?"Retainer Ventures already unlocked":"Retainer Ventures unlocked")+" · checking classes");
                run.UnlockVisit=visit=new();
            }
            ContinueVentureClasses(run,visit,now);
            return;
        }
        if(run.AccessCounted){StopVentures("Venture access changed during a guild visit. Check the journal.");return;}
        if(visit.Retry)
        {
            run.UnlockVisit=visit=new();
            run.Deadline=now.AddMinutes(20);
        }
        if(next==VentureUnlockNext.Pause)
        {
            run.Deadline=now.AddMinutes(20);
            ventureStatus=target.Name+" · Helper paused · "+(visit.BlockedSequence==0 && visit.OfferNpc!=0 &&
                visit.Stopped=="Stopped: "+visit.RouteFailure?
                "Route blocked. Walk up to the quest giver or accept the quest to resume.":
                visit.Stopped!=""?visit.Stopped:"Check your quest journal");
            return;
        }
        StartVentureHelper(run,visit,now);
    }

    private unsafe bool ResumeVentureRoute(VentureQuestVisit visit,bool busy,DateTimeOffset now)
    {
        var journal=QuestManager.Instance();
        if(busy || journal==null || independentQuestId!=0 || HelperInCutscene() || FollowStopTextEntryActive() ||
            QuestManualMovementHeld(now) || QuestToolsOtherOperation(true) || Conditions[ConditionFlag.InCombat] ||
            Conditions[ConditionFlag.Unconscious] || Conditions[ConditionFlag.InFlight] || IndependentMovementWindow())
        {visit.ResumeReadySince=default;return false;}
        bool accepted=journal->IsQuestAccepted(visit.Quest);
        bool atOffer=!accepted && visit.OfferNpc!=0 && Client.TerritoryType==visit.OfferTerritory &&
            Objects.Any(o=>o.BaseId==visit.OfferNpc && TargetWithinInteractionRange(o));
        int sequence=accepted?QuestManager.GetQuestSequence(visit.Quest):0;
        if(!VentureUnlockPolicy.MayResumeRoute(visit.Quest,visit.BlockedSequence,visit.RouteFailure,
            visit.Stopped,accepted,sequence,atOffer))
        {visit.ResumeReadySince=default;return false;}
        // Do not seize a manually opened conversation between dialogue pages.
        if(visit.ResumeReadySince==default)visit.ResumeReadySince=now;
        return now-visit.ResumeReadySince>=TimeSpan.FromSeconds(1.5);
    }

    // Bind the encounter to the actual route and the immediately following interaction.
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
        if(!step.TryGetProperty("KillEnemyDataIds",out var kills) || kills.ValueKind!=JsonValueKind.Array ||
            kills.GetArrayLength()!=1 || !kills[0].TryGetUInt32(out var enemy) ||
            !VentureUnlockPolicy.Rescue(visit.Quest,independentSequence,territory,npc,enemy,marker))
        {StopIndependentQuest("Unrecognized rescue objective. Continue manually.",true);return;}
        visit.RescueStep=independentStep;
        visit.RescueTerritory=territory;visit.RescueNpc=npc;visit.Enemy=enemy;visit.Marker=marker;
        string work=Convert.ToHexString(IndependentWork());
        if(visit.EncounterWork=="")visit.EncounterWork=work;
        if(visit.Fighting)
        {
            visit.Fighting=false;
            if(Client.TerritoryType==territory && Objects.LocalPlayer is {} player &&
                Vector3.DistanceSquared(player.Position,marker)<25*25)visit.SawFight=true;
        }
        bool present=Client.TerritoryType==territory && Objects.Any(o=>o.BaseId==npc && o.IsTargetable &&
            Vector3.DistanceSquared(o.Position,marker)<25*25);
        bool close=Client.TerritoryType==territory && Objects.LocalPlayer is {} local &&
            Vector3.DistanceSquared(local.Position,marker)<=25*25;
        if(close && !FlightActive && !Conditions[ConditionFlag.InFlight] && Objects.LocalPlayer is {} atRescue &&
            (visit.AtEncounter || Vector3.DistanceSquared(atRescue.Position,marker)<=16 ||
             ventureRun?.Request.RescueAttacks==true && Objects.OfType<Dalamud.Game.ClientState.Objects.Types.IBattleNpc>()
                .Any(e=>RescueTarget(visit,e,atRescue) && Vector3.DistanceSquared(e.Position,atRescue.Position)<=15*15)) &&
            (Conditions[ConditionFlag.MountOrOrnamentTransition] || WaitForGroundDismount(now)))
        {
            questToolsStatus="Dismounting at the rescue";return;
        }
        if(close && !FlightActive && !Conditions[ConditionFlag.Mounted] &&
            !Conditions[ConditionFlag.InFlight] && HandleRescueEnemies(visit,now))
        {
            independentStepSince=now;
            return;
        }
        if(close && VentureUnlockPolicy.CanResume(Conditions[ConditionFlag.InCombat],present,visit.SawFight,
            visit.EncounterWork!=work,visit.Confirmed))
        {
            // A single hit may end the encounter between journal polls. Allow
            // the object table to settle before clicking through to the NPC.
            if(visit.RescueQuietSince==default)visit.RescueQuietSince=now;
            if(now-visit.RescueQuietSince<TimeSpan.FromSeconds(1)){
                questToolsStatus="Checking the rescued NPC";return;
            }
            StopIndependentWalk("Rescue complete");
            visit.AtEncounter=false;
            visit.Confirmed=visit.SawFight=false;
            visit.RescueStep=-1;
            NextIndependentStep(now);
            return;
        }
        visit.RescueQuietSince=default;
        if(!visit.AtEncounter)
        {
            questToolsStatus="Navigator · approaching the rescue";
            if(!IndependentQuestTravel(step,territory,now) || Client.TerritoryType!=territory)return;
            bool airborne=Conditions[ConditionFlag.InFlight];
            if(!FlightActive && !airborne && !Conditions[ConditionFlag.MountOrOrnamentTransition] &&
                Objects.LocalPlayer is {} traveller && visit.Recovery==null && !IndependentOtherTravelBusy() &&
                QuestMountPolicy.CanFlyToRescue(Conditions[ConditionFlag.Mounted],Control.CanFly,RescueJournalMatches(visit),
                    visit.MountedFlightTried,Vector3.Distance(traveller.Position,marker)))
            {
                visit.MountedFlightTried=true;
                if(StartIndependentFlight(marker,.6f,now,true,true)){
                    RecordTravelPrompt("Venture mounted rescue flight",new{visit.Quest,territory});
                    return;
                }
            }
            if(!IndependentWalk(marker,.6f,now,allowFlight:airborne,preferFlight:airborne,keepMount:true)){questToolsStatus+=" · "+independentWalkStatus;return;}
            StopIndependentWalk("Reached the rescue");
            visit.AtEncounter=true;
        }
        independentStepSince=now;
        questToolsStatus=visit.SawFight || visit.Confirmed ?
            "Waiting for the rescued NPC or a journal update" :
            ventureRun?.Request.RescueAttacks==true?"Waiting for verified rescue enemies · manual combat also works":
            "Fight manually here · Helper resumes when the rescued NPC is available";
    }
}
