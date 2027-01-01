using System.Runtime.CompilerServices;
using EquinoxCompanion;
using Policy=EquinoxCompanion.VentureMaterialPolicy;
using Demand=EquinoxCompanion.VentureMaterialPolicy.Demand;
using Orders=EquinoxCompanion.WorkshopPurchaseOrders;

internal static class VentureOrderPriority1063Tests
{
    [ModuleInitializer] internal static void Run()
    {
        int checks=0;
        void Check(bool ok,string why)
        {
            if(!ok)throw new InvalidOperationException("GC order priority · "+why);
            checks++;
        }

        var plan=Guid.NewGuid();
        var replacement=Guid.NewGuid();
        Guid none=Guid.Empty;
        Check(Policy.Source(true,220,none,none,false,false)==Demand.Workshop,"local queue");
        Check(Policy.Source(false,220,none,none,false,false)==Demand.Hold,"disabled local queue");
        Check(Policy.Source(true,0,plan,none,false,false)==Demand.Workshop,"shared queue alone");
        Check(Policy.Source(false,0,plan,none,false,false)==Demand.Hold,"disabled shared queue");
        Check(Policy.Source(true,0,plan,plan,false,true)==Demand.Workshop,"continue a shared purchase");
        Check(Policy.Source(true,40,none,none,true,true)==Demand.Workshop,"continue a local detour");
        Check(Policy.Source(true,40,replacement,plan,false,true)==Demand.Hold,"shared plan changed");
        Check(Policy.Source(true,40,none,plan,false,false)==Demand.Hold,"local queue cannot replace a shared order");
        Check(Policy.Source(true,-1,plan,plan,false,false)==Demand.Hold,"invalid count despite matching plan");
        Check(Policy.Source(false,-1,none,none,false,false)==Demand.Hold,"unknown queue cannot release stock targets");
        Check(Policy.Source(true,0,none,none,true,false)==Demand.Hold,"detour cannot buy personal stock");
        Check(Policy.Source(true,0,none,none,false,true)==Demand.Hold,"queue ended during an exchange");
        Check(Policy.Source(true,0,none,plan,false,false)==Demand.Hold,"shared task disappeared");
        Check(Policy.Source(true,0,none,none,false,false)==Demand.Personal,"completed queue on a new visit");
        Check(Policy.Source(false,0,none,none,false,false)==Demand.Personal,"personal targets without a queue");

        // Compress the report's ingredient demand into one recipe. The first
        // group needs 4,203 Coke, with 3,110 already on retainers and 1% extra.
        const uint coke=5530,ore=5119,potash=5501,bar=30000;
        const int stored=3110;
        RetrievalEntry[] parts=[
            new(21221,"Hull",1){WorkshopGroup="Kits 1–10"},
            new(21221,"Hull",1){WorkshopGroup="Kits 11–20"},
            new(21221,"Hull",1){WorkshopGroup="Kits 21–30"}];
        WorkshopSupply[][] supplies=[
            [new(bar,"Ingot",467,3)],
            [new(ore,"Peacock Ore",10,1)],
            [new(coke,"Coke",20,1)]];
        Dictionary<uint,RetrievalRecipe[]> recipes=new(){[bar]=[new(111,bar,1,[new(coke,"Coke",3)],"BSM")]};
        var built=Orders.Build(parts,supplies,0,1,[],[],[new(coke,stored,false,false)],recipes);
        var shared=new WorkshopHelpPlan{Id=plan,Owner=1,Projects=parts.Length,Rows=built.Rows,Orders=built.Orders};
        var personal=new VentureMaterialTargets(Coke:500,Potash:500).Desired();
        personal[coke]=Math.Max(0,personal[coke]-stored);
        Check(personal[coke]==0 && shared.ValidOrders(),"personal Coke target is already full");
        Check(built.Orders.SequenceEqual(new WorkshopPurchaseOrder[]{
            new(1,coke,1136){Optional=43},new(2,ore,11),new(3,coke,20)}),
            "1,136 Coke first, then group order even when Coke occurs again");
        Check(Policy.Offers(shared.SealNeeds(),personal).All(o=>o.Item!=potash),
            "raw material enumeration cannot append a personal target");
        Check(!Policy.Offers(new Dictionary<uint,int>{{coke,0}},personal).Any(),
            "fully covered workshop line cannot release personal stock");
        Check(Policy.Offers(new Dictionary<uint,int>(),personal).Single().Item==potash,
            "unscoped list without workshop demand");

        WorkshopPurchaseOrder[] Pick(WorkshopHelpPlan p,bool enabled=true,bool current=false,
            bool started=false,Guid expected=default,uint skipped=0)
        {
            var source=Policy.Source(enabled,p.Projects,p.Id,expected,current,started);
            if(source==Demand.Hold)return [];
            var offers=source==Demand.Workshop?Orders.Offers(p.SealNeeds(),p.Orders,current):Orders.Offers(personal,[]);
            return offers.Where(o=>o.Item!=skipped).ToArray();
        }
        Check(Pick(shared).SequenceEqual(built.Orders),"no personal order appended to workshop purchases");
        Check(Pick(shared,current:true).Single()==new WorkshopPurchaseOrder(1,coke,1093),
            "current group detour excludes optional buffer");
        Check(Pick(shared,skipped:coke).Single()==new WorkshopPurchaseOrder(2,ore,11),
            "unavailable Coke leaves only eligible workshop offers");
        Check(Pick(shared,current:true,skipped:coke).Length==0,"no other source when current offer unavailable");
        Check(Pick(shared,enabled:false).Length==0,"disabled workshop keeps seals");
        Check(Pick(shared,expected:replacement).Length==0,"changed plan keeps seals");
        var held=shared.Observe(2,new("Helper",DateTimeOffset.UnixEpoch,new(){{coke,1000}}))
            .Claim(3,new VentureMaterialQuote(coke,"Coke",200,136,0){Plan=plan,Order=1});
        Check(Pick(held,started:true).SequenceEqual(built.Orders[1..]),"helper and pending exchange cover only the first order");
        Check(Pick(held,current:true).Length==0,"pending order cannot release personal targets");
        var filled=shared.Observe(2,new("Helper",DateTimeOffset.UnixEpoch,new(){{coke,1156},{ore,11}}));
        Check(Pick(filled).Length==0,"fully supplied workshop still has projects");
        Check(Pick(new(){Projects=40}).Length==0,"active queue without GC materials");
        Check(Pick(new(),started:true).Length==0,"no personal purchase during the last workshop visit");
        Check(Pick(new()).Single()==new WorkshopPurchaseOrder(0,potash,500),"resume personal stock on a fresh visit");
        Console.WriteLine($"PASS GC order priority · {checks} checks");
    }
}
