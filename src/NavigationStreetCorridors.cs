using System.Numerics;
namespace EquinoxCompanion;
// Known street geometry is a routing hint, never permission to walk through it.
// Mist subdivision's lower-to-upper road includes a descent and two stair turns.
// Coordinate reference: Lifestream HousingData.json at b36320170faafc8315f7585edb45cfbcd34e7046,
// Factual street coordinates for Mist 42/51, Goblet 22 and Shirogane 3/11.
internal static class NavigationStreetCorridors
{
    // The closest shard by straight-line distance is on a terrace 19 yalms
    // above plot 51. The lower subdivision road starts near the plot's elevation.
    internal const uint MistLowerShard=1966092;
    private static readonly Vector3 Mist51Placard=new(-765.53f,4.73f,-628.94f);
    private static readonly Vector3[] Mist51=[
        new(-717.35f,6,-693.28f),new(-736.75f,6.25f,-679.5f),
        new(-742.75f,6.25f,-671),new(-766.75f,3.25f,-629.5f)];

    // The checked bridge and recorded stair turn from the Shirogane 9 run.
    // The flat road mask turns north into a wall near X=83.
    private static readonly Vector3[] Shirogane9=[
        new(64.37f,10.02f,114.81f),new(66,10.02f,114),new(69,10.02f,114),
        new(72,11.32f,114),new(74,11.62f,114),new(76,11.05f,114),
        new(78,10.02f,116),new(80,10.02f,116),new(82,10.02f,114),
        new(96,10.02f,114),new(97.91f,10.02f,112.91f),new(111.02f,10.02f,103.62f),
        new(112.12f,10.02f,102.67f),new(112.74f,10.02f,101.32f),new(112.82f,10.02f,99.73f),
        new(112.4f,10.02f,98.12f),new(110.04f,12.53f,93.22f),new(108.14f,14.37f,90.08f),
        new(106.9f,15.34f,88.59f),new(105.38f,16.07f,87.32f),new(103.57f,16.02f,86.53f),
        new(101.62f,16,86.74f)];

    internal static bool LowerStreetShard(uint territory,int plot,Vector3 placard,uint id,Vector3 position)=>
        territory==339 && plot==51 && id==MistLowerShard && Vector3.DistanceSquared(placard,Mist51Placard)<=4 &&
        Vector3.DistanceSquared(position,Mist51[0])<=36 && MathF.Abs(position.Y-Mist51[0].Y)<=2;

