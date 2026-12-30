using System.Runtime.CompilerServices;
using EquinoxCompanion;
using static EquinoxCompanion.EditorOpenAction;

internal static class VentureEditor1011Tests
{
    [ModuleInitializer] internal static void Run()
    {
        int checks=0;
        void Check(bool ok,string label)
        {
            if(!ok)throw new InvalidOperationException("Venture editor opening · "+label);
            checks++;
        }
        const string error="You cannot put this item up for sale.";
        var opening=new VentureEditorOpen();
        var start=DateTimeOffset.FromUnixTimeSeconds(1_800_000_000);
        DateTimeOffset At(int ms)=>start.AddMilliseconds(ms);
        EditorOpenAction Poll(int ms,bool present=false,bool unchanged=true)=>opening.Check(At(ms),present,unchanged);

        opening.Reject(error,start);
        Check(Poll(10000)==Wait,"an error before the first opening cannot start a retry");
        opening.Start(start);
        opening.Reject(error,At(100));
        opening.Reject(error,At(1500));
        Check(Poll(2099)==Wait && Poll(2100)==Retry,"settle two seconds after the first rejection, ignoring duplicate toasts");
        opening.Reject(error,At(2000));
        Check(Poll(4200)==Wait,"the retry clears the first rejection and ignores earlier timestamps");
        opening.Reject("YOU CANNOT PUT THIS ITEM UP FOR SALE",At(4500));
        Check(Poll(6499)==Wait && Poll(6500)==Keep,"case-insensitive second rejection without a period keeps the piece");
        opening.Reject(error,At(6700));
        Check(Poll(6800)==Keep && Poll(25000)==Keep,"keep is terminal for this piece");

        opening.Start(start);
        foreach(string other in new[]{"",error+".","Error: "+error,error+" Retry later.","You cannot sell this item."})
            opening.Reject(other,At(100));
        Check(Poll(5999)==Wait && Poll(6000)==Retry,"new piece resets the budget and only exact rejections count");
        Check(Poll(11999)==Wait && Poll(12000)==Keep && Poll(18000)==Keep,"two silent attempts, one retry");

        opening.Start(start);
        opening.Reject(error,At(5700));
        Check(Poll(6000)==Wait && Poll(7699)==Wait,"a late rejection gets its full settling interval");
        Check(Poll(7700,present:true)==Wait && Poll(7800,unchanged:false)==Wait && Poll(7900)==Retry,
            "a visible editor or unverified state cannot consume a retry");
        Check(Poll(13900,present:true)==Wait && Poll(14000,unchanged:false)==Wait && Poll(14100)==Keep,
            "do not skip if the editor appeared or the original state cannot be confirmed");
        Check(Poll(15000,present:true)==Wait && Poll(16000,unchanged:false)==Wait && Poll(17000)==Keep,
            "the safety checks also apply after a terminal decision");
        Console.WriteLine($"PASS Companion 1011 · {checks} venture editor opening checks");
    }
}
