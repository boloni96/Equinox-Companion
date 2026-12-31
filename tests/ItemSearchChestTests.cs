using System.Runtime.CompilerServices;
using EquinoxCompanion;

internal static class ItemSearchChestTests
{
    [ModuleInitializer] internal static void Run()
    {
        int checks=0;
        void Check(bool condition,string reason)
        {
            if(!condition)throw new InvalidOperationException("Item search FC chest · "+reason);
            checks++;
        }
        var at=DateTimeOffset.UnixEpoch;
        var alt=new SharedCharacter("a","First Alt","Golem","","","Main",[],FcId:"11",ContentId:"1");
        var master=alt with{Id="b",Name="Second Alt",FcMaster=true,ContentId="2"};
        var other=alt with{Id="c",Name="Third Alt",World="Kraken",FcId="110",ContentId="3"};
        SharedCharacter[] visible=[alt,master,other,alt with{Id="d",FcMember=false,FcId="12"}];
        var members=ItemSearchIndex.ChestMembers(visible,alt.Id);
        Check(members.Count==2 && members["fc:11"]==alt,"one result per company, current member preferred, former member excluded");
        Check(ItemSearchIndex.ChestMembers(visible,null)["fc:11"]==master &&
            ItemSearchIndex.ChestMembers([alt],master.Id)["fc:11"]==alt,"only visible characters can represent a chest");

        SharedItemLocation Tab(string fc,string owner="Free Company")=>
            new("fc:"+fc,owner,"fc:"+fc+":20001","FC chest tab 2",at,[7]);
        var roster=new SharedRoster(1,at,[new("p","Player",visible)],
            Voyages:[new("11","Voyagers",at,[]),new("110","Free Company",at,[])],
            GardenHouses:[new("h","g","Free Company house","","Kraken","",1,1,"","","Harbour","",null,false,"110")],
            CachedVoyages:[new("f","F","Golem","Lighthouse",at,new("13","",null,null,null,[]))],
            ItemLocations:[Tab("11"),Tab("110"),Tab("12"),Tab("13"),Tab("14","Guild"),Tab("15","15"),
                new("a","First Alt","inventory:1","Bag",at,[7])]);
        var local=new SyncEvent("fresh","storage.observed",at.AddMinutes(1),new("1","First Alt",1,1),null,
            Storage:new("fc:11:20001","FC chest tab 2",[7],[new(7,9,true,"Ore",[new(4,9)])]));
        var rows=ItemSearchIndex.Build(roster,[local],new Dictionary<uint,string>{{7,"Ore"}})
            .Search("Ore",null).ToDictionary(r=>r.Location.OwnerId);
        var fresh=rows["fc:11"];
        Check(rows.Count==7 && fresh.Location.At==local.At && fresh.Location.Name=="FC chest tab 2" &&
            fresh.Stack.Hq && fresh.Stack.Quantity==9 && fresh.Stack.Positions?.Single().Slot==4,"latest stack preserves tab, HQ, quantity and slot");
        Check(ItemSearchIndex.ChestLabel(fresh.Location,members["fc:11"])=="Voyagers @ Golem · First Alt",
            "shared company identity survives a newer local scan");
        Check(ItemSearchIndex.ChestLabel(rows["fc:110"].Location,members["fc:110"])=="Harbour @ Kraken · Third Alt",
            "exact FC ID, house fallback and correct world for the same tab on a different FC");
        Check(rows["fc:13"].Location.OwnerName=="Lighthouse" && rows["fc:14"].Location.OwnerName=="Guild",
            "cached voyage and saved chest names");
        Check(rows["fc:12"].Location.OwnerName=="FC 12" && rows["fc:15"].Location.OwnerName=="FC 15",
            "unnamed companies remain distinct");
        Check(rows["a"].Location.OwnerName=="First Alt" && rows["a"].Location.Stacks==null,"legacy bag unchanged");
        Console.WriteLine($"Item search FC chest · {checks} checks passed");
    }
}
