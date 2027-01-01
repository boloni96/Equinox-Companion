using System.Numerics;
namespace EquinoxCompanion;

public enum GardenCareAction { Tend, Fertilize, Harvest, Plant, RemoveStarter, Inspect }
public static class GardenCarePolicy
{
    public static bool RouteTendingNeeded(AdventureTaskRule rule,SharedGardenPlan plan,bool enabled,DateTimeOffset now)=>
        enabled&&rule.Kind=="growingcycle"&&rule.HouseId==plan.HouseId&&rule.Batch==plan.Batch&&plan.Beds.Any(b=>Eligible(plan,b,GardenCareAction.Tend,now));
    public static bool TargetAllowed(ulong expected,ulong current,bool sent,GardenCareAction? action,bool closing=false)=>expected==0||expected==current||current==0&&(closing||sent&&action is GardenCareAction.Harvest or GardenCareAction.RemoveStarter or GardenCareAction.Plant or GardenCareAction.Tend or GardenCareAction.Fertilize or GardenCareAction.Inspect);
    public static SharedGardenPlan[] HouseHarvest(IEnumerable<SharedGardenPlan> plans,string house,DateTimeOffset now)=>HouseCare(plans,house,GardenCareAction.Harvest,now);
    public static SharedGardenPlan[] HouseCare(IEnumerable<SharedGardenPlan> plans,string house,GardenCareAction action,DateTimeOffset now,bool tendAll=false)=>plans.Where(p=>p.HouseId==house&&p.Beds.Any(b=>Eligible(p,b,action,now,tendAll))).OrderBy(p=>p.Batch).ToArray();
    public const string KeepGuide = "A cross is determined when the new seed is planted beside a compatible crop. Harvesting later collects that bed's possible crossbred seeds. Keep a standing neighbour only until all planting steps that need it are confirmed. Keep for repeated crosses is optional; release it when you no longer need that standing plant. Needing seeds for a later stage does not mean its parent must stay planted.";
    public static string Protection(SharedGardenPlan plan, SharedGardenBed bed)
    {
        if(bed.KeepMature)return "Kept for repeated crosses · release Keep mature in the Journal when finished.";
        // A saved replacement plan describes future crops, not the standing crop.
        // Only its confirmed planting/starter can be a protected neighbour.
        if(plan.CompletedAt!=null||bed.Status is not ("confirmed" or "starter" or "replant")||
            bed.Planted is {} planted&&planted<plan.At)return "";
        var required=(plan.Definition?.Steps??[]).Where(s=>s.Neighbour==bed.Bed && plan.Beds.FirstOrDefault(b=>b.Bed==s.Bed)?.Status!="confirmed").Select(s=>s.Bed).Distinct().ToArray();
        return required.Length>0?"Needed beside Bed "+string.Join(", ",required)+" until its planting is confirmed.":"";
    }
    public static bool MatureForCare(SharedGardenBed bed,DateTimeOffset now) => GardenVisualState.For(bed,false,now) is "ready" or "keep-mature" or "mature-estimated";
    public static bool Eligible(SharedGardenPlan plan,SharedGardenBed bed,GardenCareAction action,DateTimeOffset now,bool tendAll=false)
    {
        if(!GardenVisualState.HasActualCrop(bed)||bed.DeadConfirmedAt!=null||bed.Queued)return false;
        if(action==GardenCareAction.Harvest)return Protection(plan,bed).Length==0 && MatureForCare(bed,now);
        if(MatureForCare(bed,now) || bed.KeepMature || GardenPlantRequirement.SuppressTending(bed))return false;
        return action==GardenCareAction.Tend ? tendAll&&bed.ObservedAt!=null||bed.NextTend==null||bed.NextTend<=now : bed.LastFertilized==null||now-bed.LastFertilized>=TimeSpan.FromHours(1);
    }
    public static string Certainty(SharedGardenBed bed) => bed.Ready?"Confirmed ready":bed.Planted==null?"Planting time unknown":bed.HarvestAt is {} at?$"Estimated maturity from {at.LocalDateTime:g} · check in game; actual readiness can be later":"Harvest timing unknown";
}
public interface IGardenCarePort
{
    DateTimeOffset? MovementRecoveryUntil=>null;
    void Validate();
    string? BeforeOpen(DateTimeOffset now)=>null;
    // True when a submitted action must wait for its receipt after login.
    bool Reconnected(int bed,GardenCareAction action)=>true;
    bool Open(int bed);
    string? SkipReason(int bed,GardenCareAction action)=>null;
    bool Act(int bed,GardenCareAction action);
    bool Confirmed(int bed,GardenCareAction action,DateTimeOffset sent);
    bool Close(int bed);
    void Release();
}
// Each action is sent once; no unconfirmed action is retried.
public sealed class GardenCareRun(IGardenCarePort port)
{
    private int[] beds=[];private int index,phase;private DateTimeOffset deadline,sent,waitSince;
    public bool Running{get;private set;}
    public int Completed{get;private set;}
    public int Skipped{get;private set;}
    public string LastSkip{get;private set;}="";
    public int Total=>beds.Length;
    public GardenCareAction Action{get;private set;}
    public string Status{get;private set;}="";
    public void Start(IEnumerable<int> selected,GardenCareAction action,DateTimeOffset now)
    {
        if(Running)throw new InvalidOperationException("Finish or stop garden care first.");
        beds=selected.Where(b=>b is >=1 and <=8).Distinct().ToArray();index=phase=Completed=Skipped=0;LastSkip="";Action=action;
        waitSince=default;Running=beds.Length>0;deadline=now+GardenActionConfirmation.Window;Status=Running?$"{action} · 0/{Total}":"No eligible beds.";
    }
    public void Stop(string reason){Running=false;Status=reason;port.Release();}
    internal void Reconnected(DateTimeOffset now)
    {
        if(!Running)return;
        bool awaitReceipt=port.Reconnected(beds[index],Action);
        // Pending UI belongs to the old client state. Reopen only steps that
        // did not submit. Keep the receipt time and confirmed bed count.
        if(phase<2 || phase==2 && !awaitReceipt)phase=0;
        waitSince=default;
        deadline=now+TimeSpan.FromSeconds(30)+GardenActionConfirmation.Window;
        Status=$"Reconnected · checking {Action} · Bed {beds[index]}";
    }
    public void Tick(DateTimeOffset now,bool pauseBeforeNextBed=false)
    {
        if(!Running)return;
        try{
            port.Validate();
            if(phase==0&&pauseBeforeNextBed){deadline=now+GardenActionConfirmation.Window;Status="Waiting for Adventure connection before the next bed";return;}
            if(phase==0 && port.BeforeOpen(now) is {} menuWait){
                if(waitSince==default)waitSince=now;
                if(now-waitSince>=TimeSpan.FromMinutes(2))throw new InvalidOperationException(menuWait+" · timed out before opening bed");
                deadline=now+GardenActionConfirmation.Window;Status=menuWait;return;
            }
            waitSince=default;
            if(phase==0&&port.MovementRecoveryUntil is {} recoveryUntil&&recoveryUntil>deadline)deadline=recoveryUntil;
            if(now>=deadline)throw new InvalidOperationException($"Timed out during {Action}, Bed {beds[index]} ({(phase==0?"opening":phase==1?"sending action":phase==2?"waiting for confirmation":"closing menu")}); the last action was not retried. Resume to recheck remaining beds.");
            var bed=beds[index];Status=$"{Action} · Bed {bed} · {Completed}/{Total}";
            if(phase==1&&port.SkipReason(bed,Action) is {} reason){
                Skipped++;LastSkip=$"Bed {bed}: {reason}";phase=3;deadline=now+GardenActionConfirmation.Window;
                Status=$"Skipping {LastSkip} · {Completed} confirmed · {Skipped} skipped";return;
            }
            bool advance=phase switch{0=>port.Open(bed),1=>port.Act(bed,Action),2=>port.Confirmed(bed,Action,sent),_=>port.Close(bed)};
            if(!advance)return;
            if(phase==1)sent=now;
            if(phase==2)Completed++;
            if(++phase==4){phase=0;index++;if(index==beds.Length){Stop($"Complete · {Completed}/{Total} beds confirmed"+(Skipped>0?$" · {Skipped} skipped. Last: {LastSkip}":"."));return;}}
            deadline=now+GardenActionConfirmation.Window;
        }catch(Exception e){Stop("Stopped: "+e.Message);}
    }
}

