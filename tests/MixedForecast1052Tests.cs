using System.Runtime.CompilerServices;
using A=EquinoxCompanion.SubmarineJobOptimizer;
using B=EquinoxCompanion.SubmarineBuildSearch;
using F=EquinoxCompanion.SubmarineMilestones;
using P=EquinoxCompanion.SubmarineProgression;

internal static class MixedForecast1052Tests
{
    [ModuleInitializer] internal static void Run()
    {
        int checks=0;
        void Check(bool condition,string reason){
            if(!condition)throw new InvalidOperationException("Mixed forecast · "+reason);
            checks++;
        }
        const long now=1_800_000_000;
        // Hull 11 is fastest and the only hull that reaches the saved reward.
        // Hull 7 improves EXP without competing for one of those three copies.
        var parts=new B.Part[41];
        for(ushort id=1;id<=4;id++)parts[id]=new(id,1,5,0,0,0,0,0,1);
        parts[7]=new(7,1,5,35,0,0,0,0,1);
        parts[11]=new(11,1,5,80,0,80,0,0,1);
        var chart=new A.Chart(parts,[new(0,1,default,0,0,0,0),new(1,1,default,10,600,1,100)],
            [new(new("OJ",1200,10000),[1],[0,50,0,0,0])]);
        var levels=Enumerable.Range(0,146).Select(r=>new B.Level(r,80,100,100,0,0,0)).ToArray();
        static F.Entry Reward(int slot)=>new(new(slot,(uint)(slot+1),128,"Plan · Clay",false),
            [3,4,1,2],now+100+slot,[1],0,[1]){Loot=[new([20,50,0,0,0],[3])]};
        var level=new F.Entry(new(3,4,48,"Level up",false),[3,4,1,2],now,[1],0,[]);
        F.Entry[] crew=[Reward(0),Reward(1),Reward(2),level];
        var bags=new int[41];bags[11]=3;
        var chest=new int[41];chest[7]=1;
        var stock=new A.Stock(bags,chest,6,true);
        var data=new F.Input(now,levels,Enumerable.Repeat(1_000_000L,146).ToArray(),
            chart,[1],0,null,null,crew,stock);
        F.Row[] Preview(F.Input input)=>F.Project(input,previewUntil:now+1000);
        F.Row Fourth(F.Entry last)=>Preview(data with{Crew=[..crew.Take(3),last]})[3];
        var rows=Preview(data);
        Check(rows[3].SavedTraining && !rows[3].CustomFit && rows[3].FirstParts is [7,4,1,2] &&
            rows[3].FirstWaitFor<0 && rows[3].FirstDeparture==now,"use surplus for EXP without a wait");
        Check(rows[3].Fits.Single() is {Partner:-1,Taken:[7]} fit && fit.Selected.Daily>fit.Original.Daily,
            "one independent chest hull raises base EXP/day");
        Check(rows.Take(3).All(r=>r.CustomFit && r.First?.Label=="Plan · Clay" && r.FirstParts[0]==11),
            "all three away boats keep their reward build and saved route");
        Check(bags[11]==3 && chest[7]==1 && crew.All(e=>e.Parts[0]==3),"projected fittings are read-only");
        var early=F.Project(data,previewUntil:now+1);
        Check(early[3].FirstParts[0]==7 && early.Take(3).All(r=>r.First==null),
            "ships beyond the forecast horizon retain their claim");
        var late=Fourth(level with{Return=now+300,Boat=level.Boat with{Mode="Level up + unlock"}});
        Check(late.FirstParts[0]==7 && late.First?.Label=="Level up + unlock" && late.FirstDeparture==now+300,
            "an unlock order is still compared after the last custom departure");
        var gil=crew[2] with{Boat=crew[2].Boat with{Mode=P.Best},Loot=null,Saved=[]};
        Check(Preview(data with{Crew=[crew[0],crew[1],gil,level]})[3].FirstParts[0]==7,
            "save a qualifying hull for an away BEST order too");
        var young=gil with{Boat=gil.Boat with{Rank=76,Mode=P.OJ}};
        Check(Preview(data with{Crew=[crew[0],crew[1],young,level]})[3].FirstParts[0]==11,
            "a saved OJ order below R77 has no active gil claim");
        var together=Fourth(level with{Return=now+102});
        Check(together.FirstParts[0]==7 && together.FirstDeparture==now+102 && together.FirstWaitFor<0,
            "custom fits are applied first when a leveler returns at the same time");
        Check(Preview(data with{Stock=stock with{Room=0}})[3].Fits.Count==0,
            "no room cannot redirect the leveler to a reserved copy");
        Check(Preview(data with{Crew=[crew[0],crew[1],crew[2] with{Loot=null},level]})[3].Fits.Count==0,
            "missing custom loot data holds an independent refit");
        Check(Preview(data with{Crew=[crew[0],crew[1],crew[2] with{FixedAt=100},level]})[3].Fits.Count==0 &&
            Fourth(level with{FixedAt=77}).Fits.Count==0,"respect pinned reward and EXP builds");
        Check(Preview(data with{Crew=[level]})[0].Fits.Count==0 &&
            Preview(data with{Stock=stock with{Loose=false}})[3].Fits.Count==0,
            "no opt-in for pure leveling or fitted-only stock");
        Check(!Fourth(level with{Boat=level.Boat with{Rank=145}}).SavedTraining &&
            !Fourth(level with{Boat=level.Boat with{Mode="Off"}}).SavedTraining,
            "no independent training after cap or with voyages off");
        Check(!Preview(data with{Strategy=P.ThreePlusOne})[3].SavedTraining &&
            !F.Project(data,schedule:new(now+1000,new long[4],_=>{}))[3].SavedTraining,
            "leave FC strategy and income simulation unchanged");
        Console.WriteLine($"Mixed saved forecast 1052 · {checks} checks passed");
    }
}
