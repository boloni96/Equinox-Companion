using System.Runtime.CompilerServices;
using P=EquinoxCompanion.SubmarineProgression;
using B=EquinoxCompanion.SubmarineBuildSearch;
using X=EquinoxCompanion.SubmarineExchange;

internal static class SubmarineProgressionTests
{
    private static void Check(bool ok,string reason){if(!ok)throw new Exception(reason);}

    [ModuleInitializer]
    internal static void CheckProgression()
    {
        P.Boat[] boats=[new(0,10,76,"Level up",true),new(1,20,77,"Level up + unlock",true),
            new(2,30,76,"Level up",true),new(3,40,64,"Level up",true)];
        var pin=P.Pick(boats,P.ThreePlusOne);
        Check(P.Start==77 && pin.Matches(boats[1]) && P.Role(boats,pin,boats[1],145,0)==P.Best,"First eligible R77 uses BEST");
        Check(P.Decode("Preset · 3+1 1/20")==pin && P.Decode("Preset · 3+1 1/20/2")==(pin with{OneUnlocker=true}),
            "Existing 3+1 keeps its temporary boat and unlock policy while switching to BEST");
        Check(P.Decode(P.Encode(pin with{BestGil=false}))==(pin with{BestGil=false}) &&
            P.Role(boats,pin with{BestGil=false},boats[1],145,0)==P.OJ,"An explicit OJ override still works");
        Check(P.Decode("Preset · 3+1 1/20/5")==null,"Reject conflicting flags");
        Check(P.Decode(P.Encode(pin))==pin && P.Decode("Off")==null && P.Key("12")!=P.Key("13"),"FC scope and sync");
        boats[0]=boats[0] with{Rank=94};
        Check(P.Pick(boats.Reverse().ToArray(),pin)==pin,"Keep the first sub when ranks change");
        Check(P.Pick(boats,default).Matches(boats[0]),"Prefer fastest progression when enabling an existing FC");
        boats[3]=boats[3] with{Rank=77,Fit=false};
        Check(P.Pick(boats,pin)==pin,"Wait for slot four's equipped parts and sectors");
        boats[3]=boats[3] with{Fit=true};
        Check(P.Pick(boats,pin).Matches(boats[3]) && P.Role(boats,pin,boats[3],145,0)==P.Best &&
            P.Role(boats,pin,boats[1],145,0)==boats[1].Mode,"R77 slot four takes over BEST, temporary farmer resumes leveling");
        var automatic=pin with{BestGil=true,OneUnlocker=true};
        Check(P.Decode(P.Encode(automatic))==automatic && P.Pick(boats,automatic).BestGil,"Preserve optional FC modes through handoff");
        Check(P.Role(boats,automatic,boats[0],145,0)=="Level up + unlock" &&
            P.Role(boats,automatic,boats[2],145,0)=="Level up" &&
            P.Role(boats,pin,boats[0],145,0)=="Level up","Move the unlock job without editing saved orders");
        var resumed=new P.Boat(1,20,98,"Level up + unlock",true);
        boats[1]=resumed;
        var handoff=P.Pick(boats,automatic);
        Check(P.Role(boats,handoff,resumed,145,0)=="Level up + unlock" &&
            P.Role(boats,handoff,boats[0],145,0)=="Level up","Return unlock duty after slot four takes over");
        boats[3]=boats[3] with{Mode="Off"};
        Check(P.Pick(boats,pin)==pin,"Off is protected");
        boats[0]=boats[0] with{Mode=P.OJ};
        Check(P.Pick(boats,pin)==pin && P.Role(boats,pin,boats[0],145,0)=="Level up","A saved OJ cannot reserve another gil job");
        Check(P.Pick([new(0,10,76,"Level up",true),new(1,20,145,"Plan · Mine",true)],pin).Registration==20,"Custom plans join 3+1");
        int[] limits=[80,115,120,160,90];
        Check(P.Fits(115,160,90,limits) && !P.Fits(115,160,89,limits) && !P.Fits(114,160,90,limits)
            && !P.Fits(115,159,90,limits),"All three loot gates apply");
        var needs=P.Outstanding([1,1,1,2,2],new Dictionary<uint,int>{{1,1}},[(1,2),(2,2)],1);
        Check(needs.Count==1 && needs[1]==1,"Consume stock once and skip collected projects");
        for(int n=1,count=1;n<=5;n++){
            count*=n;
            Check(B.Routes(n,(a,b)=>new B.Leg(20,30)).Length==count,"Visit all orders");
        }
        foreach(var basis in P.Routes)Check(basis.Estimate(basis.Minutes*60)==basis.GilPerDay,"Reference time reproduces daily rate");
        CheckShips();
        CheckUpgradeAdvice();
        CheckAutoGil();
        CheckWeekly();
        CheckCompanyStrategies();
        CheckFcPriority();
        CheckPartSharing();
    }

