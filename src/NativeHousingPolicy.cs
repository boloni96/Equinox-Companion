using System.Numerics;
using System.Text.RegularExpressions;
namespace EquinoxCompanion;
public sealed record NativeHousingDistrict(uint Territory,uint LandSet,uint Gateway,string Name);

// Residential vendors offering SpecialShop 1769994 (Submersible Frames).
// Level supplies both positions in the three original districts. For 641
// and 979 use the approximate main map positions of ENpcs 1019101 and
// 1039487 (maps 364 and 679) only as approach points if layout data is absent.
internal sealed record HousingFrameSupplier(uint BaseId,Vector3 Landmark)
{
    internal static HousingFrameSupplier? ForPlot(uint territory,int plot)
    {
        if(plot is <1 or >60)return null;
        HousingFrameSupplier? main=territory switch
        {
            339=>new(1005633,new(-10.3723f,6.49953f,7.38385f)),
            340=>new(1005647,new(34.3029f,66.455f,-146.051f)),
            341=>new(1005640,new(-14.1904f,-7.54962f,-114.338f)),
            641=>new(1019101,new(-37,20,49)),
            979=>new(1039487,new(-51.5f,-21,49)),
            _=>null
        };
        if(main==null || plot<=30)return main;
        // Subdivision placements rotate in world space. The two map
        // images can have different offsets, notably in Empyreum.
        var p=main.Landmark;
        return main with{Landmark=new(-704-p.Z,p.Y,p.X-704)};
    }

    internal Vector3 Approach(IEnumerable<Vector3> points)=>points
        .Where(p=>p!=Vector3.Zero && NativeHousingPolicy.Position(p) && Vector3.DistanceSquared(p,Landmark)<100*100)
        .OrderBy(p=>Vector3.DistanceSquared(p,Landmark)).FirstOrDefault(Landmark);
}

// A successful GO SEE can finish just outside the plot boundary. Keep the
// original position, never the most recent sample, so this cannot drift.
internal readonly record struct VerifiedEstateLanding(ulong Character,uint World,uint Territory,int Ward,int Plot,Vector3 Position)
{
    internal bool Matches(ulong character,uint world,uint territory,int ward,int plot,Vector3 position) =>
        Character!=0 && Character==character && World!=0 && World==world && Territory!=0 && Territory==territory &&
        NativeHousingPolicy.Address(ward,plot) && Ward==ward && Plot==plot &&
        NativeHousingPolicy.Position(Position) && NativeHousingPolicy.Position(position) &&
        Vector3.DistanceSquared(Position,position)<=9f;
}

public static class NativeHousingPolicy
{
    // A residential shard is often a small event object. Its layout point
    // guides discovery, but it is the live object that must be within reach.
    internal static float ShardReach(int retry)=>retry<=0?2.8f:retry==1?2.2f:1.7f;
    internal static bool NearShard(Vector3 position,Vector3 marker)=>
        Position(position)&&Position(marker)&&MathF.Abs(position.Y-marker.Y)<=4f&&Vector3.DistanceSquared(position,marker)<=64;
    internal static bool CanUseShard(uint place,uint primary,uint secondary,bool locked,bool unusable,bool current)=>
        place!=0 && !locked && !unusable && !current &&
        (primary==place || secondary==place || primary==0 && secondary==0);
    internal static ShardMenuAction ShardMenu(bool open,int selections,int retries,TimeSpan elapsed)
    {
        if(open)return ShardMenuAction.Read;
        if(selections>0)return ShardMenuAction.AwaitArrival;
        if(elapsed<TimeSpan.FromSeconds(retries==0?3:5))return ShardMenuAction.Wait;
        return retries<2?ShardMenuAction.MoveCloser:ShardMenuAction.Stop;
    }
    public static NativeHousingDistrict? District(string name)=>name.Trim().ToLowerInvariant() switch {
        "mist"=>new(339,0,8,"Mist"),"lavender beds" or "the lavender beds"=>new(340,1,2,"The Lavender Beds"),
        "goblet" or "the goblet"=>new(341,2,9,"The Goblet"),"shirogane"=>new(641,3,111,"Shirogane"),"empyreum"=>new(979,4,70,"Empyreum"),_=>null};
    // A verified teleport can land on the street side without a plot identity.
    // Ordinary walking keeps the tighter visible placard approach; neither needs
    // the three-metre inward segment required by gardening.
    public static bool GoSeeArrival(bool correctWard,bool matchingPlot,Vector3 position,Vector3 placard,bool estateTeleport,bool visible)=>
        correctWard&&Position(position)&&Position(placard)&&(matchingPlot||
        MathF.Abs(position.Y-placard.Y)<=3&&Vector3.Distance(position,placard)<=(estateTeleport?12f:4.5f)&&(estateTeleport||visible));

