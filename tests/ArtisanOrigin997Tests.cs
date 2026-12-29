using System.Numerics;
using System.Runtime.CompilerServices;
using EquinoxCompanion;
using Step=EquinoxCompanion.ArtisanReturnStep;

internal static class ArtisanOrigin997Tests
{
    [ModuleInitializer] internal static void Run()
    {
        int checks=0;
        void Check(bool ok,string label)
        {
            if(!ok)throw new InvalidOperationException("Artisan return · "+label);
            checks++;
        }

        var plot=new Address("0000000000000011",73,341,16,17,0,false,false);
        var workshop=plot with{HouseId="0000000000000012",Workshop=true,Room=1023};
        var spot=new Vector3(4,2,-7);
        var house=new ArtisanOrigin(73,282,spot,plot);
        var shop=new ArtisanOrigin(73,423,spot,workshop);
        var outside=new ArtisanOrigin(73,341,spot,null,16);
        var other=plot with{Plot=18,HouseId="0000000000000013"};

        Check(shop.Next(null,false)==Step.Wait,"wait for a live location");
        Check(house.Next(outside,false)==Step.Travel && shop.Next(outside,false)==Step.Travel,
            "standing at the door is not an indoor arrival");
        Check(shop.Next(house,false)==Step.Travel && shop.Next(house,true)==Step.Blocked,
            "the main FC hall cannot substitute for the workshop or trigger a second journey");
        Check(shop.Next(outside,true)==Step.Blocked,"failed entry does not retry or resume outside");
        Check(house.Next(house with{Interior=other},false)==Step.Travel &&
            house.Next(house with{Interior=plot with{Ward=15}},true)==Step.Blocked,
            "identical interior coordinates on another plot or ward are unsafe");
        Check(house.Next(house with{Interior=plot with{Room=4}},true)==Step.Blocked &&
            house.Next(house with{Interior=plot with{Workshop=true}},true)==Step.Blocked,
            "verify room and workshop independently of the coordinates");
        Check(shop.Next(outside with{World=74},false)==Step.Blocked,"do not travel on a different world");
        Check(shop.Next(shop with{Position=spot+new Vector3(0,4,0)},true)==Step.Walk,
            "wrong floor cannot release Artisan");
        Check(shop.Next(shop with{Position=spot+new Vector3(.9f,0,.9f)},true)==Step.Walk,
            "walking distance uses both horizontal axes");
        Check(shop.Next(shop with{Position=spot+new Vector3(.5f,.2f,0)},true)==Step.Arrived &&
            house.Next(house,false)==Step.Arrived,"verify the position after travel or a same-room pause");
        Check(outside.Next(outside with{Ward=15},false)==Step.Travel &&
            outside.Next(outside with{Position=spot+Vector3.UnitZ*3},false)==Step.Walk &&
            outside.Next(outside,true)==Step.Arrived,"match the outdoor ward before walking");

        var room=house with{Interior=plot with{Room=4}};
        var apartment=house with{Interior=plot with{Apartment=true,Room=12}};
        Check(room.Next(outside,false)==Step.Blocked && apartment.Next(outside,false)==Step.Blocked &&
            room.EstateCommand(_=>plot)==null && apartment.EstateCommand(_=>plot)==null,
            "no main-house shortcut for private rooms or apartments");
        Check(shop.EstateCommand(i=>i==2?plot:null)=="ws" && shop.EstateCommand(i=>i==1?plot:null)==null,
            "only a matching FC plot can route to the workshop");
        Check(house.EstateCommand(i=>i==2?plot:null)=="efc" && house.EstateCommand(i=>i==1?plot:null)=="epriv",
            "select the matching FC or private house interior");
        Address? Shared(int property,int slot)
        {
            if(property is <1 or >4)throw new InvalidOperationException("Unsupported estate slot");
            return property==slot?plot:other;
        }
        Check(house.EstateCommand(i=>Shared(i,3))=="eshared1" && house.EstateCommand(i=>Shared(i,4))=="eshared2",
            "resolve either shared house from the current slots");
        Check(house.EstateCommand(i=>Shared(i,0))==null && house.EstateCommand(_=>null)==null,
            "a changed or unavailable property cannot redirect the return");
        var city=new ArtisanOrigin(73,132,spot,null);
        Check(city.Next(shop,false)==Step.Travel && city.Next(shop,true)==Step.Blocked &&
            city.Next(city with{Position=spot+3*Vector3.UnitX},true)==Step.Walk,
            "return to the original public map only once, then walk");
        Check(city.Next(city with{Position=new(float.NaN,0,0)},true)==Step.Wait &&
            shop.Next(shop with{Interior=null},true)!=Step.Arrived,"unreadable location cannot resume a craft");
        Console.WriteLine($"PASS Companion 997 · {checks} Artisan return checks");
    }
}