    private static void CheckCompanyStrategies()
    {
        const long start=1800000000;
        var ids=P.Companies(["42","42","","0","52"],["52","42","62"," "]).ToArray();
        Check(ids.SequenceEqual(new[]{"42","52","62"}),"Count each observed or cached FC once, including shared fleets");
        var pinned=P.ThreePlusOne with{Slot=2,Registration=300,BestGil=false,OneUnlocker=true};
        var weekly=P.TwoPlusTwo(start) with{BestGil=false,OneUnlocker=false};
        var orders=new Dictionary<string,string>{
            [P.Key("42")]=P.Encode(weekly),[P.Key("52")]=P.Encode(pinned),
            ["42/Example"]=P.Best,["52/Example"]="Level up"
        };
        P.Choice? Read(string id)=>P.Decode(orders.GetValueOrDefault(P.Key(id)));
        void Choose(string id,int index){
            var setting=P.SelectStrategy(Read(id),index,start+P.Week);
            orders[P.Key(id)]=setting is {} value?P.Encode(value):"Off";
        }
        Choose("42",2);
        Choose("52",1);
        Check(Read("42")==weekly && Read("52")==pinned,"Reopening through another member preserves the rotation date, pin and options");
        Choose("52",2);
        Check(Read("52")==P.TwoPlusTwo(start+P.Week) && Read("42")==weekly,"Changing a different FC starts its own clock");
        Choose("42",0);
        Check(Read("42")==null && Read("52")==P.TwoPlusTwo(start+P.Week) &&
            orders["42/Example"]==P.Best && orders["52/Example"]=="Level up","Turning off one FC leaves the other FC and all saved voyages alone");
        P.Boat[] fleet=[new(0,1,90,"Level up + unlock",true),new(3,2,65,"Level up",false)];
        Check(P.Role(fleet,Read("42"),fleet[0],145,start)==fleet[0].Mode,"Off cannot forecast a temporary farmer");
        Choose("42",1);
        Check(P.Role(fleet,Read("42"),fleet[0],145,start)==P.Best &&
            P.Role(fleet,Read("42"),fleet[1],145,start)==fleet[1].Mode,"One FC choice applies to all slots in the crew");
        var fixedCrew=fleet.Select(b=>b with{Mode=P.Best}).ToArray();
        Check(fixedCrew.All(b=>P.Role(fixedCrew,Read("52"),b,145,start+P.Week)==P.Best),"Incomplete crew falls back to saved BEST voyages");
    }

