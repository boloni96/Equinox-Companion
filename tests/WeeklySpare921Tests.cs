using System.Runtime.CompilerServices;
using EquinoxCompanion;
using A=EquinoxCompanion.SubmarineJobOptimizer;
using K=EquinoxCompanion.SubmarineKits;
using P=EquinoxCompanion.SubmarineProgression;
using W=EquinoxCompanion.WeeklySparePlan;
using X=EquinoxCompanion.SubmarineExchange;

internal static class WeeklySpare921Tests
{
    private static void Check(bool ok,string reason)
    {
        if(!ok)throw new InvalidOperationException("R77 spares · "+reason);
    }

    [ModuleInitializer] internal static void Run()
    {
        const long start=1700000000;
        var weekly=P.TwoPlusTwo(start);
        P.Boat[] fleet=[new(0,1,86,P.Best,true),new(1,2,77,"Level up",false),
            new(2,3,66,P.Best,false),new(3,4,41,"Level up + unlock",false)];
        P.Rotation Plan(int week)=>P.PlanFleet(fleet,weekly,145,start+P.Week*week);
        var first=Plan(0);
        var second=Plan(1);
        Check(first.Active && first.Farmers.SetEquals([0]) && first.Unlocker==1 &&
            first.Work is {Mask:1,Single:true} && W.Hold(fleet,first,145,false)=="" &&
            first.Work.Label=="#1" && first.Order(fleet[3])=="Level up","one build and three leveling jobs");
        Check(second.Work is {Mask:2,Single:true} && second.Work.Pairs[0]==(1,0) &&
            second.Farmers.SetEquals([0]) && second.Order(fleet[1])=="Level up + unlock" &&
            weekly.WaitKey(start)!=weekly.WaitKey(start+P.Week),"keep actual farmer until both reports and exchange");
        fleet[1]=fleet[1] with{Fit=true};fleet[0]=fleet[0] with{Fit=false};
        Check(Plan(1).Farmers.SetEquals([1]) && Plan(1).Unlocker==0 &&
            Plan(2).Work!.Pairs[0]==(0,1) && fleet[0].Mode==P.Best,"following week rotates back without editing saved orders");
        foreach(var mode in new P.Choice?[]{null,weekly with{ShareParts=false},P.ThreePlusOne})
            Check(P.PlanFleet(fleet,mode,145,start).Work==null,"no exchange outside sharing mode");
        foreach(var invalid in new[]{fleet[0] with{Rank=76},fleet[0] with{Registration=0},fleet[0] with{Mode="Off"},
            fleet[0] with{Rank=145},fleet[0] with{Slot=1}})
            Check(!P.PlanFleet([invalid,..fleet[1..]],weekly,145,start).Active,"reject invalid, capped or lone partner");

        fleet=[new(0,10,128,P.Best,true),new(1,11,127,P.Best,true),new(2,12,128,P.Best,true),
            new(3,13,41,"Level up + unlock",false)];
        Check(Plan(0).Farmers.SetEquals([0,1]) && Plan(0).Order(fleet[2])=="Level up + unlock" &&
            Plan(0).Order(fleet[3])=="Level up" && Plan(1).Farmers.SetEquals([0,2]) && Plan(1).Unlocker==1,
            "three ready, fourth training, one unlocker follows the non-farmer");
        fleet[2]=fleet[2] with{Fit=false};
        Check(Plan(1).Work!.Pairs[0]==(2,1) && Plan(1).Farmers.SetEquals([0,1]),"swap one pair while the other farmer works");
        for(int ready=1;ready<8;ready++){
            fleet=fleet.Select(b=>b with{Fit=(ready&(1<<b.Slot))!=0}).ToArray();
            for(int w=0;w<6;w++){
                var rotation=Plan(w);
                var (g,l)=rotation.Work!.Pairs.Single();
                Check(g!=l && g<3 && l<3 && rotation.Farmers.Count==Math.Min(2,fleet.Count(b=>b.Fit)) &&
                    rotation.Farmers.All(i=>fleet[i].Fit) && (fleet[g].Fit || fleet[l].Fit) &&
                    rotation.Order(fleet[3])=="Level up","mixed ranks stay independent of slot order");
            }
        }

        ushort[] starter=[3,4,1,6];
        var target=P.GilKit();
        var once=X.Encode(new(P.Start,target,true));
        Check(X.Decode(once) is {Once:true} && X.Decode(X.Encode(new(P.Start,target))) is {Once:false} &&
            X.Decode(once+"/once")==null,"one-time and pinned refits round trip independently");
        Check(W.Released(starter,target).SequenceEqual(starter) && W.Released([3,4,1,2],target).Length==4 &&
            W.Released([31,4,21,6],[31,4,25,34]) is [6] && W.Released([],target).Length==0,
            "only actual normal removals become temporary spares");
        var bags=new int[41];
        foreach(var id in W.Released(starter,target))bags[id]=1;
        var stock=new A.Stock(bags,new int[41],4,false){Spares=new int[41]};
        var option=new X.Option(15,target,starter,false,0);
        var swap=W.Classic([option],1,0,starter,target,stock,(_,_)=>true,false);
        var summary=W.Summarize([swap,swap],stock);
        Check(!summary.Blocked && summary.Missing.Length==0 && summary.Bags.Order().SequenceEqual(starter.Order()),
            "one returned SSSU covers repeated swaps with the same four slots");
        bags[4]=0;
        var gap=W.Classic([option],1,0,starter,target,stock,(_,_)=>true,false);
        Check(W.Summarize([gap,gap],stock).Missing is [K.Stern],"one missing stern for two swaps in a single FC");
        Check(W.ForUpgrade(1,1,0,1,1)==(1,0) && W.ForUpgrade(2,0,1,0,2)==(2,1) &&
            W.ForUpgrade(1,1,0,2,1)==(0,0) && W.ForUpgrade(1,0,2,0,1)==(0,0),
            "queued and tradeable stock cannot also fund frames");
        var recipe=new FrameRecipe(K.Stern,26511,30000);
        var reserve=new FrameReserve([K.Stern],new(){{K.Stern,2}});
        foreach(bool recycle in new[]{false,true}){
            var held=WorkshopFrames.Allocate([new(recipe,3)],[new(0,K.Stern,4)],recycle,false,reserve);
            Check(held.Trades is [{Quantity:1,Bound:false,KeepPlain:3}] && held.Missing is [{Quantity:2}] &&
                !WorkshopFrames.Isolated(held.Trades[0],3,0) && WorkshopFrames.Isolated(held.Trades[0],4,0),
                "retain local and two delivery parts at the supplier");
            var bound=WorkshopFrames.Allocate([new(recipe,2)],[new(0,K.Stern,2),new(1,K.Stern,1,true)],recycle,false,reserve);
            Check(bound.Trades.Length==0 && bound.Pulls.Length==0,"one bound FC spare plus two outgoing copies");
            var mixed=WorkshopFrames.Allocate([new(recipe,2)],[new(0,K.Stern,2),new(0,K.Stern,2,true)],recycle,false,reserve);
            Check(mixed.Trades is [{Bound:true,KeepBound:1}] && mixed.Park[K.Stern]==2,
                "park all plain copies when using surplus bound parts");
        }
        Console.WriteLine("PASS R77 upgrade spares, 1+1 rotation, unlock duty and protected frame exchanges");
    }
}
