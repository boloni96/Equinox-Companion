using System.Runtime.CompilerServices;
using EquinoxCompanion;
using P=EquinoxCompanion.SubmarineProgression;
using W=EquinoxCompanion.WeeklySparePlan;

internal static class ProjectedSpareTests
{
    [ModuleInitializer] internal static void Run()
    {
        int checks=0;
        void Check(bool ok,string message)
        {
            if(!ok)throw new InvalidOperationException("Post-fit spare stock · "+message);
            checks++;
        }
        // A recorded mixed fleet owns two gil sets and one loose C hull.
        // The farmers release both Unkiu bows and bridges on fitting.
        WorkshopFitSelection[] fits=[
            new("fc","A",0,100,[7,8,5,6],P.GilKit()),
            new("fc","B",1,101,[3,8,5,6],P.GilKit()),
            new("fc","C",2,102,[15,4,1,2],[15,4,5,10]),
            new("fc","D",3,103,[3,4,1,2],[15,4,5,6])];
        var stock=new int[41];
        foreach(var id in P.GilKit())stock[id]=2;
        stock[15]=1;
        var bags=stock.ToArray();
        var tabs=new int[41];
        var offers=new int[41];
        var released=W.LooseAfterFit(fits).ToHashSet();
        W.ProjectSpareStock(fits,true,bags,tabs,offers,released);
        Check(P.GilKit().All(id=>bags[id]==0) && bags[15]==0,"installed parts cannot serve as spares");
        Check(bags[5]==0 && bags[6]==1 && released.Contains(6),"only a genuinely released bridge remains");
        var surplus=stock.ToArray();
        surplus[24]++;
        surplus[15]=0;
        tabs[15]=1;offers[15]=2;
        W.ProjectSpareStock(fits,true,surplus,tabs,offers,[]);
        Check(surplus[24]==1 && offers[15]==0,"a bound flag is one offer, not two copies");
        tabs[15]=2;offers[15]=2;
        W.ProjectSpareStock(fits,true,new int[41],tabs,offers,[]);
        Check(tabs[15]==1 && offers[15]==2,"a surviving bound copy is still a spare");

        var need=W.DeliveryChanges(fits,true);
        ushort[] held=[15,24,25,34];
        Check(held.Where(id=>W.LegacyKitOverlap(id,true,held,need,stock,false))
            .SequenceEqual(new ushort[]{24,25,34}),"only three spent modified pieces match the old receipt");
        Check(!W.LegacyKitOverlap(24,true,held,need,stock,true),"explicit shipment wins");
        Check(!W.LegacyKitOverlap(24,false,held,need,stock,false),"verified reserve wins");
        Check(!W.LegacyKitOverlap(24,true,[24],need,stock,false),"single reserve remains protected");
        stock[24]++;
        Check(!W.LegacyKitOverlap(24,true,held,need,stock,false),"third copy is a real spare");
        stock[24]--;

        var equipped=fits.Select(f=>f.Fitted).ToArray();
        ushort[] local=[1,7,15];
        Check(W.DuplicateLevelReserve(15,local,stock,[7],equipped,false),"bound U hull still covers the same slot");
        Check(!W.DuplicateLevelReserve(15,local,stock,[7],equipped,true),"explicit normal reserve remains");
        Check(!W.DuplicateLevelReserve(15,local,stock,[1],equipped,false),"different component cannot substitute");
        Check(!W.DuplicateLevelReserve(15,local,stock,[7,15],equipped,false),"bound C hull remains protected");
        Check(!W.DuplicateLevelReserve(15,local,stock,[7],equipped,false,[7]),"a consumed spare is unavailable");
        Check(!W.DuplicateLevelReserve(15,[15],stock,[7],equipped,false),"sole local reserve remains");
        stock[31]--;
        Check(!W.DuplicateLevelReserve(15,local,stock,[7],equipped,false),"incomplete incoming kits");
        Console.WriteLine($"PASS · {checks} post-fit spare checks");
    }
}
