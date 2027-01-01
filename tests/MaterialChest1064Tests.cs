using System.Runtime.CompilerServices;
using EquinoxCompanion;

internal static class MaterialChest1064Tests
{
    [ModuleInitializer] internal static void Run()
    {
        int checks=0;
        void Check(bool ok,string why)
        {
            if(!ok)throw new InvalidOperationException("Material chest · "+why);
            checks++;
        }
        var now=new DateTimeOffset(2027,1,1,2,32,0,TimeSpan.Zero);
        var old=new DateTimeOffset(2026,12,15,23,32,23,TimeSpan.Zero);
        StorageStack[] stock=[new(5530,42,false,"Coke")];
        uint[] Missing(int count)=>MaterialChestPolicy.Missing(count,now,
            p=>p==20003?(old,stock):(now,Array.Empty<StorageStack>()));
        Check(Missing(5) is [20003u],"only fourth tab needs a refresh");
        Check(Missing(3).Length==0,"locked pages ignored");
        Check(Missing(0) is [20003u],"unknown rank never treats missing stock as zero");
        Check(MaterialChestPolicy.Missing(5,now,p=>(now,stock)).Length==0,"no visit with fresh stock");
        Check(MaterialChestPolicy.Missing(5,now,p=>p==20001?(now,null):(now,stock)) is [20001u],"absent stock");
        Check(MaterialChestPolicy.Missing(5,now,p=>(old,stock)).SequenceEqual(
            new uint[]{20000,20001,20002,20003,20004}),"each stale tab exactly once, in order");
        Check(MaterialChestPolicy.Valid(now.AddDays(-7),[],now),"verified empty page at freshness boundary");
        Check(!MaterialChestPolicy.Valid(now.AddDays(-7).AddTicks(-1),[],now),"expired empty page");
        Check(!MaterialChestPolicy.Valid(now.AddMinutes(6),stock,now),"future page");
        Check(!MaterialChestPolicy.Valid(now,[new(0,1,false,"")],now),"unknown item");
        Check(!MaterialChestPolicy.Valid(now,[new(5530,0,false,"Coke")],now),"incomplete quantity");
        Check(MaterialChestPolicy.NeedsLocalStorage(11,11,true,true,false,true),"owner on shared order");
        Check(MaterialChestPolicy.NeedsLocalStorage(11,0,true,true,false,true),"local split order");
        Check(!MaterialChestPolicy.NeedsLocalStorage(11,22,true,true,true,false),"helper never visits unrelated FC");
        Check(!MaterialChestPolicy.NeedsLocalStorage(11,0,true,false,true,false),"workshop off holds targets");
        Check(!MaterialChestPolicy.NeedsLocalStorage(11,0,false,true,true,true),"order-only cannot use personal targets");
        Check(MaterialChestPolicy.NeedsLocalStorage(11,0,false,false,true,false),"personal stock without orders");
        Check(!MaterialChestPolicy.NeedsLocalStorage(11,0,false,true,false,false),"no order or personal need");
        Check(!MaterialChestPolicy.NeedsLocalStorage(0,0,true,true,true,false),"unknown owner");
        Console.WriteLine($"PASS Material chest · {checks} checks");
    }
}