    private static void CheckUpgradeAdvice()
    {
        int[] gates=[80,115,120,160,90];
        var ready=P.CheckOjStats(124,170,155,gates);
        var shortfall=P.CheckOjStats(138,149,144,gates);
        var vessel=new P.Boat(3,14,94,"Level up + unlock",false);
        Check(shortfall.Reason=="Retr +11" && P.CheckOjStats(138,155,144,gates).Reason=="Retr +5" &&
            P.RecommendGilKit(vessel,shortfall,ready),"Show a build upgrade for measured retrieval gaps and retain the exact amount");
        var multiple=P.CheckOjStats(100,100,80,gates);
        Check(multiple.Reason=="Surv +15 · Retr +60 · Favor +10" &&
            P.RecommendGilKit(vessel with{Rank=77,Mode="Level up"},multiple,ready) &&
            P.RecommendGilKit(vessel with{Rank=145,Mode=P.Best},new("Needs range",true),ready) &&
            P.RecommendGilKit(vessel with{Mode=P.OJ},shortfall,ready),"Include range, multiple gaps, explicit BEST and OJ");
        Check(!P.RecommendGilKit(vessel,ready,ready) &&
            !P.RecommendGilKit(vessel,P.CheckOjStats(0,0,0,[]),ready) &&
            !P.RecommendGilKit(vessel,new("Verify build"),ready) &&
            !P.RecommendGilKit(vessel,shortfall,shortfall),"Never recommend replacing a working build, unknown data or an unqualified target");
        foreach(var skip in new[]{vessel with{Rank=76},vessel with{Registration=0},vessel with{Slot=-1},
            vessel with{Mode="Off"},vessel with{Mode="Plan · Housing"},vessel with{Mode="Preset · Fight Club · JORZ"}})
            Check(!P.RecommendGilKit(skip,shortfall,ready),"Respect rank, workshop identity and unrelated saved orders");
        P.Boat[] crew=[new(0,10,90,"Level up",true),vessel];
        Check(P.Role(crew,P.ThreePlusOne,vessel,145,1)==vessel.Mode &&
            P.Role(crew,P.TwoPlusTwo(1),vessel,145,1)==vessel.Mode &&
            P.Role(crew,P.ThreePlusOne,crew[0],145,1)==P.Best,"A suggested kit cannot move either handoff before it is fitted");
    }

    private static void CheckAutoGil()
    {
        const string jorz="Preset · Fight Club · JORZ",mrojz="Preset · Fight Club · MROJZ",joz="Preset · Fight Club · JOZ";
        var saved=P.Best;
        Check(P.ResolveBest(saved,[(mrojz,136407,147211,true),(jorz,139223,130663,true)])==jorz,"Highest gil/day wins even if listed second");
        Check(P.ResolveBest(saved,[(jorz,139223,130663,false),(mrojz,136407,147211,true)])==mrojz,"Ignore a locked winner");
        Check(P.ResolveBest(saved,[(jorz,0,130663,true),(mrojz,0,0,true)])==P.Best,"No full-rate route must wait for recheck");
        Check(P.ResolveBest(saved,[(P.OJ,130915,78440,true),(joz,0,0,true)])==P.OJ &&
            P.ResolveBest(saved,[(P.OJ,134281,76474,true),(joz,139449,105243,true)])==joz &&
            saved==P.Best,"Re-evaluate the same saved BEST order after collecting XP");
        Check(P.ResolveBest(saved,[(jorz,136407,130663,true),(mrojz,136407,147211,true)])==jorz,"Faster trip breaks equal daily estimates");
        Check(P.ResolveBest(mrojz,[(jorz,139223,130663,true)])==mrojz,"Manual presets stay fixed");
    }

