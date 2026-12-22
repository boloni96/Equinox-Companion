namespace EquinoxCompanion;

public interface ISellerAutoRetainer
{
    bool Available { get; }
    bool GetSuppressed();
    void SetSuppressed(bool value);
    bool IsBusy();
}
public sealed record SellerPreparation(bool Ready,string Status="",string Error="");

// One request per Companion instance, independent of shorter workshop, fleet
// and gardening requests. YesAlready owns the set and may replace or clear it.
internal sealed class WorkflowPluginPauses(SellerAutoRetainerPause retainers,Func<HashSet<string>?> yesAlready)
{
    internal const string Owner="EquinoxCompanion.Automation";
    private HashSet<string>? requests;
    private DateTimeOffset nextCheck;
    internal bool Active {get;private set;}
    internal bool DialogueHeld=>requests?.Contains(Owner)==true;
    internal string DialogueError {get;private set;}="";

    internal void Update(bool active,DateTimeOffset now)
    {
        Active=active;
        retainers.UpdateWorkflow(active,now);
        if(!active){
            requests?.Remove(Owner);
            requests=null;
            nextCheck=default;
            DialogueError="";
            return;
        }
        if(now<nextCheck && (requests==null || DialogueHeld || DialogueError.Length>0))return;
        nextCheck=now.AddMilliseconds(500);
        try{
            var current=yesAlready();
            if(!ReferenceEquals(current,requests))requests?.Remove(Owner);
            requests=current;
            requests?.Add(Owner);
            DialogueError="";
        }catch(Exception e){
            DialogueError=$"Waiting to pause YesAlready ({e.GetType().Name}).";
        }
    }

    internal SellerPreparation Check(DateTimeOffset now)
    {
        if(!Active)return new(false,"Waiting to pause other plugins.");
        if(DialogueError.Length>0)return new(false,DialogueError);
        if(requests!=null && !DialogueHeld)return new(false,"Waiting to pause YesAlready.");
        if(retainers.RestorePending)return new(false,retainers.Status);
        return retainers.Check(now);
    }

    internal void Shutdown(DateTimeOffset now)
    {
        Update(false,now);
        retainers.Shutdown(now);
    }
}

// Suppress scheduling before checking busy: already queued native actions must
// finish before Seller touches menus. Never change AutoRetainer configuration.
public sealed class SellerAutoRetainerPause(ISellerAutoRetainer api)
{
    public bool Held { get; private set; }
    public bool PreviouslySuppressed { get; private set; }
    public bool RestorePending { get; private set; }
    public string Status { get; private set; }="AutoRetainer is not paused by Seller.";
    private DateTimeOffset nextRestore,nextCheck;
    private DateTimeOffset? quietSince;
    private SellerPreparation last=new(false);

    private bool workflowActive, sellerActive;
    private DateTimeOffset nextWorkflowCheck;

    public SellerPreparation Acquire(DateTimeOffset now)
    {
        if (workflowActive && Held && !RestorePending && !sellerActive)
        {
            sellerActive = true;
            return Check(now);
        }
        var result = AcquirePause(now);
        sellerActive = Held && !RestorePending;
        return result;
    }

    public void UpdateWorkflow(bool active, DateTimeOffset now)
    {
        if (active != workflowActive) nextWorkflowCheck = default;
        workflowActive = active;
        if (!active)
        {
            if (!sellerActive) Restore(now);
            return;
        }
        if (now < nextWorkflowCheck) return;
        nextWorkflowCheck = now.AddMilliseconds(500);
        if (RestorePending) Restore(now);
        if (!Held)
        {
            AcquirePause(now);
            return;
        }
        // Recheck after a character transition or an AutoRetainer reload.
        // Seller separately verifies its handoff while it is editing prices.
        if (sellerActive || RestorePending) return;
        try
        {
            if (!api.Available)
            {
                // An unloaded instance no longer owns the flag. Read the new
                // instance's original state when it becomes available again.
                Held=false;
                quietSince=null;
                nextCheck=default;
                Status="AutoRetainer is not loaded.";
                last=new(true,Status);
                return;
            }
            if (!api.GetSuppressed())
            {
                quietSince=null;
                nextCheck=default;
                api.SetSuppressed(true);
                Check(now);
            }
        }
        catch (Exception ex)
        {
            Status = "Could not verify the AutoRetainer pause (" + ex.GetType().Name + "). Retrying.";
            quietSince=null;
            last=new(false,Status);
        }
    }

    public void Shutdown(DateTimeOffset now)
    {
        workflowActive = false;
        Release(now);
    }

    private SellerPreparation AcquirePause(DateTimeOffset now)
    {
        if(Held||RestorePending)return new(false,Status,"AutoRetainer pause from the previous run has not been released.");
        try {
            if(!api.Available){Status="AutoRetainer is not loaded.";return last=new(true,Status);}
            PreviouslySuppressed=api.GetSuppressed();
            // A setter may change state and then throw. Keep the original state
            // until restoration has been verified, including that failure path.
            Held=true;quietSince=null;nextCheck=default;
            if(!PreviouslySuppressed)api.SetSuppressed(true);
            return Check(now);
        }catch(Exception ex){Status="Could not pause AutoRetainer ("+ex.GetType().Name+").";return last=new(false,Status,Status);}
    }
    public SellerPreparation Check(DateTimeOffset now)
    {
        if(!Held)return last;
        if(now<nextCheck)return last;
        nextCheck=now.AddMilliseconds(100);
        try {
            if(!api.Available)return Fail("AutoRetainer became unavailable; Seller stopped.");
            if(!api.GetSuppressed())return Fail("AutoRetainer resumed outside Seller; Seller stopped.");
            if(api.IsBusy()){
                quietSince=null;Status="AutoRetainer paused · waiting for its current action to finish…";
                return last=new(false,Status);
            }
            quietSince??=now;
            if(now-quietSince.Value<TimeSpan.FromMilliseconds(750)){
                Status="AutoRetainer paused · waiting for the menus to settle…";
                return last=new(false,Status);
            }
            Status=PreviouslySuppressed?"AutoRetainer remains paused (it was already paused).":"AutoRetainer paused by Companion.";
            return last=new(true,Status);
        }catch(Exception ex){return Fail("AutoRetainer pause could not be verified ("+ex.GetType().Name+").");}
    }
    private SellerPreparation Fail(string message){Status=message;return last=new(false,message,message);}
    public void Release(DateTimeOffset now)
    {
        sellerActive = false;
        if (!workflowActive) Restore(now);
    }

    private void Restore(DateTimeOffset now)
    {
        if(!Held&&!RestorePending)return;
        if(RestorePending&&now<nextRestore)return;
        try {
            // If it was already paused, Seller must not resume it. If the user
            // resumed it themselves, leave that explicit change in place too.
            if(!PreviouslySuppressed&&api.Available&&api.GetSuppressed()){
                api.SetSuppressed(false);
                if(api.GetSuppressed())throw new InvalidOperationException("Pause release was not confirmed");
            }
            Held=false;RestorePending=false;quietSince=null;nextCheck=default;
            Status=PreviouslySuppressed?"AutoRetainer left paused, as before Seller.":"AutoRetainer pause released.";
        }catch(Exception ex){RestorePending=true;nextRestore=now.AddSeconds(1);Status="AutoRetainer pause release needs attention ("+ex.GetType().Name+"); retrying.";}
    }
}
