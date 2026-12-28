using System.Runtime.CompilerServices;
using System.Text.Json;
using EquinoxCompanion;
using Policy=EquinoxCompanion.VentureReceiptPolicy;
using Slots=System.Collections.Generic.Dictionary<(int Bag,int Slot),uint>;

internal static class VentureCopies980Tests
{
    [ModuleInitializer] internal static void Run()
    {
        int checks=0;
        void Check(bool good,string why)
        {
            if(!good)throw new InvalidOperationException("Venture copies · "+why);
            checks++;
        }
        const long at=1798486031;
        const uint item=7537;
        const ulong owner=123;
        var plain=new VentureGearMark(0,30000,0,0,0,0,0,default,default);
        VentureGearMark? Read(uint id,int bag,int slot)=>plain;
        var empty=new Slots{[(0,22)]=0,[(0,25)]=0,[(1,2)]=0,[(1,8)]=0,[(3205,3)]=0};
        var first=new Slots(empty){[(0,22)]=item};
        var second=new Slots(first){[(1,2)]=item};
        var third=new Slots(second){[(3205,3)]=item};
        var book=new List<SupplyStamp>();
        var watch=new VentureGearWatch();
        Check(Policy.RecordDrops(book,empty,first,item,1,at,true,"First",Read),"first Sailor Brais");
        var a=book.Single();
        watch.Scan(owner,book,first,at,Read);
        Check(Policy.AwaitingReward(first,null,item,1) && Policy.AwaitingReward(first,first,item,1) &&
            !Policy.AwaitingReward(first,second,item,1),"a previous pair does not end the arrival wait");
        watch.Change(item,1);watch.FinishBatch();
        Check(Policy.RecordDrops(book,first,second,item,1,at+1,false,"Second",Read) &&
            !watch.Scan(owner,book,second,at+1,Read),"new receipt before reconciliation");
        var b=book[1];
        Check(book.Count==2 && book[0]==a && b.Retainer=="Second" && !b.Quick && b.At==at+1 &&
            b.Drop!=Guid.Empty && a.Drop!=b.Drop && book.All(r=>!r.Retired),"both origins retained");
        Check(!Policy.RecordDrops(book,first,second,item,1,at+1,false,"Second",Read) &&
            book.Count==2,"no replay");
        var unique=Policy.VerifiedGroups(book,second,second.Values.CountBy(x=>x).ToDictionary(x=>x.Key,x=>x.Value),at+1)[item];
        Check(unique.Locations.Length==2 && unique.Reserved==a,"reserve the first pair only");
        var p=new SupplyPiece(item,a.Bag,a.Slot,"",a,true){VerifiedLocations=unique.Locations};
        var q=p with{VerifiedLocations=unique.Locations.ToArray()};
        Check(p.Equals(q) && p.GetHashCode()==q.GetHashCode() && new HashSet<SupplyPiece>{p}.Contains(q) &&
            p!=(p with{VerifiedLocations=null}),"refresh preserves unchanged selections");
        var three=new List<SupplyStamp>(book);
        Check(Policy.RecordDrops(three,second,third,item,1,at+2,true,"Third",Read) &&
            three.Count==3 && !Policy.Reconcile(three,third,at+2) && three[2].Bag==3205,"third in Armoury");
        Check(Policy.Reconcile(three,second,at+3) && three[2].Retired && !three[1].Retired &&
            !three[0].Retired,"one copy removed manually");
        Check(Policy.Retire(three,p) && !Policy.Reconcile(three,new Slots(empty){[(1,2)]=item},at+4) &&
            !three[1].Retired,"listing one leaves the other one verified");
        var reopened=JsonSerializer.Deserialize<List<SupplyStamp>>(JsonSerializer.Serialize(book))!;
        Check(reopened.SequenceEqual(book) && !new VentureGearWatch().Scan(owner,reopened,second,at+90000,Read),
            "both survive reload including an old drop");
        var sorted=new Slots(empty){[(0,25)]=item,[(3205,3)]=item};
        watch.Change(item,-1);watch.Change(item,-1);watch.Change(item,1);watch.Change(item,1);watch.FinishBatch();
        Check(watch.Scan(owner,book,sorted,at+3,Read) && book.All(s=>s.Moves==1 && !s.Retired) &&
            book.Select(s=>(s.Bag,s.Slot)).Distinct().Count()==2 && book[0].Drop==a.Drop && book[1].Drop==b.Drop,
            "sort maps identical gear one-to-one");
        var oneMoved=new Slots(sorted){[(0,25)]=0,[(1,8)]=item};
        var stationary=book.Single(s=>s.Bag==3205);
        Check(watch.Scan(owner,book,oneMoved,at+4,Read) && book.Contains(stationary) && book.All(s=>!s.Retired),
            "move only one reward");
        var mixed=new List<SupplyStamp>{a};
        Check(!Policy.RecordDrops(mixed,second,third,item,1,at+2,true,"Third",Read) &&
            Policy.VerifiedGroups(mixed,second,new(){{item,2}},at+2).Count==0,
            "existing personal pair cannot inherit verification");
        Check(Policy.Reconcile(mixed,second,at+2) && mixed.All(s=>s.Retired),"unknown duplicate stays protected");
        var replaced=new Slots(empty){[(1,2)]=item,[(1,8)]=item};
        Check(!Policy.RecordDrops([a],first,replaced,item,1,at+2,true,"Third",Read) &&
            !Policy.RecordDrops([a],first,third,item,1,at+2,true,"Third",Read) &&
            !Policy.RecordDrops([a],first,second,item,1,at+2,true,"Third",(_,_,_)=>null),
            "changed origin, unexplained extra or unreadable copy");
        var simultaneous=new List<SupplyStamp>();
        Check(Policy.RecordDrops(simultaneous,empty,second,item,2,at,true,"First",Read) &&
            simultaneous.Distinct(Policy.SameReward).Count()==2 && !Policy.Reconcile(simultaneous,second,at),
            "two individually slotted rewards from one result");
        var bad=new List<SupplyStamp>{a,b with{Drop=a.Drop}};
        Check(Policy.Reconcile(bad,second,at+3) && bad.All(r=>r.Retired),"a repeated receipt cannot certify two pieces");
        var old=a with{Drop=Guid.Empty};
        var legacy=new List<SupplyStamp>{old};
        Check(Policy.RecordDrops(legacy,first,second,item,1,at+4,true,"Third",Read) &&
            !Policy.Reconcile(legacy,second,at+4) && legacy[0]==old,"upgrade an existing verified pair without losing it");
        Console.WriteLine($"PASS 980 venture copies · {checks} acquisition, sorting, persistence and protection checks");
    }
}
