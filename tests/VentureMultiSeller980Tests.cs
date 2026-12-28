using System.Runtime.CompilerServices;
using EquinoxCompanion;
using Policy=EquinoxCompanion.VentureRewardPolicy;
using Slots=System.Collections.Generic.Dictionary<(int Bag,int Slot),uint>;

internal static class VentureMultiSeller980Tests
{
    [ModuleInitializer] internal static void Run()
    {
        int checks=0;
        void Check(bool ok,string why)
        {
            if(!ok)throw new InvalidOperationException("Venture copy sale · "+why);
            checks++;
        }
        const uint item=7537,home=410;
        const ulong owner=123;
        var now=DateTimeOffset.FromUnixTimeSeconds(1798486100);
        var a=new SupplyStamp(item,0,22,now.ToUnixTimeSeconds()-60,true,"First");
        var b=new SupplyStamp(item,3205,8,now.ToUnixTimeSeconds()-10,true,"Second");
        var first=new SupplyPiece(item,a.Bag,a.Slot,"",a,true)
            {PriceCandidate=true,VerifiedLocations=[(0,22),(3205,8)]};
        var second=first with{Bag=b.Bag,Slot=b.Slot,Receipt=b};
        var original=new Slots{[(0,22)]=item,[(3205,8)]=item,[(1,2)]=0,[(1,3)]=0};
        var staged=new Slots(original){[(3205,8)]=0,[(1,2)]=item};
        Check(Policy.ReturnedToInventory(second,original,staged)==(1,2) &&
            Policy.ReturnedToInventory(second with{VerifiedLocations=null},original,staged)==null,
            "allow staging only with proof for the other copy");
        Check(Policy.ReturnedToInventory(second,original,new(staged){[(0,22)]=0,[(1,3)]=item})==null,
            "staging cannot move the other pair");
        var sent=Policy.StagedPiece(second,(1,2),b with{Bag=1,Slot=2});
        var expected=sent with{VerifiedLocations=[(1,2),(0,22)]};
        Check(Policy.SameCopies(sent,expected) && !Policy.SameCopies(sent,first) &&
            !Policy.SameCopies(sent,sent with{VerifiedLocations=[(1,2),(1,3)]}) &&
            !Policy.SameCopies(sent,sent with{VerifiedLocations=null}),
            "staging keeps the other slot and exact receipt");
        var listed=new MarketStock(5,item,"Sailor Brais",false,1,45000,now,Materia:"");
        var old=listed with{Slot=3};
        var gone=new Slots(staged){[(1,2)]=0};
        bool Confirm(Slots live,MarketStock[] reopened)=>
            Policy.ListingConfirmed([old],[old,listed],reopened,sent,listed.Price,live);
        Check(Confirm(gone,[old,listed]) && !Confirm(gone,[old]) &&
            !Confirm(gone,[old,listed with{Price=listed.Price+1}]) &&
            !Confirm(gone,[old with{Price=50000},listed]),"new listing, same price and prior stock on both reads");
        Check(!Confirm(staged,[old,listed]) && !Confirm(new(staged){[(0,22)]=0},[old,listed]) &&
            !Confirm(new(gone){[(0,22)]=0},[old,listed]) && !Confirm(new(gone){[(1,2)]=42},[old,listed]),
            "only the selected slot can be emptied");
        Check(!Confirm(new(gone){[(0,22)]=0,[(1,3)]=item},[old,listed]) &&
            !Confirm(new(gone){[(1,3)]=item},[old,listed]) &&
            !Policy.SelectedGone(sent with{Receipt=null},gone) &&
            !Policy.SelectedGone(sent with{VerifiedLocations=[(1,2),(1,2)]},gone),
            "reject shifted, added or unverified copies");
        Check(Policy.ReversedTransfer(second,sent,original,original,[old],[old]) &&
            !Policy.ReversedTransfer(second,sent,original,staged,[old],[old]) &&
            !Policy.ReversedTransfer(second,sent,original,original,[old],[old,listed]),
            "rollback needs the full original inventory and unchanged stock");
        var receipts=new List<SupplyStamp>{a,sent.Receipt!};
        Check(VentureReceiptPolicy.Retire(receipts,sent) && !receipts[0].Retired && receipts[1].Retired &&
            !VentureReceiptPolicy.Retire(receipts,sent),"retire exactly one reward once");
        var last=first with{VerifiedLocations=null};
        var next=listed with{Slot=6};
        Check(Policy.ListingConfirmed([old,listed],[old,listed,next],[old,listed,next],last,next.Price,
            new(gone){[(0,22)]=0}),"sell the remaining copy while two others are listed");

        var pair=first with{VerifiedLocations=[(0,22),(1,2)]};
        var ask=new MarketListing("Europe",30,"Other",false,12000,1,"",now.ToUnixTimeSeconds());
        var quote=new VentureMarket.WorldPrice(item,home,25000,ask,now);
        var proofs=new Dictionary<SupplyStamp,VentureMarket.BellPrice>{{a,new(owner,home,a,null,quote)}};
        var market=new VentureMarket();
        Check(!market.Begin(owner,home,[pair,sent],now,proofs)!.Done,
            "one editor cannot supply evidence for a second return");
        proofs[sent.Receipt!]=new(owner,home,sent.Receipt!,null,quote);
        var check=market.Begin(owner,home,[pair,sent],now,proofs)!;
        Check(check.Done && check.Items.Length==1 && check.Includes(owner,home,pair) &&
            check.Includes(owner,home,sent) && !check.Includes(owner,home,second) &&
            VentureMarket.Approve([pair,sent],[pair],check,owner,home).Single()==pair,
            "one market lookup, independent approvals and exact selection");
        Console.WriteLine($"PASS 980 venture seller · {checks} repeated gear checks");
    }
}
