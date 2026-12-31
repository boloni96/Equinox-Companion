using System.Runtime.CompilerServices;
using EquinoxCompanion;
using C=EquinoxCompanion.SubmarinePartCopies;
using K=EquinoxCompanion.SubmarineKits;
using V=EquinoxCompanion.SubmarinePartVisits;
using W=EquinoxCompanion.WeeklySparePlan;
using X=EquinoxCompanion.SubmarineExchange;

internal static class SubmarinePartCopies1038Tests
{
    [ModuleInitializer] internal static void Run()
    {
        int checks=0;
        void Check(bool ok,string why)
        {
            if(!ok)throw new InvalidOperationException("Bound components · "+why);
            checks++;
        }

        const uint hull=K.Hull;
        var plain=new ChestStack(0,3,hull,1,false,1);
        var used=plain with{Container=2,Slot=5,CanDeposit=false};
        var empty=new ChestStack(1,9,0,0,false,0);
        var first=plain with{Container=20000};
        var last=used with{Container=20004};
        var both=new[]{plain,used};
        var tip=new C.Tip(hull,50,5,true,false);
        Check(C.Mixed(both,hull) && !C.Mixed([used,used],hull) && !C.Mixed([plain,last],hull),
            "compare only the same item in personal bags");
        foreach(var copies in new[]{both,both.Reverse().ToArray()}){
            Check(C.BoundTip(hull,default,tip,copies) && !C.BoundTip(hull,default,new(hull,48,3,true,true),copies),
                "a live matching bag and slot outrank bag order and stale labels");
            Check(!C.BoundTip(hull,tip,tip,copies) && !C.BoundTip(hull,default,tip with{Shown=false},copies) &&
                !C.BoundTip(hull,default,tip with{Item=K.Bow},copies) &&
                !C.BoundTip(hull,default,tip with{Index=2},copies),"reject stale, wrong item or moved tooltip");
            Check(C.BoundTip(hull,default,new(hull,hull,0,true,true),copies) &&
                !C.BoundTip(hull,default,new(hull,hull,0,false,true),copies) &&
                !C.BoundTip(hull,default,new(hull,hull,0,true,false),copies),"fresh binding header for the item");
        }
        Check(C.PreferVisit([hull],[plain,empty],id=>id==hull) &&
            !C.PreferVisit([hull],[plain,used,empty],_=>true) &&
            !C.PreferVisit([hull],[plain,empty],_=>false) && !C.PreferVisit([hull],[plain],_=>true),
            "use known stock, skip unnecessary visits and honor room");
        Check(C.PreferVisit([hull,hull],[plain,used,empty],_=>true),"two assignments may need a second bound copy");
        foreach(var stock in new[]{new[]{first,last},new[]{last,first}}){
            var goals=X.RefitGoals([[hull]],[plain,empty],stock);
            Check(goals.GetValueOrDefault(hull)==2 && C.Sources(goals,stock,[plain,empty]).SequenceEqual([last]),
                "a bound hull on the last tab outranks either tradable copy");
            Check(X.RefitGoals([[hull]],[plain,used,empty],stock).Count==0 &&
                X.RefitGoals([[hull]],[plain],stock).Count==0,"no extra pickups without need or room");
            Check(X.RefitGoals([[hull,K.Bow]],[plain,empty],stock).Count==0,"incomplete kits do not trigger partial pickups");
            var two=X.RefitGoals([[hull],[hull]],[plain,empty],stock);
            Check(two[hull]==2 && C.Sources(two,stock,[plain,empty]).Single()==last,
                "one mandatory pickup also covers the preference");
            var bag=new[]{plain,empty,empty with{Slot=8}};
            var twoBound=stock.Append(last with{Slot=7}).ToArray();
            var extra=X.RefitGoals([[hull],[hull]],bag,twoBound);
            Check(extra[hull]==3 && C.Sources(extra,twoBound,bag).Count(s=>!s.CanDeposit)==2,
                "two bound copies cover exactly two fits");
        }
        var kit=K.RegistrationGoals(3);
        var credit=new ChestStack(20000,1,K.Credit,10,false,999);
        ChestStack[] ready=[plain,plain with{Slot=4,Item=K.Stern},plain with{Slot=5,Item=K.Bow},
            plain with{Slot=6,Item=K.Shark},empty,empty with{Slot=10}];
        C.PreferBound(kit,kit,ready,[credit,last,first],1);
        Check(kit[hull]==2 && kit[K.Credit]==3 &&
            K.CanCollect(kit,[credit,first,last],ready,out var pages,out _) && pages.Contains(last.Container) &&
            C.Sources(kit,[credit,first,last],ready).ToHashSet().SetEquals([credit,last]),
            "registration picks exact credit count and late bound copy");
        Check(C.Sources(new Dictionary<uint,int>{{hull,1}},[first,last with{Hq=true}],[empty]).Single()==first,
            "wrong quality cannot authorize the bound selection");
        bool rejected=false;
        try{C.Sources(new Dictionary<uint,int>{{hull,1}},[],[empty]);}
        catch(InvalidOperationException){rejected=true;}
        Check(rejected,"missing source rejected before the first transfer");
        var required=C.StartingCopies([new(0,0,7,3),new(1,0,11,7),new(0,0,3,11)]);
        Check(required.Count==1 && required[3]==1,"the partner's removed components are already available");
        var receipt=new VoyageLoan(100,42,3,hull,last.Container,last.Slot,true,"planned"){TradableBefore=1};
        var active=receipt with{State="held"};
        var vacant=last with{Quantity=0,Item=0};
        Check(X.LoanMove(receipt,false,last.Container,[last],[plain,empty])?.Source==last &&
            X.LoanMove(active,true,last.Container,[vacant],[used,plain])?.Source==used,
            "borrow and restore only the bound copy with a tradable in bags");
        Check(X.LoanMove(receipt,false,last.Container,[last],[used,empty])==null &&
            X.LoanMove(receipt,false,last.Container,[last with{CanDeposit=true}],[plain,empty])==null &&
            X.LoanMove(active,true,last.Container,[vacant],[used,used with{Slot=7}])==null &&
            X.LoanMove(active,true,last.Container,[vacant],[plain])==null &&
            X.LoanMove(active with{TradableBefore=0},true,last.Container,[vacant],[plain,used])==null,
            "reject changed receipts, ambiguous returns and tradable substitutes");
        var now=DateTimeOffset.UtcNow;
        var ids=Enumerable.Range(1,40).ToDictionary(i=>21791u+(uint)i,i=>(ushort)i);
        var key="fc:11:20000";
        var saved=new Dictionary<string,FleetChestPage>();
        var shared=new W.Pages();
        bool Possible()=>V.Read("11",new(true,1,now),now,saved,shared,ids)?.MayHaveBound(3)==true;
        saved[key]=new(now.AddMinutes(-1),0,0){Parts=[hull]};
        Check(Possible(),"legacy records with the same part allow verification");
        saved[key]=saved[key] with{BoundParts=[]};
        Check(!Possible(),"known all-tradable page avoids extra travel");
        saved[key]=saved[key] with{BoundParts=[hull]};
        Check(Possible(),"recorded bound duplicate permits a live check");
        shared.Observe(key,now,[hull],[new(hull,1,false,"Hull",Bound:false)]);
        Check(!Possible(),"newer shared stock supersedes older local binding");
        shared.Observe(key,now,[hull],[new(hull,2,false,"Hull",[new(1,1,true,false),new(2,1,false,true)])]);
        Check(Possible(),"mixed shared stock preserves the bound candidate");
        Check(shared.Read("11",true,1,ids).Offers[3]==2,"mixed FC tab offers the bound spare first");
        var modified=receipt with{Part=31,Item=22555};
        var other=last with{Item=modified.Item};
        Check(X.LoanMove(modified,false,last.Container,[other],[plain with{Item=modified.Item},empty])?.Source==other &&
            X.LoanMove(modified with{TradableBefore=0},false,last.Container,[other],[empty])==null,
            "no unrequested modified loan, allow an identical bound copy for a direct swap");
        Console.WriteLine($"Submarine bound copies 1038 · {checks} checks passed");
    }
}
