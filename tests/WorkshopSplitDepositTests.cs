using System.Runtime.CompilerServices;
using EquinoxCompanion;
using Deposit=EquinoxCompanion.WorkshopSplitDeposit;

internal static class WorkshopSplitDepositTests
{
    [ModuleInitializer] internal static void Run()
    {
        int checks=0;
        void Check(bool ok,string label)
        {
            if(!ok)throw new InvalidOperationException("Big Split deposit · "+label);
            checks++;
        }
        void Reject(Action test,string label)
        {
            try{test();}catch(InvalidOperationException){checks++;return;}
            throw new InvalidOperationException("Unexpected Big Split deposit · "+label);
        }
        const uint ore=5119,other=5067,crystal=8,credit=1234;
        var excluded=new HashSet<uint>{credit};
        WorkshopMaterialFloor[] before=[new(ore,50,3),new(crystal,5000,0),new(other,0,0),new(credit,0,0)];
        var limits=new Dictionary<uint,int>{{ore,18},{crystal,3000},{credit,10},{WorkshopFrames.FirstFrame,5}};
        ChestStack[] Bags(int normal,int high,int shards)=>[
            new(0,0,ore,23,false,999),new(2,8,ore,normal-23,false,999),
            new(1,5,ore,high,true,999),new(3,4,other,25,false,999),
            new(2001,6,crystal,shards,false,9999),new(3,5,credit,5,false,999),
            new(0,7,WorkshopFrames.FirstFrame,1,false,1)];
        var bags=Bags(65,11,9999);
        var plan=Deposit.Capture(before,bags,limits,excluded);
        Check(plan.Start.Length==2 && !plan.Normal.ContainsKey(other),"no unrelated list, credit or frame");
        Check(plan.Normal[ore]==15 && plan.High[ore]==3,"one load limit across both qualities");
        Check(plan.Normal[crystal]==3000 && !plan.High.ContainsKey(crystal),"dedicated crystal storage and cap");
        Check(plan.Matches(bags,0),"unchanged initial stock");
        Check(plan.Matches(Bags(60,11,9999),0,new Dictionary<uint,int>{{ore,5}}),"partial receipt");
        Check(!plan.Matches(Bags(60,11,9999),0),"unconfirmed change");
        Check(!plan.Matches(Bags(49,11,9999),0,new Dictionary<uint,int>{{ore,16}}),"overdraw");
        Check(!plan.Matches(bags,0,new Dictionary<uint,int>{{other,3}}),"foreign receipt");
        Check(!plan.Matches(Bags(50,11,7000),1),"incomplete crystal transfer");
        Check(plan.Matches(Bags(50,11,6999),1),"NQ complete");
        Check(plan.Matches(Bags(50,8,6999),2),"HQ complete and excess kept");
        Check(!plan.Matches(Bags(49,9,6999),2),"equal totals do not cross qualities");
        Check(Deposit.Capture(before,Bags(48,3,4900),limits,excluded).Start.Length==0,"no gain after storage");
        var newItem=Deposit.Capture(before,bags,new Dictionary<uint,int>{{other,100}},excluded);
        Check(newItem.Normal[other]==25,"explicit zero floor caps transfer at the gain");
        Reject(()=>Deposit.Capture(before[1..],bags,limits,excluded),"missing bag floor");
        var mixed=bags.ToArray();
        mixed[0]=mixed[0] with{CanDeposit=false};
        Reject(()=>Deposit.Capture(before,mixed,limits,excluded),"protected stack in requested quality");
        var wrong=bags.ToArray();
        wrong[4]=wrong[4] with{Slot=5};
        Reject(()=>Deposit.Capture(before,wrong,limits,excluded),"wrong crystal slot");
        Console.WriteLine($"PASS Big Split deposits · {checks} checks");
    }
}
