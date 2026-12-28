using System.Numerics;
using System.Runtime.CompilerServices;
using EquinoxCompanion;

internal static class DeliveryEstate972Tests
{
    [ModuleInitializer] internal static void Run()
    {
        int checks=0;
        void Check(bool ok,string reason)
        {
            if(!ok)throw new InvalidOperationException("Delivery meeting point · "+reason);
            checks++;
        }

        var street=new Vector3(62.319f,-20,-14.248f);
        var landing=new VerifiedEstateLanding(1,74,341,16,17,street);
        bool Here(Vector3 position)=>landing.Matches(1,74,341,16,17,position);
        // One arrival, a trade, a long wait for the other client's bell visit,
        // then three opportunities to incorrectly buy the same trip again.
        foreach(var elapsed in new[]{TimeSpan.Zero,TimeSpan.FromSeconds(515),
            TimeSpan.FromSeconds(530),TimeSpan.FromSeconds(547)})
            Check(Here(street),"the verified landing still applies after "+elapsed);
        Check(Here(street+Vector3.UnitX*3),"a small step near the entrance");
        Check(!Here(street+Vector3.UnitX*3.1f),"movement cannot drag the original point along");
        Check(!Here(street+Vector3.UnitY*5),"another elevation");
        Check(!Here(new(float.NaN,0,0)) && !Here(new(0,float.PositiveInfinity,0)),"unavailable actor coordinates");
        Check(!landing.Matches(2,74,341,16,17,street),"character switch");
        Check(!landing.Matches(1,410,341,16,17,street),"same estate coordinates on a different world");
        Check(!landing.Matches(1,74,339,16,17,street),"different district");
        Check(!landing.Matches(1,74,341,15,17,street),"different ward");
        Check(!landing.Matches(1,74,341,16,18,street),"different plot");
        Check(!default(VerifiedEstateLanding).Matches(0,0,0,0,0,default),"empty proof");
        var signs=Enumerable.Range(0,60).Select(i=>new Vector3(500+30*i,-20,400)).ToArray();
        var gates=signs.Select(p=>(Vector3?)p).ToArray();
        signs[16]=new(61,-20,-13);
        gates[16]=new Vector3(71.01302f,-20,-4.480289f);
        Check(NativeHousingPolicy.CanWalkFromPlot(17,null,street,signs,gates),"already at the gate after rejoining");
        Check(!NativeHousingPolicy.CanWalkFromPlot(17,18,street,signs,gates),"live neighbour conflicts with gate");
        Check(!NativeHousingPolicy.CanWalkFromPlot(17,null,street+Vector3.UnitX*40,signs,gates),"moved down the street");
        Console.WriteLine($"PASS 972 Delivery estate · {checks} checks · repeat arrival, handoffs and location changes");
    }
}
