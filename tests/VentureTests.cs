using EquinoxCompanion;
internal static class VentureTests
{
    [System.Runtime.CompilerServices.ModuleInitializer]
    internal static void Run()
    {
        void Verify(bool condition,string label){if(!condition)throw new Exception("Venture: "+label);}
        var book=VenturePolicy.Import("""{"SavedPlans":[{"Name":"Seeds","List":[{"ID":41,"Num":5},{"ID":42,"Num":1}],"PlanCompleteBehavior":0},{"Name":"Broken","List":[{"ID":0,"Num":0}] }]}""");
        var plan=book.Single().Value;
        Verify(plan.Length==6 && plan.Next(4)==41 && plan.Next(5)==42 && plan.Next(6)==41,"transition and restart");
        Verify((plan with{End=VentureEnd.Stop}).Next(6)==0 && (plan with{End=VentureEnd.Quick}).Next(6)==395 && (plan with{End=VentureEnd.RepeatLast}).Next(6)==42,"end modes");
        var order=new VentureOrder(true,VentureMode.Plan,"Seeds");
        VentureProgress? progress=null;
        for(int i=0;i<6;i++)progress=VenturePolicy.Advance(plan,order,progress,i==5?42u:41u,2000+i);
        Verify(progress!.Assigned==6 && VenturePolicy.Index(plan,order with{Reset="reset"},progress)==0,"reset only own progress");
        Verify(VenturePolicy.Advance(plan,order,progress,41,5000).Assigned==1,"next cycle");
        bool refused=false;
        try{VenturePolicy.Advance(plan,order,progress,41,2005);}catch(InvalidOperationException){refused=true;}
        Verify(refused,"duplicate completion");
        Verify(!VenturePolicy.Ready([100,100,100,400,580],400)&&VenturePolicy.Ready([100,100,100,400,580],580),"wait for fifth");
        Verify(VenturePolicy.Ready([100,900,950],700) && !VenturePolicy.Ready([100,900,950],699),"ten minute absolute cap");
        Verify(VenturePolicy.Ready([100],100)&&!VenturePolicy.Ready([],100),"one enabled");
        Verify(VenturePolicy.Category(16)!=VenturePolicy.Category(17),"miners and botanists");
        Verify(!VenturePolicy.CanPack(1,false,false,2,1,0,1)&&!VenturePolicy.CanPack(999,true,false,3,2,0,3)
            && !VenturePolicy.CanPack(999,false,true,3,2,0,3)&&!VenturePolicy.CanPack(999,false,false,3,2,2,3)
            && !VenturePolicy.CanPack(999,false,false,3,2,1,1)&&VenturePolicy.CanPack(999,false,false,3,2,1,2),"packing safeguards");
        Console.WriteLine("PASS Ventures import, transitions, timers and inventory");
    }
}
