using System.Runtime.CompilerServices;
using EquinoxCompanion;
using Policy=EquinoxCompanion.VentureReceiptPolicy;

internal static class VentureMultiGc980Tests
{
    [ModuleInitializer] internal static void Run()
    {
        int checks=0;
        void Check(bool ok,string why)
        {
            if(!ok)throw new InvalidOperationException("Venture GC copies · "+why);
            checks++;
        }

        const uint item=17400;
        SupplyPiece Piece(int bag,int slot,string name,long at)=>new(item,bag,slot,"",
            new SupplyStamp(item,bag,slot,at,true,name){Drop=Guid.NewGuid()},false)
            {VerifiedLocations=[(0,4),(3205,6)]};
        var a=Piece(0,4,"Scout",101);
        var b=Piece(3205,6,"Hunter",105);
        var rowA=a with{Index=2,Seals=1240};
        var rowB=b with{Index=2,Seals=1240};
        SupplyPiece[] approved=[a,b],rows=[rowA,rowB];
        Check(Policy.OfficerCopies(rows,approved,approved),"both distinct named rewards qualified");
        Check(!Policy.OfficerCopies(rows,approved,[a]),"one selected copy does not approve a same-name group");
        Check(!Policy.OfficerCopies([rowA],approved,approved) &&
              !Policy.OfficerCopies([rowA,rowA],approved,approved),"each officer bag and slot required exactly once");
        Check(!Policy.OfficerCopies([rowA,rowB with{Seals=1241}],approved,approved),"different seal awards");
        Check(!Policy.OfficerCopies(rows,[a,b with{Block="Keep first copy"}],approved) &&
              !Policy.OfficerCopies(rows,[a,b with{Receipt=null}],approved),"protected or unverified sibling");
        string? Block(SupplyPiece[] live,SupplyPiece[] allowed)=>
            Policy.DeliveryBlock(rowA,true,allowed,true,live,3000,3000,90000);
        Check(Block(approved,approved)==null,"fully verified copies pass confirmation");
        Check(Block(approved,[a])!=null && Block([a,b with{Receipt=null}],approved)!=null &&
            Block([a,b with{Block="Protected"}],approved)!=null,"all siblings still approved at confirmation");
        Check(Block([a,b with{Receipt=b.Receipt! with{Moves=1}}],approved)!=null &&
            Block([a,b with{VerifiedLocations=[(0,4),(3205,7)]}],approved)!=null,
            "a sort, a changed stamp or a stale group invalidates the confirmation");
        Check(Block([a with{VerifiedLocations=null}],approved)!=null,"sibling removed before confirming");
        var prior=new Dictionary<(int Bag,int Slot),uint>{[(0,4)]=item,[(3205,6)]=item,[(1,7)]=5,[(1,8)]=0};
        SupplyPiece? Consumed(Dictionary<(int Bag,int Slot),uint> after,int balance=4240,bool open=false)=>
            Policy.DeliveredCopy(rowA,rows,prior,after,3000,balance,open);
        var left=new Dictionary<(int Bag,int Slot),uint>(prior){[(3205,6)]=0};
        Check(Consumed(left)==rowB && Consumed(new(prior){[(0,4)]=0})==rowA,
            "the actual consumed slot determines which approved receipt retires");
        Check(Consumed(left,3000)==null && Consumed(left,open:true)==null && Consumed(prior)==null,
            "wait for the closed dialog, credited seals and removal");
        Check(Consumed(new(left){[(0,4)]=0})==null && Consumed(new(left){[(1,8)]=item})==null &&
            Consumed(new(left){[(1,7)]=0})==null && Consumed(new(left){[(3205,6)]=5})==null,
            "reject extra removals, moves and unrelated changes");
        var receipts=new List<SupplyStamp>{a.Receipt!,b.Receipt!};
        Check(Policy.Retire(receipts,Consumed(left)!) && !receipts[0].Retired && receipts[1].Retired,
            "retire only the consumed copy");
        var last=a with{VerifiedLocations=null};
        var lastRow=rowA with{VerifiedLocations=null};
        Check(Policy.OfficerCopies([lastRow],[last],[a]) &&
              Policy.DeliveryBlock(lastRow,true,[a],true,[last],4240,4240,90000)==null &&
              Policy.DeliveredCopy(lastRow,[lastRow],null,new(left){[(0,4)]=0},4240,5480,false)==lastRow,
            "a verified sibling can proceed on the next officer scan as a single remaining piece");
        Console.WriteLine($"PASS 980 venture GC · {checks} multi-copy approval and delivery checks");
    }
}
