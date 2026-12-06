namespace EquinoxCompanion;

public sealed partial class Plugin
{
    private sealed record RestartRequest(string Board,string Generation,string Pairing,bool Garden,DateTimeOffset Requested);
    private RestartRequest? pendingAdventureRestart, activeRestartScope;
    private AdventureStop[] restartExtraStops=[];
    private string adventureRestartStatus="";

    private AdventureBoard WithRestartStops(AdventureBoard board) =>
        activeRestartScope is {} scope && scope.Board==board.Id && scope.Generation==board.Generation &&
        scope.Pairing==config.PairingKey && restartExtraStops.Length>0
            ? board with { Stops=[..board.Stops,..restartExtraStops] } : board;

    private void TickAdventureRestart()
    {
        if (pendingAdventureRestart is not {} request) return;
        if (!adventureWindow.IsOpen || request.Pairing!=config.PairingKey || !config.SyncEnabled ||
            !Player.IsLoaded || retainerAdventure!=null || gardenTendRoute!=null)
        {
            pendingAdventureRestart=null;
            adventureRestartStatus="Restart cancelled because the active session changed.";
            return;
        }
        if (DateTimeOffset.UtcNow-request.Requested>TimeSpan.FromSeconds(30))
        {
            pendingAdventureRestart=null;
            adventureRestartStatus="Could not refresh the paired roster and adventure. Restart to try again.";
            return;
        }
        if (!adventureFresh || adventureFetched<request.Requested || !rosterReceivedAt.HasValue ||
            rosterReceivedAt.Value<request.Requested || rosterReadFailed || config.SharedRoster is not {} roster) return;
        pendingAdventureRestart=null;
        var board=adventureBoards.FirstOrDefault(b=>b.Id==request.Board && b.Generation==request.Generation);
        if (board==null) { adventureRestartStatus="The saved adventure changed. Restart the current version."; return; }
        var scoped=FilterAdventure(board);
        var savedIds=board.Stops.SelectMany(s=>s.CharacterIds??[]).Concat(board.Stops.SelectMany(s=>s.Tasks).Select(t=>t.Rule?.Cid??"")).ToHashSet();
        var characters=roster.People.SelectMany(p=>p.Characters.Select(c=>(Person:p.Id,Character:c))).ToArray();
        var savedAccounts=characters.Where(x=>savedIds.Contains(x.Character.Id))
            .Select(x=>AdventureAccountKey(x.Person,SharedCharacterGrouping.AccountKey(x.Character))).ToHashSet();
        var selected=characters.Where(x=>adventureFilterAll
            ? savedAccounts.Contains(AdventureAccountKey(x.Person,SharedCharacterGrouping.AccountKey(x.Character)))
            : adventureFilterPerson==x.Person || adventureFilterAccounts.Contains(AdventureAccountKey(x.Person,x.Character.AccountId)))
            .Select(x=>x.Character).ToArray();
        activeRestartScope=request;
        restartExtraStops=DiscoverRestartStops(scoped,board,selected,request.Garden);
        var previous=ChecklistRound(board);
        var checks=new Dictionary<string,AdventureRoundCheck>(previous?.Checks??new());
        var resetAt=DateTimeOffset.UtcNow;
        var freshTasks=scoped.Stops.Concat(restartExtraStops).SelectMany(s=>s.Tasks)
            .Where(t=>request.Garden?AdventurePolicy.IsGardenTask(t):t.Rule?.Kind=="market").ToArray();
        foreach(var task in freshTasks)checks[task.Id]=new(resetAt,false);
        var extra=(previous?.ExtraStops??[]).Concat(restartExtraStops).ToArray();
        UpdateChecklistRound(board,new(board.Generation,checks,extra));
        adventureSelected=board.Id;restartedFollowBoard=board.Id;adventurePrompt=null;adventureCompletion.Clear();adventureFollowSession.Reset();
        var updated=FilterAdventure(adventureBoards.First(b=>b.Id==board.Id));
        if(updated.Stops.Length>0)AdventureAction(updated,index:0);
        CacheAdventures();
        int added=restartExtraStops.Sum(s=>s.Tasks.Length);
        adventureRestartStatus=$"Fresh checklist on this client · {freshTasks.Select(t=>t.Id).Distinct().Count()} reset · {added} added. Ready when you are.";
    }

    private AdventureStop[] DiscoverRestartStops(AdventureBoard board,AdventureBoard template,SharedCharacter[] selected,bool garden)
    {
        var tasks=board.Stops.SelectMany(s=>s.Tasks).ToArray();
        var stops=new List<AdventureStop>();
        var retainers=tasks.Select(t=>(t.Rule?.Cid,t.Rule?.RetainerId)).ToHashSet();
        var batches=tasks.Where(AdventurePolicy.IsGardenTask).Select(t=>(t.Rule!.HouseId,t.Rule.Batch)).ToHashSet();
        var gardenRules=template.Stops.SelectMany(s=>s.Tasks).Where(AdventurePolicy.IsGardenTask).Select(t=>t.Rule!).ToArray();
        var jobs=gardenRules.SelectMany(r=>r.Jobs??(r.Kind is "growingcycle" or "garden"
            ? new[]{"care","harvest","planplant","inspect"} : new[]{r.Kind})).Distinct().ToArray();
        var plans=garden?GardenPlanSources().ToLookup(p=>p.HouseId):null;
        foreach(var c in selected.OrderByDescending(c=>c.Id==CurrentSharedCharacter()?.Id))
        {
            var extra=new List<AdventureTask>();
            if(garden && jobs.Length>0)
            {
                foreach(var h in c.Houses.Where(h=>!h.Paused && CountsForCharacter(c,h)))
                foreach(var p in plans![h.Id])
                {
                    if(batches.Contains((h.Id,0)) || !batches.Add((h.Id,p.Batch))) continue;
                    var rule=new AdventureTaskRule("garden",h.Id,p.Batch,Cid:c.Id,Jobs:jobs,PhysicalPatch:p.PhysicalPatch);
                    extra.Add(new($"restart/garden/{h.Id}/{p.Batch}",h.Name+" · Batch "+p.Batch,c.Name,false,false,Rule:rule));
                }
            }
            else if(!garden)
            {
                var listed=c.RetainerMarket is {} market
                    ? market.Retainers.Where(r=>r.Items.Length>0).Select(r=>(r.Id,r.Name))
                    : marketLedger.Retainers.Where(r=>r.Stock.Length>0 && r.CharacterId.ToString()==c.ContentId && r.World==c.World)
                        .Select(r=>(Id:r.Id.ToString(),r.Name));
                foreach(var r in listed)
                {
                    if(!ulong.TryParse(r.Id,out var id) || id==0 || !retainers.Add((c.Id,r.Id)))continue;
                    extra.Add(new($"restart/market/{c.Id}/{r.Id}",r.Name,c.Name,false,false,Rule:new("market",Cid:c.Id,RetainerId:r.Id)));
                }
            }
            if(extra.Count>0)stops.Add(new(c.Name,c.World,"",0,extra.ToArray(),c.World,[c.Id]));
        }
        return stops.ToArray();
    }
}