    private static void CheckWeekly()
    {
        const long start=1800000000;
        var weekly=P.TwoPlusTwo(start);
        Check(P.Decode("Preset · 2+2 1800000000/2")==weekly && P.Decode("Preset · 2+2 1800000000/0")==(weekly with{OneUnlocker=false}),
            "Existing rotation uses BEST without resetting its start time");
        var fixedOJ=weekly with{BestGil=false};
        Check(P.Decode(P.Encode(fixedOJ))==fixedOJ && P.Decode("Preset · 2+2 1800000000/7")==null,"Keep explicit weekly OJ override");
        Check(P.Decode(P.Encode(weekly))==weekly && P.Decode("Preset · 2+2 0/3")==null,"Rotate from one shared UTC instant");
        Check(P.Decode("Preset · 3+1 2/200/3")==new P.Choice(2,200,true,true),"Keep existing 3+1 settings");
        P.Boat[] fleet=[new(0,1,107,"Level up",true),new(1,2,94,"Level up",true),
            new(2,3,98,"Level up + unlock",true),new(3,4,77,"Level up",true)];
        string[] Roles(long now)=>fleet.Select(b=>P.Role(fleet,weekly,b,145,now)).ToArray();
        var first=Roles(start);
        Check(first.SequenceEqual(new[]{"Level up + unlock",P.Best,"Level up",P.Best}),"Farm slots 2 and 4 first");
        Check(Roles(start+P.Week-1).SequenceEqual(first) && Roles(start+2*P.Week).SequenceEqual(first),"Exact weekly boundary and cycle");
        Check(Roles(start+P.Week).SequenceEqual(new[]{P.Best,"Level up + unlock",P.Best,"Level up"}),"Swap both pairs and unlock lead");
        Check(P.Role(fleet.Reverse().ToArray(),weekly,fleet[3],145,start)==P.Best,"Sorting cannot change a role");
        fleet[3]=fleet[3] with{Rank=76};
        Check(Roles(start)[3]!=P.Best && Roles(start).Count(x=>x==P.Best)==2,"Keep lower ranks leveling");
        fleet[3]=fleet[3] with{Rank=100,Fit=false};
        Check(Roles(start)[3]!=P.Best,"Do not assign a missing build");
        fleet[3]=fleet[3] with{Fit=true,Mode="Off"};
        fleet[2]=fleet[2] with{Mode="Preset · Fight Club · MROJZ"};
        Check(Roles(start).SequenceEqual(fleet.Select(b=>b.Mode)),"Off stays disabled and prevents partial 2+2");
        fleet[3]=fleet[3] with{Mode="Level up"};
        fleet[2]=fleet[2] with{Mode="Level up"};
        fleet[0]=fleet[0] with{Rank=145};
        for(int w=0;w<3;w++){
            var roles=Roles(start+w*P.Week);
            Check(roles[0]==P.Best && roles.Count(x=>x==P.Best)==2 && roles[w+1]==P.Best,"Max-rank farmer and weekly rotation for other slots");
        }
        fleet=fleet.Select(b=>b with{Rank=145}).ToArray();
        Check(Roles(start).All(x=>x==P.Best),"Keep all capped eligible subs farming");
        fleet[2]=fleet[2] with{Registration=0};
        Check(Roles(start).SequenceEqual(fleet.Select(b=>b.Mode)),"No guessed rotation from incomplete slots");
    }

