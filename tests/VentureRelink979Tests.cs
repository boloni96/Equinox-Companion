using System.Runtime.CompilerServices;
using EquinoxCompanion;
using Policy=EquinoxCompanion.VentureReceiptPolicy;

internal static class VentureRelink979Tests
{
    [ModuleInitializer] internal static void Run()
    {
        int checks=0;
        void Check(bool ok,string why)
        {
            if(!ok)throw new InvalidOperationException("Venture relink · "+why);
            checks++;
        }

        // Leonis's .975 Sailor Brais started in bag 1, slot 23. Simulate
        // an old client losing verification after a move to another bag.
        const string name="Leonis Verelle";
        const long at=1798486031, now=at+3600;
        var original=new SupplyStamp(7537,0,22,at,true,"Scout",Retired:true);
        var returned=new VentureLog(at,name,"Scout · 1 × Sailor Brais",7537,1);
        var moved=new SupplyPiece(7537,1,4,"",null,true){Relinkable=true};
        var unconfirmed=original with{Ended="Move unconfirmed"};
        bool Offered(SupplyStamp r,SupplyPiece p,VentureLog log,long time=now)=>
            Policy.RelinkCandidates([r],[p],name,[log],time).SingleOrDefault()==r;

        Check(Offered(original,moved,returned) && Offered(unconfirmed,moved,returned),
            "legacy and unconfirmed moves are reviewable");
        Check(Offered(original,moved with{Bag=3205},returned with{At=at-1}) &&
            Offered(original,moved with{Bag=0},returned with{At=at+1}),
            "Armoury or same bag move with one second of clock skew");
        Check(!Offered(original,moved,returned,at-1) && !Offered(original,moved,returned,at+86401),
            "refuse future or expired receipts");
        Check(!Offered(original with{Retired=false},moved,returned) &&
            !Offered(original,moved with{Bag=0,Slot=22},returned),"only a retired, displaced reward qualifies");
        foreach(string reason in new[]{"Processed","Removed","Duplicate"})
            Check(!Offered(original with{Ended=reason},moved,returned),"refuse "+reason);
        Check(Policy.RelinkCandidates([original],[moved],name,[],now).Length==0 &&
            !Offered(original,moved,returned with{Character="Another"}) &&
            !Offered(original,moved,returned with{Message="Other · 1 × Sailor Brais"}) &&
            !Offered(original,moved,returned with{Item=7538}) &&
            !Offered(original,moved,returned with{Quantity=2}) &&
            !Offered(original,moved,returned with{At=at+2}),"require the matching venture return");
        Check(!Offered(original,moved with{OtherHq=true},returned) &&
            !Offered(original,moved with{Relinkable=false},returned) &&
            !Offered(original,moved with{Receipt=original with{Retired=false,Bag=1,Slot=4}},returned),
            "only an unclaimed plain piece qualifies");
        Check(Policy.RelinkCandidates([original],[moved,moved with{Slot=5}],name,[returned],now).Length==0,
            "ambiguous live copies cannot be reviewed");

        var receipts=new List<SupplyStamp>{original};
        bool Confirm(params SupplyPiece[] live)=>Policy.TryRelink(receipts,original,moved,live,name,[returned],now);
        Check(!Confirm() && !Confirm(moved with{Slot=5}) && !Confirm(moved with{Bag=2}) &&
            !Confirm(moved,moved with{Slot=5}) && !Confirm(moved with{Relinkable=false}) &&
            !Confirm(moved with{OtherHq=true}) && !Confirm(moved with{RelinkCrafter=42}) &&
            receipts.Single()==original,
            "a stale confirmation must leave the original receipt untouched");
        Check(!Policy.TryRelink(receipts,original,moved,[moved],name,[],now) &&
            !Policy.TryRelink(receipts,original,moved,[moved],name,[returned],at+86401),
            "recheck history and age when the user confirms");
        Check(Confirm(moved) && receipts.Single()==(original with{Retired=false,Bag=1,Slot=4,Moves=1}) &&
            (moved with{Receipt=receipts.Single()}).Verified,"restore the reviewed drop with its original provenance");
        Check(!Confirm(moved) && receipts.Count==1 && !receipts[0].Retired,
            "an already accepted review cannot be replayed");
        Console.WriteLine($"PASS 979 venture relink · {checks} manual recovery checks");
    }
}
