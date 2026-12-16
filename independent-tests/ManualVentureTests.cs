using System.Numerics;
using EquinoxCompanion;

internal static class ManualVentureTests
{
    internal static void Run()
    {
        static void Check(bool pass,string reason)
        {
            if(!pass)throw new Exception(reason);
        }
        var p=Enumerable.Range(0,211).Select(i=>new Vector3(i*.7f,0,0)).ToArray();
        var a=new RememberedWalkingRoute(152,p[127],.25f,p[..128],true,false,p[^1]);
        var b=new RememberedWalkingRoute(152,p[^1],.25f,p[127..],true,false,p[^1]);
        static bool Clear(Vector3 from,Vector3 to)=>Vector3.Distance(from,to)<=2.9f && MathF.Abs(from.Y-to.Y)<=1.2f;
        Vector3[]? Replay(Vector3 start,RememberedWalkingRoute[] routes)=>WalkingRouteMemory.CompleteManual(
            routes,152,start,p[^1],.6f,Clear,[]);
        var full=Replay(p[0],[a,b]);
        Check(full!=null && full.SequenceEqual(p),"old recordings rejoin at the shared sample, beyond twelve points");
        var rest=Replay(p[145],[a,b]);
        Check(rest!=null && rest.SequenceEqual(p[145..]),"resume at the closest point without returning to the start");
        Check(Replay(p[0]+Vector3.UnitZ*6,[a,b])?[^1]==p[^1],"connect from an offset teleport landing");
        Check(Replay(p[0]+Vector3.UnitY*3,[a,b])==null && Replay(p[0],[b])==null,"reject another floor or a distant start");
        Check(Replay(p[0],[a,b with{Territory=151}])==null && Replay(p[0],[a with{Airborne=true},b])==null &&
            Replay(p[0],[a,b with{IntendedGoal=Vector3.Zero}])==null &&
            Replay(p[0],[a,b with{Points=p[129..]}])==null,"reject unrelated, airborne and discontinuous recordings");
        Check(WalkingRouteMemory.CompleteManual([a,b],152,p[0],p[^1],.6f,(_,_)=>false,[])==null &&
            WalkingRouteMemory.CompleteManual([a,b],152,p[0],p[^1],.6f,Clear,[p[182]])==null,
            "reject failed live connectors and known obstructions further ahead");
        var arrival=new RememberedWalkingRoute(131,p[^1],2.95f,p[..^4]);
        Check(WalkingRouteMemory.CompleteManual([arrival],131,p[0],p[^1],3.2f,Clear,[])==null &&
            WalkingRouteMemory.CompleteManual([arrival],131,p[0],p[^1],3.2f,Clear,[],true)?[^1]==p[^5] &&
            WalkingRouteMemory.CompleteManual([arrival],131,p[0],p[^1],3.2f,Clear,[p[100]],true)==null,
            "only opted-in visits can reuse a checked interaction approach and still avoid blocked edges");

        var launch=HawthorneRescue.Launch;var landing=HawthorneRescue.Landing;var goal=HawthorneRescue.Marker;
        Check(HawthorneRescue.Matches(1432,1,152,goal) && !HawthorneRescue.Matches(1433,1,152,goal) &&
            !HawthorneRescue.Matches(1432,255,152,goal) && !HawthorneRescue.Matches(1432,1,152,launch),
            "the shortcut belongs only to the Gridania rescue");
        var approach=HawthorneRescue.Approach;var exit=HawthorneRescue.Exit;
        Vector3[]? Leg(Vector3 pos,Vector3 end)=>WalkingRouteMemory.CompleteManual([approach,exit],152,pos,end,.6f,Clear,[]);
        Check(Leg(new(-196.31f,2.72f,290.02f),launch)?[^1]==launch &&
            Leg(landing,goal)?[^1]==goal && Leg(exit.Points[18],goal)?[1]==exit.Points[19],
            "Hawthorne approach, confirmed landing and mid-trail resume");
        Check(Leg(approach.Points[0],goal)==null && Leg(launch,goal)==null,"never walk across the ledge");
        Check(HawthorneRescue.AtLaunch(launch) && !HawthorneRescue.AtLaunch(launch+Vector3.UnitZ) &&
            HawthorneRescue.InCrossing(new(-170.96f,4.62f,291.72f),TimeSpan.FromSeconds(.36)) &&
            !HawthorneRescue.InCrossing(landing,TimeSpan.FromSeconds(3)) &&
            !HawthorneRescue.InCrossing(landing+Vector3.UnitZ*2,TimeSpan.FromSeconds(1)) &&
            HawthorneRescue.AtLanding(landing) && !HawthorneRescue.AtLanding(landing+Vector3.UnitY*2),
            "bounded launch, arc, timeout and landing confirmation");
        Vector3 stopped=new(-174.77228f,3.390692f,291.62067f);
        var expected=HawthorneRescue.ExpectedLanding(stopped);
        var bends=HawthorneRescue.Arc(stopped,expected);
        Check(HawthorneRescue.AtLaunch(stopped) && !HawthorneRescue.AtLaunch(new(-174.2f,3.24f,291.64f)) &&
            approach.Points.All(pt=>pt.X< -174.2f) && HawthorneRescue.AtLanding(expected) &&
            HawthorneRescue.OnLowerTrail(expected) && !HawthorneRescue.OnLowerTrail(stopped) &&
            Leg(expected,goal)?[^1]==goal && bends.Length==6 && bends[^1]==expected &&
            bends.All(pt=>HawthorneRescue.InCrossing(pt,TimeSpan.FromSeconds(1.25))),
            "launch at the last supported position and reconnect below without the rejected waypoint");
        Console.WriteLine("PASS Hawthorne supported takeoff, translated arc and lower trail rejoin");
        Console.WriteLine("PASS recorded walk replay, partial resume, obstacle checks and Hawthorne rescue crossing");
        Vector3 plaza=new(29.32126f,1.2f,22.86718f),offer=new(29.19043f,-1.41232f,52.65881f);
        // The report has an upper plaza at 1.2 and a street at -2.8 directly
        // below. This synthetic ramp is deliberately off the straight line.
        foreach(var stride in new[]{1.25f,.85f,1f})
        {
            var street=new LayeredStreet();
            var search=new CollisionRouteSearch(street,plaza,offer,2.5f,
                arrival:x=>Vector3.Distance(x,offer)<=2.5f,layeredCrossing:true,floorProbeStride:stride);
            for(int i=0;i<3000 && !search.Finished;i++){
                search.Advance(milliseconds:20,edgeBudget:24);
                Check(search.TakeVerifiedPrefix()==null,"no prefix escapes from the wrong deck");
            }
            Check(search.Path is {} path && path.Any(x=>x.X>42) && Vector3.Distance(path[^1],offer)<=2.5f &&
                path.Zip(path.Skip(1)).All(pair=>street.Traverse(pair.First,pair.Second)) &&
                search.BudgetYields>0 && search.Expanded<5200,"take a supported side ramp and resume interrupted floor probes");
        }
        var sealedStreet=new LayeredStreet{Sealed=true};
        var blocked=new WalkingFloorProbe(sealedStreet,plaza,offer,1.25f,x=>Vector3.Distance(x,offer)<=2.5f);
        for(int i=0;i<80000 && !blocked.Finished;i++)blocked.Step();
        Check(blocked.Finished && blocked.Path==null,"an apparent connection with a blocked sweep stays private");
        Console.WriteLine("PASS layered venture street, alternate ramp, interrupted probe and no unchecked movement");
    }
    private sealed class LayeredStreet:IWalkingCollision
    {
        internal bool Sealed;
        private int reads;
        public bool Ground(Vector3 p,out Vector3 floor)
        {
            if(!Sealed && ++reads==73)throw new NavigationSliceExpiredException();
            floor=p;
            if(p.X<18 || p.X>49 || p.Z<20 || p.Z>56)return false;
            float lower=-2.8f+Math.Clamp((p.Z-48)*.3f,0,1.4f);
            float y=p.X>=42 ? MathF.Max(lower,1.2f-Math.Clamp((p.Z-32)*.4f,0,4)) :
                p.Z<=41 && p.Y>-.8f?1.2f:lower;
            floor.Y=y;
            return MathF.Abs(p.Y-y)<=.72f;
        }
        public bool GuidePassage(Vector3 a,Vector3 b)=>!((a.X<42)!=(b.X<42) &&
            MathF.Max(a.Z,b.Z)>31 && MathF.Min(a.Z,b.Z)<43);
        public bool Traverse(Vector3 a,Vector3 b)=>GuidePassage(a,b) && MathF.Abs(a.Y-b.Y)<=.45f &&
            Vector3.Distance(a,b)<1 && (!Sealed || MathF.Max(a.Z,b.Z)<34);
    }
}