    private static void CheckFcPriority()
    {
        const long start=1800000000;
        var weekly=P.TwoPlusTwo(start);
        const string unlock="Level up + unlock",level="Level up";
        P.Boat[] crew=[new(0,1,128,P.Best,true),new(1,2,127,P.Best,true),
            new(2,3,128,P.Best,true),new(3,4,62,unlock,false)];
        var saved=crew.Select(b=>b.Mode).ToArray();
        P.Rotation Plan(P.Choice? choice,long week=0)=>P.PlanFleet(crew,choice,145,start+week*P.Week);
        string[] Orders(P.Rotation p)=>crew.Select(p.Order).ToArray();
        P.StrategyReport Report(P.Rotation p,params int[] sectors)=>P.InspectStrategy(p,
            crew.Select(b=>new P.DispatchCheck(b,p.Order(b)==P.Best && b.Fit?P.OJ:p.Order(b),
                b.Fit?new(""):new("Retr +11",true),b.Fit?"":"SUSU → W+S+U+C+ · 4 parts")).ToArray(),sectors.ToHashSet());
        var first=Plan(weekly);
        Check(first.Active && first.Swaps && Orders(first).SequenceEqual(new[]{P.Best,P.Best,unlock,level}) &&
            Orders(Plan(weekly,1)).SequenceEqual(new[]{P.Best,unlock,P.Best,level}),
            "Three saved BEST orders give exactly two jobs, rotating across the three qualifying subs");
        Check(Report(first,10,15).Status=="2 farming · 3 rotate" && Report(first,10,15).Steps[3].Text.Contains("R77") &&
            Orders(Plan(null)).SequenceEqual(saved),"Preview identifies under-rank sub and switching the strategy off restores all saved voyages");
        var single=P.ThreePlusOne with{OneUnlocker=true};
        Check(Orders(Plan(single)).SequenceEqual(new[]{P.Best,level,unlock,level}),"3+1 overrides all three saved BEST orders");
        crew[3]=crew[3] with{Rank=77,Fit=true,Mode="Redeploy"};
        Check(Orders(Plan(single)).SequenceEqual(new[]{unlock,level,level,P.Best}),"Slot four takes over despite a saved redeploy order");
        crew[1]=crew[1] with{Mode="Plan · Housing"};
        crew[2]=crew[2] with{Mode=P.OJ};
        var manual=crew.Select(b=>b.Mode).ToArray();
        Check(Orders(Plan(weekly with{BestGil=false})).SequenceEqual(new[]{unlock,P.OJ,level,P.OJ}),
            "All enabled modes participate in OJ override");
        // Exercise every combination of enabled and qualifying slots in both strategies.
        for(int enabled=0;enabled<16;enabled++)for(int fit=0;fit<16;fit++){
            crew=crew.Select((b,i)=>b with{Mode=(enabled & (1<<i))!=0?manual[i]:"Off",Fit=(fit & (1<<i))!=0}).ToArray();
            int qualifying=crew.Count(b=>b.Mode!="Off" && b.Fit);
            var original=crew.Select(b=>b.Mode).ToArray();
            foreach(var policy in new[]{weekly,single}){
                int jobs=policy.Weekly && qualifying>=2?2:1;
                bool active=qualifying>=jobs && (!policy.Weekly || enabled==15);
                for(int w=0;w<3;w++){
                    var rotation=Plan(policy,w);
                    var orders=Orders(rotation);
                    Check(rotation.Active==active && (!active?orders.SequenceEqual(original):
                        orders.Count(x=>x==P.Best)==jobs && crew.All(b=>b.Mode=="Off"?rotation.Order(b)=="Off":
                            rotation.Order(b)==P.Best?b.Fit:P.Leveling(rotation.Order(b)))),
                        "Whole-FC priority, eligibility and saved fallback must agree for every slot mask");
                }
            }
            Check(crew.Select(b=>b.Mode).SequenceEqual(original),"Planning never overwrites a saved voyage");
        }
        crew=[new(0,1,90,unlock,true),new(1,2,89,level,true),new(2,3,95,unlock,false),new(3,4,94,unlock,false)];
        var pair=Plan(weekly);
        var report=Report(pair,10,15);
        Check(!pair.Swaps && Orders(pair).SequenceEqual(new[]{P.Best,P.Best,unlock,level}) &&
            Orders(Plan(weekly,1)).SequenceEqual(Orders(pair)) && report.Status.Contains("Same pair") &&
            report.Steps[3].Text.Contains("Retrieval +11") && report.Steps[3].Text.Contains("W+S+U+C+"),
            "Two qualifying subs keep farming, the other two get actionable build gaps");
        crew[0]=crew[0] with{Mode=P.Best};
        crew[1]=crew[1] with{Fit=false};
        var early=Plan(weekly);
        Check(early.Active && early.Work is {Single:true} && early.Farmers.SetEquals([0]) &&
            Orders(early).Count(P.Leveling)==3,"One build shares while the remaining subs train");
        var fallback=Plan(weekly with{ShareParts=false});
        Check(!fallback.Active && Report(fallback,10,15).Status=="Saved · 1/2 ready" &&
            Orders(fallback).SequenceEqual(crew.Select(b=>b.Mode)) && Plan(single).Active,
            "Without part sharing a single BEST falls back to saved voyages in 2+2 but runs 3+1");
        crew[0]=crew[0] with{Fit=false};
        Check(Report(Plan(weekly),10).Detail.Contains("Verify O at") && Report(Plan(weekly),15).Detail.Contains("Verify J at") &&
            Report(Plan(single)).Detail.Contains("O + J") && Orders(Plan(single)).SequenceEqual(crew.Select(b=>b.Mode)),
            "Distinguish missing sector observations from unavailable fitted builds");
        crew[3]=crew[3] with{Slot=0,Fit=true};
        Check(Plan(single).Reason==P.Hold.Slots && Report(Plan(weekly)).Steps[0].Text.Contains("Refresh"),
            "Duplicate workshop slots explain the fallback and never assign two farmers to one slot");
    }

