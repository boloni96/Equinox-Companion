using EquinoxCompanion;
using System.Runtime.CompilerServices;
using A=EquinoxCompanion.SubmarineJobOptimizer;
using B=EquinoxCompanion.SubmarineBuildSearch;
using F=EquinoxCompanion.SubmarineMilestones;

internal static class FleetRecovery1049Tests
{
    [ModuleInitializer]
    internal static void Run()
    {
        int checks=0;
        void Check(bool value,string name)
        {
            if(!value)throw new InvalidOperationException("Fleet recovery · "+name);
            checks++;
        }

        var start=DateTimeOffset.UnixEpoch.AddHours(1);
        var home=new FleetReturnRetry();
        home.RememberSource(7);
        home.RememberSource(8);
        var now=start;
        foreach(var delay in new[]{10,30,90,300,300})
        {
            home.Defer(now);
            Check(home.RetryAt==now.AddSeconds(delay),"bounded return delay");
            Check(!home.Allowed(7,3,true,true,true,false,home.RetryAt.AddTicks(-1)),"no early return");
            now=home.RetryAt;
            Check(home.Allowed(7,3,true,true,true,false,now),"retry from the last operator");
        }
        Check(home.Allowed(0,3,false,true,true,false,now),"verified title-screen return");
        Check(home.Allowed(3,3,true,true,true,false,now),"late arrival at the origin");
        Check(!home.Allowed(7,0,true,true,true,false,now),"missing original identity");
        Check(!home.Allowed(8,3,true,true,true,false,now),"unexpected character");
        Check(!home.Allowed(0,3,true,true,true,false,now),"loading screen");
        Check(!home.Allowed(7,3,true,false,true,false,now),"changed roster");
        Check(!home.Allowed(0,3,false,true,false,false,now),"unverified login");
        Check(!home.Allowed(7,3,true,true,true,true,now),"pending dialogue");
        Check(FleetReturnRetry.CanRetryCraft(0,3,3,1,1,false,false),"original crafter");
        Check(!FleetReturnRetry.CanRetryCraft(1,3,3,1,1,false,false),"bounded craft retry");
        Check(!FleetReturnRetry.CanRetryCraft(0,3,4,1,1,false,false),"different crafter");
        Check(!FleetReturnRetry.CanRetryCraft(0,3,3,1,2,false,false),"different world");
        Check(!FleetReturnRetry.CanRetryCraft(0,3,3,1,1,true,false),"explicit cancellation");
        Check(!FleetReturnRetry.CanRetryCraft(0,3,3,1,1,false,true),"another walk took over");
        Check(!GatheringHandoff.CanRestore(3,7,false,false,false),"GBR never resumes on operator");
        Check(!GatheringHandoff.CanRestore(3,3,false,false,true),"GBR waits for tour");
        Check(GatheringHandoff.CanRestore(3,3,false,false,false),"GBR on original login");

        var sources=new HousingShardApproach();
        Check(!sources.Stalled(1,45,start) && sources.Source==1,"pin initial shard");
        Check(!sources.Stalled(1,47,start.AddSeconds(15)) && sources.Source==1,"bend in street");
        Check(!sources.Stalled(1,41,start.AddSeconds(28)),"moving toward the original target");
        Check(!sources.Stalled(1,41,start.AddSeconds(57)),"grace after progress");
        Check(sources.Stalled(1,41,start.AddSeconds(58)),"stationary for thirty seconds");
        Check(!sources.Reject(1,true,false) && sources.Source==1,"pinned user interaction");
        Check(!sources.Reject(1,false,true) && sources.Source==1,"never replay a submitted teleport");
        Check(sources.Reject(1,false,false) && sources.Source==null && sources.Tried(1),"release stalled source");
        Check(!sources.Stalled(2,38,start.AddSeconds(59)) && sources.Source==2,"fresh alternative");
        sources.RetryInteraction(start.AddSeconds(83));
        Check(!sources.Stalled(2,39,start.AddSeconds(95)),"closer interaction gets time");
        Check(!sources.Reject(1,false,false),"failed source cannot be selected twice");
        Check(sources.Reject(2,false,false) && !sources.Reject(3,false,false),"bounded alternatives");

        var levels=Enumerable.Range(0,101).Select(r=>new B.Level(r,40,0,0,0,0,0)).ToArray();
        var parts=new B.Part[41];
        foreach(ushort id in new ushort[]{1,2,3,4,8,12})
            parts[id]=new(id,1,5,20,40,id==12?120:id==8?60:0,30,20,1);
        var chart=new A.Chart(parts,[new(0,1,default,0,0,0,0),new(1,1,default,40,0,1,100)],[]);
        static F.Entry Custom(int slot)=>new(new(slot,(uint)(700+slot),100,"Plan · A",false),
            [3,4,1,2],0,[],0,[1]){Loot=[new([50,100,10,20,30],[2,3])]};
        var stock=new A.Stock(new int[41],new int[41],4,true);
        stock.Chest[8]=1;
        var extra=new int[41];extra[12]=1;
        var plan=new F.Input(1000,levels,Enumerable.Repeat(1000L,101).ToArray(),chart,[1],0,null,null,[Custom(0)],stock)
            {Holders=[new("Other",extra)]};
        var projected=F.Project(plan)[0];
        Check(projected.CustomFit && projected.FirstParts[1]==8 && projected.First?.Label=="Plan · A" &&
            projected.Fits.Single().Taken.SequenceEqual(new ushort[]{8}),"Off forecasts an accessible chest fit at cap");
        Check(projected.Alternative is {Name:"Other"} alt && alt.Parts[1]==12 && alt.Needed.Single()==12,
            "a better build in another bag stays advisory");
        Check(stock.Chest[8]==1 && extra[12]==1,"forecast leaves input unchanged");
        var protectedBags=new int[41];protectedBags[8]=1;
        var local=stock with{Bags=protectedBags,LocalSpares=SubmarineJobSpares.Flag(8)};
        Check(F.Project(plan with{Stock=local})[0].Fits.Single().Taken.SequenceEqual(new ushort[]{8}),
            "the protected local spare is not used instead of an available chest copy");
        Check(F.Project(plan with{Crew=[Custom(0),Custom(1)]}).Count(r=>r.Alternative!=null)==1,
            "one member copy is suggested only once");
        Check(F.Project(plan with{Stock=stock with{Room=0}})[0] is {Alternative:null,Fits.Count:0},
            "no room for transfer or pickup");
        Check(!F.Project(plan with{Crew=[Custom(0) with{FixedAt=100}]})[0].CustomFit,
            "a pinned build cannot be overridden");
        Check(!F.Project(plan with{Open=[]})[0].CustomFit,"no swap on an unavailable plan");
        var equal=new int[41];equal[8]=1;
        Check(F.Project(plan with{Holders=[new("Equal",equal)]})[0].Alternative==null,
            "no handoff for a build already available");

        var donor=Custom(1) with{Parts=[3,12,1,2],Return=1120,Route=[1],
            Loot=[new([0,1,10,20,30],[2])]};
        F.Row[] Pair(F.Entry partner)=>F.Project(plan with{Crew=[Custom(0),partner]});
        var ready=Pair(donor);
        var vessel=new A.Vessel(0,levels[100],[3,4,1,2]);
        var loan=new A.Vessel(1,levels[100],[3,12,1,2]);
        var lend=new A.Request(chart,loan,loan,stock,false,false){SoloOrder="Plan · A",Custom=donor.Loot};
        var seek=new A.Request(chart,vessel,vessel,stock,false,false){
            SoloOrder="Plan · A",Custom=Custom(0).Loot,Partners=[lend]};
        Check(A.Shopping([seek],1,stock).SequenceEqual(new ushort[]{8}),
            "one chest replacement for the returning donor");
        var held=new int[41];held[8]=1;
        var bagStock=stock with{Bags=held,Chest=new int[41]};
        var pairResult=A.CustomDeparture(seek with{Items=bagStock},[lend],3);
        Check(pairResult.WaitSlot<0 && pairResult.Result.Pick is {Linked:true} change &&
            change.Gil.Parts[1]==8 && change.Level.Parts[1]==12 && change.Withdraw.Length==0,
            "recheck with the chest copy now in bags uses the same donor fit");
        Check(ready[0].FirstWaitFor==1 && ready[0].Waiting==120 && ready[0].FirstDeparture==1120 &&
            ready[0].FirstParts[1]==12 && ready[0].Alternative==null,
            "only a stronger shared build warrants waiting and an equal member copy is unnecessary");
        Check(ready[1].FirstDeparture==1120 && ready[1].FirstParts[1]==8 && ready[1].Incoming==100 &&
            ready[1].Fits.Single().Partner==0 && ready[0].Fits.Single().Partner==1,
            "both boats launch with the projected swap and one inbound EXP credit");
        var immediate=Pair(donor with{Return=0});
        Check(immediate[0].FirstDeparture==1000 && immediate[0].FirstWaitFor<0 && immediate[0].FirstParts[1]==12,
            "swap without waiting when both are home");
        var same=Pair(donor with{Parts=[3,8,1,2]});
        Check(same[0].FirstDeparture==1000 && same[0].FirstParts[1]==8 && same[0].FirstWaitFor<0,
            "do not wait for an identical spare in the chest");
        var protectedDonor=Pair(donor with{Loot=Custom(1).Loot});
        Check(protectedDonor[0].FirstDeparture==1000 && protectedDonor[0].FirstParts[1]==8 &&
            protectedDonor[1].FirstParts[1]==12,"preserve the donor's loot pools");
        Check(Pair(donor with{FixedAt=100})[0].FirstWaitFor<0,"a pinned donor is not available");
        Check(Pair(donor with{Return=-1})[0].FirstWaitFor<0,"unknown returns do not cause an indefinite hold");
        var exp=Pair(donor with{Boat=donor.Boat with{Mode="Level up"},Loot=null});
        Check(exp[0].FirstWaitFor==1 && exp[1].FirstParts[1]==8 && exp[1].First?.Label=="Level up",
            "an EXP partner can swap when daily progress is preserved");
        Console.WriteLine($"Fleet recovery 1049 · {checks} checks passed");
    }
}
