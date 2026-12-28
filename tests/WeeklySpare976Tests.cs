using System.Runtime.CompilerServices;
using EquinoxCompanion;
using W=EquinoxCompanion.WeeklySparePlan;

internal static class WeeklySpare976Tests
{
    [ModuleInitializer] internal static void Run()
    {
        int checks=0;
        void Check(bool ok,string why)
        {
            if(!ok)throw new InvalidOperationException("Weekly FC chest · "+why);
            checks++;
        }
        foreach(var (rank,tabs) in new[]{(0,0),(1,1),(2,1),(3,3),(9,3),(10,4),(14,4),(15,5),(30,5),(31,0)})
            Check(W.ChestTabs(rank)==tabs,"rank "+rank);

        const string fc="9234567890123456789",world="Cuchulainn";
        var now=DateTimeOffset.UtcNow;
        var old=now.AddDays(-8);
        var pages=new W.Pages();
        var parts=new Dictionary<uint,ushort>{{21799,8}};
        var company=new FreeCompanyDetails(fc,"Test Company","TEST",35,"Test Master",
            new CompanyProfileDetails(6,0,"member-list",world,null,"","","","","","",""));
        pages.Observe($"fc:{fc}:20000",now,[],[]);
        pages.Observe($"fc:{fc}:20001",now,[21799],[new(21799,1,false,"Part")]);
        pages.Observe($"fc:{fc}:20002",now,[],[]);
        pages.Observe($"fc:{fc}:20004",old,[21799],[new(21799,1,false,"Part",Bound:true)]);
        var unknown=pages.Scope(fc,world,31,now);
        Check(unknown.Mask==31 && !unknown.Coverage(3,5).Contains('/') &&
            !unknown.Verified(3,5,0,now,now),"three recorded tabs do not establish the rank");
        pages.ObserveCompany(company,old);
        Check(pages.Scope(fc,world,31,now).Unlocked==0,"stale profile");
        pages.ObserveCompany(company,now);
        Check(pages.Scope(fc,"Other",31,now).Unlocked==0 && pages.Scope("other",world,31,now).Unlocked==0,
            "different world or company");
        var all=pages.Scope(fc,world,31,now);
        var stock=pages.Read(fc,true,all.Mask,parts,now);
        Check(all.Mask==7 && stock.Count==3 && stock.Expected==3 && stock.OldTabs==0 &&
            all.Coverage(stock.Count,stock.Expected).Contains("3/3") &&
            all.Verified(stock.Count,stock.Expected,stock.OldTabs,now,now),"rank six with all unlocked pages");
        Check(stock.Offers[8]==1 && pages.Locations(fc,all.Mask,true,now,false)[21799].SequenceEqual(new[]{2}),
            "stock and locations ignore locked pages");
        var limited=pages.Scope(fc,world,29,now);
        Check(limited.Mask==5 && pages.Read(fc,true,limited.Mask,parts,now).Offers[8]==0 &&
            limited.Coverage(2,2).Contains("3 unlocked"),"permissions independent from unlocks");
        Check(!pages.Scope(fc,world,null,now).Verified(3,3,0,now,now) &&
            !pages.Scope(fc,world,0,now).Verified(0,0,0,now,now) &&
            !all.Verified(3,3,0,old,now),"missing, denied or stale permission");
        Check(!all.Verified(2,3,0,now,now) && !all.Verified(3,3,2,now,now),"missing or stale tab");
        pages.Observe($"fc:{fc}:20003",now.AddSeconds(1),[],[]);
        Check(pages.Scope(fc,world,31,now).Unlocked==0,"newer page contradicts profile");
        Console.WriteLine($"PASS 976 · weekly FC chest · {checks} checks");
    }
}
