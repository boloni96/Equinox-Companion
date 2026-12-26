using Dalamud.Game.ClientState.Conditions;
namespace EquinoxCompanion;
public sealed partial class Plugin
{
    private readonly CelebrationCheckGate celebrationChecks=new();
    private IEnumerator<bool>? celebrationEventWork;
    private string celebrationWorkPairing="";
    private long celebrationEvidenceRevision;
    private string celebrationLastTrigger="Startup";
    private DateTimeOffset celebrationLastTriggerAt;
    private ulong celebrationWorkCharacter;
    private void StopCelebrationCheck(){celebrationEventWork?.Dispose();celebrationEventWork=null;}
    private void AdvanceCelebrationCheck()
    {
        if(celebrationEventWork==null||celebrationHistoryTask is {IsCompleted:false})return;
        var started=System.Diagnostics.Stopwatch.GetTimestamp();
        try{if(!CelebrationWorkBudget.Advance(celebrationEventWork))StopCelebrationCheck();}
        catch(Exception e){StopCelebrationCheck();eventCelebrationStatus="Completion check is waiting: "+e.Message;}
        finally{RecordPerformanceElapsed("Celebration: event check slice",started);}
    }
    private CelebrationStamps? celebrationScanned;
    private Task<CelebrationStamps>? celebrationScan;
    private DateTimeOffset celebrationScanRetry;
    private bool CelebrationInputsReady(DateTimeOffset now)
    {
        var roster=config.SharedRoster;
        var boards=adventureBoards;
        var fresh=adventureFresh;
        if(celebrationScan is {} pending){
            if(!pending.IsCompleted)return false;
            celebrationScan=null;
            if(!pending.IsCompletedSuccessfully){
                _=pending.Exception;
                celebrationScanRetry=now.AddSeconds(10);
                eventCelebrationStatus="Waiting to recheck account completion data.";
                return false;
            }
            var result=pending.GetAwaiter().GetResult();
            // A roster or Adventure refresh may have arrived in flight. Only
            // publish results for the exact current snapshots on this thread.
            if(result.Inputs.Matches(roster,boards,fresh)){
                bool rosterChanged=result.Roster!=celebrationScanned?.Roster;
                bool boardChanged=result.Boards!=celebrationScanned?.Boards;
                celebrationScanned=result;
                if(rosterChanged || boardChanged){
                    StopCelebrationCheck();
                    RequestCelebrationCheck(rosterChanged?"Journal completion evidence changed":"Adventure completion evidence changed");
                }
                return true;
            }
        }
        var previous=celebrationScanned;
        if(previous?.Inputs.Matches(roster,boards,fresh)==true)return true;
        if(now>=celebrationScanRetry){
            var inputs=new CelebrationInputs(roster,boards,fresh);
            celebrationScan=Task.Run(()=>inputs.Scan(previous));
        }
        return false;
    }
    private ulong celebrationCharacter;
    private DateTimeOffset celebrationFashionCycle;
    private bool celebrationFashionOpen;
    private void RequestCelebrationCheck(string reason="Completion request"){celebrationLastTrigger=reason;celebrationLastTriggerAt=DateTimeOffset.UtcNow;celebrationEvidenceRevision++;celebrationChecks.Request(celebrationLastTriggerAt);}
    private void UpdateCelebrationChecks(DateTimeOffset now)
    {
        ResetCelebrationScope();
        var characterId=Player.IsLoaded?Player.ContentId:0;
        var cycle=FashionCompletion.Cycle(now);
        var fashionOpen=FashionCompletion.IsOpen(now);
        if(characterId!=celebrationCharacter||cycle!=celebrationFashionCycle||fashionOpen!=celebrationFashionOpen){
            celebrationCharacter=characterId;celebrationFashionCycle=cycle;celebrationFashionOpen=fashionOpen;RequestCelebrationCheck("Character or Fashion cycle changed");
        }
        if(celebrationEventWork!=null&&(celebrationWorkCharacter!=characterId||celebrationWorkPairing!=config.PairingKey))StopCelebrationCheck();
        if(!CelebrationInputsReady(now))return;
        var ready=characterId!=0&&rewardRun==null&&!keyboundBuying&&!Conditions[ConditionFlag.BetweenAreas]&&!Conditions[ConditionFlag.BetweenAreas51];
        if(celebrationEventWork==null&&celebrationChecks.Take(now,ready)){
            ObserveSafely("Celebration: fashion check",ObserveAccountFashionCompletion);
            celebrationWorkCharacter=characterId;celebrationWorkPairing=config.PairingKey;
            celebrationEventWork=ObserveEventAccountCompletion(celebrationEvidenceRevision).GetEnumerator();
        }
        if(ready)AdvanceCelebrationCheck();
    }
}
