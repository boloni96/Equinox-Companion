using System.Runtime.CompilerServices;
using EquinoxCompanion;
using P=EquinoxCompanion.SubmarineProgression;
using L=EquinoxCompanion.SubmarineLevelKits;
using B=EquinoxCompanion.FcStrategyBatch;

internal static class FcStrategyBatchTests
{
    [ModuleInitializer] internal static void Run()
    {
        int checks=0;
        void Expect(bool ok,string label)
        {
            if(!ok)throw new InvalidOperationException("FC bulk actions · "+label);
            checks++;
        }
        const long now=1800000000;
        var current=P.TwoPlusTwo(now-2*P.Week) with{FirstPair=3,BestGil=false,OneUnlocker=false};
        var crew=Enumerable.Range(0,4).Select(i=>new P.Boat(i,(uint)(55+i),90,P.Best,i<2)).ToArray();
        var manual=L.Encode(L.ReuseBridge());
        var auto=B.Edit.Automatic;
        var levelOnly=new B.Edit(0,0,0,0,B.Set.Automatic,0);
        B.Result Resolve(P.Choice? saved,B.Edit action,bool locked=false)=>
            B.Resolve(saved,manual,action,now,crew,locked);
        var edit=Resolve(current,levelOnly);
        Expect(edit.Choice==current && L.Automatic(L.Decode(edit.Parts)),"change only the parts");
        var before=Resolve(current,auto);
        Expect(before.Choice==(current with{BestGil=true,OneUnlocker=true}) &&
            before.Choice.Value.WeeklyFrom==current.WeeklyFrom,"keep weekly clock and original pair");
        var ready=Resolve(null,auto);
        Expect(ready.Choice==(P.TwoPlusTwo(now) with{FirstPair=3}) && !P.PlanFleet(crew[..2],ready.Choice,145,now).Active &&
            P.PlanFleet(crew,ready.Choice,145,now).Active,"new strategy activates when ready");
        Expect(Resolve(null,levelOnly).Reason!="" && Resolve(P.ThreePlusOne,levelOnly).Reason!="" &&
            Resolve(current with{ShareParts=false},levelOnly).Reason!="" && Resolve(current,auto,true).Reason!="",
            "unrelated modes, loans and exchanges skipped");
        var fallBack=Resolve(current,new(B.Mode.Three,0,0,0,0,3));
        Expect(fallBack.Choice is {Weekly:false,Slot:1,Registration:56,BestGil:false} &&
            fallBack.Parts==manual,"3+1 binds the selected registration");
        Expect(Resolve(current,new(B.Mode.Three,0,0,0,0,4)).Reason!="","ineligible preferred farmer");
        var off=Resolve(current,new(B.Mode.Off,0,0,0,0,0));
        Expect(off.Choice==null && off.Parts==manual,"disable only the strategy");
        foreach(var set in new[]{B.Set.Csuu,B.Set.Csuw,B.Set.Sssu,B.Set.Original,B.Set.Normal}){
            var choice=B.Resolve(current,"unused",levelOnly with{Parts=set},now,crew,false);
            Expect(choice.Reason=="" && (set==B.Set.Original?choice.Parts=="Off":L.Decode(choice.Parts)!=null),"normal preset "+set);
        }
        var orders=new Dictionary<string,string>{
            ["1/Hope"]=P.Best,["2/Trust"]="Off",[P.Key("1")]=P.Encode(current),[L.Key("1")]=manual,
            [P.Key("3")]=P.Encode(P.ThreePlusOne)};
        Expect(B.Apply(orders,[("1",before),("1",before),("2",ready),("0",ready),("3",Resolve(current,auto,true))])==2 &&
            orders.Count==7 && orders["1/Hope"]==P.Best && orders["2/Trust"]=="Off" &&
            P.Decode(orders[P.Key("1")])==before.Choice && P.Decode(orders[P.Key("3")])==P.ThreePlusOne,
            "one edit per selected FC, saved voyages and untouched rows unchanged");
        Expect(B.Apply(orders,[("1",before),("2",ready)])==0,"second apply is a no-op");
        string automatic=L.Encode(L.ByJob());
        var balance=new B.Edit{GilPriority=B.Toggle.Off};
        var local=B.Resolve(current,automatic,balance,now,crew,false);
        Expect(local.Reason=="" && local.GilPriorityChange==false && local.Choice==current && local.Parts==automatic,
            "priority-only edit keeps weekly date, paired strategy and leveling mode");
        var snapshot=new Dictionary<string,string>{[P.Key("1")]=P.Encode(current),[L.Key("1")]=automatic};
        Expect(B.Apply(snapshot,[("1",local)])==0 && snapshot.Count==2 &&
            snapshot[P.Key("1")]==P.Encode(current) && snapshot[L.Key("1")]==automatic,"local priority leaves paired orders untouched");
        Expect(B.Resolve(current,automatic,balance,now,crew,false,false).Reason!="" &&
            B.Resolve(current,automatic,balance with{GilPriority=B.Toggle.On},now,crew,false,false).GilPriorityChange==true,
            "balanced persists and gil priority can be restored");
        Expect(B.Resolve(current,automatic,balance,now,crew,true).Reason!="" &&
            B.Resolve(current with{ShareParts=false},automatic,balance,now,crew,false).Reason!="" &&
            Resolve(current,balance).Reason!="" && Resolve(P.ThreePlusOne,balance).Reason!="",
            "priority skips busy, non-sharing, manual and non-weekly fleets");
        Expect(B.Resolve(null,"Off",auto with{GilPriority=B.Toggle.Off},now,crew,false).GilPriorityChange==false &&
            B.Resolve(current,automatic,auto,now,crew,false,false).GilPriorityChange==null,
            "bulk activation honors explicit choice and leaves existing opt-outs intact");
        Console.WriteLine($"PASS Companion · {checks} FC bulk action groups");
    }
}
