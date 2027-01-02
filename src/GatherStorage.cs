using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Game.ClientState.Objects.Enums;

namespace EquinoxCompanion;

public sealed partial class Plugin
{
    private enum GatherStop { Node, Pause, Travel, Bell, Entrust, Verify }
    private sealed class GatherTrip(ulong owner,GatherStorageSettings settings,DateTimeOffset now)
    {
        internal readonly ulong Owner=owner;
        internal readonly GatherStorageSettings Settings=settings;
        internal GatherStop Step;
        internal GatherStop? Reopen;
        internal DateTimeOffset Deadline=now.AddMinutes(10),Next;
        internal bool Paused,Opened,Walking,Travel;
        internal string ListKey="";
        internal bool FullStop;
        internal readonly WorkshopReceiptRecheck SpaceCheck=new();
        internal Dictionary<uint,uint> Before=[];
        internal Dictionary<uint,int> Moved=[];
    }
    private GatherTrip? gatherStorageTrip;
    private DateTimeOffset gatherStorageNext,gatherSawActive;
    private ulong gatherSawOwner;
    private string gatherActiveKey="";
    private string gatherStorageStatus="";
    private ulong gatherStorageBlocked;
    private void DrawGatherStorage()
    {
        if(!Player.IsLoaded)return;
        var id=Player.ContentId;
        var cfg=config.GatherStorage.GetValueOrDefault(id)??new();
        SameLineIfFits(ButtonWidth("GBR storage…"));
        if(ImGui.SmallButton(gatherStorageTrip!=null?"GBR · storing…":cfg.Enabled?"GBR storage · on":"GBR storage…"))
            ImGui.OpenPopup("GBR storage");
        if(!ImGui.BeginPopup("GBR storage"))return;
        try{
            ImGui.PushTextWrapPos(ImGui.GetCursorPosX()+ImGui.GetFontSize()*29);
            try{
                var active=cfg.Enabled;
                if(ImGui.Checkbox("Auto-store during Auto-Gather · this character",ref active))
                    cfg=cfg with{Enabled=active};
                ImGui.BeginDisabled(gatherStorageTrip!=null);
                string Pick(string label,string value,bool crystal){
                    if(ImGui.BeginCombo(label,value==""?"Off":value==GatherStoragePolicy.Gathered?"All gatherable materials":value)){
                        if(ImGui.Selectable("Off",value==""))value="";
                        if(!crystal && ImGui.Selectable("All gatherable materials",value==GatherStoragePolicy.Gathered))value=GatherStoragePolicy.Gathered;
                        foreach(var p in config.RetrievalPresets.Where(p=>!p.ArtisanPreset).OrderBy(p=>p.Name))
                            if(ImGui.Selectable(p.Name,value==p.Name))value=p.Name;
                        ImGui.EndCombo();
                    }
                    return value;
                }
                cfg=cfg with{Materials=Pick("Bags",cfg.Materials,false),Crystals=Pick("Crystals",cfg.Crystals,true)};
                int room=cfg.FreeSlots,cap=cfg.CrystalLimit;
                if(ImGui.SliderInt("Free bag slots",ref room,0,10))cfg=cfg with{FreeSlots=room};
                WorkshopInfoHover("Set 0 to wait for full bags. A confirmed GBR inventory-full stop also triggers pickup. Manual stops stay off. Temporary gathering or crafting lists stay in control.");
                if(ImGui.SliderInt("Shard / crystal / cluster",ref cap,9000,9999))cfg=cfg with{CrystalLimit=cap};
                ImGui.EndDisabled();
                if(cfg!=config.GatherStorage.GetValueOrDefault(id) && (cfg.Enabled || config.GatherStorage.ContainsKey(id) || cfg!=new GatherStorageSettings())){
                    config.GatherStorage[id]=cfg;gatherStorageBlocked=0;SaveConfiguration();
                    if(!cfg.Enabled && gatherStorageTrip!=null)StopGatherStorage("Disabled by you.");
                }
                ImGui.TextWrapped("Requires a normal GBR list with retainer counting and Allagan Tools.");
                ImGui.TextWrapped("FC workshop bell · this character’s retainers · plan destination or usual assignments");
                ImGui.TextWrapped("Deposit matching gatherables above Keep. Only capped types use the crystal plan.");
                SameLineIfFits(32);
                WorkshopInfoHint("Gear, submarine parts, frames and Dive Credits stay in bags.");
                if(gatherStorageStatus!="")ImGui.TextWrapped(gatherStorageStatus);
                if(gatherStorageTrip!=null && ImGui.Button("Stop storage · leave gathering paused"))StopGatherStorage("Stopped by you.");
                if(gatherStorageBlocked==id && ImGui.Button("Check again when GBR is running")){gatherStorageBlocked=0;gatherStorageStatus="";}
            }finally{ImGui.PopTextWrapPos();}
        }finally{ImGui.EndPopup();}
    }

