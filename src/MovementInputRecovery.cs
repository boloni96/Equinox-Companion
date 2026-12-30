namespace EquinoxCompanion;
public sealed partial class Plugin
{
    private readonly MovementRetry groundMovementRetry=new(),flightMovementRetry=new();
    private sealed class MovementInputUnavailable(Exception inner):InvalidOperationException(
        "Movement input could not start after three attempts. Restart this game client if it persists.",inner) { }
    private bool MovementInputWaiting(MovementRetry retry,DateTimeOffset now)
    {
        int seconds=retry.WaitSeconds(now);
        if(seconds==0)return false;
        independentLease.Revoke();
        flightLease.Revoke();
        independentMoving=false;
        if(retry==groundMovementRetry){
            independentProgressAt=now;
            independentEntranceForward?.Pause(now);
        }else flightProgressAt=now;
        independentInputBlock=independentWalkStatus=$"Movement input unavailable · retrying in {seconds}s";
        return true;
    }
    private bool TryMovementInput(Action activate,bool flight=false)
    {
        var retry=flight?flightMovementRetry:groundMovementRetry;
        if(MovementInputWaiting(retry,DateTimeOffset.UtcNow))return false;
        try{
            activate();
        }
        catch(Exception e) when(MovementRetry.IsAllocationFailure(e)){
            var now=DateTimeOffset.UtcNow;
            bool again=retry.Failed(now);
            MovementInputWaiting(retry,now);
            Log.Warning(e,"Movement input allocation failed");
            RecordTravelPrompt("Movement allocation failed",new{run=independentNavigationRun,flight,again,waitSeconds=retry.WaitSeconds(now),error=e.GetType().Name});
            var failure=new MovementInputUnavailable(e);
            errorJournal.Record("movement-allocation",again?independentWalkStatus:failure.Message,exceptionType:e.GetType().Name);
            if(!again)throw failure;
            return false;
        }
        retry.Succeeded();
        return true;
    }
    private void ActivateGroundInput()
    {
        EnsureIndependentGroundInput();
        if(!independentForwardHook!.IsEnabled)independentForwardHook.Enable();
    }
    private unsafe void ActivateFlightInput()
    {
        independentFlightHook??=Interop.HookFromSignature<FlightInputRead>("E8 ?? ?? ?? ?? 0F B6 0D ?? ?? ?? ?? B8",IndependentFlightInput);
        if(!independentFlightHook.IsEnabled)independentFlightHook.Enable();
    }
}
