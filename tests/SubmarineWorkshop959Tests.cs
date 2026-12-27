using System.Runtime.CompilerServices;
using EquinoxCompanion;
using A=EquinoxCompanion.SubmarineJobOptimizer;
using B=EquinoxCompanion.SubmarineBuildSearch;
using L=EquinoxCompanion.SubmarineLevelKits;
using P=EquinoxCompanion.SubmarineProgression;
using W=EquinoxCompanion.WeeklySparePlan;
using X=EquinoxCompanion.SubmarineExchange;

internal static class SubmarineWorkshop959Tests
{
    [ModuleInitializer] internal static void Run()
    {
        int checks=0;
        void Check(bool ok,string message){
            if(!ok)throw new InvalidOperationException("2+2 refit reuse · "+message);
            checks++;
        }
        // Leveling at R96 + R95, with the two complete modified sets coming
        // off the other submarines. The unlock job must still reach sector 70.
        var parts=new B.Part[41];
        foreach(var p in new B.Part[]{
            new(1,1,5,10,-20,50,40,15,1),new(2,1,5,20,20,20,20,20,1),
            new(3,1,5,20,40,-10,30,20,1),new(4,1,5,60,30,-30,20,15,1),
            new(5,15,9,20,-15,60,20,10,2),new(6,15,9,25,30,25,5,30,2),
            new(7,15,9,0,60,15,10,15,2),new(8,15,9,30,40,15,0,25,2),
            new(9,25,12,-15,20,25,60,15,3),new(10,25,12,20,45,0,25,40,3),
            new(11,25,12,35,15,-15,55,20,3),new(12,25,12,0,55,15,20,15,3),
            new(13,35,14,-10,30,65,10,0,4),new(14,35,14,35,-15,55,20,50,4),
            new(15,35,14,25,40,40,-10,25,4),new(16,35,14,35,25,10,25,25,4),
            new(17,45,17,-15,40,45,30,40,5),new(18,45,17,-5,30,55,20,60,5),
            new(19,45,17,30,-15,10,75,5,5),new(20,45,17,35,-15,20,60,5,5),
            new(21,50,20,15,-15,55,50,25,6),new(24,50,20,70,35,-25,25,25,6),
            new(25,50,20,25,-10,65,25,20,6),new(26,50,20,30,35,30,10,40,6),
            new(31,50,20,40,20,-10,55,30,6),new(32,50,20,5,60,20,20,20,6),
            new(34,50,20,35,-10,60,20,55,6),new(39,50,20,30,-15,10,80,10,6)})parts[p.Id]=p;
        A.Site[] sites=[
            new(52,3,new(64,591,0),0,0,0,0),
            new(53,3,new(199,455,100),22,880,70,730428),
            new(65,3,new(659,637,300),30,980,80,935015),
            new(66,3,new(626,805,500),31,1000,81,958391),
            new(68,3,new(481,918,100),33,1080,85,1057886),
            new(70,3,new(736,764,600),35,1140,88,1139230,1)];
        var data=new A.Chart(parts,sites,[]);
        var stock=new A.Stock(new int[41],new int[41],0,false);
        ushort[] old=[39,32,21,26],current=[3,8,1,6],kit=[15,4,5,26];
        var gil=P.GilKit();
        var a=new A.Request(data,new(0,new(91,80,41,62,57,70,51),old),
            new(2,new(96,80,46,72,61,82,55),current),stock,true,true);
        var b=new A.Request(data,new(1,new(90,80,40,60,55,70,50),old),
            new(3,new(95,80,45,70,60,80,55),current),stock,true,false);
        var result=A.WorkshopFleet([a,b]);
        Check(result[0].NormalLeveler?.Parts is [15,4,5,6] && result[1].NormalLeveler?.Parts is [15,4,5,10],
            "compare against the normal-only winners");
        Check(result.All(p=>p.Leveler!.Parts.SequenceEqual(kit)) && result[0].Leveler!.Goal==70 &&
            result[0].Leveler!.Route.Split(',').Contains("70") && result[1].Leveler!.Goal==0,
            "reuse both bridges without dropping the unlock");
        Check(Math.Abs(result[0].Leveler!.Daily-2146744)<2 && Math.Abs(result[1].Leveler!.Daily-2138245)<2,
            "base EXP per day");
        Check(old is [39,32,21,26] && current is [3,8,1,6] && !stock.Bags.Any(x=>x!=0),"immutable snapshot");
        var one=A.WorkshopFleet([a,b with{Gil=b.Gil with{Parts=[39,32,21,34]}}]);
        Check(one[0].NormalLeveler==null && one[1].Leveler!.Parts.SequenceEqual(kit),
            "allocate a single bridge to the larger gain");
        var none=A.WorkshopFleet([a with{Gil=a.Gil with{Parts=gil}},b with{Gil=b.Gil with{Parts=gil}}]);
        Check(none.All(p=>p.NormalLeveler==null && L.Normal(p.Leveler!.Parts)),"no phantom modified parts");
        var held=A.WorkshopFleet([a with{Gil=a.Gil with{Parts=gil},Level=a.Level with{Parts=kit}},
            b with{Gil=b.Gil with{Parts=gil}}]);
        Check(held[0].Leveler!.Parts.SequenceEqual(kit) && held[1].NormalLeveler==null,
            "retain a working bridge without also offering it to another sub");
        var weak=parts.ToArray();
        weak[26]=weak[26] with{Speed=0,Range=0};
        var chart=data with{Parts=weak};
        var slow=A.WorkshopFleet([a with{Data=chart},b with{Data=chart}]);
        Check(slow.All(p=>p.NormalLeveler==null),"no downgrade for the sake of reuse");
        var low=a with{Gil=a.Gil with{Rank=a.Gil.Rank with{Capacity=40}}};
        Check(A.WorkshopFleet([low,b])[0].Leveler!.Parts.All(id=>id<=20),"respect partner capacity");

        WorkshopFitSelection Fit(int i,ushort[] from,ushort[] to)=>new("FC","Boat "+i,i,(uint)i+1,from,to);
        var original=new[]{Fit(0,old,gil),Fit(1,old,gil),Fit(2,current,L.ReuseBridge()),Fit(3,current,L.Balanced())};
        var revised=new[]{original[0],original[1],Fit(2,current,kit),Fit(3,current,kit)};
        Check(W.ReuseForTraining(revised) is [26,26] && W.Changes(revised).Length==14 &&
            W.Changes(revised).Count(id=>id>20)==8 && W.LooseAfterFit(revised).All(id=>id<=20),
            "only eight modified farming components ordered");
        Check(W.LooseAfterFit(revised).Count(id=>id==6)==2 &&
            W.ReuseForTraining(revised.Select(f=>f.Slot>=2?f with{Fc="Other"}:f).ToArray()).Length==0,
            "keep spares separate and never borrow from another FC");
        var cargo=W.Cargo(revised,id=>id,[],[]);
        Check(!cargo.Any(i=>i.ItemId==26) && cargo.Sum(i=>i.Quantity)==14,"delivery excludes reuses");
        X.Grade Grade(int slot,ushort[] p)=>new(true,p.SequenceEqual(gil),100);
        var swap=L.Exchange(2,0,kit,gil,Grade,[]).Single();
        Check(swap.Receiver.SequenceEqual(gil) && swap.Donor.SequenceEqual(kit) &&
            L.Exchange(2,0,gil,kit,Grade,[]).Length==0,"complete mixed set follows the leveling job");
        var upgrades=W.Changes(original).GroupBy(id=>id).Select(g=>new RetrievalEntry(g.Key,"Part",g.Count())
            {Purpose=WorkshopPurpose.Upgrade}).ToArray();
        RetrievalEntry[] frames=[new(10,"Frame original",2){Purpose=WorkshopPurpose.FrameOriginal}];
        WorkshopUpgradeBatch prior=new(DateTimeOffset.UnixEpoch,original,[],frames,upgrades,[]);
        var queue=new WorkshopQueueSave{Items=W.Batch(frames,[],upgrades),UpgradeBatches=[prior]};
        var trim=W.RevisedUpgrades(queue,revised,id=>id);
        Check(trim!=null && trim.Sum(i=>i.Quantity)==14 && trim.All(i=>i.ItemId!=10) &&
            queue.Items.Sum(i=>i.Quantity)==17,"preview removes just the upgrade, leaves frame originals alone");
        queue.Completed=1;
        Check(W.RevisedUpgrades(queue,revised,id=>id)==null,"protect started batches");
        queue.Completed=0;queue.Items=queue.Items.Skip(1).ToArray();
        Check(W.RevisedUpgrades(queue,revised,id=>id)==null,"protect manual edits");
        // One saved review can need fewer upgrades but a different bridge.
        // All three FCs share the queue, never the equipped components.
        var second=new[]{
            Fit(0,[23,24,5,34],gil),Fit(1,[23,24,37,34],gil),
            Fit(2,[23,24,37,34],L.Balanced()),Fit(3,[15,4,1,2],L.ReuseBridge())
        }.Select(f=>f with{Fc="Second"}).ToArray();
        var third=new[]{
            Fit(0,[7,8,5,6],gil),Fit(1,[7,8,5,6],gil),
            Fit(2,[3,4,1,2],L.ReuseBridge()),Fit(3,[3,4,1,2],L.ReuseBridge())
        }.Select(f=>f with{Fc="Third"}).ToArray();
        var before=original.Concat(second).Concat(third).ToArray();
        second[2]=second[2] with{Target=[23,24,5,6]};
        var after=revised.Concat(second).Concat(third).ToArray();
        RetrievalEntry[] Orders(WorkshopFitSelection[] rows)=>W.Changes(rows).GroupBy(id=>id)
            .Select(g=>new RetrievalEntry(g.Key,"Part",g.Count()){Purpose=WorkshopPurpose.Upgrade}).ToArray();
        var batch=prior with{Fits=before,Upgrades=Orders(before),Originals=[
            new(4,"Stern",2){Purpose=WorkshopPurpose.FrameOriginal},
            new(5,"Bow",5){Purpose=WorkshopPurpose.FrameOriginal},
            new(11,"Hull",6){Purpose=WorkshopPurpose.FrameOriginal},
            new(14,"Bridge",4){Purpose=WorkshopPurpose.FrameOriginal}]};
        var saved=new WorkshopQueueSave{Items=W.Batch(batch.Originals,[],batch.Upgrades),UpgradeBatches=[batch]};
        var bridge=new RetrievalEntry(6,"Bridge",1){Purpose=WorkshopPurpose.Upgrade};
        var next=W.RevisedUpgrades(saved,after,id=>id,[bridge]);
        Check(saved.Items.Sum(x=>x.Quantity)==51 && next!=null && next.Sum(x=>x.Quantity)==31 &&
            W.Batch(batch.Originals,[],next).Sum(x=>x.Quantity)==48 &&
            next.SelectMany(x=>Enumerable.Repeat(x.ItemId,x.Quantity)).Order()
                .SequenceEqual(W.Changes(after).Select(id=>(uint)id).Order()),
            "51 to 48 with four dropped upgrades, one new bridge and 17 unchanged frame originals");
        Check(W.RevisedUpgrades(saved,after,id=>id,[bridge with{Quantity=2}])==null &&
            W.RevisedUpgrades(saved,after,id=>id,[bridge with{ItemId=26}])==null,
            "no duplicate or unrelated replacements");
        Console.WriteLine($"PASS 959 2+2 workshop · {checks} checks · modified reuse, EXP, shifts, queue and delivery");
    }
}
