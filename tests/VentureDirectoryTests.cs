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
        Console.WriteLine("PASS Venture directory, grouping, character checkboxes, funds and assignment identity");
    }
}
