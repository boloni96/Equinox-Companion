using System.Numerics;

namespace EquinoxCompanion;

internal enum VentureTimeoutAction { Stop, Wait, Defer, Home }

// A timeout is never permission to send another callback. Leave consumes an
// already-owned stop, including any protected transaction that still needs review.
internal static class VentureRecoveryPolicy
{
    internal static VentureTimeoutAction Timeout(Plugin.SupplyAction action,bool atBell,bool owned,
        Plugin.VStage stage,bool returning,bool changing,bool prompt)
    {
        if(action!=Plugin.SupplyAction.Normal || atBell || !owned)return VentureTimeoutAction.Stop;
        if(changing || prompt || stage==Plugin.VStage.Leave)return VentureTimeoutAction.Wait;
        if(returning)return VentureTimeoutAction.Home;
        return VentureTimeoutAction.Defer;
    }

    internal static TimeSpan ReturnDelay(int attempts)=>TimeSpan.FromSeconds(attempts switch
        { <=0=>15,1=>30,2=>60,3=>120,_=>300 });

    // Spare seals and a future order do not justify interrupting production.
    // An owned pause remains work even when the external plugin reports idle.
    internal static bool CanShopAhead(bool batch,bool gathering,bool crafting,
        Func<bool> autoGather,Func<bool> artisan)
    {
        if(batch || gathering || crafting)return false;
        try{return !autoGather() && !artisan();}
        catch(Exception){return false;} // Missing IPC during a reload. Retry next scheduling pass.
    }

    // When production is waiting, even an approved GC hand-in only needs
    // enough room for its reward. Keep all other quote limits in force.
    internal static int RoomDeficit(int seals,int max,int reward)
    {
        if(reward is <=0 or >10000 || seals<0 || max<=0 || seals>max)return 0;
        return Math.Max(0,VentureRewardPolicy.SealRoom(reward)-(max-seals));
    }

    internal static int RoomUnits(int count,int price,int seals,int max,int? reward)
    {
        if(count<=0 || price<=0)return 0;
        if(reward==null)return count;
        int deficit=RoomDeficit(seals,max,reward.Value);
        return deficit<=0?0:Math.Min(count,1+(deficit-1)/price);
    }

    // Recheck only unstarted, shopping-only stops. A newly due bell keeps
    // its position, and deferred purchases must not count as visited bells.
    internal static int DeferShopStops(Queue<SharedCharacter> stops,Dictionary<string,Guid> shops,
        Func<string,bool> due)
    {
        int count=stops.Count;
        for(int i=0;i<count;i++)
        {
            var actor=stops.Dequeue();
            if(!shops.Remove(actor.Id) || due(actor.Id))stops.Enqueue(actor);
        }
        return count-stops.Count;
    }

    // This estimate only schedules a visit. The shop must recompute demand and
    // verify the buyer, bag capacity, stock, limits and price before each exchange.
    internal static bool ShopDue(WorkshopHelpPlan? plan,string person,ulong buyer,DateTimeOffset now,
        SupplySettings cfg,SupplyForecast forecast,SupplyOwner? funds,int spent,
        bool recovering,bool held,DateTimeOffset retry)
    {
        if(plan==null || buyer==0 || plan.Id==Guid.Empty || plan.Owner==0 || plan.Person!=person ||
            string.IsNullOrEmpty(person) || plan.Signature.Length==0 || plan.Projects<=0 ||
            plan.Issue.Length!=0 || !plan.Fresh(now) || plan.Pending.ContainsKey(buyer) ||
            held || retry>now || !cfg.WorkshopMaterials || forecast.Active<=0 ||
            !VentureMaterialPolicy.Covered(cfg,forecast,recovering) ||
            funds is not {Company:>=1 and <=3,Rank:>=9} || funds.Seals>funds.Max)return false;
        foreach(var row in plan.Rows)
        {
            int price=VentureMaterialPolicy.UnitSeals(row.Item);
            if(price>0 && VentureMaterialPolicy.Quantity(cfg,funds.Seals,spent,price,plan.Remaining(row.Item),1)>0)
                return true;
        }
        return false;
    }
}

