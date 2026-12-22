using EquinoxCompanion;
using System.Runtime.CompilerServices;
using D=EquinoxCompanion.SubmarineDelivery;
using K=EquinoxCompanion.SubmarineKits;

internal static class DeliveryPicker890Tests
{
    private static void Check(bool ok,string why)
    {
        if(!ok)throw new Exception("Delivery picker · "+why);
    }

    [ModuleInitializer] internal static void Run()
    {
        SharedCharacter Character(string id,string fc,string world,bool master=false)=>
            new(id,master?"FC Master":"Same Floater",world,"DC","Region",master?"MAIN":"ALT",[],
                AccountId:master?"main":"alt",FcMember:true,FcId:fc,FcMaster:master,
                GameAccountKey:master?"main":"alt",ContentId:id);
        var master=Character("1","100","Famfrit",true);
        var floater=Character("2","100","Famfrit");
        var backup=floater with {Id="3",ContentId="3",Name="Other Floater"};
        var other=Character("4","200","Sophia");
        var carrier=Character("5","100","Famfrit",true);
        var roster=new SharedRoster(1,default,[new("owner","Owner",[master]),
            new("sir","Sir",[floater,backup,other,carrier,
                floater with{Id="6",ContentId=""},floater with{Id="7",ContentId="7",FcMember=false}])]);
        var contacts=D.Contacts(roster);
        var company=("Sweet Attention","FC Master","Owner","owner");
        foreach(var query in new[]{" same FLOATER ","Famfr","100","SWEET","master","owner",""})
            Check(new DeliveryRecipientFilter("Floaters","owner",query).Matches(floater,company),
                "Match character, World, FC ID, FC, master and owner.");
        var filter=new DeliveryRecipientFilter("Floaters","owner","famfrit");
        Check(!filter.Matches(master,company) && !filter.Matches(other,company) &&
            !filter.Matches(floater,("Sweet Attention","FC Master","Owner","different")) &&
            new DeliveryRecipientFilter("Regulars","?","sweet").Matches(master,("FC 100","Unverified","","?"),"Sweet Attention"),
            "Combine role, owner and World. Allow an unverified owner and workshop FC name.");

        var bag=new Dictionary<uint,int>{[K.Bow]=1,[K.Credit]=2};
        var first=new K.Company("100","Sweet Attention",1,3,[new("Boat",true,false)],[
            new("1","Master",true,false,new(){[K.Hull]=2,[K.Bow]=2,[K.Stern]=2}),
            new("2","Floater",false,false,bag),new("3","Backup",false,false,new())]);
        var second=new K.Company("200","Other",1,2,[],[new("4","Same name",true,false,new())]);
        Dictionary<(string Fc,int Number),D.Recipient> picks=[];
        var selection=new D.Selection(picks);
        List<K.Slot> Plan()=>K.Plan([first,second],true,D.ResolveRecipients(picks,contacts));
        D.Choice[] Options(List<K.Slot> slots)=>D.Choices(slots,contacts,[],carrier.ContentId);
        var initial=Plan();
        var options=Options(initial);
        var shown=options.Where(o=>o.Member.Account=="sir/alt" && filter.Matches(o.Member.Character,company)).ToArray();
        Check(initial.Take(2).All(s=>s.Holder?.Owner==master.Id) && shown.Length==4 &&
            options.All(o=>o.Member.Id is "1" or "2" or "3" or "4") && options.Length==7,
            "Offer floater accounts even if the master owns the suggested kits. Exclude self, former and unsynced members.");
        Check(selection.SelectShown(shown)==2 && selection.Count==0,"Do not guess between two matching floaters.");
        Check(selection.SelectShown(shown.Where(o=>o.Member.Id=="2"))==0 && selection.Count==2 &&
            selection.SelectShown(shown)==0 && selection.Count==2 && picks.Values.All(p=>p.Id=="2"),
            "One assignment per slot, preserving the user's choices during bulk selection.");
        D.Target[] Round(string account="sir/alt"){
            var slots=Plan();
            return selection.ForRound(account,slots,Options(slots),contacts);
        }
        var target=Round().Single();
        Check(target.Receiver?.Id=="2" && target.Slots.SequenceEqual(new[]{2,3}) &&
            target.Missing.Single(i=>i.ItemId==K.Credit).Quantity==6 && target.Missing.Single(i=>i.ItemId==K.Bow).Quantity==1,
            "Use selected bags and merge multiple kits into a single visit.");
        selection.Clear(shown.Where(o=>o.Slot.Number==2));
        target=Round().Single();
        Check(target.Slots.SequenceEqual(new[]{3}) && target.Goal.Single(i=>i.ItemId==K.Credit).Quantity==7 &&
            target.Missing.Single(i=>i.ItemId==K.Credit).Quantity==5 && target.Goal.Single(i=>i.ItemId==K.Stern).Quantity==1,
            "Keep two held credits for the unchecked slot without adding its missing credit or parts.");
        selection.Set(("100",2),contacts.Single(c=>c.Id=="3"));
        selection.SelectShown(options.Where(o=>o.Member.Id=="4"));
        Check(Round().Length==3,"Additional searches retain the earlier selections.");
        selection.Clear(shown);
        Check(Round().Single().Receiver?.Id=="4","Clear only shown matches in the group.");
        selection.Clear();
        Check(Round().Length==0 && picks.Count==3,"Clearing a round leaves the workshop assignments intact.");
        selection.SelectShown(shown.Where(o=>o.Member.Id=="2"));
        Check(Round("owner/main").Length==0 && Round().Length==0,"No selection leaks across receiving accounts.");
        bag[K.Hull]=bag[K.Stern]=bag[K.Unkiu]=1;bag[K.Credit]=3;
        var stocked=Plan();
        Check(stocked[0].Supplied && D.Choices(stocked,contacts,[("100",3)],carrier.ContentId).All(o=>o.Slot.Fc=="200"),
            "Bulk selection skips supplied and excluded workshop slots.");
        Console.WriteLine("PASS delivery 890 · shared filters, floater selection, account changes and one kit per slot");
    }
}