    private static void CheckPartSharing()
    {
        long start=1800000000;
        P.Boat[] fleet=[new(0,1,90,"Level up",true),new(1,2,89,"Level up",true),
            new(2,3,95,"Level up + unlock",false),new(3,4,94,P.Best,false)];
        var weekly=P.TwoPlusTwo(start);
        var split=X.Anchor(weekly,fleet,145);
        Check(split.FirstPair==3 && split.Target(start)==3 && split.Target(start+P.Week)==12 &&
            P.Decode(P.Encode(split))==split && P.Decode(P.Encode(split with{ShareParts=false}))==(split with{ShareParts=false}),
            "Pair anchor and sharing preference survive paired FC settings");
        Check(X.Pairs(12).SequenceEqual(new[]{(2,0),(3,1)}) && X.Pairs(3).SequenceEqual(new[]{(0,2),(1,3)}),
            "Pair incoming and outgoing submarines independently");
        Check(X.WaitUntil(40,80,50,true)==80 && X.WaitUntil(40,80,80,true)==0 &&
            X.WaitUntil(40,80,50,false)==0 && X.WaitUntil(-1,80,50,true)==0 && X.WaitUntil(0,80,50,true)==80,
            "Wait only for a needed exchange and release both when the partner comes home");
        var active=P.PlanFleet(fleet,split,145,start);
        Check(active.Farmers.SetEquals(new[]{0,1}) && active.Swaps,"First eligible pair farms until the weekly boundary");
        fleet[2]=fleet[2] with{Fit=true};
        Check(P.PlanFleet(fleet,split,145,start+P.Week).Farmers.SetEquals(new[]{2,1}),
            "An early exchange does not take the other partner's gil job");
        fleet[3]=fleet[3] with{Fit=true};
        Check(P.PlanFleet(fleet,split,145,start+P.Week).Farmers.SetEquals(new[]{2,3}) &&
            P.PlanFleet(fleet,split,145,start+2*P.Week).Farmers.SetEquals(new[]{0,1}) &&
            X.Anchor(weekly,fleet,145)==weekly,"Once all four qualify, alternate duties without more changes");
        ushort[] low=[3,8,1,6],high=[39,32,21,26];
        X.Grade Grade(int slot,ushort[] parts)=>new(true,slot==0 || parts[0]==39,100);
        var choice=X.Options(2,0,low,high,Grade).First();
        Check(choice.Mask==1 && choice.Both && P.Code(choice.Receiver)=="Y+USU" && P.Code(choice.Donor)=="SW+S+U+",
            "One shared hull replaces a full refit");
        Check(X.Options(2,0,high,high,Grade).Length==0 &&
            X.Options(2,0,choice.Receiver,choice.Donor,Grade).Length==0,"Never exchange already-qualifying builds");
        var moves=X.Moves(choice,2,0,low,high,id=>id==3?1:0,(_,_)=>true);
        Check(moves.Length==2 && moves[0].Slot==0 && moves[1].Slot==2 &&
            X.Moves(choice,2,0,low,high,_=>0,(_,_)=>true).Length==0 &&
            X.Moves(choice,2,0,low,high,id=>id==7?1:0,(_,_)=>true).Length==3 &&
            X.Moves(choice,2,0,low,high,id=>id==3?1:0,(_,_)=>false).Length==0,
            "A temporary spare is required and every intermediate fit must be legal");
        var exchange=new EquinoxCompanion.VoyageExchange(100,2,0,3,1,"A","B",low,high,moves,new(){{3,1},{39,0}});
        int Before(ushort part)=>part==3?1:0;
        int During(ushort part)=>part==39?1:0;
        Check(X.Stage(exchange,low,high,Before)==0 && X.Stage(exchange,low,choice.Donor,During)==1 &&
            X.Stage(exchange,choice.Receiver,choice.Donor,Before)==2 && X.Stage(exchange,low,choice.Donor,Before)==-1 &&
            X.Stage(exchange,choice.Receiver,high,Before)==-1,"Resume only from a matching fitted and bag inventory state");
        var two=new X.Option(3,[39,32,1,6],[3,8,21,26],true,1);
        Check(X.Moves(two,2,0,low,high,id=>id==3?1:0,(_,_)=>true).Length==0 &&
            X.Moves(two,2,0,low,high,id=>id is 3 or 8?1:0,(_,_)=>true).Length==4,
            "Preflight every required spare before starting a multi-part exchange");
    }