// A local bookmark only. Never serialize callbacks, menus, target objects,
// spending authorizations or assumptions about which game action succeeded.
public sealed record VentureStopKey(string Id,string Account,string World,string Name,string Content)
{
    internal static VentureStopKey For(SharedCharacter actor)=>
        new(actor.Id,actor.AccountId,actor.World,actor.Name,actor.ContentId);

    internal bool Matches(SharedCharacter c)=>Id.Length!=0 && c.Id==Id && Account==c.AccountId &&
        World==c.World && Name==c.Name && ulong.TryParse(Content,out var id) && id!=0 && c.ContentId==Content;
}

public sealed record VentureCheckpoint(string Person,VentureStopKey Origin,VentureStopKey[] Remaining,DateTimeOffset At)
{
    internal SharedCharacter? Verify(SharedPerson person)
    {
        if(person.Id!=Person || Origin==null || Remaining==null ||
            Remaining.Any(k=>k==null || !person.Characters.Any(k.Matches)))return null;
        return person.Characters.FirstOrDefault(Origin.Matches);
    }
}


// The New Gridania plaza overlaps the road vertically. A straight search
// from the recorded section's end repeatedly mapped the lower floor. These
// are short goals on the upper ramp and west road from the reverse search.
// Each one still has to pass the ordinary ground and collision checks.
internal sealed class VentureOfficerApproach
{
    private static readonly Vector3[] Ramp=[
        new(21.7f,1.2f,24.4f),new(16.2f,1.2f,23.9f),new(12.2f,-.1f,19.9f),
        new(8.2f,-1.7f,24.9f),new(-3.8f,-2.9f,20.9f),new(-13.8f,-3.9f,20.9f),
        new(-23.8f,-4.5f,12.9f),new(-35.8f,-3.5f,12.9f),new(-47.8f,-3.8f,14.9f),
        new(-56.8f,-2,10.9f),new(-60.8f,-.5f,7.9f),new(-59.8f,-.5f,-3.1f)
    ];
    private Vector3 last;
    private DateTimeOffset progress;
    private int index=-1;
    private bool alternate;
    internal bool Finished=>index>=Ramp.Length;
    internal bool Changed {get;private set;}
    internal bool Blocked {get;private set;}
    internal Vector3? Step(uint zone,uint npc,Vector3 here,DateTimeOffset now)
    {
        Changed=false;
        if(zone!=132 || npc is not (1002393 or 1002394))return null;
        if(progress==default || Vector3.DistanceSquared(here,last)>=1)
        {
            progress=now;
            last=here;
        }
        if(index<0)
        {
            if(now-progress<TimeSpan.FromSeconds(12))return null;
            // Join the recorded corridor only on the correct level.
            int join=0;
            for(int i=1;i<Ramp.Length;i++)
                if(Vector3.DistanceSquared(here,Ramp[i])<Vector3.DistanceSquared(here,Ramp[join]))join=i;
            if(Vector3.DistanceSquared(here,Ramp[join])>100 || MathF.Abs(here.Y-Ramp[join].Y)>2)return null;
            index=join;
            Changed=true;
        }
        else if(now-progress>=TimeSpan.FromSeconds(18))
        {
            if(index==0 && !alternate)alternate=true;
            else {Blocked=true;return null;}
            Changed=true;
        }
        while(!Finished && VentureBellPolicy.Reached(here,Goal))
        {
            index++;
            Changed=true;
        }
        if(Changed){progress=now;last=here;}
        return Finished?null:Goal;
    }
    private Vector3 Goal=>index==0 && alternate?new(22.2f,1.2f,22.9f):Ramp[index];
}
