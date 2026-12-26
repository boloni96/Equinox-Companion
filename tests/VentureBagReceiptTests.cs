using System.Runtime.CompilerServices;
using EquinoxCompanion;

internal static class VentureBagReceiptTests
{
    private static void Check(bool ok,string message)
    {
        if(!ok)throw new InvalidOperationException("Venture bag receipt · "+message);
    }

    [ModuleInitializer]
    internal static void Run()
    {
        CheckBag(0,13,11828,-3);
        CheckBag(1,17,26374,3);
        CheckBag(2,1,123,0);
        CheckBag(3,35,456,1);
        var book=new VentureSupplies();
        book.RewardHistoryThrough["c"]=115;
        book.RewardBagHistoryThrough["c"]=70;
        var copy=book.Copy();
        book.RewardBagHistoryThrough["c"]=120;
        Check(copy.RewardHistoryThrough["c"]==115 && copy.RewardBagHistoryThrough["c"]==70,
            "Armoury and regular bags retain separate progress across saves");
        Console.WriteLine("PASS verified venture gear in all ordinary bags, split stacks and independent history");

        var old=new OrganizerDresserSnapshot(DateTimeOffset.UtcNow,[],[],false){DresserItems=[1,2,3,4]};
        Check(old.DresserUsed==null && old.DresserCapacity==null,"older appearances do not imply free slots");
        Check(OrganizerStoragePolicy.DresserUsage([123u,0u,123u,456u])==(3,4) &&
            OrganizerStoragePolicy.DresserUsage([99u])==(1,1),"occupied slots count duplicates and each outfit once");
        Check(GearStoragePolicy.DresserFits(0,false,true) && !GearStoragePolicy.DresserFits(0,true,true) &&
            !GearStoragePolicy.DresserFits(0,false,false) && GearStoragePolicy.DresserFits(1,true,false) &&
            GearStoragePolicy.Destination(true,false,false,false,false,false)==GearStorageDestination.Armoire,
            "full dresser still permits undyed additions to existing outfits and eligible Armoire items");
        Console.WriteLine("PASS actual dresser slot counts and full storage protections");
    }

    private static void CheckBag(int bag,int position,uint id,int arrival)
    {
        const long at=100000;
        var reward=new VentureLog(at,"Example","Helper · 1 × Gear",id,1);
        var live=new Dictionary<(int Bag,int Slot),uint>{[(bag,position-1)]=id};
        StorageDetails Bag(bool added,int quantity=42,int offset=0,bool hq=false,bool bound=false)
        {
            var stacks=new List<StorageStack>{
                new(64,quantity+10,false,"Material",[new(4,quantity,false),new(5,10,false)],false),
                new(68,12,true,"Other material",[new(9,12,false)],false)
            };
            if(added)stacks.Add(new(id,1,hq,"Gear",[new(position+offset,1,bound)],bound));
            return new("bag:"+bag,"Bag",stacks.Select(x=>x.ItemId).ToArray(),stacks.ToArray());
        }
        SyncEvent View(int seconds,StorageDetails stock,string owner="7")=>
            new("event","storage.observed",DateTimeOffset.FromUnixTimeSeconds(at+seconds),
                new(owner,"Example",1,1),null,Storage:stock);
        var before=View(-24,Bag(false));
        var drop=View(arrival,Bag(true));
        var later=View(80,Bag(true,28));
        SupplyStamp[] Recover(SyncEvent[] views,long cursor=0,VentureLog[]? history=null)=>
            VentureReceiptPolicy.RecoverRewards("7","Example",[new("retainer","Helper",1,100,0,0)],
                history??[reward],views,live,long.MaxValue,at+900,"Quick Exploration",cursor);
        Check(Recover([before,drop,later]).Single()==new SupplyStamp(id,bag,position-1,at,false,"Helper"),
            "an earlier Armoury check cannot hide a verified bag drop");
        Check(Recover([before,drop],at).Length==0 && Recover([before,drop],0,[reward,reward]).Length==0 &&
            Recover([before,View(arrival,Bag(true),"8")]).Length==0 && Recover([drop,later]).Length==0,
            "no repeat, ambiguous reward, wrong character or missing before view");
        Check(Recover([before,View(arrival,Bag(true,43))]).Length==0 &&
            Recover([before,View(arrival,Bag(true,hq:true))]).Length==0 &&
            Recover([before,View(arrival,Bag(true,bound:true))]).Length==0 &&
            Recover([before,View(arrival,Bag(true) with{Stacks=null})]).Length==0 &&
            Recover([before,View(-8,Bag(true))]).Length==0,
            "conflicting stack count, HQ, bound, incomplete or early addition");
        Check(Recover([before,drop,View(30,Bag(false)),later]).Length==0 &&
            Recover([before,drop,View(30,Bag(true,offset:position>1?-1:1)),later]).Length==0 &&
            Recover([before,drop,View(30,Bag(true) with{Key="bag:3203"})]).Length==0,
            "removed, moved or conflicting copies stay protected");
        live[(3203,1)]=id;
        Check(Recover([before,drop]).Length==0,"live duplicate stays protected");
        live.Clear();
        Check(Recover([before,drop]).Length==0,"manual storage cannot recreate a missing receipt");
    }
}
