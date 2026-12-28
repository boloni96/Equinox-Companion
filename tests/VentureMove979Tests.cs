using EquinoxCompanion;
using System.Runtime.CompilerServices;
using System.Text.Json;

internal static class VentureMove979Tests
{
    [ModuleInitializer] internal static void Run()
    {
        int checks=0;
        void Check(bool ok,string why)
        {
            if(!ok)throw new InvalidOperationException("Venture moves · "+why);
            checks++;
        }
        const long now=1798486031;
        const ulong owner=42;
        var brais=new SupplyStamp(7537,0,22,now,true,"Scout");
        var first=new SupplyPiece(7537,0,22,"",brais,true);
        var flat=new VentureGearMark(0,30000,0,0,0,0,0,default,default);
        VentureGearMark? Read(uint id,int bag,int slot)=>flat;
        var before=new Dictionary<(int Bag,int Slot),uint>{[(0,22)]=7537,[(1,9)]=0,[(3205,3)]=0};
        var moved=new Dictionary<(int Bag,int Slot),uint>(before){[(0,22)]=0,[(1,9)]=7537};
        var armoury=new Dictionary<(int Bag,int Slot),uint>(before){[(0,22)]=0,[(3205,3)]=7537};
        var receipts=new List<SupplyStamp>{brais};
        var watch=new VentureGearWatch();
        Check(!watch.Scan(owner,receipts,before,now,Read),"baseline");
        watch.Change(7537,-1);watch.Change(7537,1);watch.FinishBatch();
        Check(watch.Scan(owner,receipts,moved,now+1,Read) &&
            receipts.Single()==(brais with{Bag=1,Slot=9,Moves=1}),"bag to bag with metadata intact");
        var second=first with{Bag=1,Slot=9,Receipt=receipts[0]};
        Check(second.Verified && !first.Approves(second) && !second.SameDrop(first) &&
            !VentureReceiptPolicy.Matches(receipts[0],7537,0,22,now+1),"movement cannot redirect a previous approval");
        var held=new HashSet<SupplyStamp>(VentureReceiptPolicy.SameReward){brais};
        Check(held.Contains(second.Receipt!) && !held.Contains(brais with{At=now+1}) &&
            !held.Contains(brais with{Retainer="Different"}) && !held.Contains(brais with{Item=1}),
            "sale holds follow only the same return");
        Check(watch.Scan(owner,receipts,armoury,now+2,Read) &&
            receipts[0]==(brais with{Bag=3205,Slot=3,Moves=2}),"move to Armoury");
        Check(watch.Scan(owner,receipts,before,now+3,Read) && receipts[0].Moves==3 &&
            !(first with{Receipt=receipts[0]}).Approves(first),"back to the original slot still needs fresh approval");
        var copy=JsonSerializer.Deserialize<List<SupplyStamp>>(JsonSerializer.Serialize(receipts))!;
        Check(!new VentureGearWatch().Scan(owner,copy,before,now+300000,Read) &&
            copy[0]==receipts[0],"save, reopen and verify the updated location days later");

        // All 140 bag slots change together. No empty destination exists and the
        // game may announce all removals before the additions in the same batch.
        var stock=new Dictionary<(int Bag,int Slot),uint>();
        var rotated=new Dictionary<(int Bag,int Slot),uint>();
        var sorted=new List<SupplyStamp>();
        for(int i=0;i<140;i++)
        {
            uint item=(uint)(50000+i);
            sorted.Add(new(item,i/35,i%35,now-140+i,i%2==0,"R"+i));
            stock[(i/35,i%35)]=item;
            int dest=(i+37)%140;
            rotated[(dest/35,dest%35)]=item;
        }
        var original=sorted.ToArray();
        var order=new VentureGearWatch();
        order.Scan(owner,sorted,stock,now,Read);
        foreach(var id in stock.Values)order.Change(id,-1);
        foreach(var id in rotated.Values)order.Change(id,1);
        order.FinishBatch();
        Check(order.Scan(owner,sorted,rotated,now+1,Read) &&
            sorted.Select((stamp,i)=>stamp==(original[i] with{Bag=(i+37)%140/35,Slot=(i+37)%140%35,Moves=1})).All(b=>b),
            "140-piece sort preserves every original reward and its retainer");
        Check(!order.Scan(owner,sorted,rotated,now+2,Read),"stable observations do not dirty the save");
        var x=sorted[0];var y=sorted[1];
        rotated[(x.Bag,x.Slot)]=y.Item;rotated[(y.Bag,y.Slot)]=x.Item;
        Check(order.Scan(owner,sorted,rotated,now+3,Read) && sorted[0]==(x with{Slot=y.Slot,Moves=2}) &&
            sorted[1]==(y with{Slot=x.Slot,Moves=2}) && sorted.Skip(2).All(r=>r.Moves==1),"two-way swap");
        void Refuse(string why,Dictionary<(int Bag,int Slot),uint> live,
            ulong character=owner,long delay=1,bool interrupted=false,bool mismatch=false)
        {
            var tracker=new VentureGearWatch();
            var list=new List<SupplyStamp>{brais};
            tracker.Scan(owner,list,before,now,Read);
            if(interrupted)
            {
                tracker.Change(7537,-1);tracker.FinishBatch();
                tracker.Change(7537,1);tracker.FinishBatch();
            }
            tracker.Scan(character,list,live,now+delay,(id,b,s)=>mismatch?flat with{Flags=1}:flat);
            Check(list.Single().Retired && list.Single().Moves==0,why);
            tracker.Scan(character,list,before,now+delay+1,Read);
            Check(list.Single().Retired,"no resurrection · "+why);
        }
        Refuse("same ID reacquired after removal",moved,interrupted:true);
        Refuse("quality or attributes changed",moved,mismatch:true);
        Refuse("another character",moved,character:43);
        Refuse("unobserved interval",moved,delay:60);
        Refuse("missing original bag",new(){[(1,9)]=7537});
        Refuse("duplicate",new(moved){[(0,22)]=7537});
        Refuse("missing",new(moved){[(1,9)]=0});
        Refuse("outside live gear bags",new(){[(0,22)]=0,[(4000,0)]=7537});
        var consumed=new List<SupplyStamp>{brais};
        Check(VentureReceiptPolicy.Retire(consumed,first) && consumed[0].Ended=="Processed" &&
            !watch.Scan(owner,consumed,moved,now+4,Read) && consumed[0].Retired,"completed gear stays processed");
        Console.WriteLine($"PASS 979 venture moves · {checks} checks including a full 140-slot sort");
    }
}