public static class GardenAutoPlant
{
    public static SharedGardenPlan[] HousePlans(IEnumerable<SharedGardenPlan> plans,string house)=>plans.Where(p=>p.HouseId==house&&p.Definition?.Steps.Length>0&&p.CompletedAt==null&&p.Beds.Any(b=>b.Crop.Length>0&&b.Status is not ("confirmed" or "starter"))).OrderBy(p=>p.Batch).ToArray();
    public static (int Bed,GardenCareAction Action)? Next(SharedGardenPlan plan)
    {
        if(!GardenGuidance.ValidOrder(plan))throw new InvalidOperationException("Saved planting order is invalid. Review this batch before auto planting.");
        var next=GardenGuidance.Next(plan);if(next==null)return null;
        if(GardenPlantRequirement.RemoveStarter(next)){
            if(next.KeepMature||next.Planted==null||next.Planted<plan.At||!GardenCropIdentity.Same(next.ActualCrop,next.Crop)||next.ActualSoil!=next.StarterSoil)
                throw new InvalidOperationException("The recorded crop is not the plan's confirmed temporary starter. Inspect it before continuing.");
            return(next.Bed,GardenCareAction.RemoveStarter);
        }
        if(GardenVisualState.HasActualCrop(next)&&next.ActualCrop!="Empty")throw new InvalidOperationException("The next bed contains an existing crop. Auto plant only removes a verified temporary starter.");
        return(next.Bed,GardenCareAction.Plant);
    }
    public static bool MatchesPlantConfirmation(string prompt,string seed,string soil)
    {
        static string Clean(string text)=>string.Join(" ",text.Split((char[]?)null,StringSplitOptions.RemoveEmptyEntries)).ToLowerInvariant();
        var text=Clean(prompt);var requiredSeed=Clean(seed);var requiredSoil=Clean(soil);
        return text.Length<=600&&requiredSeed.Length>0&&requiredSoil.Length>0&&text.EndsWith("?")&&
            (text.StartsWith("prepare the bed with ")||text.StartsWith("plant "))&&text.Contains(requiredSeed)&&text.Contains(requiredSoil);
    }
    public static bool MatchesConfirmation(GardenCareAction action,string prompt)
    {
        var text=prompt.Trim().ToLowerInvariant();if(text.Length>600)return false;
        return action switch{
            GardenCareAction.RemoveStarter=>text.Contains("remove")&&text.Contains("crop"),
            GardenCareAction.Harvest=>text.Contains("harvest")&&text.Contains("crop"),
            GardenCareAction.Plant=>text.Contains("plant")&&(text.Contains("seed")||text.Contains("soil")),
            GardenCareAction.Fertilize=>text.Contains("fertiliz")&&(text.Contains("crop")||text.Contains("fishmeal")),_=>false};
    }
    // Prepare only the beds used by the incoming route layout. Existing protection
    // is evaluated against the outgoing plan until all harvest receipts arrive.
    public static (bool Empty,GardenCareAction? Action,int[] Beds,string Reason) PrepareRouteBeds(
        SharedGardenPlan plan,GardenPlanDefinition next,DateTimeOffset now,bool harvest,bool tend,bool inspect=true)
    {
        var ids=next.Steps.Select(s=>s.Bed).Distinct().Order().ToArray();
        var required=ids.Select(id=>plan.Beds.FirstOrDefault(b=>b.Bed==id)).ToArray();
        if(ids.Length==0||ids.Any(id=>id is <1 or >8)||required.Any(b=>b==null))
            throw new InvalidOperationException("The route layout has missing or invalid beds.");
        if(required.Any(b=>b!.ObservedAt==null))return(false,inspect?GardenCareAction.Inspect:null,ids,inspect?"Inspecting beds before planting":"Waiting for recent bed inspection to sync");
        if(required.All(b=>b!.ActualCrop=="Empty"))return(true,null,[],"");
        var active=plan.Beds.Where(GardenVisualState.HasActualCrop).ToArray();
        var occupied=required.OfType<SharedGardenBed>().Where(b=>b.ActualCrop!="Empty").ToArray();
        if(harvest&&active.Length>0&&active.All(b=>GardenCarePolicy.MatureForCare(b,now))&&occupied.All(b=>GardenCarePolicy.Eligible(plan,b,GardenCareAction.Harvest,now)))
            return(false,GardenCareAction.Harvest,occupied.Select(b=>b.Bed).ToArray(),"Harvesting ready crops before planting");
        var due=plan.Beds.Where(b=>GardenCarePolicy.Eligible(plan,b,GardenCareAction.Tend,now)).Select(b=>b.Bed).ToArray();
        if(tend&&due.Length>0)return(false,GardenCareAction.Tend,due,"Tending while waiting to plant");
        return(false,null,[],!harvest?"Enable Harvest full batches to clear ready crops before planting":
            occupied.Any(b=>GardenCarePolicy.Protection(plan,b).Length>0)?"Waiting for protected breeding neighbours before planting":"Waiting for the whole batch to mature before planting");
    }
    public static bool NeedsPostPlantTend(SharedGardenPlan plan,SharedGardenBed bed) =>
        bed.Status=="confirmed"&&bed.Planted is {} planted&&planted>=plan.At&&
        (bed.Watered==null||bed.Watered<=planted)&&!bed.Ready&&bed.DeadConfirmedAt==null&&!bed.Queued&&
        GardenVisualState.HasActualCrop(bed)&&GardenCropIdentity.Same(bed.ActualCrop,bed.Crop)&&
        !GardenPlantRequirement.SuppressTending(bed);
    public static bool PartialHarvest(SharedGardenPlan plan)=>plan.Beds.Any(b=>GardenVisualState.HasActualCrop(b)&&!b.Ready&&b.DeadConfirmedAt==null);
}

