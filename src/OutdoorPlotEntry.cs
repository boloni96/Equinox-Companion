using System.Numerics;
namespace EquinoxCompanion;
// The same bounded entry used after private/FC teleport, without door actions.
internal sealed class OutdoorPlotEntry(Vector3 direction,Vector3? interior=null,Vector3? gardenLanding=null)
{
    public Vector3 Direction { get; }=Vector3.Normalize(new(direction.X,0,direction.Z));
    public Vector3? Goal=interior;
    public bool GeometryRoute { get; }=interior.HasValue;
    internal const float GardenEntryDistance=12f;
    private Vector3? boundaryPosition;
    public int Steps;
    public DateTimeOffset? ForwardFinishedAt;
    private DateTimeOffset? lastForwardProgress;
    private float bestForwardDistance;

    internal bool MatchesForwardStep(Vector3 target) =>
        gardenLanding.HasValue && !GeometryRoute && !ForwardFinishedAt.HasValue &&
        Goal is {} goal && Vector3.DistanceSquared(goal,target)<.01f;

    internal bool ForwardStalled(Vector3 position, DateTimeOffset now, bool moving)
    {
        if (gardenLanding is not {} start || !moving)
        {
            lastForwardProgress = null;
            return false;
        }
        float distance = Vector3.Dot(position - start, Direction);
        if (lastForwardProgress == null || distance >= bestForwardDistance + .1f)
        {
            bestForwardDistance = distance;
            lastForwardProgress = now;
        }
        return now - lastForwardProgress.Value >= TimeSpan.FromSeconds(1);
    }

    private Vector3? confirmationGoal;
    public bool FinishingEntry=>confirmationGoal.HasValue;
    // Estate identity can become available on the street-side edge of a gate.
    // Finish the current entry segment before handing movement to the garden.
    public bool ForwardDistanceReached(Vector3 position) =>
        gardenLanding is {} start && Vector3.Dot(position-start,Direction)>=GardenEntryDistance-.3f;
    public bool Confirm(Vector3 position,bool matchingEstate){
        if(!matchingEstate)return false;
        if(gardenLanding.HasValue){
            // Count actual forward movement along the landing heading, including on sloping plots.
            return ForwardDistanceReached(position);
        }
        if(GeometryRoute){
            boundaryPosition??=position;
            return Vector3.Distance(position,Goal!.Value)<=.5f||
                new Vector2(position.X-boundaryPosition.Value.X,position.Z-boundaryPosition.Value.Z).Length()>=3;
        }
        confirmationGoal??=Goal??Next(position);
        var goal=confirmationGoal.Value;
        var offset=position-goal;var along=Vector3.Dot(new(offset.X,0,offset.Z),Direction);
        var sideways=new Vector2(offset.X-Direction.X*along,offset.Z-Direction.Z*along).Length();
        return along>=-.35f&&along<=1&&sideways<=.75f&&MathF.Abs(offset.Y)<=.7f;
    }
    public Vector3 Next(Vector3 position){
        if(Steps>=6)throw new InvalidOperationException("Plot entry did not reach the requested estate within six short steps.");
        Steps++;return (Goal=position+Direction*3).Value;
    }
}

internal sealed record GardenEstateLanding(ulong Character,uint World,uint Territory,int Ward,int Plot,Vector3 Position,float Rotation)
{
    public Vector3? HeadingFor(ulong character,uint world,uint territory,int ward,int plot,Vector3 position)
    {
        if(character!=Character||world!=World||territory!=Territory||ward!=Ward||plot!=Plot||
            Vector3.DistanceSquared(Position,position)>1f)return null;
        return new Vector3(MathF.Sin(Rotation),0,MathF.Cos(Rotation));
    }
}
