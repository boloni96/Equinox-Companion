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
        Console.WriteLine("PASS recorded walk replay, partial resume, obstacle checks and Hawthorne rescue crossing");
    }
}
