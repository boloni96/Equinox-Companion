namespace EquinoxCompanion;

public sealed partial class Plugin
{
    private sealed record RestartRequest(string Board,string Generation,string Pairing,bool Garden,DateTimeOffset Requested);
    private RestartRequest? pendingAdventureRestart;
    private bool waitingForRound;
    private string adventureRestartStatus="";
    private string? restartedFollowBoard;

    private void TickAdventureRestart()
    {
        if (pendingAdventureRestart is not {} request || waitingForRound) return;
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
            adventureRestartStatus="Could not refresh the saved adventure. Try again.";
            return;
        }
        if (adventureRequest!=null || !adventureFresh || adventureFetched<request.Requested ||
            !adventureFilterAll && (rosterReceivedAt==null || rosterReceivedAt.Value<request.Requested || rosterReadFailed)) return;
        var board=adventureBoards.FirstOrDefault(b=>b.Id==request.Board && b.Generation==request.Generation);
        if (board==null) { pendingAdventureRestart=null; adventureRestartStatus="The adventure changed. Open its latest version."; return; }
        waitingForRound=true;
        adventureMutation=true;
        adventureRequestKey=config.PairingKey;
        adventureRestartStatus="Saving the fresh checklist to the paired Journal…";
        adventureRequest=adventureSync.Restart(config.PairingKey,board,request.Garden,
            adventureFilterAll?null:AdventureFilterCharacters().ToArray());
    }

    private void ReceiveRestart(AdventureReply reply)
    {
        if (!waitingForRound) return;
        waitingForRound=false;
        pendingAdventureRestart=null;
        if (reply.Boards?.FirstOrDefault() is not {} board)
        {
            adventureRestartStatus=reply.Status;
            return;
        }
        adventureSelected=restartedFollowBoard=board.Id;
        adventurePrompt=null;
        adventureQueuedAction=null;
        ClearAdventureFollowIntent();
        adventureCompletion.Clear();
        adventureFollowSession.Reset();
        adventureRestartStatus=$"Fresh checklist saved to Journal · {board.Stops.Sum(s=>s.Tasks.Length)} tasks · {board.Stops.Length} stops.";
    }
}
