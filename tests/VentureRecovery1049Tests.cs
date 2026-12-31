using System.Numerics;
using EquinoxCompanion;
using System.Runtime.CompilerServices;
using Action=EquinoxCompanion.Plugin.SupplyAction;
using Stage=EquinoxCompanion.Plugin.VStage;
using Decision=EquinoxCompanion.VentureTimeoutAction;

internal static class VentureRecovery1049Tests
{
    [ModuleInitializer]
    internal static void Run()
    {
        int checks=0;
        void Check(bool ok,string reason)
        {
            if(!ok)throw new InvalidOperationException("Venture recovery · "+reason);
            checks++;
        }

        Decision Decide(Stage stage,bool home=false,bool busy=false,bool prompt=false,bool owned=true,
            bool bell=false,Action action=Action.Normal)=>
            VentureRecoveryPolicy.Timeout(action,bell,owned,stage,home,busy,prompt);
        foreach(var stage in new[]{Stage.Open,Stage.Menu,Stage.Ask,Stage.Verify,Stage.Supplies,Stage.Gear,
            Stage.Wardrobe,Stage.Travel,Stage.Switch,Stage.Prepare,Stage.Posting})
        {
            Check(Decide(stage)==Decision.Defer,"skip one timed-out visit · "+stage);
            Check(Decide(stage,prompt:true)==Decision.Wait,"never bypass a modal · "+stage);
        }
        Check(Decide(Stage.Leave)==Decision.Wait,"complete exit before switching");
        Check(Decide(Stage.Switch,home:true)==Decision.Home,"retry original login");
        Check(Decide(Stage.Switch,home:true,busy:true)==Decision.Wait,"no duplicate switch");
        Check(Decide(Stage.Switch,home:true,owned:false)==Decision.Stop,"wrong character");
        Check(Decide(Stage.Menu,bell:true)==Decision.Stop,"bell shortcut stays put");
        Check(Decide(Stage.Supplies,action:Action.GcRequests)==Decision.Stop,"GC tour retains own guards");
        Check(VentureRecoveryPolicy.ReturnDelay(0).TotalSeconds==15 &&
            VentureRecoveryPolicy.ReturnDelay(2).TotalSeconds==60 &&
            VentureRecoveryPolicy.ReturnDelay(80).TotalSeconds==300,"bounded home retry");

        var now=DateTimeOffset.UnixEpoch.AddDays(21);
        var plaza=new Vector3(23.708683f,1.1999874f,24.915827f);
        var ramp=new VentureOfficerApproach();
        Vector3? Step(int seconds,Vector3 position)=>ramp.Step(132,1002393,position,now.AddSeconds(seconds));
        Check(Step(0,plaza)==null && Step(11,plaza)==null,"let normal navigation work");
        var first=Step(12,plaza);
        Check(first is {X:>20 and <23,Y:>1} && ramp.Changed,"Caelen · join west ramp on upper floor");
        var second=Step(30,plaza);
        Check(second!=null && second!=first && !ramp.Blocked,"use a different ramp entrance");
        Check(Step(48,plaza)==null && ramp.Blocked,"bounded fallback instead of retrying indefinitely");
        ramp=new();
        Check(Step(0,plaza)==null && Step(9,plaza-new Vector3(2,0,0))==null &&
            Step(15,plaza-new Vector3(2,0,0))==null,"progress resets the wait");
        ramp=new();
        var under=new Vector3(20,-2.8f,24);
        Check(Step(0,under)==null && Step(20,under)==null,"never join from the floor below");
        ramp=new();
        Check(Step(0,plaza)==null && ramp.Step(133,1002393,plaza,now.AddMinutes(1))==null &&
            ramp.Step(132,1002390,plaza,now.AddMinutes(1))==null,"officer and territory");
        var next=Step(12,plaza);
        for(int i=0;i<18 && next is {} wp;i++)next=Step(13+i,wp);
        Check(next==null && ramp.Finished && !ramp.Blocked,"return control to NPC targeting");

        var home=new SharedCharacter("main","Leonis","Rafflesia","","","Main",[],ContentId:"1");
        var alt=new SharedCharacter("alt","Solari","Golem","","","Alt",[],ContentId:"2");
        var person=new SharedPerson("sir","Sir",[home,alt]);
        var route=new VentureCheckpoint(person.Id,VentureStopKey.For(home),[VentureStopKey.For(alt)],now);
        Check(route.Verify(person)==home,"original login verified");
        Check(route.Verify(person with {Id="other"})==null,"different person");
        Check(route.Verify(person with {Characters=[home,alt with{ContentId="3"}]})==null,"replacement");
        Check(route.Verify(person with {Characters=[home with{World="Other"},alt]})==null,"moved origin");
        var book=new VentureBook{Route=route}.Snapshot();
        Check(book.Route==route && book.Local.Count==0,"local checkpoint survives snapshot without sync edits");

        var plan=new WorkshopHelpPlan{Id=Guid.NewGuid(),Owner=1,Person=person.Id,At=now,
            Projects=124,Signature="Main",Rows=[new(5530,"Coke",0,0,10007)]};
        var cfg=new SupplySettings(Enabled:true,KeepSeals:10){BuyMaterials=true};
        var funds=new SupplyOwner(1,9,26695,90000,[]);
        var forecast=new SupplyForecast(2,994,1,0);
        bool Due(WorkshopHelpPlan? shared=null,SupplySettings? policy=null,SupplyOwner? balance=null,
            SupplyForecast? data=null,int spent=0,bool held=false,bool recover=false,DateTimeOffset retry=default)=>
            VentureRecoveryPolicy.ShopDue(shared??plan,person.Id,2,now,policy??cfg,data??forecast,
                balance??funds,spent,recover,held,retry);
        Check(Due(),"spare seals without any gear or Venture purchase");
        Check(!Due(plan with{Issue="Waiting"}) && !Due(plan with{At=now.AddDays(-8)}),"stale demand");
        Check(!Due(plan with{Person="other"}),"never shop outside the person");
        Check(!Due(policy:cfg with{WorkshopMaterials=false}) && !Due(policy:cfg with{BuyMaterials=false}),
            "separate spending permissions");
        Check(!Due(balance:funds with{Rank=8}) && !Due(balance:funds with{Seals=209}) &&
            Due(balance:funds with{Seals=210}),"rank and last seal");
        Check(!Due(spent:cfg.MaterialDailySeals-199),"material daily cap");
        Check(!Due(data:forecast with{Tokens=239}) && Due(data:forecast with{Tokens=240}),"five-day reserve");
        Check(!Due(data:forecast with{Unknown=1}) && !Due(recover:true),"check retainers first");
        Check(!Due(held:true) && !Due(retry:now.AddMinutes(1)),"receipt and cooldown");
        Check(!Due(plan with{Pending=new(){[2]=new(5530,1,0)}}),"pending purchase");
        Check(!Due(plan.Observe(3,new("Helper",now,new(){[5530]=10007}))),"already covered");
        Check(!Due(plan with{Rows=[new(123,"Not sold",0,0,7)]}),"skip non-GC goods");
        Console.WriteLine($"Venture recovery 1049 · {checks} checks passed");
    }
}