    private static bool NearMist51(Vector3 goal)=>Vector3.DistanceSquared(goal,Mist51Placard)<=11*11 &&
        MathF.Abs(goal.Y-Mist51Placard.Y)<=3;
    internal static bool NeedsHousingDetour(uint territory,Vector3 start,Vector3 goal)=>
        CollisionRouteSearch.Horizontal(start,goal) is >=12 and <=150 &&
        (MathF.Abs(start.Y-goal.Y)>=2 || territory==339 && NearMist51(goal));
    internal static bool OnUpperTerrace(uint territory,Vector3 from,Vector3 goal)=>
        territory==339 && NearMist51(goal) && MathF.Abs(from.Y-24)<=2 &&
        Vector3.DistanceSquared(from,new(-743.7f,24,-556.51f))<=9*9;
    private static readonly Vector3[] MistUpperStreet=[
        new(-689.5554f,17.994486f,-620.03986f),
        new(-686.25f,15.75f,-647.75f),new(-685,15.75f,-665),
        new(-684,16,-665.75f),new(-676.75f,19.5f,-665.75f),
        new(-675,19.75f,-665.5f),new(-671,19.75f,-664.5f),
        new(-668.75f,21.25f,-660.25f),new(-668,21.25f,-659.25f),
        new(-667,21.25f,-659.25f),new(-666.5f,21.25f,-659.75f),
        new(-664.75f,25,-669.25f),new(-662.5f,25,-669.5f),
        new(-658.3998f,25.169823f,-655.8979f)];
    private static readonly Vector3[] Goblet22=[
        new(160.1938f,-30.000004f,-32.66404f),
        new(157.75f,-26.25f,-21.5f),
        new(157.25f,-25.75f,-19.75f),
        new(157.0f,-25.75f,-19.25f),
        new(152.25f,-25.75f,-18.5f),
        new(151.25f,-25.75f,-18.5f),
        new(131.0f,-25.75f,-19.0f),
        new(128.0f,-25.5f,-20.5f),
        new(127.25f,-17.75f,-37.0f),
        new(125.25f,-17.75f,-37.0f),
        new(122.25f,-17.75f,-27.75f),
        new(110.5f,-13.75f,-23.25f),
        new(106.721466f,-14.000001f,-22.213255f)];
    private static readonly Vector3[] Shirogane11=[
        new(100.3069f,30.02f,25.35472f),
        new(87.0f,30.25f,20.0f),
        new(85.75f,30.25f,20.0f),
        new(76.0f,23.0f,32.75f),
        new(70.10685f,22.0f,42.908703f),
        new(75.25f,22.25f,51.0f),
        new(77.80867f,22.0f,53.54726f)];
    private static readonly Vector3[] Shirogane3=[
        new(-5.845466f,10.020003f,100.10435f),
        new(25.75f,10.25f,115.75f),
        new(24.75f,9.75f,118.5f),
        new(22.0f,6.5f,124.75f),
        new(16.72184f,5.999982f,130.41754f)];
    public static Vector3[]? Guide(uint territory,Vector3 start,Vector3 goal){
        Vector3[][] streets=territory switch{339=>[MistUpperStreet,Mist51],341=>[Goblet22],641=>[Shirogane11,Shirogane3,Shirogane9],_=>[]};
        foreach(var street in streets){
            var arrivalMargin=street==Shirogane9?9:territory==341?8:6;
            if(street==Mist51?NearMist51(goal):Vector3.Distance(goal,street[^1])<=arrivalMargin &&
                (street!=Shirogane9 || MathF.Abs(goal.Y-street[^1].Y)<=3)){
                var remaining=Resume(street,start);
                if(remaining==null && Vector3.Distance(start,street[0])<=6 && MathF.Abs(start.Y-street[0].Y)<=2)remaining=street;
                if(remaining==null)continue;
                if(street==Shirogane9 && goal.X<99 && goal.Z>89)
                    return [..remaining,new(98.61f,16.08f,86.63f),new(97.59f,16.09f,87.66f),new(97.01f,16.52f,89.32f),goal];
                return remaining.Append(goal).ToArray();
            }
            if(Vector3.Distance(goal,street[0])<=6 && MathF.Abs(goal.Y-street[0].Y)<=2){
                var reverse=street.Reverse().ToArray();
                if(Resume(reverse,start) is {} remaining)return remaining.Append(goal).ToArray();
                if(Vector3.Distance(start,street[^1])<=arrivalMargin && MathF.Abs(start.Y-street[^1].Y)<=2)return reverse.Append(goal).ToArray();
            }
        }
        return null;
    }
    internal static Vector3[]? Resume(IReadOnlyList<Vector3> street,Vector3 start){
        var best=float.MaxValue;var index=-1;var join=default(Vector3);
        for(var i=1;i<street.Count;i++){
            var edge=street[i]-street[i-1];var length=edge.LengthSquared();if(length<.000001f)continue;
            var t=Math.Clamp(Vector3.Dot(start-street[i-1],edge)/length,0,1);
            var point=street[i-1]+t*edge;
            var distance=Vector3.DistanceSquared(start,point);
            if(CollisionRouteSearch.Horizontal(start,point)>2||MathF.Abs(start.Y-point.Y)>1||distance>=best)continue;
            best=distance;index=i;join=point;
        }
        if(index<0)return null;
        // Still only a hint: the seed validates the join and every onward step.
        return new[]{join}.Concat(street.Skip(index)).ToArray();
    }
}
