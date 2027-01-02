using System.Runtime.CompilerServices;
using EquinoxCompanion;

internal static class CollectionLockedBell1092Tests
{
    [ModuleInitializer]
    internal static void Run()
    {
        int count=0;
        void Check(bool ok,string message)
        {
            if(!ok)throw new InvalidOperationException("Collection public bell · "+message);
            count++;
        }
        bool Skip(bool entrust=false,int checkedEstates=2,bool? unlocked=false,bool idle=true,
            ulong bell=0,int confirmed=0,bool operation=false) =>
            CollectionRetainersPolicy.SkipLockedPublicBell(entrust,checkedEstates,unlocked,idle,bell,confirmed,operation);
        Check(Skip(),"locked public shard after both donor estates");
        Check(!Skip(entrust:true),"required deposit cannot be bypassed");
        Check(!Skip(checkedEstates:1),"try private first");
        Check(!Skip(unlocked:null),"unknown unlock data must wait");
        Check(!Skip(unlocked:true),"public shard is available");
        Check(!Skip(idle:false),"busy inventory or prior action");
        Check(!Skip(bell:2),"a selected bell stays active");
        Check(!Skip(confirmed:1),"keep confirmed transfers in the visit");
        Check(!Skip(operation:true),"never skip a pending transfer");
        Console.WriteLine($"Collection public bell · {count} checks passed");
    }
}