    private void StopGatherStorage(string reason)
    {
        var trip=gatherStorageTrip;
        if(trip==null)return;
        gatherStorageTrip=null;gatherStorageBlocked=trip.Owner;
        if((trip.Step==GatherStop.Entrust || trip.Reopen==GatherStop.Entrust) && organizeRunning)StopOrganize("Stopped · "+reason);
        if(trip.Travel && (estateTrip!=null || estateHomeReturn!=null))StopEstateTravel(reason);
        if(trip.Walking && workshopWalking){workshopWalking=false;StopIndependentWalk(reason);}
        gatherStorageStatus=reason+(trip.Paused?" · GBR paused. Check stock before restarting.":"");
        PrintEquinox("GBR storage · "+gatherStorageStatus);
        RecordTravelPrompt("GBR storage stopped",new{trip.Owner,trip.Step,reason,trip.Moved});
    }

    private StorageRoute[] GatherRoutes(GatherStorageSettings cfg)
    {
        var parts=Enumerable.Range(1,40).Select(id=>WeeklyItem((ushort)id)).ToHashSet();
        parts.Add(SubmarineKits.Credit);
        for(uint id=26508;id<26528;id++)parts.Add(id);
        var materials=workshopGatherableIds??=WorkshopGatherableIds();
        return GatherStoragePolicy.Routes(cfg,FrameBags(),ReadChestContainer(2001),
            config.RetrievalPresets.Where(p=>!p.ArtisanPreset),OrganizeCategory,materials.Contains,parts);
    }

