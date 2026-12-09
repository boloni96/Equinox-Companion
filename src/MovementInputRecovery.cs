namespace EquinoxCompanion;
public sealed partial class Plugin
{
    private DateTimeOffset movementRetryAt;
    private bool movementRetryPending;
    private const string MovementUnavailable = "Windows could not allocate movement input. Close unused applications and restart this game client if it persists.";
    private bool TryMovementInput(Action activate)
    {
        var now=DateTimeOffset.UtcNow;
        if(now<movementRetryAt){
            if(movementRetryPending)return false;
            throw new InvalidOperationException(MovementUnavailable);
        }
        try{
            activate();
            movementRetryPending=false;
            movementRetryAt=default;
            return true;
        }
        catch(Exception e) when(e.ToString().Contains("MemoryBuffer",StringComparison.OrdinalIgnoreCase) ||
                                e.ToString().Contains("VirtualAlloc2",StringComparison.OrdinalIgnoreCase)){
            independentLease.Revoke();
            flightLease.Revoke();
            independentMoving=false;
            Log.Warning(e,"Movement input allocation failed");
            errorJournal.Record("movement-allocation",MovementUnavailable,exceptionType:e.GetType().Name);
            if(!movementRetryPending){
                movementRetryPending=true;
                movementRetryAt=now.AddMilliseconds(600);
                independentWalkStatus="Waiting for movement input · retrying once";
                return false;
            }
            movementRetryPending=false;
            movementRetryAt=now.AddSeconds(30);
            throw new InvalidOperationException(MovementUnavailable,e);
        }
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
