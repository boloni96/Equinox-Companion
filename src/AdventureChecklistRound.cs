namespace EquinoxCompanion;

public sealed record AdventureRoundCheck(DateTimeOffset Since, bool Checked);
public sealed record AdventureChecklistRound(string Generation, Dictionary<string,AdventureRoundCheck> Checks, AdventureStop[] ExtraStops);

public sealed partial class Plugin
{
    private string checklistPairingHash="";
    private string? restartedFollowBoard;

    private AdventureChecklistRound? ChecklistRound(AdventureBoard board) =>
        config.AdventureRounds.TryGetValue(board.Id,out var round) && round.Generation==board.Generation &&
        config.AdventureRoundsPairing==checklistPairingHash && adventureConnectionKey==config.PairingKey ? round : null;

    private AdventureBoard ApplyChecklistRound(AdventureBoard board)
    {
        if (ChecklistRound(board) is not {} round) return board;
        var known=board.Stops.SelectMany(s=>s.Tasks).Select(t=>t.Id).ToHashSet();
        var extras=round.ExtraStops.Select(s=>s with { Tasks=s.Tasks.Where(t=>known.Add(t.Id)).ToArray() }).Where(s=>s.Tasks.Length>0);
        var market=config.SharedRoster?.People.SelectMany(p=>p.Characters).SelectMany(c=>
            (c.RetainerMarket?.Retainers??[]).Select(r=>(Key:(c.Id,r.Id),r.LastVisit))).ToLookup(x=>x.Key);
        AdventureTask Apply(AdventureTask task)
        {
            if (!round.Checks.TryGetValue(task.Id,out var check)) return task;
            var rule=task.Rule;
            bool visited=rule is {Kind:"market"} && market?[(rule.Cid,rule.RetainerId)].Any(r=>r.LastVisit>check.Since)==true;
            if(rule?.Kind=="growingcycle")rule=new("garden",HouseId:rule.HouseId,Batch:rule.Batch,Cid:rule.Cid);
            return task with {Done=check.Checked||visited, CanCheck=true, ServerConfirmed=false, Rule=rule,
                Status=visited?"Retainer visited this round":check.Checked?"Checked this round":"Ready for this round"};
        }
        return board with {Stops=board.Stops.Concat(extras).Select(s=>s with {Tasks=s.Tasks.Select(Apply).ToArray()}).ToArray(),
            Pending=board.Pending?.Where(p=>!round.Checks.ContainsKey(p.TaskId)).ToArray()};
    }

    private void UpdateChecklistRound(AdventureBoard board, AdventureChecklistRound round)
    {
        if(config.AdventureRoundsPairing!=checklistPairingHash)config.AdventureRounds.Clear();
        config.AdventureRoundsPairing=checklistPairingHash;
        config.AdventureRounds[board.Id]=round;
        adventureBoards=adventureBoards.Select(b=>b.Id==board.Id?ApplyChecklistRound(b):b).ToArray();
        SaveConfiguration();
    }
}
