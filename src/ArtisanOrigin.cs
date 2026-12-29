using System.Numerics;

namespace EquinoxCompanion;

internal enum ArtisanReturnStep { Wait, Travel, Walk, Arrived, Blocked }

// Returning is optional. Discard the destination after a failed attempt so
// that waiting for a safe resume cannot start a second journey.
internal class ArtisanReturnPlan(ArtisanOrigin? origin)
{
    internal ArtisanOrigin? Origin {get;private set;}=origin;
    internal bool Attempted;
    internal DateTimeOffset Deadline,TeleportUntil;
    private DateTimeOffset missingSince;

    internal void ResumeInPlace()=>Origin=null;
    internal bool Expired(DateTimeOffset now)=>Origin!=null && Deadline!=default && now>=Deadline;

    internal ArtisanReturnStep Next(ArtisanOrigin? current,DateTimeOffset now)
    {
        if(Origin==null || Expired(now))return ArtisanReturnStep.Blocked;
        var step=Origin.Next(current,Attempted);
        if(step==ArtisanReturnStep.Wait)
        {
            if(missingSince==default)missingSince=now;
            if(now>=TeleportUntil && now-missingSince>=TimeSpan.FromSeconds(12))return ArtisanReturnStep.Blocked;
        }
        else missingSince=default;
        if(step==ArtisanReturnStep.Blocked && now<TeleportUntil)return ArtisanReturnStep.Wait;
        return step;
    }
}

// Interior maps and coordinates are shared by many houses. Ward is one-based
// outdoors. Indoors the address includes its own district, ward, plot and room.
internal sealed record ArtisanOrigin(uint World,uint Territory,Vector3 Position,Address? Interior,int Ward=0)
{
    internal const float Range=1f;
    private bool Valid=>World!=0 && Territory!=0 && float.IsFinite(Position.LengthSquared()) &&
        (Interior==null ? Ward is >=0 and <=60 :
            Ward==0 && Interior.WorldId==World && Interior.TerritoryTypeId!=0 && Interior.Ward>0 && Interior.Plot>0);

    private static bool SamePlot(Address a,Address b)=>a.WorldId==b.WorldId && a.TerritoryTypeId==b.TerritoryTypeId &&
        a.Ward==b.Ward && a.Plot==b.Plot && a.Apartment==b.Apartment;

    private bool SameRoom(Address? other)=>Interior==null ? other==null :
        other!=null && SamePlot(Interior,other) && Interior.Workshop==other.Workshop && Interior.Room==other.Room;

    internal ArtisanReturnStep Next(ArtisanOrigin? current,bool attempted)
    {
        if(current==null || !current.Valid)return ArtisanReturnStep.Wait;
        if(!Valid || World!=current.World)return ArtisanReturnStep.Blocked;
        if(Territory!=current.Territory || Ward!=current.Ward || !SameRoom(current.Interior))
        {
            if(attempted || Interior is {Apartment:true} or {Workshop:false,Room:not 0})return ArtisanReturnStep.Blocked;
            return ArtisanReturnStep.Travel;
        }
        var d=current.Position-Position;
        return d.X*d.X+d.Z*d.Z<=Range*Range && MathF.Abs(d.Y)<=1.2f
            ?ArtisanReturnStep.Arrived:ArtisanReturnStep.Walk;
    }

    internal string? EstateCommand(Func<int,Address?> owned)
    {
        if(!Valid || Interior is not {Apartment:false} home)return null;
        bool Matches(int property)=>owned(property) is {} address && SamePlot(home,address);
        if(home.Workshop)return Matches(2)?"ws":null;
        if(home.Room!=0)return null;
        if(Matches(2))return "efc";
        if(Matches(1))return "epriv";
        if(Matches(3))return "eshared1";
        return Matches(4)?"eshared2":null;
    }
}
