using System.Runtime.CompilerServices;
using EquinoxCompanion;
using K=EquinoxCompanion.SubmarineKits;
using D=EquinoxCompanion.SubmarineDelivery;
using W=EquinoxCompanion.WeeklySparePlan;

internal static class SubmarineRegistration948Tests
{
    [ModuleInitializer] internal static void Run()
    {
        static void Check(bool ok,string label)
        {
            if(!ok)throw new InvalidOperationException("Registration kit · "+label);
        }
        var goals=K.RegistrationGoals(3);
        Check(K.Basic.All(id=>goals[id]==1) && goals[K.Credit]==3 && goals.Count==5 &&
            K.RegistrationGoals(4).Count==0 && K.RegistrationGoals(1,true).ContainsKey(K.Shark) &&
            !K.RegistrationGoals(5,true).ContainsKey(K.Shark) && K.RegistrationGoals(7)[K.Credit]==7,"exact offer costs");
        static ChestStack Stack(uint page,int index,uint item,int n=1)=>new(page,index,item,n,false,item==K.Credit?999:1);
        var stock=new[]{Stack(20000,0,K.Hull),Stack(20001,0,K.Stern),Stack(20001,1,K.Bow),
            Stack(20003,0,K.Shark),Stack(20000,1,K.Credit),Stack(20004,0,K.Credit,9)};
        var empty=Enumerable.Range(0,5).Select(i=>Stack(0,i,0,0)).ToArray();
        Check(K.CanCollect(goals,stock,empty,out var pages,out var missing) && pages.Length==4 &&
            missing.Count==0 && stock[^1].Quantity==9 && empty[0].Item==0,"SSSS and credits split across tabs");
        Check(!K.CanCollect(goals,stock,empty[..4],out _,out var full) && full.Count==0,"no partial withdrawal into full bags");
        var mixed=new[]{Stack(1,0,K.Hull),Stack(1,1,K.Credit,2)}.Concat(empty[..3]).ToArray();
        Check(K.CanCollect(goals,stock,mixed,out var used,out _) && !used.Contains(20004u),
            "use bag parts and merge remaining credit without taking the rest");
        Check(!K.CanCollect(goals,stock[..^1],empty,out _,out var shortfall) && shortfall[K.Credit]==2,
            "short credits");
        Check(!K.CanCollect(goals,stock.Where(s=>s.Item!=K.Bow),empty,out _,out var parts) && parts[K.Bow]==1,
            "missing one part");
        var tabs=new Dictionary<int,Dictionary<uint,int>>{
            [0]=new(){[K.Hull]=1,[K.Credit]=2},[1]=new(){[K.Shark]=1,[K.Bow]=1,[K.Stern]=1,[K.Credit]=1}};
        var op=new K.Bag("first","A",true,true,[]){ChestMask=3};
        var second=new K.Bag("second","B",true,false,[]){ChestMask=3};
        var fc=new K.Company("1","First",1,3,[new("Donor",true,false)],[op,second]){Tabs=tabs};
        var plan=K.Plan([fc],true);
        Check(plan[0].Supplied && !plan[0].Upgrade && plan[0].FromChest?[K.Credit]==3 &&
            !plan[1].Supplied && plan[1].CreditsMissing==5 && tabs[0][K.Hull]==1,
            "shared chest counted once across operators and slots, loose Shark before swap");
        Check(!K.Plan([fc with{Members=[op with{ChestMask=1}]}],false)[0].Supplied &&
            !K.Plan([fc with{Members=[op with{Registration=false}]}],false)[0].Supplied &&
            !K.Plan([fc with{Tabs=null}],false)[0].Supplied,"no unauthorized tab, registration or disabled restock");
        var company=fc with{Slots=2,Members=[op with{Counts=null}]};
        Check(K.Plan([company],false)[0].Supplied,"complete verified chest even without a bag record");
        var split=K.Plan([fc with{Slots=2,Members=[op with{Counts=new(){[K.Hull]=1,[K.Credit]=2},ChestMask=2}]}],true);
        var target=D.Targets(split,[],[]).Single();
        Check(split[0].Supplied && split[0].FromChest?[K.Credit]==1 && !target.NeedsVisit &&
            target.Goal.Length==2 && target.Goal.Single(i=>i.ItemId==K.Credit).Quantity==2,
            "Item Delivery only reserves actual bag share");
        var now=DateTimeOffset.UtcNow;
        var recorded=new W.Pages();
        recorded.Observe("fc:1:20000",now,[K.Hull],[new(K.Hull,1,false,"Hull",[])]);
        recorded.Observe("fc:1:20001",now.AddDays(-8),[K.Bow],[new(K.Bow,1,false,"Bow",[])]);
        Check(recorded.RegistrationTabs("1",now).Count==1 && recorded.RegistrationTabs("2",now).Count==0,
            "no stale tab or other company");
        recorded.Observe("fc:1:20000",now.AddSeconds(1),[],[]);
        Check(recorded.RegistrationTabs("1",now)[0].Count==0,"new empty tab clears the old kit");
        Console.WriteLine("PASS 948 · FC registration parts and Dive Credits, permissions, split tabs, capacity and shared reservations");
    }
}
