using System.Numerics;
using System.Runtime.CompilerServices;
using EquinoxCompanion;
internal static class NativeHousing458Tests
{
    [ModuleInitializer] internal static void Run()
    {
        var delay=TimeSpan.FromSeconds(6);
        if(NativeHousingPolicy.ShardMenu(true,0,0,TimeSpan.Zero)!=ShardMenuAction.Read ||
           NativeHousingPolicy.ShardMenu(false,0,0,TimeSpan.FromSeconds(1))!=ShardMenuAction.Wait ||
           NativeHousingPolicy.ShardMenu(false,0,0,delay)!=ShardMenuAction.MoveCloser ||
           NativeHousingPolicy.ShardMenu(false,0,2,delay)!=ShardMenuAction.Stop ||
           NativeHousingPolicy.ShardMenu(false,1,1,delay)!=ShardMenuAction.AwaitArrival ||
           NativeHousingPolicy.ShardReach(0)<=NativeHousingPolicy.ShardReach(1) ||
           NativeHousingPolicy.ShardReach(1)<=NativeHousingPolicy.ShardReach(2))
            throw new Exception("Adopt an open menu, retry closer within bounds and wait after selection.");
        if(!NativeHousingPolicy.NearShard(new(2,0,1),Vector3.Zero) ||
           NativeHousingPolicy.NearShard(new(0,6,0),Vector3.Zero) ||
           NativeHousingPolicy.NearShard(new(12,0,0),Vector3.Zero) ||
           !NativeHousingPolicy.CanUseShard(4,3,4,false,false,false) ||
           NativeHousingPolicy.CanUseShard(4,3,5,false,false,false) ||
           NativeHousingPolicy.CanUseShard(4,4,0,true,false,false) ||
           NativeHousingPolicy.CanUseShard(4,4,0,false,true,false) ||
           NativeHousingPolicy.CanUseShard(4,4,0,false,false,true))
            throw new Exception("Reject unrelated, locked, unusable and current shard entries.");
        foreach(var name in new[]{"Mist","Lavender Beds","The Lavender Beds","The Goblet","Goblet","Shirogane","Empyreum"})
            if(NativeHousingPolicy.District(name)==null)throw new Exception("Known district missing.");
        if(NativeHousingPolicy.District("unknown")!=null)throw new Exception("Unknown district accepted.");
        if(!NativeHousingPolicy.Address(1,1)||!NativeHousingPolicy.Address(30,60)||NativeHousingPolicy.Address(31,1)||NativeHousingPolicy.Address(1,61)||NativeHousingPolicy.Address(0,1)||NativeHousingPolicy.Address(1,0))throw new Exception("Housing address bounds failed.");
        if(!NativeHousingPolicy.WardPrompt("Travel to 15th Ward, Shirogane?",15,"Shirogane")||
            NativeHousingPolicy.WardPrompt("Travel to 15th Ward, Shirogane?",5,"Shirogane")||
            NativeHousingPolicy.WardPrompt("Travel to 15th Ward, Mist?",15,"Shirogane")||
            NativeHousingPolicy.WardPrompt("Cancel travel to 15th Ward, Shirogane?",15,"Shirogane")||
            NativeHousingPolicy.WardPrompt("Travel to Shirogane?",15,"Shirogane"))throw new Exception("Ward confirmation must verify action, full ward number and district.");
        if(NativeHousingPolicy.Position(new(float.NaN,0,0))||NativeHousingPolicy.Position(new(0,float.PositiveInfinity,0)))throw new Exception("Invalid housing geometry accepted.");
        Console.WriteLine("Native housing district, address bounds and exact ward confirmation guards passed.");
    }
}
