namespace EquinoxCompanion;

// Shared across walks, separate for ground and flight. Repeated polling or
// pressing Resume cannot consume a retry or reset the allocation cooldown.
internal sealed class MovementRetry
{
    private DateTimeOffset retryAt;
    private int failures;

    internal int WaitSeconds(DateTimeOffset now) =>
        now>=retryAt ? 0 : (int)Math.Ceiling((retryAt-now).TotalSeconds);

    internal bool Failed(DateTimeOffset now)
    {
        failures++;
        retryAt=failures==1 ? now.AddMilliseconds(600) : now.AddSeconds(30);
        if(failures<3)return true;
        failures=0;
        return false;
    }

    internal void Succeeded()
    {
        failures=0;
        retryAt=default;
    }

    internal static bool IsAllocationFailure(Exception error)
    {
        for(Exception? ex=error;ex!=null;ex=ex.InnerException)
            if(ex.GetType().Name=="BufferAllocationException" ||
                ex.Message.Contains("MemoryBuffer",StringComparison.OrdinalIgnoreCase) ||
                ex.Message.Contains("VirtualAlloc2",StringComparison.OrdinalIgnoreCase))return true;
        return false;
    }
}
