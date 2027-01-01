namespace EquinoxCompanion;
public sealed partial class Plugin
{
    // These are created only by GC materials actions in Companion.
    // Never adopt an independently started GBR or Artisan list.
    private sealed record DailyGatherRun(ulong Owner,long Reset,GatherListStart.OwnedRun Run);
    private sealed record DailyCraftRun(ulong Owner,long Reset,GcMaterialSelection Targets,string Title,
        int Id,object List,bool Quick,RetainerRetrieval.CraftStep[] Steps);
    private DailyGatherRun? gcGatherRun;
    private DailyCraftRun? gcCraftRun;

    private void CheckReconnectMaterials(DateTimeOffset now)
    {
        if(gcGatherRun==null && gcCraftRun==null || !Player.IsLoaded || artisanPause!=null ||
            Conditions[Dalamud.Game.ClientState.Conditions.ConditionFlag.BetweenAreas] ||
            Conditions[Dalamud.Game.ClientState.Conditions.ConditionFlag.BetweenAreas51])return;
        var cid=Player.ContentId;
        var reset=GcRequestPolicy.NextReset(now.ToUnixTimeSeconds());
        if(gcGatherRun is {} g && g.Owner==cid && gatherStorageTrip==null && config.FleetGatherResumeCharacter!=cid)
        {
            try
            {
                if(g.Reset!=reset || !GatherBuddyLoaded() || !AutoGatherEnabled())gcGatherRun=null;
            }
            catch{gcGatherRun=null;}
        }
        if(gcCraftRun is {} craft && craft.Owner==cid)
        {
            try
            {
                if(craft.Reset!=reset || !SameWorkshopArtisanList(craft.Id) ||
                    ReadArtisan() is not {List:true,Paused:false,StopRequested:false,Repeat:false})gcCraftRun=null;
            }
            catch{gcCraftRun=null;}
        }
    }

    private void StopReconnectMaterials(object owner,string reason)
    {
        if(ReferenceEquals(gcGatherRun,owner))gcGatherRun=null;
        if(ReferenceEquals(gcCraftRun,owner))gcCraftRun=null;
        gcRequestsMessage=reason;
    }

    private bool ResumeReconnectMaterials(object owner,DateTimeOffset now)
    {
        var reset=GcRequestPolicy.NextReset(now.ToUnixTimeSeconds());
        if(owner is DailyGatherRun g && g.Owner==Player.ContentId && g.Reset==reset)
        {
            if(!GatherBuddyLoaded() || GatherRuntime() is not {} runtime || !VentureInventorySettled())return false;
            var targets=g.Run.Verify(SplitGatherManager(runtime));
            if(targets.Length==0 || !WorkshopStockSettled(targets.Select(t=>t.Id)))return false;
            var remaining=GatherProgress();
            if(remaining==null)return false;
            if(remaining.Value.Left==0)
            {gcGatherRun=null;gcRequestsMessage="Reconnected · GC materials gathered";return true;}
            if(!AutoGatherEnabled())
            {
                var busy=Pi.GetIpcSubscriber<bool>(GatherBuddyIpc+"Automation.IsBusy");
                if(busy.HasFunction && busy.InvokeFunc() || gatherHandoff.Holding || ActiveSynthesis())return false;
                g.Run.Verify(SplitGatherManager(runtime));
                EnableAutoGather(true);
                if(!AutoGatherEnabled())throw new InvalidOperationException("GatherBuddy did not resume.");
            }
            gcRequestsMessage="Reconnected · gathering outstanding GC materials";return true;
        }
        if(owner is DailyCraftRun craft && craft.Owner==Player.ContentId && craft.Reset==reset)
        {
            if(!WorkshopArtisanAvailable() || !VentureInventorySettled() || !FleetBagsLoaded())return false;
            var state=ReadArtisan();
            if(state.Repeat || state.StopRequested || state.Paused)
                throw new InvalidOperationException("Artisan paused or changed. Check the GC list.");
            if(state.List)
            {
                if(!SameWorkshopArtisanList(craft.Id))throw new InvalidOperationException("Artisan list changed.");
                gcRequestsMessage="Reconnected · Artisan is processing the same GC list";return true;
            }
            if(ActiveSynthesis() || ArtisanRead("IsBusy") || retrievalCatalog==null)return false;
            var remaining=RefreshGcPlan(craft.Targets,out _,out _);
            if(remaining.Withdraw.Length!=0 || remaining.Missing.Length!=0 ||
                !AutomationReconnectPolicy.Subset(craft.Steps.Select(s=>(s.RecipeId,s.Crafts)),
                    remaining.Steps.Select(s=>(s.RecipeId,s.Crafts))))
                throw new InvalidOperationException("Review changed GC recipes or ingredients.");
            gcCraftRun=null;
            if(remaining.Steps.Length==0){gcRequestsMessage="Reconnected · GC crafts complete";return true;}
            var title=craft.Title+" · remaining";
            int id=StartWorkshopArtisanList(title,remaining.Steps,craft.Quick,out var created);
            gcCraftRun=craft with{Title=title,Id=id,List=created,Steps=remaining.Steps};
            gcRequestsMessage=$"Reconnected · {remaining.Steps.Length} remaining GC recipes";return true;
        }
        throw new InvalidOperationException("GC day or crafter changed.");
    }

    private void ResumeGcHandIn(GcHandIn old,DateTimeOffset now)
    {
        if(!ReferenceEquals(gcHandIn,old) || old.Reset!=GcRequestPolicy.NextReset(now.ToUnixTimeSeconds()) ||
            CurrentSharedCharacter() is not {} current || current.Id!=old.Character || old.Owner!=Player.ContentId ||
            config.SharedRoster?.People.SingleOrDefault(p=>p.Characters.Any(x=>x.Id==current.Id)) is not {} person)
            throw new InvalidOperationException("Daily requests changed.");
        var rows=old.Rows.Skip(old.Index).ToArray();
        EndGcHandIn("Reconnected · rechecking remaining requests with the Personnel Officer");
        if(rows.Length==0)return;
        var lists=new Dictionary<string,GcTourList>{[current.Id]=new(current.ContentId,current.AccountId,current.World,rows)};
        RequestVentures(person,[current],action:SupplyAction.GcRequests,daily:new GcTour(ventureScope,old.Reset,old.AllowHq,lists));
        if(ventureRequest==null)gcRequestTurnInStatus=ventureStatus;
    }

    private void ResumeArtisanReturn(ArtisanPause pause,DateTimeOffset now)
    {
        if(artisanPause!=pause || pause.Owner!=Player.ContentId || pause.Return?.Origin is not {} origin)
            throw new InvalidOperationException("The original crafting return changed.");
        EndArtisanMovement(pause,"Reconnecting to the original craft");
        pause.CrossedLogin=true;
        pause.Return=new ArtisanReturn(origin){Deadline=now.AddMinutes(6)};
        artisanRestoreAt=now;
    }
}
