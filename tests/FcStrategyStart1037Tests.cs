using System.Runtime.CompilerServices;
using P=EquinoxCompanion.SubmarineProgression;
using B=EquinoxCompanion.FcStrategyBatch;
using L=EquinoxCompanion.SubmarineLevelKits;
using W=EquinoxCompanion.WeeklySparePlan;

internal static class FcStrategyStart1037Tests
{
    [ModuleInitializer] internal static void Run()
    {
        const long start=1800000000;
        int checks=0;
        void Check(bool ok,string why)
        {
            if(!ok)throw new InvalidOperationException("2+2 week one · "+why);
            checks++;
        }
        P.Boat Ship(int slot,int rank,long? xp,bool fit=true)=>
            new(slot,(uint)(slot+10),rank,"Level up",fit){Experience=xp};
        P.Choice Choose(P.Boat[] ships)=>P.SelectStrategy(null,2,start,ships)!.Value;
        P.Rotation Plan(P.Boat[] ships,P.Choice choice,int week=0)=>P.PlanFleet(ships,choice,145,start+week*P.Week);
        P.Boat[] bay=[Ship(0,128,513),Ship(1,128,829),Ship(2,129,0),Ship(3,48,999999,false)];
        var initial=Choose(bay);
        Check(initial.FirstPair==6 && initial.BestGil && initial.OneUnlocker &&
            initial.WeeklyFrom==start && P.Decode(P.Encode(initial))==initial,
            "R129 and the R128 with more EXP start on gil, independent of the lowest rank's EXP");
        Check(Choose(bay.Reverse().ToArray())==initial &&
            P.SelectStrategy(P.ThreePlusOne,2,start,bay)==initial,"roster order and previous strategy");
        var flip=bay.ToArray();
        flip[0]=flip[0] with{Experience=900};
        Check(Choose(flip).FirstPair==5 && P.SelectStrategy(initial,2,start+P.Week,flip)==initial &&
            Plan(flip,initial).Farmers.SetEquals([1,2]),"new EXP breaks ties only at selection");
        flip[0]=flip[0] with{Experience=829};
        Check(Choose(flip).FirstPair==5 && Choose(flip.Select(b=>b with{Experience=null}).ToArray()).FirstPair==5,
            "equal or unavailable EXP uses the lower workshop slot");
        Check(Choose([bay[0] with{Experience=null},bay[1] with{Experience=0},bay[2],bay[3]]).FirstPair==6,
            "a confirmed EXP reading takes priority over an unknown reading at the same rank");
        Check(Choose(bay[..3]).FirstPair==0 && Choose([bay[0],bay[0],bay[2],bay[3]]).FirstPair==0 &&
            Choose([bay[0],bay[1],bay[2],bay[3] with{Registration=0}]).FirstPair==0,
            "do not invent pair assignments from missing or duplicate slots");
        var opening=Plan(bay,initial);
        Check(opening.Work?.Mask==6 && opening.Farmers.SetEquals([1,2]) &&
            opening.Order(bay[0])=="Level up + unlock" && opening.Order(bay[3])=="Level up",
            "three mature boats start with the preferred pair and two leveling jobs");
        Check(P.JobShift(bay,initial,145,start)?.Mask==6 &&
            P.NextShift(bay,opening,145,start).Farmers.SetEquals(Plan(bay,initial,1).Farmers),
            "automatic part jobs and the next-week forecast agree with departure");
        foreach(bool share in new[]{true,false}){
            var choice=initial with{ShareParts=share};
            var weeks=Enumerable.Range(0,3).Select(i=>Plan(bay,choice,i)).ToArray();
            Check(weeks[0].Farmers.SetEquals([1,2]) && weeks.All(w=>w.Farmers.Count==2 && !w.Farmers.Contains(3)) &&
                Enumerable.Range(0,3).All(i=>weeks.Count(w=>w.Farmers.Contains(i))==2),
                "three-way weekly rotation keeps the R48 leveling");
        }
        var crew=bay.ToArray();
        crew[3]=Ship(3,117,1000);
        var kits=new[]{P.GilKit(),P.GilKit(),L.Balanced(),L.Balanced()};
        Check(W.MixedChoice(initial,crew,kits,145,start)==initial &&
            L.Anchor(initial,crew,145,L.ByJob(),i=>kits[i],start)==initial,
            "workshop and auto parts keep the starting pair even when other boats currently wear gil kits");
        foreach(int mask in new[]{3,5,6,9,10,12}){
            foreach(bool share in new[]{true,false}){
                var manual=initial with{FirstPair=mask,ShareParts=share};
                var weeks=Enumerable.Range(0,3).Select(i=>Plan(crew,manual,i)).ToArray();
                Check(P.Decode(P.Encode(manual))==manual &&
                    weeks.Select(w=>w.Farmers.Sum(i=>1<<i)).SequenceEqual(new[]{mask,15^mask,mask}) &&
                    weeks.All(w=>crew.Count(b=>P.Leveling(w.Order(b)))==2) &&
                    weeks.All(w=>share?w.Work?.Mask==w.Farmers.Sum(i=>1<<i):w.Work==null),
                    "all six manual pairs rotate at the boundary with or without part sharing");
            }
            foreach(int ready in new[]{3,5,6,9,10,12}){
                var ships=crew.Select(b=>b with{Fit=(ready&(1<<b.Slot))!=0}).ToArray();
                var rotation=Plan(ships,initial with{FirstPair=mask});
                Check(rotation.Farmers.Sum(i=>1<<i)==ready && rotation.Work is {} shift && shift.Mask==mask &&
                    shift.Pairs.All(p=>ships[p.Receiver].Fit || ships[p.Donor].Fit) &&
                    P.AfterSharing(ships,rotation).Farmers.Sum(i=>1<<i)==mask,
                    "pair a receiver with a qualified donor and wait for successful refits");
            }
        }
        var capped=crew.ToArray();
        capped[0]=capped[0] with{Rank=145};
        Check(Enumerable.Range(0,3).All(i=>Plan(capped,initial,i).Farmers.Contains(0)),
            "eligible capped boats keep farming");
        Check(!Plan([bay[0],bay[1],bay[2],bay[3] with{Mode="Off"}],initial).Active,
            "an Off boat still prevents a forced 2+2 split");
        var batch=B.Resolve(null,"Off",B.Edit.Automatic,start,bay,false);
        var existing=initial with{FirstPair=3,WeeklyFrom=start-P.Week,BestGil=false};
        var rerank=new B.Edit(0,0,0,0,0,0){ReorderWeekly=true};
        Check(batch.Choice==initial && B.Resolve(existing,"Off",B.Edit.Automatic,start,bay,false).Choice?.FirstPair==3,
            "bulk activation ranks each fleet and respects an existing pair");
        Check(B.Resolve(existing,"Off",rerank,start,bay,false).Choice==(existing with{FirstPair=6}) &&
            B.Resolve(existing,"Off",rerank,start,bay,true).Choice==existing &&
            B.Resolve(existing,"Off",rerank,start,bay[..3],false).Choice==existing,
            "explicit bulk reranking preserves the clock and skips busy and incomplete FCs");
        Console.WriteLine($"FC starting pairs 1037 · {checks} checks passed");
    }
}
