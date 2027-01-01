namespace EquinoxCompanion;

internal static class RoutineReconnectPolicy
{
    private const string Message="Connection with the server was lost.";

    // The in-world error has separate text nodes, no AtkValues. Its code
    // can precede the body. Reject extra text, extra actions and partial loads.
    internal static bool Lost(IEnumerable<string> nodes,string label,bool oneButton)
    {
        if(!oneButton || label.Trim()!="OK")return false;
        var text=nodes.Select(x=>string.Join(" ",x.Split((char[]?)null,StringSplitOptions.RemoveEmptyEntries)))
            .Where(x=>x.Length>0).Take(3).ToArray();
        return text.Length==2 && text.Contains(Message) && text.Any(x=>x is "90001" or "90002");
    }

    internal static bool CanPin(ulong owner,string target,int slot,int recorded)=>
        owner!=0 && target==owner.ToString(System.Globalization.CultureInfo.InvariantCulture) &&
        slot is >=0 and <=15 && (recorded<0 || recorded==slot);

    internal static bool CanReconnect(bool sameRun,bool paired,bool sameLogin,bool idleLogin,
        bool unloaded,bool exactDialog,TimeSpan gap)=>
        sameRun && paired && sameLogin && idleLogin && unloaded && exactDialog &&
        gap>=TimeSpan.Zero && gap<=TimeSpan.FromSeconds(60);

    internal static bool Assigned(uint wanted,long previous,uint current,long timer,long now)=>
        wanted!=0 && wanted==current && timer>now && timer!=previous;

    internal static bool Resumed(ulong expected,ulong loaded,bool paired,bool sameLogin,bool ready)=>
        expected!=0 && expected==loaded && paired && sameLogin && ready;
}
