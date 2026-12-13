using EquinoxCompanion;

internal static class VentureDirectoryTests
{
    [System.Runtime.CompilerServices.ModuleInitializer]
    internal static void Run()
    {
        static void Check(bool ok,string why)
        {
            if(!ok)throw new Exception("Venture roster · "+why);
        }
        var logged=new SharedCharacter("current","Leonis","Rafflesia","Dynamis","NA","MAIN",[],
            AccountId:"main1",FcMember:true,ContentId:"101");
        var other=logged with{Id="other",Name="Other",ContentId="102",FcMaster=true};
        var alt=other with{Id="alt",AccountId="main2",ContentId="103"};
        var floater=logged with{Id="same-role",Name="Another",ContentId="104"};
        var people=new SharedPerson[]{new("sir","Sir",[alt,other,floater,logged])};
        var accounts=VentureDirectory.Accounts(people[0].Characters,"current");
        Check(accounts.Length==2 && accounts[0].Key=="main1","logged-in account first even with identical labels");
        var groups=VentureDirectory.Groups(accounts[0],"current");
        Check(groups[0].Key=="Floaters" && groups[0].First()==logged && groups[1].Key=="Regulars","logged-in role and character first");
        Check(VentureDirectory.Groups(accounts[0],"")[0].Key=="Regulars","usual grouping without login");
        var roster=new SharedRoster(1,default,people,ItemLocations:[
            new("current","Leonis","retainer:13:10000","Retainer Store · Inventory 1",default,[]),
            new("current","Leonis","retainer:13:10001","Retainer Store · Inventory 2",default,[]),
            new("other","Other","retainer:14:12001","Retainer Store · Crystals",default,[]),
            new("current","Leonis","retainer:15:99","Retainer Invalid · Wrong type",default,[]),
            new("unknown","Other","retainer:16:10001","Retainer Another · Inventory 2",default,[])]);
        var market=new MarketRetainer(10,"Miner",101,"Leonis",1,"Rafflesia","Sir","MAIN",0,default,[],
            SharedCharacterId:"current",JobId:16,Level:100);
        MarketRetainer[] records=[market,market with{Id=11,Name="Botanist",JobId=17},
            market with{Id=12,World="Balmung",Name="WrongWorld"},
            market with{Id=18,CharacterId=102,Name="WrongOwner"}];
        var organizer=new Dictionary<ulong,Dictionary<ulong,string>>{[101]=new(){[10]="Old",[17]="Retainer 17",[20]="Storage"}};
        var captured=new VentureRoster(5,66,500,[]);
        Check(new VentureDirectory(roster,_=>null,[market],[],new(),unavailable:id=>id=="current")
            .For("current").Count==0,"confirmed empty bell overrides historical market and storage entries");
        VentureDirectory Build()=>new(roster,id=>id=="current"?captured:null,records,organizer,new());
        var dir=Build();
        var rows=dir.For("current");
        Check(rows.Count==4 && rows[0].Row.Job==16 && rows[1].Row.Level==100 && rows[2].Row.Name=="Storage"
            && rows[3].Row.Name=="Store" && dir.For("other").Single().Row.Id=="14","owner checks, display order, duplicate and placeholder filters");
        Check(rows.All(x=>x.State(1)==VentureState.Unrecorded) && captured.Rows.Length==0,"names never manufacture timers or mutate automation");
        Check(rows[0].CanConfigure && !rows[2].CanConfigure,"job required before planning");
        captured=captured with{Rows=[new("10","Renamed",17,95,3,450),new("23","Away",16,50,42,600),
            new("24","Idle",16,31,0,0),new("25","Unknown",0,0,30,0)]};
        rows=Build().For("current");
        Check(rows.Count(x=>x.Row.Id=="10")==1 && rows[0].Row.Name=="Renamed" && rows[0].Row.Job==17,
            "bell data overrides historical profile");
        Check(rows.Take(4).Select(p=>p.State(500)).SequenceEqual([VentureState.Complete,VentureState.Away,VentureState.Idle,VentureState.Unrecorded]),
            "complete, away, idle, unknown");
        var ten=Enumerable.Range(1,10).Select(i=>new VentureProfile(new(i.ToString(),"R"+i,16,100,0,0))).Append(rows[3]).ToArray();
        var orders=ten.ToDictionary(x=>x.Row.Id,x=>new VentureOrder(x.Row.Id=="2",VentureMode.Plan,"Seeds","progress"));
        VentureOrder Read(VentureRetainer r)=>orders[r.Id];
        Check(VentureSelection.Count(ten,Read).Partial && !VentureSelection.Count(ten,Read).All,"partial selection");
        foreach(var (row,order) in VentureSelection.Toggle(ten,Read,true))orders[row.Id]=order;
        Check(VentureSelection.Count(ten,Read)==new VentureSelection(10,10) && !orders["25"].Enabled,"ten checked, no job untouched");
        foreach(var (row,order) in VentureSelection.Toggle(ten,Read,false))orders[row.Id]=order;
        Check(orders.Values.All(x=>!x.Enabled && x.Plan=="Seeds" && x.Reset=="progress" && x.Mode==VentureMode.Plan),"disable preserves plans and progress");
        Check(!VentureSelection.Count([],Read).All && !VentureSelection.Toggle(ten,Read,false).Any(),"empty and unchanged selection");
        Check(VenturePolicy.Funds(0,1).Contains("need 1, have 0") && VenturePolicy.Funds(2,1)=="","venture shortage and affordable assignment");
        Check(VenturePolicy.MatchesAsk(20,20,false,"","") &&
            VenturePolicy.MatchesAsk(20,0,false,"Old World Fig Seeds","Old World Fig Seeds") &&
            !VenturePolicy.MatchesAsk(20,0,false,"Old World Fig","Old World Fig Seeds") &&
            !VenturePolicy.MatchesAsk(20,0,false,"","") && !VenturePolicy.MatchesAsk(20,20,true,"",""),"only matching ready dialogs");
        var now=DateTimeOffset.FromUnixTimeSeconds(1800000000);
        var sale=new MarketIncome("a",101,"Leonis",1,"Rafflesia",81,"Sales",12,"Logs",false,4,20,19,now,"receipt");
        var actor=new Actor("101","Leonis",1,1,"Rafflesia","Rafflesia");
        var stored=new SyncEvent("saved","market.retainers",now,actor,null,Market:new([
            new("15","Fisher",0,2300,now,null,[],18,94,"FSH",now)]));
        var saved=new VentureDirectory(roster,_=>null,records,organizer,new(),
            VentureDirectory.LatestSales([sale with{Retainer="Old",At=now.AddHours(-2)},sale,
                sale with{RetainerId=91,World="Balmung"},sale with{RetainerId=92,CharacterId=0}]),
            savedMarket:[stored],progress:k=>k=="current/15"?new("",1,395,1800000200):null);
        var known=saved.For("current");
        var trainee=market with{JobId=5,Level=30,Name="Archer"};
        var training=new VentureOrder(true,VentureMode.Level,"","keep");
        VentureOrder Training(VentureRetainer r)=>r.Id=="10"?training:new();
        var remaining=Enumerable.Range(11,9).ToDictionary(i=>(ulong)i,i=>"Unverified "+i);
        var firstVisit=new VentureDirectory(roster,_=>null,[trainee],new(){[101]=remaining},new()).For("current");
        var verify=VentureSelection.VerifyAtBell(firstVisit,Training,_=>false);
        Check(firstVisit.Count==10 && verify.Length==1 && verify[0].Id=="10" &&
            VentureSelection.Count(firstVisit,Training)==new VentureSelection(1,1),"one configured saved class queues a first visit");
        Check(VentureSelection.Toggle(firstVisit,Training,false).Single().Order==training with{Enabled=false},
            "Preparation toggle preserves training and leaves nine unknown jobs alone");
        Check(VentureSelection.VerifyAtBell(firstVisit,_=>new(),_=>false).Length==0 &&
            VentureSelection.VerifyAtBell(firstVisit,Training,_=>true).Length==0,"disabled and deferred visits stay out");
        var live=new VentureProfile(verify[0] with{Task=395,Return=2000});
        Check(VentureSelection.VerifyAtBell([live],Training,_=>false).Length==0 &&
            VentureSelection.VerifyAtBell([live with{Row=live.Row with{Task=0,Return=0}}],Training,_=>false).Length==0 &&
            VentureSelection.VerifyAtBell([live with{Row=live.Row with{Return=0}}],Training,_=>false).Length==1,
            "an active task without a timer needs verification, verified away and idle rows use normal scheduling");
        Console.WriteLine("PASS first Auto Ventures visit for one enabled retainer out of ten saved profiles");
        var seller=known.Single(x=>x.Row.Id=="81");
        Check(seller.Row.Name=="Sales" && seller.Saved.Sale?.Quantity==4 && known.All(x=>x.Row.Id is not ("91" or "92")),
            "only latest personal sale for the correct world");
        var fish=known.Single(x=>x.Row.Id=="15");
        Check(fish.Row.Job==18 && fish.Row.Level==94 && fish.Saved.Market?.Gil==2300 && fish.Saved.Dispatch?.Last==395 &&
            fish.CanConfigure && !fish.Recorded && fish.State(1800000100)==VentureState.Unrecorded,"stored details do not create timers");
        Check(known.Single(x=>x.Row.Name=="Store").Saved is {Pages:2,Inventory:null},"partial inventory is not empty");
        var equipped=new VentureEvidence();
        equipped.Storage(11000,now,[new(1,1,false,"Hatchet",[new(1,1)])]);
        for(int i=0;i<7;i++)equipped.Storage(10000+i,now,[new(2,10,false,"Stack",[new(1,9),new(2,1)])]);
        Check(equipped.MainHand=="Hatchet" && equipped.Inventory?.Used==14,"inventory counts occupied slots instead of quantities");
        equipped.Storage(10001,now.AddMinutes(1),null);
        Check(equipped.Inventory==null,"newer incomplete page clears count");
        var slots=Enumerable.Range(0,175).Select(i=>new ChestStack((uint)(10000+i/25),i%25,i<21?4u:0u,i<21?7:0,false,99)).ToArray();
        var full=ten.Take(10).Select(x=>x.Row).ToArray();
        var complete=new VentureDirectory(roster,id=>id=="current"?new(200,51,300,full):null,[market],[],new(),
            inventories:[new(101,10,now,slots),new(102,10,now,slots)]);
        Check(complete.For("current").Count==10 && complete.For("current").Last().Saved.Inventory?.Used==21 &&
            complete.For("current").Last().Saved.Market!=null && complete.For("other").All(x=>x.Row.Id!="10"),
            "ten-row roster keeps supplemental observations without crossing accounts");
        var supplied=roster with{People=[people[0] with{Characters=[logged with{FcId="77"}]}],
            SubmarineSupplies=[new("current",now,new("77",100,100,51,140)),new("current",now.AddMinutes(1),new("78",1,1,99,140))]};
        Check(new VentureDirectory(supplied,_=>null,[],[],new()).FreeSpace("current")?.Free==51,"verified character and FC space");
        var poll=new VentureObservation();
        Check(poll.Due(101,false,false,now) && !poll.Due(101,false,false,now.AddSeconds(1)) &&
            poll.Due(101,true,true,now.AddSeconds(1)) && !poll.Due(101,true,true,now.AddSeconds(1.1)),
            "first bell frame bypasses inventory delay without polling every frame");
        poll.Retry(now.AddSeconds(1),true);
        Check(poll.Due(101,true,true,now.AddSeconds(1.3)) && poll.Due(102,false,false,now.AddSeconds(1.4)) &&
            !poll.Due(0,false,false,now.AddSeconds(1.5)),"retry loading list, new character and logout");
        Console.WriteLine("PASS Venture history, saved Market profiles, inventory, account isolation and brief bell visits");
        Console.WriteLine("PASS Venture directory, grouping, character checkboxes, funds and assignment identity");
    }
}
