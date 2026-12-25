using System.Runtime.CompilerServices;
using EquinoxCompanion;
using A=EquinoxCompanion.SubmarineJobOptimizer;
using D=EquinoxCompanion.SubmarineDelivery;
using K=EquinoxCompanion.SubmarineKits;
using P=EquinoxCompanion.SubmarineProgression;
using W=EquinoxCompanion.WeeklySparePlan;
using X=EquinoxCompanion.SubmarineExchange;

internal static class WeeklySpare919Tests
{
    private static void Check(bool ok,string detail)
    {
        if(!ok)throw new InvalidOperationException("Weekly spare forecast · "+detail);
    }
    [ModuleInitializer] internal static void Run()
    {
        var crew=Enumerable.Range(0,4).Select(i=>new P.Boat(i,(uint)(i+10),77,"Level up",i<2)).ToArray();
        var weekly=P.TwoPlusTwo(100) with{FirstPair=3};
        var plan=P.PlanFleet(crew,weekly,145,100);
        Check(W.Hold(crew,plan,145,false)=="" && (15^weekly.Target(100))==weekly.Target(100+P.Week),"next shift");
        Check(W.Hold(crew,plan,145,true)!="" && W.Hold(crew,plan with{Settings=weekly with{ShareParts=false}},145,false)!="" &&
            W.Hold(crew,plan with{Settings=P.ThreePlusOne},145,false)!="" && W.Hold(crew[..3],plan,145,false)!="","rotation gates");
        foreach(var invalid in new[]{crew[3] with{Rank=76},crew[3] with{Rank=145},crew[3] with{Registration=0},
            crew[3] with{Mode="Off"},crew[3] with{Slot=0}})
            Check(W.Hold([..crew[..3],invalid],plan,145,false)!="","ineligible fourth sub");

        var now=DateTimeOffset.UtcNow;
        var pages=new W.Pages();
        var map=new Dictionary<uint,ushort>{{K.Hull,3},{K.Stern,4},{K.Bow,1},{K.Shark,2},{21799,8},{999,39}};
        pages.Observe("fc:a:20000",now,[K.Hull],[new(K.Hull,1,false,"Hull")]);
        pages.Observe("fc:a:20000",now.AddMinutes(-1),[K.Bow],[new(K.Bow,1,false,"Bow")]);
        pages.Observe("fc:a:20001",now,[21799,999],[new(21799,1,false,"Stern",Bound:true),new(999,1,false,"Modified")]);
        pages.Observe("fc:b:20000",now,[K.Shark],[new(K.Shark,1,false,"Bridge")]);
        pages.Observe("fc:a:20003",now,[K.Bow],null);
        var tab=pages.Read("a",true,1,map);
        Check(tab.Count==1 && tab.Expected==1 && tab.Offers[3]==1 && tab.Offers.Sum()==1,"operator tabs and FC isolation");
        var all=pages.Read("a",true,31,map);
        Check(all.Expected==5 && all.Count==2 && all.Offers[8]==2 && all.Offers.Sum()==3,"partial chest and bound alternative");
        Check(pages.Read("a",false,31,map).Offers.Sum()==0,"restock off");
        pages.Observe("fc:a:20000",now.AddSeconds(1),[],[]);
        Check(pages.Read("a",true,1,map).Offers[3]==0,"new empty page clears old stock");
        var bags=new DeliveryBagIndex();
        bags.Observe("first","bag:0",now,[K.Hull],[new(K.Hull,1,false,"Hull",Bound:true)]);
        bags.Observe("second","bag:1",now,[K.Stern],[new(K.Stern,1,false,"Stern")]);
        Check(bags.PartBags("first").Oldest==null && bags.PartBags("first").Known.Single().ItemId==K.Hull,
            "partial bags prove only presence on that operator");
        for(int i=1;i<4;i++)bags.Observe("first","bag:"+i,now,[],[]);
        Check(bags.PartBags("first").Oldest==now,"four complete inventory pages");

        var stock=new A.Stock(new int[41],new int[41],4,false){Spares=new int[41]};
        X.Option swap=new(3,[39,32,1,6],[3,8,21,26],true,100);
        W.Pair Preview(A.Stock s)=>W.Classic([swap],2,0,[3,8,1,6],[39,32,21,26],s,(_,_)=>true,false);
        var pair=Preview(stock);
        var result=W.Summarize([pair,pair],stock);
        Check(result.Missing.Order().SequenceEqual(new uint[]{K.Hull,K.Stern}) && !result.Blocked,
            "two pairs reuse one normal hull and one stern");
        Check(W.Summarize([new([1,2,3,4])],stock).Missing.Order().SequenceEqual(K.Basic.Order()),"equipment to item IDs");
        var partial=stock with{Spares=tab.Offers};
        Check(W.Summarize([Preview(partial)],partial).Missing is [K.Stern],"only the uncovered component");
        var mixed=stock with{Spares=all.Offers,Bags=new int[41]};
        mixed.Bags[3]=1;
        Check(W.Summarize([Preview(mixed)],mixed) is {Bags:[3],Chest:[8],Missing.Length:0},"bound compatible replacement");
        Check(W.Classic([],2,0,[],[],stock,(_,_)=>false,true) is {Used.Length:0,Blocked:false},"jobs only");
        var one=new W.Order("a","1",result.Missing,true);
        var two=new W.Order("b","2",[K.Stern],false);
        var queue=W.Craft([one,one,two],new Dictionary<uint,int>{{K.Hull,1}},[(K.Stern,2)],1);
        Check(queue.Count==1 && queue[K.Stern]==1,"unfinished queue, owner stock and one pool per FC");
        Check(W.Craft([one,two],new Dictionary<uint,int>(),[(K.Hull,1),(K.Stern,2)],0).Count==0,"repeat queue click");
        D.Contact Member(string id,string fc)=>new(new(id,"Member","World","DC","Region","alt",[],
            AccountId:"alt",FcMember:true,FcId:fc,GameAccountKey:"alt",ContentId:id),"p/alt","Alt");
        D.Contact[] contacts=[Member("1","a"),Member("2","b")];
        var stops=W.Stops([one,two],contacts,"9",false);
        Check(stops.Length==2 && stops[0].Items.Length==2 && stops[1].Items is [{ItemId:K.Stern,Quantity:1}] &&
            stops.All(s=>s.Kit==null && s.Items.All(i=>i.Quantity==1 && K.Basic.Contains(i.ItemId))),
            "per-recipient goals have no registration, credits or supplies");
        Check(W.Stops([one,two],contacts,"1",false) is [{Recipient:"2"}] &&
            DeliveryRoundStop.Visits(stops,true,(owner,_)=>owner=="1"?1:null) is [{Recipient:"2"}],"self and stocked visits skipped");
        bool rejected=false;
        try{W.Stops([one with{Owner="2"}],contacts,"9",false);}
        catch(InvalidOperationException){rejected=true;}
        Check(rejected,"stale FC membership");
        var relay=DeliveryRelayPlan.Build("9","8",[],stops,true,(_,_)=>0);
        Check(relay.Returns.Length==2 && relay.Stops.Single().Items.Single(i=>i.ItemId==K.Stern).Quantity==2,"relay load");
        Console.WriteLine("PASS all-FC weekly spare checks, mixed tabs, queue and operator delivery");
    }
}
