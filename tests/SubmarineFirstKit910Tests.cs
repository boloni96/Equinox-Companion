using System.Runtime.CompilerServices;
using EquinoxCompanion;
using K=EquinoxCompanion.SubmarineKits;
using D=EquinoxCompanion.SubmarineDelivery;

internal static class SubmarineFirstKit910Tests
{
    private static void Check(bool ok,string why)
    {
        if(!ok)throw new Exception("First submarine · "+why);
    }

    [ModuleInitializer] internal static void Run()
    {
        var now=DateTimeOffset.FromUnixTimeSeconds(1800000000);
        SharedCharacter Member(string id,string fc)=>new(id,"Member "+id,"World","DC","Region","Alt",[],
            AccountId:"alt",FcId:fc,FcMember:true,ContentId:id,GameAccountKey:"alt");
        var master=Member("1","42") with{FcMaster=true};
        var other=Member("2","42");
        var carrier=Member("3","73") with{AccountId="main",GameAccountKey="main"};
        SharedCachedVoyage Cache(SharedCharacter c,int? slots,int time,params CachedSubmarine[] boats)=>
            new(c.Id,c.Name,c.World,"First FC",now.AddSeconds(time),new(c.FcId,"autoretainer",10,5,slots,boats));
        var roster=new SharedRoster(1,now,[new("person","Person",
            [master,other,carrier,Member("4","81") with{FcMember=false},Member("5","0")])]);
        var opened=Cache(master,1,0);
        var blank=Cache(other,0,1);
        var fc=SubmarineDisplayIndex.Build(roster with{CachedVoyages=[opened,blank]},[]);
        Check(fc.NextRegistrationCost("42")==1 && fc.Summary(["42","42"],0).OpenSlots==1 &&
            fc.Summary(["42"],0).Subs==0 && fc.NextEnabledReturn("42",_=>true,0)==null &&
            !fc.UnverifiedFirst.ContainsKey("42"),"A newer unscanned member must not hide an open first slot.");
        var direct=SubmarineDisplayIndex.Build(roster with{Voyages=[new("42","First FC",now,[],1)]},[]);
        Check(direct.RegistrationSlots("42")== (0,1),"Direct zero with capacity one.");
        var unknown=SubmarineDisplayIndex.Build(roster with{CachedVoyages=[blank,Cache(master,null,2)]},[]);
        Check(unknown.UnverifiedFirst.Count==2 && unknown.UnverifiedFirst.ContainsKey("42") &&
            unknown.NextRegistrationCost("42")==null && unknown.Summary(["42","73"],0).OpenSlots==0 &&
            !unknown.KitStillOpen("42",[1],false) && unknown.KitStillOpen("42",[1],true) &&
            !unknown.KitStillOpen("42",[2],true) && !unknown.KitStillOpen("81",[1],true) &&
            !unknown.KitStillOpen("0",[1],true) && !unknown.KitStillOpen("missing",[1],true),
            "0/0 and roster-only entries need a planning choice. Invalid and former FCs cannot be chosen.");
        var observed=new Dictionary<string,DateTimeOffset>{{"42",now}};
        var panel=SubmarineDisplayIndex.Build(roster with{CachedVoyages=[blank]},[],observed);
        Check(panel.NextRegistrationCost("42")==1 && panel.KitStillOpen("42",[1],false) &&
            panel.NextRegistrationCost("73")==null && !panel.UnverifiedFirst.ContainsKey("42"),
            "Only the FC with a verified one-credit offer is ready.");
        Check(SubmarineVoyagePolicy.RegistrationOffer("Outfit and register a submersible. (Dive credit required: 1)",0) &&
            !SubmarineVoyagePolicy.RegistrationOffer("Outfit and register a submersible. (Dive credits required: 3)",0),
            "Only a first registration price proves slot one.");
        var boat=new CachedSubmarine("One",10,1000,[],[],[],0,0);
        // Import order is not observation order. Two FC members can report different trips.
        var directTrip=new SubmarineDetails(3,"One",41,3000,4,[3,4,1,6],[]);
        var sameTrip=boat with{Rank=41,ReturnTime=3000,PartItems=[21794,21795,21792,21797]};
        var earlierTrip=boat with{Rank=25,PartItems=[21794,21795,21792,21793]};
        var records=SubmarineDisplayIndex.Build(roster with{
            Voyages=[new("42","First FC",now,[directTrip],4)],
            CachedVoyages=[Cache(master,4,1,sameTrip),Cache(other,4,2,earlierTrip),
                Cache(carrier,4,3,sameTrip with{Rank=99})]},[]);
        var recordedReturn=records.RecordedTimers("42",_=>true,2000)["One"];
        var selectedTrip=records.VesselForReturn("42","One",recordedReturn,directTrip);
        Check(recordedReturn==3000 && selectedTrip.Rank==41 && !selectedTrip.CachedFirst &&
            selectedTrip.Saved?.PartItems.Last()==21797,"keep rank, bridge and timer on one trip across FC members");
        var freshTrip=records.VesselForReturn("42","One",3000,directTrip with{ReturnTime=1000,Rank=25});
        Check(freshTrip.CachedFirst && freshTrip.Rank==41,"newer cached departure takes precedence over an older workshop");
        Check(records.VesselForReturn("42","One",4000,directTrip).Saved==null &&
            records.VesselForReturn("42","One",3000,null).Rank==41,"ignore unrelated timers and same-named subs in other FCs");
        Console.WriteLine("PASS fleet report: same-voyage rank and parts with competing FC imports");
        var active=SubmarineDisplayIndex.Build(roster with{
            CachedVoyages=[Cache(master,2,0,boat),Cache(other,1,2),Cache(master,0,3)]},[],observed);
        Check(active.NextRegistrationCost("42")==3 && active.RegistrationSlots("42",true)==(1,2) &&
            !active.KitStillOpen("42",[1],true) && active.KitStillOpen("42",[2],false) &&
            active.NextEnabledReturn("42",_=>true,0)==1000 && active.Caches[master.Id].Data.Slots==0,
            "New empty imports do not erase a vessel, revive its kit, or regress live stock data.");
        var registered=SubmarineDisplayIndex.Build(roster with{
            Voyages=[new("42","First FC",now,[new(0,"One",1,0,1,[],[])],1)],CachedVoyages=[opened]},[],observed);
        Check(registered.NextRegistrationCost("42")==null && !registered.KitStillOpen("42",[1],true),
            "Registration cancels even a previously confirmed first delivery.");
        var (count,capacity)=fc.RegistrationSlots("42");
        var stock=new Dictionary<uint,int>{{K.Unkiu,1}};
        var company=new K.Company("42","First FC",count,capacity,[new("stale",true,false)],
            [new(master.Id,master.Name,true,false,stock)]);
        foreach(bool upgrade in new[]{false,true}){
            var slots=K.Plan([company,company],upgrade);
            var first=slots.Single();
            Check(first.Number==1 && first.Cost==1 && first.CreditsMissing==1 && !first.Upgrade &&
                first.Missing.SequenceEqual(K.Basic),"Exactly one Shark kit and one Dive Credit in either mode.");
            Check(K.ToQueue(slots,[(K.Bow,1)],0).Count==3 &&
                K.ToQueue(slots,K.Basic.Select(id=>(id,1)),0).Count==0,"Deduct unfinished projects once.");
            var contacts=D.Contacts(roster);
            var targets=D.Targets(slots,contacts,[]);
            var stop=D.Plan(contacts.Single(c=>c.Id==carrier.Id),targets,null,targets,true,(_,_)=>0).Single();
            Check(stop.Recipient==master.Id && targets.Single().Slots is [1] && stop.Items.Length==5 &&
                stop.Items.All(i=>i.Quantity==1 && (i.ItemId==K.Credit || K.Basic.Contains(i.ItemId))),
                "Item Delivery includes the exact first-registration set.");
        }
        foreach(var item in K.Basic)stock[item]=1;
        var creditOnly=K.Plan([company],true);
        Check(K.ToQueue(creditOnly,[],0).Count==0 && creditOnly.Single().CreditsMissing==1 &&
            D.Targets(creditOnly,D.Contacts(roster),[]).Single().Missing.Single().ItemId==K.Credit,
            "Only the credit is missing.");
        stock[K.Credit]=1;
        Check(K.Plan([company],true).Single().Supplied,"Do not resupply a complete first kit.");
        Console.WriteLine("910 first submarine passed · confirmed and provisional FCs, stale caches, Shark kits, credits and delivery.");
    }
}
