using System.Runtime.CompilerServices;
using EquinoxCompanion;
using A=EquinoxCompanion.SubmarineJobOptimizer;
using B=EquinoxCompanion.SubmarineBuildSearch;
using F=EquinoxCompanion.SubmarineForecast;
using I=EquinoxCompanion.SubmarineIncome;
using M=EquinoxCompanion.SubmarineMilestones;
using P=EquinoxCompanion.SubmarineProgression;
using S=EquinoxCompanion.SubmarineSales;

internal static class SubmarineIncome949Tests
{
    [ModuleInitializer] internal static void Run()
    {
        static void Check(bool ok,string name){
            if(!ok)throw new InvalidOperationException("Fleet income · "+name);
        }
        const long now=1_800_000_000;
        var levels=Enumerable.Range(0,146).Select(r=>new B.Level(r,40,0,0,0,0,0)).ToArray();
        var costs=Enumerable.Repeat(1000L,146).ToArray();
        var parts=new B.Part[41];
        for(ushort i=1;i<=4;i++)parts[i]=new(i,1,5,25,15,10,10,10,1);
        var chart=new A.Chart(parts,[
            new(0,1,default,0,0,0,0),new(1,1,default,40,0,1,100),
            new(2,1,default,40,0,77,500),new(3,1,default,40,0,80,500),
            new(4,1,default,40,0,1,900)],
            [new(new("OJ",1440,1000),[2],[0,0,0,0,0]),new(new("JORZ",1440,3000),[3],[0,0,0,0,0])]);
        static M.Entry Sub(int slot,int rank,string mode="Level up")=>
            new(new(slot,(uint)(700+slot),rank,mode,false),[3,4,1,2],0,[],0,[]);
        var low=Sub(0,76) with{Experience=900,Return=now+600,Route=[1]};
        var fleet=new M.Input(now,levels,costs,chart,[1,2,3],0,P.ThreePlusOne,null,[low],null);
        var item=new S.Item(12,"Material",10,false);
        var stop=new F.Stop(1,1,"Level",1,2,0,40,default,[],[new(item,new(10,10,10),default)]);
        var economy=new F.Inputs(new(){{12,item}},new(){{1,stop},{2,stop with{Id=2}},
            {3,stop with{Id=3}},{4,stop with{Id=4}}},[],null,[],null,new(),new(),new(3,5,2,0,100),false,true);
        I.Input Input(M.Input data,params I.Window[] windows)=>new(now,windows,economy,
            [new("42","Test","Person","World",data.Crew.Select(s=>"Boat"+s.Boat.Slot).ToArray(),data)],[],[],true);
        var week=new I.Window("Week",now,now+P.Week);
        var day=new I.Window("Day",now,now+86401);
        var growth=I.Calculate(Input(fleet,week,day)).Ships.Single();
        var gain=growth.Totals[0];
        Check(gain.Returns==14 && gain.New77==1 && gain.Farm==13 && gain.Npc==27010 &&
            growth.Totals[1].Npc==1010 && growth.Ranks[0]==83 && growth.LastRoute[0]=="JORZ",
            "level first, earn on OJ after R77 and switch to JORZ at R80");
        Check(low.Boat.Rank==76 && low.Experience==900 && M.Project(fleet)[0].To77==now+600,
            "projection leaves rank and source observations unchanged");
        var later=parts.ToArray();
        later[8]=new(8,77,5,25,45,10,10,10,1);
        var held=new int[41];held[8]=1;
        var delayedFit=fleet with{Chart=chart with{Parts=later,Sites=[chart.Sites[0],chart.Sites[1],
                chart.Sites[2] with{Distance=80}]},Open=[1,2],Crew=[Sub(0,76)],Preference=[0],
            Needed=Enumerable.Repeat(3000L,146).ToArray(),Strategy=P.TwoPlusTwo(now),
            Stock=new(held,new int[41],1,true)};
        var late=M.Project(delayedFit,default,new(now+16*86400,[0],_=>{}))[0];
        Check(late.Fits.Single().When==now+15*86400 && late.Fits[0].After[1]==8 && held[8]==1,
            "revisit confirmed parts when rank eligibility arrives after two weeks");
        var cap=fleet with{Strategy=null,Crew=[Sub(0,145,P.Best)]};
        var earned=I.Calculate(Input(cap,day)).Ships[0].Totals[0];
        Check(earned.Npc==6000 && earned.Returns==2 && earned.Net==5968 && earned.Kits==4 &&
            earned.Tanks==4 && earned.NewCap==0,"repeat max rank, deduct tanks and kits");
        Check(I.Calculate(Input(cap,day) with{Economy=economy with{Cost=economy.Cost with{Kit=-1}}})
            .Ships[0].Totals[0].Net==null,"unpriced repairs");
        var saved=cap with{Crew=[Sub(0,145,"Plan A") with{Saved=[1]},Sub(1,90,"Off"),
            Sub(2,90,"Redeploy") with{Route=[1]},Sub(3,0,P.Best)]};
        var set=I.Calculate(Input(saved,day)).Ships;
        Check(set[0].Totals[0].Npc==20 && set[1].Totals[0].Returns==0 && set[2].Totals[0].Npc==20 &&
            set[3].Problem!="" && I.Sum(set,1)[0].Npc==40,"custom plans, redeploy, unknown and disabled");
        var split=fleet with{Strategy=P.TwoPlusTwo(now) with{ShareParts=false,OneUnlocker=false},
            Needed=Enumerable.Repeat(1_000_000L,146).ToArray(),Open=[1,2,3,4],
            Crew=Enumerable.Range(0,4).Select(i=>Sub(i,90)).ToArray()};
        var shifts=I.Calculate(Input(split,week,new I.Window("Week 2",week.Until,week.Until+P.Week))).Ships;
        Check(shifts[0].Totals[0].Farm==0 && shifts[1].Totals[0].Farm==13 &&
            shifts[0].Totals[1].Farm==13 && shifts[1].Totals[1].Farm==1,
            "2+2 switches at dispatch, credit the old voyage at the boundary");
        var receipt=$"42/700/Boat0/{now-3600}";
        var haul=new VoyageHaul(receipt,DateTimeOffset.FromUnixTimeSeconds(now-3000),"101",new(){{12,7}});
        var old=Input(cap with{Crew=[saved.Crew[0]]},new I.Window("Early",now,now+43800),day) with{
            Hauls=[haul with{Historical=true},haul],Reports=[new(receipt,[new(1,new(){{12,7}})])]};
        var learned=I.Calculate(old);
        Check(learned.Samples==1 && learned.Older==0 && learned.Timed==1 &&
            learned.Ships[0].Delay==600 && learned.Ships[0].Totals[0].Returns==0 &&
            learned.Ships[0].Totals[1].Npc==20,"deduplicate, blend prior and observe pickup delay");
        Check(I.Calculate(old with{Hauls=[haul with{Historical=true}],Older=false}).Samples==0,
            "exclude imported history");
        var stale=Input(cap with{Crew=[saved.Crew[0] with{Return=now-3600,Route=[1]}]},day) with{Hauls=[haul]};
        Check(I.Calculate(stale).Ships[0].Totals[0].Returns==1,"do not value an already collected incoming voyage twice");
        Check(I.Calculate(Input(fleet with{Crew=[low with{Route=[]}]},day)).Ships[0].Totals[0].Missing==1,
            "unpriced inbound report is visible");
        var start=new DateTimeOffset(new DateTime(2028,1,31,12,0,0,DateTimeKind.Local));
        foreach(bool calendar in new[]{false,true}){
            var windows=I.Windows(start,calendar);
            Check(windows.Length==15 && windows[3].From==windows[2].From && windows[^1].Until==windows[2].Until &&
                Enumerable.Range(3,11).All(i=>windows[i].Until==windows[i+1].From) &&
                DateTimeOffset.FromUnixTimeSeconds(windows[0].From).LocalDateTime.DayOfWeek==DayOfWeek.Monday &&
                DateTimeOffset.FromUnixTimeSeconds(windows[1].From).LocalDateTime.Day==(calendar?1:31),
                "continuous year, leap day and local calendar");
            long t=start.ToUnixTimeSeconds();
            var projection=I.Calculate(Input(cap with{Now=t},windows) with{Now=t}).Ships[0].Totals;
            Check(projection[2].Npc==projection.Skip(3).Sum(a=>a.Npc) && projection[2].Returns>=729,
                "monthly breakdown matches the yearly total");
        }
        var at=DateTimeOffset.FromUnixTimeSeconds(now);
        var check=new SubmarineJobSpares.PartCheck();
        static uint Lookup(ushort id)=>1000u+id;
        check.Finish(at,3,[12,13,14],Lookup);
        Check(check.JustChecked(at.AddSeconds(40)) && !check.JustChecked(at.AddSeconds(60)) &&
            !check.JustChecked(at.AddSeconds(-1)) && !new SubmarineJobSpares.PartCheck().JustChecked(at),
            "only this run's recent completed search suppresses a second trip");
        check.Finish(at,3,[1001],Lookup);
        Check(!check.JustChecked(at),"Shark parts still trigger a live upgrade check");
        check.Finish(at,5,[1040],Lookup);
        Check(!check.JustChecked(at),"modified parts still trigger a live upgrade check");
        check.Finish(at,0,[],Lookup);
        Check(!check.JustChecked(at),"zero readable pages cannot prove absence");
        check.Finish(at,5,[],id=>id==20?0u:Lookup(id));
        Check(!check.JustChecked(at),"incomplete part lookup cannot prove absence");
        Console.WriteLine("PASS 949 · projected earnings, rank changes, weekly shifts, costs, calendar, history and FC checks");
    }
}
