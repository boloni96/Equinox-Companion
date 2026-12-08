using System.Numerics;
using FFXIVClientStructs.FFXIV.Common.Component.BGCollision;
namespace EquinoxCompanion;
internal sealed class GameFlightCollision:IFlightCollision
{
    private static readonly Vector3[] offsets=[new(0,.3f,0),new(0,1.3f,0),new(0,2.5f,0),new(.8f,1.3f,0),new(-.8f,1.3f,0),new(0,1.3f,.8f),new(0,1.3f,-.8f)];
    internal float? Ceiling {get;set;}
    internal string LastProbe { get; private set; } = "";
    internal Vector3? LastHit { get; private set; }
    private bool Hits(Vector3 origin,Vector3 direction,float distance,string probe){
        if(!BGCollisionModule.RaycastMaterialFilter(origin,direction,out var hit,distance))return false;
        LastProbe=probe;LastHit=hit.Point;return true;
    }
    public bool Clear(Vector3 from,Vector3 to){
        LastProbe="";LastHit=null;
        if(!FlightNavigationPolicy.WithinCeiling(from,to,Ceiling)){LastProbe="Reported flight altitude limit";return false;}
        if(!GameWalkingCollision.Available())throw new CollisionGeometryLoadingException();
        var delta=to-from;var length=delta.Length();if(!float.IsFinite(length)||length>8)return false;
        // Sweep multiple body-height/width rays, including endpoint cross-sections.
        foreach(var offset in offsets){
            if(length>.01f&&Hits(from+offset,delta/length,length,"flight segment"))return false;
        }
        // The mount already occupies its live origin. A sideways probe there can
        // touch scenery behind it even when every forward ray and the exit are clear.
        bool shortDeparture=length>.01f && length<=1.51f && Plugin.Objects.LocalPlayer is {} player &&
            Vector3.DistanceSquared(from,player.Position)<.01f;
        foreach(var point in new[]{from,to}){
            if(shortDeparture && point==from)continue;
            foreach(var axis in new[]{Vector3.UnitX,Vector3.UnitZ})
                if(Hits(point+Vector3.UnitY*1.3f-axis*.8f,axis,1.6f,point==from?"starting clearance":"ending clearance"))return false;
        }
        return true;
    }
}
