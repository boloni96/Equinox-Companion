using System.Numerics;
using System.Runtime.CompilerServices;
using EquinoxCompanion;
internal static class GardenEntry526Tests
{
    [ModuleInitializer] internal static void Run()
    {
        var now=DateTimeOffset.UtcNow;
        var address=new Address("0000000000000001",410,641,15,15,0,false,false,"Rafflesia","Shirogane");
        var actor=new Actor("123","Gardener",410,410,"Rafflesia","Rafflesia");
        var plan=new SharedGardenPlan("house","House","Rafflesia","Shirogane",15,15,2,"",now,[],address.HouseId,PhysicalPatch:1);
        var receipt=new SyncEvent("receipt","garden.tended",now.AddSeconds(1),actor,address,Patch:1,Bed:1);
        bool Valid(SyncEvent e)=>GardenTargetMap.ActionReceipt(e,x=>x,plan,1,"garden.tended","123",now);
        if(!Valid(receipt)||Valid(receipt with{Bed=2})||Valid(receipt with{At=now.AddSeconds(-1)})||Valid(receipt with{Kind="garden.status"})||Valid(receipt with{Actor=actor with{ContentId="999"}}))
            throw new Exception("Only fresh successful tending of this exact bed by this character may satisfy an early action");
        var landing=new Vector3(10,0,10);
        var teleport=new GardenEstateLanding(123,410,641,15,15,landing,0);
        var heading=teleport.HeadingFor(123,410,641,15,15,landing);
        if(heading!=Vector3.UnitZ||teleport.HeadingFor(123,410,641,15,16,landing)!=null||
            teleport.HeadingFor(123,410,641,15,15,landing+Vector3.UnitX*2)!=null)
            throw new Exception("Use the settled heading only at the verified teleport landing");
        foreach (var command in new[]{"shared","shared2","sha","sha2","fc","priv"})
            if (EstateTravelCommand.Parse(command)?.Mode != 0)
                throw new Exception(command + " must stop at the teleport landing.");
        foreach (var command in new[]{"eshared","eshared2","efc","epriv","ws"})
            if (EstateTravelCommand.Parse(command)?.Mode is not (2 or 3))
                throw new Exception(command + " must enter the estate.");
        var forward=new OutdoorPlotEntry(heading.Value);
        var goal=forward.Next(landing);
        if(forward.GeometryRoute||forward.Confirm(goal,false)||!forward.Confirm(goal,true))
            throw new Exception("Garden teleport entry needs a checked forward step and matching plot");
        var garden=new OutdoorPlotEntry(Vector3.UnitX,gardenLanding:landing);
        if(garden.Confirm(landing,true)||garden.Confirm(landing+Vector3.UnitX*9,true)||
            garden.Confirm(landing+Vector3.UnitZ*12,true)||garden.Confirm(landing+Vector3.UnitX*12,false)||
            !garden.Confirm(landing+Vector3.UnitX*12+Vector3.UnitY,true))
            throw new Exception("Gardening must reach 12 yalms along the teleport heading on the matching plot");
        var wall = new OutdoorPlotEntry(Vector3.UnitX,gardenLanding:landing);
        if (wall.ForwardStalled(landing,now,true)
            || wall.ForwardStalled(landing+Vector3.UnitX,now.AddSeconds(.8),true)
            || !wall.ForwardStalled(landing+Vector3.UnitX,now.AddSeconds(2),true)
            || wall.ForwardStalled(landing,now.AddSeconds(5),false)
            || wall.ForwardStalled(landing,now.AddSeconds(6),true))
            throw new Exception("Detect a blocked forward segment from actual movement, excluding pauses.");
        var entry=new OutdoorPlotEntry(Vector3.UnitZ,landing);
        if(!entry.GeometryRoute||entry.Goal!=landing)throw new Exception("Garden plot entry lost its geometry destination");
        if(entry.Confirm(landing,false))throw new Exception("Coordinates alone must not confirm the estate");
        if(entry.Confirm(new Vector3(10,0,6),true))throw new Exception("Street-edge identity must not finish plot entry immediately");
        if(!entry.Confirm(landing,true))throw new Exception("Verified destination plot should finish entry");
    }
}