// A bounded entrance approach after verified arrival in the destination ward.
public static class GardenPlotApproachPolicy
{
    private static bool Finite(Vector3 p)=>float.IsFinite(p.X)&&float.IsFinite(p.Y)&&float.IsFinite(p.Z);
    public static Vector3[] Path(Vector3 position,Vector3 entrance,Vector3? door,float rotation=0)
    {
        if(!Finite(position)||!Finite(entrance)||!float.IsFinite(rotation)||Vector3.Distance(position,entrance)>15f)
            throw new InvalidOperationException("Cannot verify the house entrance. Move inside the destination plot and restart.");
        var inward=door is {} point&&Finite(point)&&Vector3.Distance(point,entrance)<=30f?point-position:new Vector3(MathF.Sin(rotation),0,MathF.Cos(rotation))*10f;inward.Y=0;
        var distance=inward.Length();
        if(distance<3f)throw new InvalidOperationException("Too close to the house door for an entrance step. Move inside the yard and restart.");
        return [position+inward/distance*Math.Min(3f,distance-2f)];
    }
}

// Watch recent progress, not displacement from the starting point.
public sealed class GardenWalkProgress
{
    private Vector3 position;
    private DateTimeOffset progressed;
    public void Reset(Vector3 current,DateTimeOffset now){position=current;progressed=now;}
    public bool Blocked(Vector3 current,DateTimeOffset now)
    {
        if(Vector3.Distance(current,position)>=.3f){Reset(current,now);return false;}
        return now-progressed>=TimeSpan.FromSeconds(3);
    }
}

