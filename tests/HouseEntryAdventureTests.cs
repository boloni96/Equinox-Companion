using System.Runtime.CompilerServices;
using EquinoxCompanion;

internal static class HouseEntryAdventureTests
{
    private static void Check(bool ok, string name)
    {
        if (!ok) throw new Exception("Automatic house entries · " + name);
    }

    [ModuleInitializer]
    internal static void Run()
    {
        var now = new DateTimeOffset(2026, 12, 24, 20, 0, 0, TimeSpan.Zero);
        var home = new SharedHouse("h1","A1","Private house","One","Rafflesia","The Goblet",
            19, 22,"Small","Owner One","","",now.AddDays(-8),false);
        var fc = home with { Id = "h2", GameHouseId = "A2", Type = "Free Company house", FcId = "123", Plot = 11 };
        var owner = new SharedCharacter("owner",home.OwnerName,home.World,"Dynamis","NA","Main",[home,fc],
            "login1",FcMember:true,FcId:"123",FcMaster:true,ContentId:"1");
        var second = owner with { Id="member",Name="Member Two",AccountId="login2",ContentId="2",FcMaster=false };
        AdventureTask Visit(string id, string cid, string kind = "visit") =>
            new("task-"+id+cid,"House","",true,false,ServerConfirmed:true,Rule:new(Kind:kind,HouseId:id,Cid:cid));
        AdventureBoard Board(params AdventureTask[] tasks) =>
            new("route","gen",now.ToString("O"),"multi","Homes",
                [new AdventureStop("Home","", "",1,tasks,home.World,["owner","member"])],0,1,Protocol:2);
        var board = Board(Visit(home.Id, owner.Id), Visit(fc.Id, owner.Id), Visit(fc.Id, second.Id));
        HouseEntryPlan Build(AdventureBoard b, Func<SharedCharacter,string?>? block = null,
            Func<SharedHouse,SharedHouse>? project = null) =>
            HouseEntryPolicy.Build(b,[owner,second],second.Id,now,block??(_=>null),project??(h=>h));
        var plan = Build(board);
        Check(plan.Stops.Length == 2 && plan.Stops[0].Character.Id == second.Id && plan.Stops[0].House.Id == fc.Id,
            "Prefer current eligible member. Count FC once even across two accounts");
        Check(plan.Stops[1].Character.Id == owner.Id && plan.Stops[1].House.Id == home.Id,"Private owner only");
        Check(Build(board,c=>c.Id==second.Id?"unavailable":null).Stops.All(x=>x.Character.Id==owner.Id),"Verified fallback");
        Check(Build(Board(Visit(home.Id,second.Id))).Stops.Length==0,"No private tenants");
        Check(Build(Board(Visit(fc.Id,owner.Id)),c=>c.Id==owner.Id?"unverified":null).Stops.Length==0,"No out-of-filter FC partner");
        Check(Build(Board(Visit(fc.Id,"absent"))).Stops.Length==0,"Do not silently move an unassigned stop");
        Check(Build(Board(Visit(home.Id,owner.Id,"garden"),Visit(fc.Id,second.Id,"market"))).Stops.Length==0,"Ignore unrelated jobs");
        Check(Build(board,project:h=>h.Id==fc.Id?h with {LastEntry=now}:h).Stops.Single().House.Id==home.Id,"Local FC visit does not check private");
        Check(Build(board,project:h=>h.Id==home.Id?h with {LastEntry=now}:h).Stops.Single().House.Id==fc.Id,"Local private visit does not check FC");
        Check(!HouseEntryPolicy.Eligible(second with {FcId="999"},fc,[owner,second]),"Reject changed FC");
        Check(!HouseEntryPolicy.Eligible(second with {FcMember=false},fc,[owner,second]),"Reject former FC member");
        Check(HouseEntryPolicy.Due(home,now) && !HouseEntryPolicy.Due(home,now.AddTicks(-1)),"Yellow begins at eight days");
        Check(!HouseShortcutSelection.Checked(home,now.AddDays(-1)) && !HouseEntryPolicy.Due(home,now.AddDays(-1)),"Day seven is unchecked and green");
        Check(HouseEntryPolicy.Due(home with {LastEntry=now.AddDays(-31)},now) &&
              HouseEntryPolicy.Due(home with {LastEntry=now.AddDays(-46)},now),"Include older warnings");
        Check(!HouseEntryPolicy.Due(home with {Paused=true},now) &&
              !HouseEntryPolicy.Due(home with {LastEntry=null},now) &&
              !HouseEntryPolicy.Due(home with {LastEntry=now.AddHours(1)},now),"Paused, unknown or future");
        var planned = new HouseEntryStop(owner, home);
        var company = new HouseEntryStop(second, fc);
        Check(HouseEntryPolicy.Recheck(company,board,[owner,second],now,h=>h,out var ready)==null &&
            ready==company,"Still selected and due at the door");
        Check(HouseEntryPolicy.Recheck(company,board,[owner,second],now,h=>h with {LastEntry=now},out var noLongerDue)!=null &&
            noLongerDue==null,"FC member entered before arrival");
        Check(HouseEntryPolicy.Recheck(company,Board(Visit(fc.Id,owner.Id)),[owner,second],now,h=>h,out _)!=null,
            "Member removed from the active selection");
        Check(HouseEntryPolicy.Recheck(planned,board,[owner,owner,second],now,h=>h,out _)!=null,
            "Ambiguous character stops travel");
        Check(!HouseEntryPolicy.SameTarget(planned,new(owner,home with {Plot=47})) &&
              !HouseEntryPolicy.SameTarget(planned,new(owner with {ContentId="3"},home)),"Changed target");
        var address = new Address("A1",1,2,19,22,0,false,false,"Rafflesia","Goblet");
        var actor = new Actor("1",owner.Name,1,1,owner.World);
        var entered = new HouseObservation("event",now,"house.entered",actor,address);
        bool Confirm(HouseObservation visit)=>HouseEntryPolicy.Confirmed(visit,planned,"1",now);
        Check(Confirm(entered),"Count confirmed entry");
        Check(!Confirm(entered with {Kind="house.observedInside"}) &&
              !Confirm(entered with {ObservedAt=now.AddSeconds(-1)}) &&
              !Confirm(entered with {Actor=actor with {ContentId="2"}}),"Reject reloads and unrelated actors or entries");
        foreach (var wrong in new[] {address with {Room=1},address with {Workshop=true},address with {Apartment=true},
            address with {WorldName="Kraken"},address with {HouseId="A2"},address with {Ward=4},
            address with {Plot=1},address with {DistrictName="Mist"}})
            Check(!Confirm(entered with {Address=wrong}),"Wrong address or room");
        var gate=new ObservationGate();
        gate.Observe("outside",now);
        Check(!gate.OutsideSettled,"Wait for outdoor debounce");
        gate.Observe("outside",now.AddSeconds(1));
        Check(gate.OutsideSettled,"Outdoor position confirmed");
        gate.Observe("A1",now.AddSeconds(2));
        Check(!gate.OutsideSettled && gate.Observe("A1",now.AddSeconds(3))=="house.entered","Observe an actual transition");
        gate.Reset();
        Check(!gate.OutsideSettled,"Do not reuse last character's location");
    }
}
