using System.Runtime.CompilerServices;
using L=EquinoxCompanion.SubmarineLevelKits;
using Home=EquinoxCompanion.WorkshopHomeStock;

internal static class WorkshopHomeStockTests
{
    [ModuleInitializer] internal static void Run()
    {
        int checks=0;
        void Check(bool ok,string reason)
        {
            if(!ok)throw new InvalidOperationException("Home workshop stock · "+reason);
            checks++;
        }
        static bool Exactly(int[] actual,params ushort[] ids)
        {
            var expected=new int[41];
            foreach(var id in ids)expected[id]++;
            return actual.SequenceEqual(expected);
        }
        // The Sneaky Haven after Trust fitted its new hull and bow.
        ushort[] gil=[31,24,25,34],level=[15,4,5,6];
        ushort[][] home=[[39,32,21,26],[15,32,5,26],gil,[3,8,1,6]];
        var reserve=Home.Reserve(home,L.ByJob());
        Check(Exactly(reserve,31,24,25,34,4,4,15,5),
            "one gil kit, two Shark sterns, a Coelacanth hull and an Unkiu bow stay local");
        Check(Home.Reserve(home.Reverse().ToArray(),null).SequenceEqual(reserve) &&
            Home.Reserve(home,[]).SequenceEqual(reserve),"role rotation preserves the default reserve");
        Check(Exactly(Home.Reserve(home,L.Balanced()),31,24,25,34,4,4,15,5,10,10),
            "an exact CSUW preference protects both Whale bridges");
        Check(Exactly(Home.Reserve(home,level),31,24,25,34,4,4,15,5,6),
            "a normal-only CSUU order keeps its exact spare bridge");
        Check(Exactly(Home.Reserve([gil,level,level,gil],null)),"fitted kits are never ordered twice");
        Check(Exactly(Home.Reserve([gil,gil,[15,4,5,26],[15,4,5,2]],L.ByJob()),6),
            "each modified bridge can satisfy only one normal bridge");
        Check(Exactly(Home.Reserve([gil,gil,[15,4,5,26],[15,4,5,26]],null)),
            "two fitted modified bridges cover both automatic leveling roles");
        Check(Exactly(Home.Reserve(home,null,[gil,gil,level,level]),31,24,25,34,4,4,15,5,6),
            "explicit targets protect extra pieces without duplicating the default demand");
        Check(Exactly(Home.Reserve(home,null,[gil,gil,gil,gil]),31,31,31,24,24,24,25,25,25,34,34,34,4,4,15,5),
            "higher explicit quantities retain multiplicity after subtracting fitted copies");
        Check(Exactly(Home.Reserve(home[..3],null)) && Exactly(Home.Reserve([gil,level,level,[0]],null)),
            "incomplete or invalid fleet data cannot create a mixed plan");
        reserve[4]=0;
        Check(Home.Reserve(home,null)[4]==2 && home[1] is [15,32,5,26] && level is [15,4,5,6],
            "caller changes and earlier previews leave source builds intact");
        Console.WriteLine($"PASS · {checks} home workshop reserve checks");
    }
}