    private unsafe void TickGatherStorage(DateTimeOffset now)
    {
        if(now<gatherStorageNext)return;
        gatherStorageNext=now.AddMilliseconds(gatherStorageTrip==null?1000:250);
        try{
            if(gatherStorageTrip==null){
                if(!Player.IsLoaded || !config.EnableRetriever || gatherStorageBlocked==Player.ContentId ||
                    config.GatherStorage.GetValueOrDefault(Player.ContentId) is not {Enabled:true} cfg ||
                    config.FleetGatherResumeCharacter!=0 || ArtisanWorkActive || artisanPause!=null || FrameConflict() ||
                    WorkflowTravelActive() || assignedLogin!=null || Conditions[ConditionFlag.InCombat] ||
                    Conditions[ConditionFlag.BoundByDuty] || Conditions[ConditionFlag.OccupiedSummoningBell] ||
                    !FleetBagsLoaded() || StorageOperationsPending() || !GatherBuddyLoaded())return;
                bool running=AutoGatherEnabled();
                if(running){
                    if(gatherSawOwner!=Player.ContentId){gatherSawOwner=Player.ContentId;gatherActiveKey="";}
                    gatherSawActive=now;
                    if(!workshopSavedTotals && !workshopBagsOnly && !workshopOtherList && workshopClock is {Kind:"GBR"} clock && clock.Owner==Player.ContentId)gatherActiveKey=clock.Key;
                }else if(gatherSawOwner!=Player.ContentId || now-gatherSawActive>TimeSpan.FromSeconds(15) ||
                    GatherStopReason()!="Inventory is full")return;
                if(!ReadChestContainer(2001).Any(s=>GatherStoragePolicy.CrystalDue(cfg,s)) &&
                    !GatherStoragePolicy.MaterialDue(cfg,FrameBags().Count(s=>s.Item==0)))return;
                if(TemporaryGatheringWork()!=null)return;
                var current=GatherProgress(true);
                if(current==null || current.Value.Left<=0){
                    gatherStorageStatus="Waiting for an unfinished GBR list with retainer counting.";return;
                }
                if(!running && !GatherStoragePolicy.RecoverFullStop(true,GatherStopReason(),FrameBags().Count(s=>s.Item==0),
                    gatherActiveKey,current.Value.Key,current.Value.Left))return;
                gatherStorageTrip=new(Player.ContentId,cfg,now){ListKey=current.Value.Key};
                gatherStorageStatus="Waiting for the current gathering node";
            }
            var j=gatherStorageTrip;
            if(now>j.Deadline || !config.EnableRetriever || config.GatherStorage.GetValueOrDefault(j.Owner)!=j.Settings ||
                !Player.IsLoaded || Player.ContentId!=j.Owner || Conditions[ConditionFlag.LoggingOut] ||
                Conditions[ConditionFlag.InCombat] || Conditions[ConditionFlag.BoundByDuty] || !GatherBuddyLoaded() ||
                VentureBusy || fleetTour!=null || fleetRun!=null || assignedLogin!=null || workshopRunning ||
                workshopCombinedStage!=0 || deliveryRun.Length!=0 || TraderRunning)
                throw new InvalidOperationException("Timeout, owner, settings or active routine changed.");
            if(Conditions[ConditionFlag.BetweenAreas] || Conditions[ConditionFlag.BetweenAreas51] ||
                HelperInCutscene() || !FleetBagsLoaded() || StorageOperationsPending() || now<j.Next)return;
            if(j.Step is GatherStop.Node or GatherStop.Pause){
                ObserveGathering(now,true);
                if(!j.Paused && !AutoGatherEnabled()){
                    if(!j.FullStop){
                        var progress=GatherProgress(true);
                        if(progress==null || !GatherStoragePolicy.RecoverFullStop(true,GatherStopReason(),
                            FrameBags().Count(s=>s.Item==0),j.ListKey,progress.Value.Key,progress.Value.Left)){
                            gatherStorageTrip=null;gatherStorageStatus="GBR stopped. No automatic restart.";return;
                        }
                        j.FullStop=true;
                    }
                    gatherHandoff.FullInventoryStop(now);
                }
                if(j.Paused && !j.FullStop && gatherHandoff.Working && !AutoGatherEnabled() && TemporaryGatheringWork()==null){
                    EnableAutoGather(true);j.Paused=false;j.Step=GatherStop.Node;
                    gatherHandoff.FinishingNode();return;
                }
                if(!j.Paused && !j.FullStop && ApproachWait(now) is {} approach){
                    j.Deadline=now.AddMinutes(10);gatherStorageStatus=approach;return;
                }
                if(!gatherHandoff.CanPause(now) || VisibleFollowAddon("SelectYesno"))return;
                if(TemporaryGatheringWork()!=null || config.FleetGatherResumeCharacter!=0 || ArtisanWorkActive ||
                    artisanPause!=null || WorkflowTravelActive())throw new InvalidOperationException("Another routine has control.");
                if(!j.Paused){
                    if(GatherProgress(true) is not {} still || still.Key!=j.ListKey || still.Left==0 ||
                        j.FullStop==AutoGatherEnabled()){
                        gatherStorageTrip=null;gatherStorageStatus="GBR list changed or finished.";return;
                    }
                    if(WorkshopGatherRetainers(true,out _)==null)throw new InvalidOperationException("Check GBR retainer counting and Allagan Tools.");
                    if(GatherRoutes(j.Settings).Length==0){gatherStorageTrip=null;return;}
                    if(!OwnFleetWorkshop() && AddressOf(EstateDestinationHouse(0)) is not {Apartment:false})
                        throw new InvalidOperationException("No verified FC workshop destination.");
                    if(!j.FullStop){
                        if(ApproachWait(now,true) is {} finalCheck){gatherStorageStatus=finalCheck;return;}
                        EnableAutoGather(false);
                    }
                    gatherApproach.Clear();nextApproachCheck=default;
                    j.Paused=true;gatherHandoff.Paused(now);j.Step=GatherStop.Pause;
                    gatherSawOwner=0;gatherActiveKey="";
                    gatherStorageStatus="Confirming Auto-Gather pause";return;
                }
                if(AutoGatherEnabled())throw new InvalidOperationException("GBR did not confirm the pause.");
                gatherHandoff.Released();
                if(OwnFleetWorkshop()){j.Step=GatherStop.Bell;j.Deadline=now.AddMinutes(3);return;}
                StartEstateTravelCommand(EstateTravelCommand.Parse("ws")!.Value,refreshYard:true);
                if(estateTrip==null && estateHomeReturn==null)throw new InvalidOperationException(estateTravelStatus);
                j.Step=GatherStop.Travel;j.Travel=true;j.Next=now.AddSeconds(4);j.Deadline=now.AddMinutes(10);
                gatherStorageStatus="Travelling to your FC workshop";return;
            }
            if(AutoGatherEnabled())throw new InvalidOperationException("Auto-Gather was restarted outside this trip.");
            if(j.Step==GatherStop.Travel){
                if(WorkflowTravelActive())return;
                j.Travel=false;j.Step=GatherStop.Bell;j.Deadline=now.AddMinutes(3);
            }
            if(!OwnFleetWorkshop() || Player.CurrentWorld.RowId!=Player.HomeWorld.RowId)
                throw new InvalidOperationException("Did not reach your home FC workshop.");
            if(j.Step==GatherStop.Bell){
                if(j.Reopen==GatherStop.Verify)
                {
                    j.Reopen=null;
                    j.Step=GatherStop.Verify;
                    j.Deadline=now.AddMinutes(2);
                    return;
                }
                gatherStorageStatus="Opening the workshop summoning bell";
                if(!VisibleFollowAddon("RetainerList")){
                    if(Conditions[ConditionFlag.OccupiedSummoningBell] || Objects.LocalPlayer is not {} self)return;
                    var bell=Objects.Where(o=>o.IsTargetable && o.ObjectKind is ObjectKind.EventObj or ObjectKind.EventNpc &&
                        string.Equals(DataManager.GetExcelSheet<Lumina.Excel.Sheets.EObjName>(Dalamud.Game.ClientLanguage.English)
                            .GetRowOrDefault(o.BaseId)?.Singular.ToString(),"summoning bell",StringComparison.OrdinalIgnoreCase))
                        .OrderBy(o=>Vector3.DistanceSquared(self.Position,o.Position)).FirstOrDefault();
                    if(bell==null)return;
                    j.Walking=true;
                    if(ApproachWorkshopTarget(bell,4,now) && HousingInteract(bell)){
                        j.Walking=false;j.Opened=true;j.Next=now.AddSeconds(2);
                    }
                    return;
                }
                if(!j.Opened || !RetainerToolsContext() || !ReadSellerRetainers().Any())return;
                if(j.Reopen==GatherStop.Entrust)
                {
                    if(organizeRunning && !ResumeDisconnectedOrganizer(now))return;
                    j.Reopen=null;
                    j.Step=GatherStop.Entrust;
                    j.Deadline=now.AddMinutes(20);
                    return;
                }
                var counts=WorkshopGatherRetainers(true,out _)??throw new InvalidOperationException("Retainer counting unavailable.");
                var rules=GatherRoutes(j.Settings);
                if(rules.Length==0)throw new InvalidOperationException("Inventory changed. Review the saved plans.");
                j.Before=rules.SelectMany(r=>r.Items).Distinct().ToDictionary(id=>id,id=>counts(id));
                retrievalError="";
                StartStorageRouting(rules,true,temporarySelection:true);
                if(!organizeRunning)throw new InvalidOperationException(retrievalError.Length==0?"Check retainer access and plans.":retrievalError);
                j.Step=GatherStop.Entrust;j.Deadline=now.AddMinutes(20);
                RecordTravelPrompt("GBR workshop entrust",new{j.Owner,j.Settings,rules});
                return;
            }
            if(j.Step==GatherStop.Entrust){
                gatherStorageStatus=organizeStatus;
                if(organizeRunning)return;
                if(organizePending!=null || organizerDeferred>0 || !organizeStatus.StartsWith("Complete",StringComparison.Ordinal) ||
                    organizerEntrusted.Count==0)throw new InvalidOperationException(organizeStatus);
                j.Moved=new(organizerEntrusted);
                j.Step=GatherStop.Verify;j.Deadline=now.AddMinutes(2);
            }
            if(j.Opened && VisibleFollowAddon("RetainerList")){CloseSellerAddon("RetainerList");return;}
            if(Conditions[ConditionFlag.OccupiedSummoningBell] || VisibleFollowAddon("SelectYesno"))return;
            gatherStorageStatus="Verifying bag space and retainer totals";
            bool room=!GatherStoragePolicy.MaterialDue(j.Settings,FrameBags().Count(s=>s.Item==0)) &&
                !ReadChestContainer(2001).Any(s=>GatherStoragePolicy.CrystalDue(j.Settings,s));
            if(!j.SpaceCheck.Ready(room,now,"Still at the storage limit. Check remaining space and Keep amounts."))return;
            var check=WorkshopGatherRetainers(true,out _);
            if(check==null || !GatherStoragePolicy.CountsSettled(j.Before,j.Moved,check))return;
            if(TemporaryGatheringWork()!=null || ArtisanWorkActive || FollowTransitionBusy())return;
            if(GatherProgress(true) is not {} remaining || remaining.Key!=j.ListKey || remaining.Left<=0){
                gatherStorageTrip=null;gatherStorageStatus="Stored materials. The list changed or finished, so GBR stayed off.";
                PrintEquinox(gatherStorageStatus);return;
            }
            EnableAutoGather(true);
            if(!AutoGatherEnabled())throw new InvalidOperationException("GBR did not confirm the restart.");
            gatherStorageTrip=null;gatherStorageStatus=$"Stored {j.Moved.Values.Sum():N0} items · Auto-Gather resumed";
            PrintEquinox(gatherStorageStatus);
            RecordTravelPrompt("GBR storage confirmed",new{j.Owner,j.Moved});
        }catch(Exception ex){
            if(gatherStorageTrip!=null)StopGatherStorage(ex.Message);
            else gatherStorageStatus=ex.Message;
        }
    }
}
