using EquinoxCompanion;
using System.Runtime.CompilerServices;

internal static class VentureShopping1072Tests
{
    [ModuleInitializer]
    internal static void Run()
    {
        int checks=0;
        void Check(bool ok,string scenario)
        {
            if(!ok)throw new InvalidOperationException("Advance GC shopping · "+scenario);
            checks++;
        }

        int probes=0;
        bool Idle(){probes++;return false;}
        bool Busy(){probes++;return true;}
        bool Unavailable()=>throw new InvalidOperationException("IPC is reloading");
        for(int mask=0;mask<32;mask++)
        {
            probes=0;
            bool allowed=VentureRecoveryPolicy.CanShopAhead((mask&1)!=0,(mask&2)!=0,(mask&4)!=0,
                (mask&8)!=0?Busy:Idle,(mask&16)!=0?Busy:Idle);
            Check(allowed==(mask==0),"batch, held gathering, held crafting, GBR, Artisan · "+mask);
            Check(probes==((mask&7)!=0?0:(mask&8)!=0?1:2),"skip unnecessary IPC · "+mask);
        }
        Check(!VentureRecoveryPolicy.CanShopAhead(false,false,false,Unavailable,Idle),"GBR unavailable");
        Check(!VentureRecoveryPolicy.CanShopAhead(false,false,false,Idle,Unavailable),"Artisan unavailable");

        var main=new SharedCharacter("main","Leonis","Rafflesia","","","Main",[],ContentId:"1");
        var helper=new SharedCharacter("alt","Ryker","Cuchulainn","","","Alt",[],ContentId:"2");
        var other=new SharedCharacter("third","Caelen","Cuchulainn","","","Main",[],ContentId:"3");
        var plan=Guid.NewGuid();
        var shops=new Dictionary<string,Guid>{{main.Id,plan},{helper.Id,plan}};
        var stops=new Queue<SharedCharacter>(new[]{main,helper});
        Check(VentureRecoveryPolicy.DeferShopStops(stops,shops,_=>false)==2 &&
            stops.Count==0 && shops.Count==0,"two speculative visits leave gathering alone");
        foreach(var actor in new[]{main,other,helper})stops.Enqueue(actor);
        shops[main.Id]=shops[helper.Id]=plan;
        var called=new List<string>();
        int removed=VentureRecoveryPolicy.DeferShopStops(stops,shops,id=>{called.Add(id);return id==helper.Id;});
        Check(removed==1 && shops.Count==0,"remove a future order, promote a newly returned retainer");
        Check(called.SequenceEqual(new[]{main.Id,helper.Id}),"preserve existing bell and funding visits");
        Check(stops.SequenceEqual(new[]{other,helper}),"keep route order");
        Check(VentureRecoveryPolicy.DeferShopStops(stops,shops,_=>Unavailable())==0 &&
            stops.SequenceEqual(new[]{other,helper}),"second check is harmless");

        var now=DateTimeOffset.UnixEpoch.AddDays(12);
        var order=new WorkshopHelpPlan{Id=plan,Owner=1,Person="sir",At=now,Projects=220,
            Signature="Main",Rows=[new(5530,"Coke",0,0,99)]};
        bool Schedule(bool active)=>VentureRecoveryPolicy.CanShopAhead(false,false,false,()=>active,Idle) &&
            VentureRecoveryPolicy.ShopDue(order,"sir",2,now,new SupplySettings(Enabled:true,KeepSeals:10)
                {BuyMaterials=true,MaterialHours=48},new SupplyForecast(2,1658,1,0),
                new SupplyOwner(1,9,67025,90000,[]),0,false,false,default);
        Check(!Schedule(true),"do not pause Cobalt Ore to buy 99 Coke");
        Check(Schedule(false),"same outstanding order can wake an idle buyer");
        order=order.Observe(3,new("Helper",now,new(){[5530]=99}));
        Check(!Schedule(false),"recheck stock after gathering instead of replaying the visit");
        int Room(int? reward,int seals=89900,int price=200,int limit=99)=>
            VentureRecoveryPolicy.RoomUnits(limit,price,seals,90000,reward);
        Check(Room(null)==99,"idle, manual or dedicated split order");
        Check(Room(1000)==7,"buy just enough for a blocked reward with 100 free seals");
        Check(Room(1001)==8,"round a partial unit up");
        Check(Room(1000,price:1500)==1,"use the actual exchange price");
        Check(Room(1000,limit:3)==3,"preserve a smaller shortage or budget");
        Check(Room(1000,89300)==4,"partially filled order only needs the difference");
        Check(Room(1000,88500)==0 && Room(1000,88499)==0,"leave the shop once the turn-in fits");
        Check(Room(0)==0 && Room(10001)==0 && Room(1000,90001)==0 && Room(1000,price:0)==0,
            "reject invalid offer or balance");
        Console.WriteLine($"Venture shopping 1072 · {checks} checks passed");
    }
}
