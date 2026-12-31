using System.Runtime.CompilerServices;
using EquinoxCompanion;
using A=EquinoxCompanion.SubmarineJobOptimizer;
using B=EquinoxCompanion.SubmarineBuildSearch;
using F=EquinoxCompanion.SubmarineMilestones;
using P=EquinoxCompanion.SubmarineProgression;
using S=EquinoxCompanion.SubmarineJobSpares;

internal static class SubmarineMilestones947Tests
{
    [ModuleInitializer] internal static void Run()
    {
        static void Check(bool value,string label)
        {
            if(!value)throw new InvalidOperationException("Rank forecast · "+label);
        }
        const long now=1_800_000_000L;
        var levels=Enumerable.Range(0,146).Select(r=>new B.Level(r,40,0,0,0,0,0)).ToArray();
        var costs=Enumerable.Repeat(1000L,146).ToArray();
        var parts=new B.Part[41];
        foreach(var p in new B.Part[]{
            new(1,1,5,10,-20,50,40,15,1),new(2,1,5,20,20,20,20,20,1),
            new(3,1,5,20,40,-10,30,20,1),new(4,1,5,60,30,-30,20,15,1),
            new(8,15,9,30,40,15,0,25,2)})parts[p.Id]=p;
        var chart=new A.Chart(parts,[
            new(0,1,default,0,0,0,0),new(1,1,default,40,0,1,100),
            new(2,1,default,40,0,77,500),new(3,1,default,40,0,1,800)],
            [new(new("OJ",1200,10000),[1],[0,0,0,0,0]),new(new("JORZ",1200,30000),[2],[0,0,0,0,0])]);
        static F.Entry Sub(int slot,int rank,string mode="Level up")=>
            new(new(slot,(uint)(700+slot),rank,mode,false),[3,4,1,2],0,[],0,[]);
        var low=Sub(3,76) with{Experience=900,Return=now+600,Route=[1]};
        var input=new F.Input(now,levels,costs,chart,[1,2],0,null,null,[low],null);
        F.Row Estimate(F.Entry s)=>F.Project(input with{Crew=[s]})[0];
        var row=Estimate(low);
        Check(row.To77==now+600 && row.Incoming==100 && row.FirstXP==500 &&
            row.ToCap==now+600+68*86400L,"return EXP once, better route after R77");
        Check(Estimate(low with{Experience=null}).To77==now+600+9*43200,"unknown bar starts at zero");
        var idle=Estimate(low with{Return=0});
        Check(idle.To77==now+43200 && idle.Incoming==0,"idle last voyage is not pending");
        var unknown=Estimate(low with{Route=[]});
        Check(unknown.UnknownReturn && unknown.To77==now+600+43200,"unknown route waits without XP");
        Check(Estimate(low with{Return=now-50}).To77==now,"unclaimed report");
        var farmer=Estimate(Sub(0,144,P.Best));
        Check(farmer.First?.Label=="JORZ" && farmer.FirstXP==500 && farmer.ToCap==now+86400,
            "gil/day is not EXP/day");
        Check(Estimate(Sub(0,145)).ToCap==now && Estimate(Sub(0,144,"Off")).ToCap==null &&
            Estimate(Sub(0,0)).Problem.Length>0,"cap, off and no rank");
        Check(Estimate(Sub(0,144,"Plan · A") with{Saved=[1]}).ToCap==now+10*43200,
            "saved route is not replaced by a higher EXP route");
        var locked=Estimate(Sub(0,76,"Level up + unlock"));
        Check(locked.First?.Goal==1 && locked.Discoveries==1 && locked.To77==now+3*43200,
            "new sector becomes available only after the targeted return");
        var fleet=F.Project(input with{Strategy=P.TwoPlusTwo(now),
            Crew=[Sub(0,128,P.Best),Sub(1,127,P.Best),Sub(2,128,P.Best),Sub(3,43)]});
        Check(fleet[0].First?.Label=="JORZ" && fleet[1].Farming>0 && fleet[1].Unlocking+fleet[1].Leveling>0 &&
            fleet[2].First?.Goal==1 && fleet[3].First?.Label=="Level up" &&
            fleet[3].To77< fleet[3].ToCap && fleet.All(s=>s.ToCap!=null),"weekly 2+2, unlock lead, solo #4 and cap");

        var held=new int[41];held[8]=1;
        var stock=S.Inventory(held,new int[41],S.Flag(8),true);
        var upgrade=input with{Strategy=P.TwoPlusTwo(now),Preference=[0],Stock=stock,
            Chart=chart with{Sites=[chart.Sites[0],chart.Sites[1],new(2,1,default,78,0,1,450)]},
            Crew=[Sub(3,43),Sub(2,43)]};
        var fits=F.Project(upgrade);
        var swap=fits[1].Fits.Single();
        Check(swap.Moves.Single()==new VoyageFit(2,1,4,8) && swap.Spares?[8]==4 &&
            fits[0].Fits.Count==0 && stock.Bags[8]==1 && upgrade.Crew.All(e=>e.Parts[1]==4),
            "one loose stern cannot be fitted twice or change the source snapshot");
        var chest=stock with{Bags=new int[41],Chest=held,Room=1};
        var fourth=F.Project(upgrade with{Crew=[Sub(3,43)],Stock=chest})[0];
        Check(fourth.Fits.Single().Taken.Single()==8 && fourth.FirstXP==450 && held[8]==1 &&
            F.Project(upgrade with{Crew=[Sub(3,43)],Stock=chest with{Room=0}})[0].Fits.Count==0,
            "FC chest, capacity and projected route after upgrade");
        var strong=Sub(2,100) with{Parts=[3,8,1,2],Return=now+3600,Route=[1]};
        var spare=new int[41];spare[4]=1;
        var handoff=input with{
            Strategy=P.TwoPlusTwo(now) with{FirstPair=3},Preference=[0],Stock=new(spare,new int[41],0,false),
            Chart=chart with{Routes=[chart.Routes[0] with{Limits=[0,60,0,0,0]}]},
            Crew=[Sub(0,100),Sub(1,100) with{Parts=[3,8,1,2]},strong,Sub(3,100)]};
        var pair=F.Project(handoff);
        Check(pair[0].FirstWaitFor==2 && pair[0].FirstDeparture==now+3600 &&
            pair[0].FirstParts[1]==8,"first launch records its partner and actual build before the next shift");
        Check(pair[0].Waiting>=3600 && pair[0].Fits.First().When==now+3600 &&
            pair[0].Fits.First().Partner==2 && pair[0].Fits.First().After[1]==8 &&
            pair[2].Fits.First().After[1]==4 && pair[0].First?.Label=="OJ" &&
            pair[0].Fits.Any(f=>f.Next && f.After[1]==4),"wait for shared fit, show both sides and rotate back");
        Check(F.Project(handoff with{Stock=new(new int[41],new int[41],0,false)})[0].Fits.Count==0,
            "no invented temporary part");
        Console.WriteLine("PASS 947 · R43 refits, 2+2 shifts, unlocks, saved trips, voyage EXP, R77 and cap");
    }
}