    // Called only in the correct outdoor ward. A trade can finish just outside
    // the gate, where the game reports no plot. Require a unique nearby marker.
    internal static bool CanWalkFromPlot(int plot, int? currentPlot, Vector3 position,
        Vector3[] placards, Vector3?[] landings)
    {
        var index = plot - 1;
        if (plot is < 1 or > 60 || index >= placards.Length || index >= landings.Length ||
            landings[index] is not {} landing || !Position(position) ||
            !Position(placards[index]) || !Position(landing)) return false;
        if (currentPlot.HasValue) return currentPlot == plot;

        bool Closest(Vector3 marker, float range, bool door)
        {
            var distance = Vector3.DistanceSquared(position, marker);
            if (MathF.Abs(position.Y - marker.Y) > 3 || distance > range * range) return false;
            for (int i = 0; i < (door ? landings.Length : placards.Length); i++)
            {
                if (i == index) continue;
                var other = door ? landings[i] : placards[i];
                if (other is {} point && Vector3.DistanceSquared(position, point) <= distance) return false;
            }
            return true;
        }
        return Closest(placards[index], 12, false) || Closest(landing, 18, true);
    }

    public static bool WardChoice(string expected,string actual){
        static string Clean(string text)=>Regex.Replace(text,@"\s*\([^)]*\)","").Trim().TrimEnd('.').Trim();
        return !string.IsNullOrWhiteSpace(expected)&&string.Equals(Clean(expected),Clean(actual),StringComparison.OrdinalIgnoreCase)||
            string.Equals(Clean(actual),"Go to specified ward",StringComparison.OrdinalIgnoreCase);
    }
    public static bool Address(int ward,int plot)=>ward is >=1 and <=30 && plot is >=1 and <=60;
    public static bool WardPrompt(string text,int ward,string district)
    {
        // Unknown/localized confirmations are left for manual confirmation.
        if(!text.StartsWith("Travel to ",StringComparison.Ordinal)||!text.EndsWith('?'))return false;
        var match=Regex.Match(text,@"\b(\d+)(?:st|nd|rd|th)?\s+Ward\b",RegexOptions.IgnoreCase);
        return match.Success&&int.TryParse(match.Groups[1].Value,out var number)&&number==ward&&text.Contains(district,StringComparison.OrdinalIgnoreCase);
    }
    public static bool Position(Vector3 p)=>float.IsFinite(p.X)&&float.IsFinite(p.Y)&&float.IsFinite(p.Z)&&p.LengthSquared()<100000000;
}

internal enum ShardMenuAction { Wait, Read, MoveCloser, AwaitArrival, Stop }

public sealed record BringWardDestination(uint Territory,string District,int Ward)
{
    public static BringWardDestination? Capture(uint territory,int ward,bool outdoor){
        if(!outdoor||ward is <1 or >30)return null;
        var district=new[]{"Mist","The Lavender Beds","The Goblet","Shirogane","Empyreum"}
            .Select(NativeHousingPolicy.District).FirstOrDefault(d=>d?.Territory==territory);
        return district==null?null:new(territory,district.Name,ward);
    }
    public bool Matches(uint territory,int ward,bool outdoor)=>outdoor&&Territory==territory&&Ward==ward;
}
