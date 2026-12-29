using System.Runtime.CompilerServices;
using EquinoxCompanion;
using Use=EquinoxCompanion.WorkshopPurpose;

internal static class WorkshopReserve983Tests
{
    [ModuleInitializer]
    internal static void Run()
    {
        const uint stern=24347,modified=24367;
        static uint Item(ushort id)=>id switch{20=>24347u,40=>24367u,_=>10000u+id};
        static void Check(bool ok,string why)
        {
            if(!ok)throw new InvalidOperationException("Inactive workshop queues · "+why);
        }

        var bayberry=new WorkshopQueueSave{Character=1,Items=[new(stern,"Syldra-class Stern",3)]};
        var other=new WorkshopQueueSave{Character=2,Items=bayberry.Items,Completed=3};
        Check(WorkshopPartPlan.InactiveReservations([bayberry,other],1,Item).Count==0,
            "no reservation for an unstarted draft or another character");
        bayberry.Completed=2;
        var partial=WorkshopPartPlan.InactiveReservations([bayberry,other],1,Item);
        Check(partial.Count==1 && partial[stern]==2,"only finished copies count");
        bayberry.Completed=3;
        var held=WorkshopPartPlan.InactiveReservations([bayberry,other],1,Item);
        var stock=WorkshopFrames.Spendable([new(WorkshopFrames.Bags,stern,1),new(WorkshopFrames.Chest,stern,3)],
            new FrameReserve([],held));
        Check(held[stern]==3 && stock.Sum(s=>s.Quantity)==1,"keep three tradable sterns across stores");

        var mixed=new WorkshopQueueSave{Character=1,Completed=7,Items=[
            new(stern,"Original",2){Purpose=Use.FrameOriginal},
            new(stern,"Registration",1){Purpose=Use.Registration},
            new(stern,"Upgrade",1){Purpose=Use.Upgrade},
            new(stern,"Reserved separately",1){Purpose=Use.WeeklySpare},
            new(90000,"Unrelated project",1),
            new(modified,"Modified",2){Purpose=Use.Upgrade}
        ]};
        held=WorkshopPartPlan.InactiveReservations([bayberry,mixed],1,Item);
        Check(held.Count==2 && held[stern]==6 && held[modified]==1,
            "reserve one open frame original and avoid counting FC spare orders twice");
        mixed.Completed=8;
        WorkshopPolicy.ClearCompleted(bayberry);
        held=WorkshopPartPlan.InactiveReservations([bayberry,mixed],1,Item);
        Check(held.Count==2 && held[stern]==2 && held[modified]==2,
            "release cleared receipts and consumed originals");
        Console.WriteLine("PASS 983 · inactive queue reservations and frame protection");
    }
}
