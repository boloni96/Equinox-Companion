using System.Runtime.CompilerServices;
using EquinoxCompanion;
using P=EquinoxCompanion.SubmarineProgression;
using W=EquinoxCompanion.WeeklySparePlan;

internal static class LocalFittings1043Tests
{
    [ModuleInitializer] internal static void Run()
    {
        int checks=0;
        void Check(bool ok,string why){
            if(!ok)throw new InvalidOperationException("Local refits · "+why);
            checks++;
        }
        WorkshopFitSelection[] fits=Enumerable.Range(0,4).Select(i=>
            new WorkshopFitSelection("100","Ship "+i,i,(uint)(10+i),
                i<2 ? new ushort[]{39,32,21,26} : new ushort[]{3,8,1,6},i<2 ? P.GilKit() : new ushort[]{15,4,5,26})).ToArray();
        var batch=new WorkshopUpgradeBatch(DateTimeOffset.UnixEpoch,fits,
            [new("100","Local","Carrier",[],false,false){Recipient="carrier"}],[],[],[]);
        var q=new WorkshopQueueSave{Completed=41,Items=[new(100,"Part",41)],UpgradeBatches=[batch]};
        var crew=fits.Select(f=>(f.Slot,f.Registration,Parts:f.Fitted)).ToArray();
        int[]? Local()=>W.LocalFittings(q,"100","carrier",crew);
        var claim=Local()!;
        Check(claim.Sum()==14 && new[]{31,24,25,34,15,4,5}.All(i=>claim[i]==2),"keep the 14 allocated copies");
        Check(claim[26]==0,"reuse both equipped bridges");
        Check(W.LocalFittings(q,"200","carrier",crew)==null && W.LocalFittings(q,"100","alt",crew)==null,"wrong FC or operator");
        q.Completed--;Check(Local()==null,"unfinished queue");q.Completed++;
        q.PendingDeposit=1;Check(Local()==null,"deposit pending");q.PendingDeposit=0;
        crew[0].Registration++;Check(Local()==null,"different registration");crew[0].Registration--;
        crew[0].Parts=P.GilKit();Check(Local()![31]==1,"one fit completed");
        for(int i=0;i<4;i++)crew[i].Parts=fits[i^2].Target;
        Check(Local()!.Sum()==0,"both jobs rotated and all parts fitted");
        var held=new int[41];var locked=new int[41];var hard=new int[41];
        locked[31]=6;
        SubmarineJobOptimizer.Stock Bags()=>SubmarineJobSpares.Inventory(held,locked,0,true,claim,hard);
        Check(Bags().AvailableChest(31,2)==2,"completed receipts on other FCs do not block local tabs");
        Check(Bags().AvailableChest(31,6)==2,"keep the outbound copies");
        Check(Bags().AvailableChest(31,0)==0,"no imaginary parts");
        hard[31]=1;
        Check(Bags().AvailableChest(31,2)==1,"separate commitment protected first");
        hard[31]=0;held[31]=1;
        Check(Bags().Bags[31]==1 && Bags().AvailableChest(31,2)==1,"one copy already withdrawn");
        held[31]=2;
        Check(Bags().Bags[31]==2 && Bags().AvailableChest(31,4)==0,"validate after withdrawal without duplicate release");
        Check(SubmarineJobSpares.Inventory(held,locked,0,true).AvailableChest(31,4)==0,"no local entitlement");
        var boats=fits.Select(f=>new P.Boat(f.Slot,f.Registration,f.Slot<2?92:96,"Level up",f.Slot<2)).ToArray();
        var settings=P.TwoPlusTwo(100) with{FirstPair=12};
        var rotation=P.PlanFleet(boats,settings,145,200);
        Check(rotation.Farmers.SetEquals([0,1]),"current fitted pair");
        Check(P.AfterSharing(boats,rotation).Farmers.SetEquals([2,3]),"higher-ranked scheduled farmers");
        Check(P.AfterSharing(boats,P.NextShift(boats,rotation,145,200)).Farmers.SetEquals([0,1]),"next week");
        Console.WriteLine($"Local fittings 1043 · {checks} checks passed");
    }
}
