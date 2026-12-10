namespace EquinoxCompanion;
public static class MapTravelPolicy
{
    // The live AreaMap stores one decimal digit, e.g. integer 11 + digit 3 = 11.3.
    // The SDK MouseCoords helper divides that digit by 100 and reports 11.03.
    public static float CursorCoordinate(ushort whole,ushort tenths)=>tenths<=9?whole+tenths/10f:float.NaN;
    public static string TooltipName(string text)
    {
        var lines=text.Split(['\r','\n'],StringSplitOptions.TrimEntries|StringSplitOptions.RemoveEmptyEntries);
        return string.Join(" ",lines.TakeWhile(line=>!(line.StartsWith('(') && line.Contains('\ue049'))));
    }
    public static bool CanSelectTown(string requested,string? actual,bool locked,bool unusable,bool current)=>!locked&&!unusable&&!current&&!string.IsNullOrWhiteSpace(actual)&&string.Equals(requested,actual,StringComparison.Ordinal);
    public static bool MatchesDestination(int type, uint key, uint icon, uint subtext, bool main, uint id, uint networkName)
    {
        if(main) return type == 3 && key == id;
        if(networkName == 0) return false;
        return type == 4 && key == networkName || type == 0 && icon == 60352 && subtext == networkName;
    }

    public static bool ResidentialDestination(uint[] markers, IReadOnlyCollection<string> labels, uint place, string name) =>
        place!=0 && markers.Contains(place) && (labels.Count==0 || labels.Contains(TooltipName(name),StringComparer.OrdinalIgnoreCase));

    public static bool Hit(int markerX,int markerY,uint size,float hoverX,float hoverY)
    {
        if(size==0||!float.IsFinite(hoverX)||!float.IsFinite(hoverY))return false;
        var scale=size/100f;
        var x=markerX/2048f*41f/scale+1f;
        var y=markerY/2048f*41f/scale+1f;
        // Tooltip identity is checked separately; coordinates prevent same-name markers on another floor/map.
        return MathF.Max(MathF.Abs(x-hoverX),MathF.Abs(y-hoverY))<=.6f/scale+.1f;
    }
}
