using System.Runtime.CompilerServices;
using EquinoxCompanion;

internal static class DiagnosticSlices1035Tests
{
    [ModuleInitializer] internal static void Run()
    {
        int checks=0,errors=0,disposed=0;
        var order=new List<int>();
        void Check(bool ok,string message)
        {
            if(!ok)throw new InvalidOperationException("Diagnostic slices · "+message);
            checks++;
        }
        static bool Measure(string _,Func<bool> read)=>read();
        void Fail(string key,Exception ex)
        {
            Check(key=="unavailable" && ex is InvalidOperationException,"identify a failed section");
            errors++;
        }
        IEnumerable<object?> Many(int count)
        {
            try{
                for(int i=0;i<count;i++){
                    order.Add(i);
                    yield return null;
                }
            }finally{disposed++;}
        }
        using(var work=new DiagnosticSlices()){
            work.Add("fleet and characters",Many(213));
            work.Once("unavailable",()=>throw new InvalidOperationException());
            work.Once("supply",()=>order.Add(213));
            Check(order.Count==0,"the export click does no work");
            Check(!work.Advance(Measure,Fail,()=>true) && order.Count==1,"yield after a costly unit");
            Check(!work.Advance(Measure,Fail,()=>false) && order.Count==17,"cap work per frame");
            int frames=0;
            while(!work.Advance(Measure,Fail,()=>false))
                if(++frames>30)throw new InvalidOperationException("Capture did not finish");
            Check(order.SequenceEqual(Enumerable.Range(0,214)),"preserve order and every row");
            Check(errors==1 && disposed==1,"isolate failures and complete the other sections");
            Check(work.Advance(Measure,Fail,()=>false) && order.Count==214,"no duplicate capture");
        }
        order.Clear();
        using(var work=new DiagnosticSlices()){
            work.Add("partial",Many(40));
            work.Once("other character",()=>order.Add(40));
            work.Advance(Measure,Fail,()=>true);
        }
        Check(disposed==2 && order.SequenceEqual([0]),"discard pending work when the owner changes");
        Console.WriteLine($"Diagnostic slices 1035 · {checks} checks passed");
    }
}
