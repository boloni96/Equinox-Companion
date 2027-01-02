using System.Runtime.CompilerServices;
using EquinoxCompanion;

internal static class MissingEstateBell1092Tests
{
    [ModuleInitializer]
    internal static void Run()
    {
        int count=0;
        void Check(bool ok,string message)
        {
            if(!ok)throw new InvalidOperationException("Missing estate bell · "+message);
            count++;
        }

        var gate=new MissingEstateBell();
        MissingBellAction At(int s,bool house=false,bool idle=true,bool before=true,ulong local=0) =>
            gate.Observe(house,idle,before,local,DateTimeOffset.UnixEpoch.AddSeconds(s));
        bool Settling(int s,bool house=false) =>
            Enumerable.Range(s,15).All(i=>At(i,house)==MissingBellAction.Wait);
        Check(Settling(0) && At(15)==MissingBellAction.TryPrivate,"FC tries private once");
        Check(Settling(16,true) && At(31,true)==MissingBellAction.Skip,"private skips only this stop");
        Check(Settling(32,true) && At(47,true)==MissingBellAction.Skip,"private-only never tries FC");
        Check(Settling(48) && At(63,idle:false)==MissingBellAction.Wait && Settling(64),"storage and travel reset");
        gate.Reset();
        Check(Settling(0) && At(15,before:false)==MissingBellAction.Wait && Settling(16),"no fallback after interaction");
        gate.Reset();
        Check(Settling(0) && At(15,local:77)==MissingBellAction.Wait && Settling(16),"no switch away from a local bell");
        gate.Reset();
        Check(Settling(0) && Settling(15,true),"new location starts a new observation");
        gate.Reset();
        Check(Settling(0) && Settling(40),"do not count a load or long gap");
        gate.Reset();
        Check(Settling(0) && Settling(0),"clock reversal starts fresh");
        Console.WriteLine($"Missing estate bell · {count} checks passed");
    }
}
