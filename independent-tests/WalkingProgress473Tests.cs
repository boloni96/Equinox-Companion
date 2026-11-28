using System.Numerics;
using System.Runtime.CompilerServices;
using EquinoxCompanion;
internal static class WalkingProgress473Tests
{
    [ModuleInitializer] internal static void Run(){
        Vector3[] road=[Vector3.Zero,new(1,0,0),new(2,0,0),new(3,0,0)];
        // A slow frame crosses a waypoint without ending inside its radius.
        var next=WalkingSteering.AdvanceWaypoint(new(1.4f,0,0),road,1,(_,_)=>false,new(.6f,0,0));
        if(next!=2)throw new Exception("A crossed waypoint must not pull movement backwards.");
        if(WalkingSteering.PursuitTarget(new(1.4f,0,0),road,next,(_,_)=>false,(_,_)=>false)!=new Vector3(1.4f,0,0))throw new Exception("Consumed points never authorize blocked movement.");
        if(WalkingSteering.AdvanceWaypoint(new(1.4f,2,0),road,1,(_,_)=>false,new(.6f,2,0))!=1)throw new Exception("Crossing above a waypoint is not reaching its floor.");
        if(WalkingSteering.AdvanceWaypoint(new(4,0,0),road,1,(_,_)=>false,Vector3.Zero)!=1)throw new Exception("Large discontinuities cannot consume unwalked points.");
        Vector3[] pending=[new(-10,0,0),new(-6,0,0),new(-2,0,0),new(0,0,0),new(2,0,0)];
        if(WalkingSteering.RejoinIndex(Vector3.Zero,pending,(_,_)=>true)!=3||
           WalkingSteering.RejoinIndex(new(0,9,0),pending,(_,_)=>true)!=-1||
           WalkingSteering.RejoinIndex(new(0,0,1),pending,(_,_)=>false)!=-1)
            throw new Exception("A pending route must rejoin at the walker or replan on the current floor.");
        var outwards=Enumerable.Range(0,13).Select(x=>new Vector3(x,0,x)).ToArray();
        if(!WalkingSteering.RetracesSection(outwards,outwards.Reverse().ToArray())||
            WalkingSteering.RetracesSection(outwards,[outwards[^1],outwards[^1]+new Vector3(-2,0,2)]))
            throw new Exception("Hold a reversed partial section while allowing a street corner.");
        var back=outwards.Reverse().Skip(1);
        var singleReturn=outwards.Concat(back).ToArray();
        if(WalkingSteering.RepeatedPass(singleReturn)||!WalkingSteering.RepeatedPass(singleReturn.Concat(outwards.Skip(1)).Concat(back).ToArray()))
            throw new Exception("A single legitimate return is allowed; repeated passes must trigger route recovery.");
        if(WalkingSteering.RepeatedPass(singleReturn.Concat(outwards.Select(p=>p+Vector3.UnitY*4)).ToArray()))
            throw new Exception("Walking above the earlier route is not a repeated pass.");
        var joined=WalkingSteering.JoinContinuation([Vector3.Zero,new(1,0,0)],[new(1,0,0),new(2,0,0),new(3,0,0)]);
        if(joined==null||joined.Length!=4)throw new Exception("Ready continuation must join without repeating the boundary point.");
        var target=WalkingSteering.PursuitTarget(new(.7f,0,0),joined,1,(_,_)=>true);
        if(target.X<=1)throw new Exception("Pursuit should continue beyond the old section end without a pause.");
        if(WalkingSteering.JoinContinuation(road,[new(3,1,0),new(4,1,0)])!=null)throw new Exception("Disconnected sections cannot merge.");
        Console.WriteLine("473 crossed-waypoint, floor isolation and continuous section handoff tests passed.");
    }
}
