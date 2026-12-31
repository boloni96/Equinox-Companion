using System.Runtime.CompilerServices;
using EquinoxCompanion;
using W=EquinoxCompanion.WeeklySparePlan;
using P=EquinoxCompanion.SubmarineProgression;

internal static class WorkshopDelivery1040Tests
{
    [ModuleInitializer] internal static void Run()
    {
        int checks=0;
        void Check(bool ok,string why){
            if(!ok)throw new InvalidOperationException("Prepared delivery · "+why);
            checks++;
        }
        static uint Item(ushort id)=>id switch {
            31=>24358,24=>24351,25=>24352,34=>24361,15=>23905,4=>21795,5=>21796,6=>21797,
            _=>throw new InvalidOperationException("Unexpected delivery component "+id)
        };
        static WorkshopFitSelection Fit(string fc,int slot,ushort[] before,ushort[] target)=>
            new(fc,"Sub "+slot,slot,(uint)(100+slot),before,target);
        var gil=P.GilKit();
        ushort[] training=[15,4,5,6];
        WorkshopFitSelection[] saved=[Fit("A",0,[23,24,5,34],gil),Fit("A",1,[23,24,37,34],gil),
            Fit("A",2,[23,24,37,34],[23,24,5,6]),Fit("A",3,[15,4,1,2],training)];
        ushort[] changed=[23,20,37,34];
        var fleet=saved.Select(f=>W.CurrentFit(f,"A",f.Slot,f.Registration,f.Slot==3?f.Fitted:changed)!).ToArray();
        Check(fleet.All(f=>f!=null) && fleet[0].Fitted.SequenceEqual(changed) &&
            saved[0].Fitted[1]==24 && fleet[0].Target.SequenceEqual(gil),"recalculate equipment without changing the plan");
        Check(W.CurrentFit(saved[0],"B",0,100,changed)==null && W.CurrentFit(saved[0],"A",1,100,changed)==null,
            "other FC or slot cannot inherit a target");
        Check(W.CurrentFit(saved[0],"A",0,0,changed)==null && W.CurrentFit(saved[0],"A",0,101,changed)==null,
            "missing or replaced registration");
        Check(W.CurrentFit(saved[0],"A",0,100,[23,20,37,1])==null &&
            W.CurrentFit(saved[0] with{Target=[]},"A",0,100,changed)==null,"invalid equipment");
        var a=W.Cargo(fleet,Item,[],new(){{24351,3},{21796,1}},true);
        Check(a.Length==4 && a.Sum(i=>i.Quantity)==7 &&
            a.Any(i=>i.ItemId==24358 && i.Quantity==2) && a.Any(i=>i.ItemId==24352 && i.Quantity==2) &&
            a.Any(i=>i.ItemId==21796 && i.Quantity==1) && a.Any(i=>i.ItemId==21797 && i.Quantity==2),
            "three replacement sterns and one bow covered at the destination");
        var swapped=saved.Select(f=>f with{Fitted=saved[(f.Slot+2)%4].Target}).ToArray();
        Check(W.Cargo(swapped,Item,[],[],true).Length==0,"weekly rotation must not duplicate fitted kits");
        Check(W.Cargo(swapped,Item,[21795,21795],[],true).Single().Quantity==1,"one reusable spare");
        WorkshopFitSelection[] Pair(string fc,bool bridge)=>[Fit(fc,0,[7,8,5,6],gil),Fit(fc,1,[3,8,5,6],gil),
            Fit(fc,2,bridge?[3,4,1,6]:[3,4,1,2],training),Fit(fc,3,[3,4,1,2],training)];
        var b=W.Cargo(Pair("B",true),Item,[],[],true);
        var c=W.Cargo(Pair("C",false),Item,[],[],true);
        Check(b.SequenceEqual(c) && b.Length==5 && b.All(i=>i.Quantity==2),"two remote ten-part allocations");
        WorkshopFitSelection[] local=[Fit("D",0,[39,32,21,26],gil),Fit("D",1,[39,32,21,26],gil),
            Fit("D",2,[3,8,1,6],[15,4,5,26]),Fit("D",3,[3,8,1,6],[15,4,5,26])];
        var home=W.Cargo(local,Item,[],[],true);
        Check(home.Sum(i=>i.Quantity)==14,"reuse two released modified bridges locally");
        Dictionary<uint,int> finished=new(){{24358,8},{24352,8},{23905,6},{21795,2},{24351,6},{24361,6},{21796,3},{21797,2}};
        var sent=SubmarineDelivery.Sum(a.Concat(b).Concat(c));
        Check(sent.Sum(i=>i.Quantity)==27 && W.Cargo(local,Item,[],finished,true).Length==0,"27 remote, 14 local");
        Check(SubmarineDelivery.Sum(sent.Concat(home)).ToDictionary(i=>i.ItemId,i=>i.Quantity)
            .OrderBy(i=>i.Key).SequenceEqual(finished.OrderBy(i=>i.Key)),"all 41 accounted for by exact ID");
        var page=finished.SelectMany(p=>Enumerable.Repeat(p.Key,p.Value))
            .Select((id,i)=>new ChestStack(20001,i,id,1,false,1)).ToArray();
        var keep=home.ToDictionary(i=>i.ItemId,i=>i.Quantity);
        var available=W.PickupSources(page,keep,out var left);
        Check(left.Count==0 && keep.Count==7 && available.Length==27 &&
            sent.All(i=>available.Count(s=>s.Item==i.ItemId)==i.Quantity),"protect local chest stock during pickup");
        var one=page[0];
        var first=W.PickupSources([one],keep,out var next);
        Check(first.Length==0 && next[one.Item]==1 && W.PickupSources(
            [one with{Container=20002},one with{Container=20002,Slot=1,CanDeposit=false}],next,out _).Single().CanDeposit,
            "bound local reserve across tabs");
        var stock=new ManualDeliveryStock(_=>new DeliveryCopies(2,2),_=>0,(_,_)=>0);
        stock.Prioritize("upgrade",[new(21797,false,2)]);
        var early=stock.Allocate([new("registration",[new(21797,false,1)],false)],true);
        var later=stock.Allocate([new("upgrade",[new(21797,false,2)],false)],true);
        Check(early.Length==0 && later.Single().Items.Single().Quantity==2,"outbound kit cannot take return upgrades");
        var surplus=new ManualDeliveryStock(_=>new DeliveryCopies(2,2),_=>0,(owner,_)=>owner=="upgrade"?1:0);
        surplus.Prioritize("upgrade",[new(21797,false,2)]);
        Check(surplus.Allocate([new("registration",[new(21797,false,2)],false)],true).Single().Items.Single().Quantity==1,
            "allow surplus after deducting the operator's own copy");
        Console.WriteLine($"Prepared submarine delivery 1040 · {checks} checks passed");
    }
}