    private static void CheckShips()
    {
        // Numeric regression fixture for the four workshop slots (SubmarinePart and SubmarineRank).
        B.Part[] parts=[
            new(1,1,5,10,-20,50,40,15,1),
            new(2,1,5,20,20,20,20,20,1),
            new(3,1,5,20,40,-10,30,20,1),
            new(4,1,5,60,30,-30,20,15,1),
            new(5,15,9,20,-15,60,20,10,2),
            new(6,15,9,25,30,25,5,30,2),
            new(7,15,9,0,60,15,10,15,2),
            new(8,15,9,30,40,15,0,25,2),
            new(9,25,12,-15,20,25,60,15,3),
            new(10,25,12,20,45,0,25,40,3),
            new(11,25,12,35,15,-15,55,20,3),
            new(12,25,12,0,55,15,20,15,3),
            new(13,35,14,-10,30,65,10,0,4),
            new(14,35,14,35,-15,55,20,50,4),
            new(15,35,14,25,40,40,-10,25,4),
            new(16,35,14,35,25,10,25,25,4),
            new(17,45,17,-15,40,45,30,40,5),
            new(18,45,17,-5,30,55,20,60,5),
            new(19,45,17,30,-15,10,75,5,5),
            new(20,45,17,35,-15,20,60,5,5),
            new(21,50,20,15,-15,55,50,25,6),
            new(22,50,20,30,25,25,25,35,6),
            new(23,50,20,25,45,-5,40,35,6),
            new(24,50,20,70,35,-25,25,25,6),
            new(25,50,20,25,-10,65,25,20,6),
            new(26,50,20,30,35,30,10,40,6),
            new(27,50,20,5,65,20,15,25,6),
            new(28,50,20,35,45,20,5,35,6),
            new(29,50,20,-10,25,25,65,25,6),
            new(30,50,20,25,50,0,30,45,6),
            new(31,50,20,40,20,-10,55,30,6),
            new(32,50,20,5,60,20,20,20,6),
            new(33,50,20,-10,30,70,15,5,6),
            new(34,50,20,35,-10,60,20,55,6),
            new(35,50,20,30,40,40,-5,30,6),
            new(36,50,20,40,30,10,25,30,6),
            new(37,50,20,-10,40,45,30,40,6),
            new(38,50,20,-5,30,60,20,60,6),
            new(39,50,20,30,-15,10,80,10,6),
            new(40,50,20,35,-10,20,60,10,6),
        ];
        var slots=Enumerable.Range(0,4).Select(i=>parts.Where(p=>(p.Id+1)%4==i).ToArray()).ToArray();
        var rank=new B.Level(94,80,45,68,58,74,54);
        B.Leg[] All(int speed)=>[new B.Leg(1,0)];
        Check(B.Find(rank with{Capacity=1000,Range=500},slots,[],false,-500,-500,-500,All).Length==10000,"All mixed builds");
        Check(B.Find(rank with{Capacity=1000,Range=500},slots,[],true,-500,-500,-500,All).Length==625,"Unmodified-only builds");
        (int X,int Y,int Z,int Survey,int Distance)[] sectors=[(483,927,0,0,0),(630,490,500,660,14),(900,600,600,480,12),(430,100,1000,1020,17)];
        B.Leg[] Visits(int speed,int stops)=>B.Routes(stops,(i,j)=>{
            var x=sectors[i];var y=sectors[j];
            var d=System.Numerics.Vector3.Distance(new(x.X,x.Y,x.Z),new(y.X,y.Y,y.Z));
            return new((int)(d*3990/(speed*100)*60)+(int)(y.Survey*4200.0/speed),(int)(d*.035f)+y.Distance);
        });
        var oj=B.Find(rank,slots,[31,24,25,14],false,115,160,90,s=>Visits(s,2));
        var best=B.Find(rank,slots,[],false,115,160,90,s=>Visits(s,2),true).Single();
        Check(oj.Length==5779 && P.Code(best.Parts)=="W+S+U+C" && best.Seconds/60==1274 && best.Repair==22 &&
            oj.Single(x=>x.Changes==0).Seconds==best.Seconds,"R94 OJ fastest and cheaper tie");
        Check(oj.Single(x=>P.Code(x.Parts)=="S+C+S+U+").Seconds/60==1489,"Separate the highlighted preview from fastest");
        var joz=B.Find(rank,slots,[],false,140,195,110,s=>Visits(s,3),true).Single();
        Check(P.Code(joz.Parts)=="W+S+U+C+" && joz.Seconds/60==1754 &&
            P.Routes[2].Estimate(joz.Seconds)>P.Routes[0].Estimate(best.Seconds),"R94 JOZ earns more per day than OJ under reference assumptions");
        B.Part[][] Fitted(params ushort[] ids)=>slots.Select((slotParts,index)=>slotParts.Where(p=>p.Id==ids[index]).ToArray()).ToArray();
        var gil=P.GilKit();
        var shared=B.Find(rank,Fitted(39,8,1,6),[],false,115,160,90,s=>Visits(s,2),true).Single();
        Check(shared.Retrieval==199 && shared.Surveillance==158 && shared.Favor==134 && shared.Range==103,
            "R94 can qualify for full OJ with just the modified Syldra pressure hull");
        var market=P.MarketKit();
        Check(P.Code(gil)=="W+S+U+C+" && P.Code(market)=="C+U+Y+C+","Workshop kits keep all four modified parts");
        var entry=B.Find(new(77,80,21,26,34,45,25),Fitted(gil),[],false,115,160,90,s=>Visits(s,2),true).Single();
        Check(entry.Range==61 && entry.Needed==59 && entry.Surveillance==124 && entry.Retrieval==170 &&
            entry.Favor==155 && entry.Seconds/60==1344,"R77 gil kit clears OJ at full thresholds");
        Check(B.Find(new(76,80,20,23,30,45,24),Fitted(gil),[],false,115,160,90,s=>Visits(s,2),true).Length==0,
            "R76 has only 58 range");
        var loot=B.Find(new(145,80,100,130,110,140,105),Fitted(market),[],false,275,0,265,s=>[new B.Leg(1,244)],true).Single();
        Check(P.MarketRank==145 && loot.Range==245 && loot.Surveillance==275 && loot.Favor==265 && loot.Retrieval==190,
            "Northern Empty C K L clears range, surveillance and favor");
        Check(!P.Upgrades(gil,gil).Any() && P.Upgrades(gil,market).SequenceEqual(new ushort[]{35,28,37}),
            "Skip fitted parts and keep the shared modified bridge");
        var replacements=Enumerable.Range(0,3).SelectMany(i=>P.Upgrades([23,24,37,34],gil)).Select(id=>(uint)id);
        var missing=P.Outstanding(replacements,new Dictionary<uint,int>{{31,1}},[(25,1)],0);
        Check(missing.Count==2 && missing[31]==2 && missing[25]==2,"Three S+S+Y+C+ upgrades share stock and pending projects once");
        var chosen=B.Find(rank,Fitted(23,24,21,34),[],false,140,195,110,s=>Visits(s,3),true).Single();
        Check(P.Code(chosen.Parts)=="S+S+S+C+" && chosen.Seconds/60==1888 && chosen.Range==123 &&
            chosen.Favor==194 && chosen.Surveillance==143 && chosen.Retrieval==209,"Preserve selected parts even when a faster build exists");
        Check(B.Find(rank,Fitted(3,8,1,6),[],false,115,160,90,s=>Visits(s,2),true).Length==0,
            "Do not project optimal earnings using an under-equipped vessel");
        var current=B.Find(rank,Fitted(3,8,1,6),[],false,0,0,0,s=>Visits(s,2),true).Single();
        var check=P.CheckOjStats(current.Surveillance,current.Retrieval,current.Favor,[80,115,120,160,90]);
        Check(P.Code(current.Parts)=="SUSU" && check.Reason=="Retr +11" && P.Upgrades(current.Parts,gil).Count()==4 &&
            B.Find(rank,Fitted(gil),[],false,115,160,90,s=>Visits(s,2),true).Length==1,
            "R94 SUSU shortfall and the proposed four-part replacement agree with the Ship calculator");
        var start=B.Find(new(85,80,33,49,48,58,39),slots,[],false,115,160,90,s=>Visits(s,2),true).Single();
        var cap=B.Find(new(145,80,100,130,110,140,105),slots,[],false,115,160,90,s=>Visits(s,2),true).Single();
        Check(start.Seconds/60==1307 && cap.Seconds/60==1161,"R85 and endgame OJ");
    }
}
