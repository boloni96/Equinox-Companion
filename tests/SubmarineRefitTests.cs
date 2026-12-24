using System.Runtime.CompilerServices;
using EquinoxCompanion;
using P=EquinoxCompanion.SubmarineProgression;
using X=EquinoxCompanion.SubmarineExchange;

internal static class SubmarineRefitTests
{
    private static void Check(bool ok,string reason){if(!ok)throw new Exception(reason);}

    [ModuleInitializer]
    internal static void CheckRefits()
    {
        ushort[] old=[3,8,1,6], working=[39,32,21,26];
        var gil=P.GilKit();var market=P.MarketKit();
        var truth=new P.Boat(3,222,94,"Level up + unlock",false);
        P.BuildCheck Grade(ushort[] parts)=>parts.SequenceEqual(old)?new("Retr +11",true):new("");
        Check(X.Upgrade(truth,old,null,true,Grade)!.SequenceEqual(gil) &&
            X.Upgrade(truth with{Rank=76},old,null,true,Grade)==null &&
            X.Upgrade(truth with{Rank=77},old,null,false,Grade)!.SequenceEqual(gil),
            "Check the new rank after receiving voyage XP, including the first R77 departure");
        Check(X.Upgrade(truth,working,null,true,Grade)==null && X.Upgrade(truth,gil,null,true,Grade)==null &&
            X.Upgrade(truth,old,null,true,_=>new("Verify build"))==null &&
            X.Upgrade(truth with{Mode="Off"},old,null,true,Grade)==null &&
            X.Upgrade(truth with{Mode="Plan · Loot"},old,null,false,Grade)==null,
            "Keep a working build, unverified data, disabled subs and unrelated plans untouched");

        X.Target selected=new(145,market);
        var saved=X.Decode(X.Encode(selected));
        Check(saved is {Rank:145} && saved.Parts.SequenceEqual(market) &&
            X.Decode("Off")==null && X.Decode("Preset · Fit 77/31/24/25/0")==null &&
            X.TargetKey("1",truth)!=X.TargetKey("2",truth) &&
            X.TargetKey("1",truth)!=X.TargetKey("1",truth with{Registration=223}) &&
            X.TargetKey("1",truth)!=X.TargetKey("1",truth with{Slot=0}),"FC, registration, slot and exact part IDs");
        Check(X.Upgrade(truth,old,saved,true,Grade)==null &&
            X.Upgrade(truth with{Rank=145},gil,saved,false,Grade)!.SequenceEqual(market) &&
            X.Upgrade(truth with{Rank=145},market,saved,true,Grade)==null &&
            X.Upgrade(truth with{Rank=145,Mode="Off"},gil,saved,true,Grade)==null,
            "An assigned R145 build waits its turn and will not re-equip identical parts");

        // The first slot is too heavy until the second slot is replaced.
        var moves=X.RefitMoves(3,old,gil,p=>p[0]!=31 || p[1]==24);
        Check(moves.Length==4 && moves[0].Part==1 && X.RefitMoves(3,gil,market,_=>true).Length==3 &&
            X.RefitMoves(3,old,gil,p=>p.SequenceEqual(gil)).Length==0 &&
            X.RefitMoves(3,old,[31,25,24,34],_=>true).Length==0,
            "Find safe intermediate fits, reuse matching parts and never begin an impossible upgrade");
        var held=gil.Concat(old).ToDictionary(id=>id,id=>gil.Contains(id)?1:0);
        VoyageExchange plan=new(100,3,-1,222,0,"Truth","",old,[],moves,new(held),true);
        var live=old.ToArray();
        int Stock(ushort id)=>held[id];
        for(int i=0;i<moves.Length;i++){
            Check(X.Stage(plan,live,[],Stock)==i,"Resume at each verified component");
            var m=moves[i];live[m.Part]=m.To;
            Check(X.Stage(plan,live,[],Stock)==-1,"Wait until both inventory changes are confirmed");
            held[m.To]--;held[m.From]++;
        }
        Check(X.Stage(plan,live,[],Stock)==4 && live.SequenceEqual(gil) && old.All(id=>held[id]==1),
            "All replaced components return to bags");
        Check(X.Stage(plan with{Moves=[moves[0] with{Slot=2}]},old,[],_=>1)==-1 &&
            X.Stage(plan with{Stock=new(){{3,0}}},old,[],_=>0)==-1,"Reject a wrong slot and partial stock");
        ushort[] almost=[31,24,25,6];
        var last=X.RefitMoves(3,almost,gil,_=>true);
        var one=plan with{ReceiverParts=almost,Moves=last,Stock=new(){{6,0},{34,1}}};
        Check(last.Length==1 && X.Stage(one,almost,[],id=>id==34?1:0)==0 &&
            X.Stage(one,gil,[],id=>id==6?1:0)==1,"A single missing part can complete the build");

        ChestStack Bag(uint item)=>new(0,0,item,item==0?0:1,false,1);
        ChestStack Page(uint page,uint item)=>new(page,0,item,1,false,1);
        uint[] set=[1001,1002,1003,1004];
        ChestStack[] bags=[Bag(1001),Bag(0),Bag(0),Bag(0),Bag(0),Bag(0),Bag(0),Bag(0)];
        ChestStack[] split=[Page(20000,1002),Page(20002,1003),Page(20004,1004)];
        var goals=X.RefitGoals([set,set],bags,split);
        Check(goals.Count==3 && !goals.ContainsKey(1001) && goals.Values.All(v=>v==1),
            "Two subs sharing one set across bags and three chest tabs withdraw exactly one kit");
        Check(X.RefitGoals([set],bags,split[..2]).Count==0 && X.RefitGoals([set],bags[..3],split).Count==0 &&
            X.RefitGoals([set],set.Select(Bag).ToArray(),[]).Count==0,
            "No partial withdrawal when stock or space is short, no withdrawal with full bag kit");
        var both=X.RefitGoals([set,set],bags,[..split,..split,Page(20001,1001)]);
        Check(both.Count==4 && both.Values.All(v=>v==2),"Absolute bag goals cover two complete kits");
        var shorter=X.RefitGoals([set,[1002,1003]],bags,split[..2]);
        Check(shorter.Count==2 && shorter[1002]==1 && shorter[1003]==1,"Incomplete set cannot reserve a later sub's parts");
    }
}