public sealed class GardenWalkRecovery
{
    private Vector3 destination,side;
    private int attempts;
    public DateTimeOffset? Deadline{get;private set;}
    public void Reset(Vector3 start,Vector3 target)
    {
        destination=target;attempts=0;Deadline=null;
        var forward=target-start;forward.Y=0;
        side=forward.LengthSquared()>.01f?Vector3.Normalize(new Vector3(-forward.Z,0,forward.X)):Vector3.Zero;
    }
    public Vector3[]? Next(Vector3 current,DateTimeOffset now)
    {
        if(Deadline is {} end&&now>=end)return null;
        if(side==Vector3.Zero||!float.IsFinite(current.X)||!float.IsFinite(current.Y)||!float.IsFinite(current.Z)||Vector3.Distance(current,destination)>35)return null;
        Deadline??=now.AddSeconds(30);
        var offset=side*(attempts==0?.8f:attempts%2==1?-1.6f:1.6f);attempts++;
        return [current+offset,destination];
    }
}

public sealed class GardenArrivalGate
{
    private Vector3 position;
    private DateTimeOffset? quietSince;
    public void Reset(){quietSince=null;}
    public bool Ready(bool travelPending,Vector3 current,DateTimeOffset now)
    {
        if(travelPending||!float.IsFinite(current.X)||!float.IsFinite(current.Y)||!float.IsFinite(current.Z)){Reset();return false;}
        if(quietSince==null||Vector3.Distance(current,position)>.15f){position=current;quietSince=now;return false;}
        return now-quietSince.Value>=TimeSpan.FromSeconds(3);
    }
}
