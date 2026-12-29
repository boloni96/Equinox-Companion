using System.Runtime.CompilerServices;
using EquinoxCompanion;
using Live=EquinoxCompanion.WorkshopLivePolicy;

internal static class WorkshopMaterials1000Tests
{
    [ModuleInitializer] internal static void Run()
    {
        int checks=0;
        void Check(bool ok,string label)
        {
            if(!ok)throw new InvalidOperationException("Live workshop materials · "+label);
            checks++;
        }
        var projects=new Dictionary<uint,WorkshopProject>{
            [300]=new(1,300,"Stern",[[new(201,"Ingot",5,2)]],1,1),
            [301]=new(2,301,"Bow",[[new(202,"Rivet",1,1)],[new(201,"Ingot",5,3)],[new(203,"Plate",1,1)]],1,1)};
        RetrievalEntry[] queue=[..Enumerable.Repeat(new RetrievalEntry(300,"Stern",1),16),
            ..Enumerable.Repeat(new RetrievalEntry(301,"Bow",1),50)];
        var batch=Live.Supplies(queue,16,projects,null);
        var all=Live.Supplies(queue,66,projects,null);
        Check(batch.Length==16 && batch.Sum(part=>part.Single().RemainingQuantity)==160 &&
            all.Length==66 && all[16][0].ItemId==202,"projects 1–16 stay separate from later bow materials");
        var phase=new WorkshopPhase(301,1,3,[new(201,"Ingot",5,3,1)]);
        var started=Live.Supplies(queue[16..],2,projects,phase);
        Check(started[0].Length==2 && started[0][0].RemainingQuantity==10 && started[0][1].ItemId==203 &&
            started[1].Length==3 && started[1][1].RemainingQuantity==15,"apply live progress only to the first copy");
        bool Reject(int count,WorkshopPhase? current)
        {
            try{Live.Supplies(queue,count,projects,current);return false;}
            catch(Exception ex) when(ex is InvalidOperationException or ArgumentException){return true;}
        }
        Check(Reject(1,phase) && Reject(67,null),"reject changed projects and invalid ranges");

        var recipes=new Dictionary<uint,RetrievalRecipe[]>{[201]=[new(101,201,2,[new(200,"Ore",3)],"BSM")]};
        PreparationPlan Plan(int nq,int hq,int ore,params WorkshopBulkStock[] stored)=>
            WorkshopBatchPolicy.Prepare(batch[0],0,new(){{201,nq+hq},{200,ore}},new(){{201,hq}},stored,recipes,true).Plan;
        var before=Plan(0,0,6);
        var ingot=before.Rows.Single(r=>r.ItemId==201);
        var raw=before.Rows.Single(r=>r.ItemId==200);
        Check(ingot.MissingIngredients.Single()=="Ore" && raw.Missing==9 &&
            Live.Show(ingot,0) && Live.Show(raw,0) && !Live.Show(ingot,1) && Live.Show(raw,1),
            "name the ingredient on the blocked craft but count the shortage only once");
        Check(Live.Show(ingot,2) && !Live.Show(raw,2) && Live.Show(ingot,4) && !Live.Show(raw,4) &&
            Live.Show(raw,5) && !Live.Show(ingot,5),"craft, turn-in and ingredient filters");
        var updated=Plan(4,0,0);
        Check(before.Steps.Single().Crafts==5 && updated.Steps.Single().Crafts==3 &&
            updated.Missing.Single().Quantity==9,"two finished crafts consume six ore without increasing the shortfall");
        Check(Plan(8,2,3).Steps.Single().Crafts==1 && Plan(5,5,0).Steps.Length==0,
            "respect complete NQ and HQ sets while crafting");
        var covered=Plan(8,2,0,new WorkshopBulkStock(201,2,false,true)).Rows.Single();
        Check(!Live.Show(covered,0) && Live.Show(covered,3) && covered.Retainers==2 &&
            !Live.Show(Plan(10,0,0).Rows.Single(),0),"retain stored and completed items in the full view only");

        var last=DateTimeOffset.UnixEpoch;
        Check(Live.Refresh(last,default,false),"display immediately after resuming");
        Check(!Live.Refresh(last.AddMilliseconds(999),last,true) && Live.Refresh(last.AddSeconds(1),last,true),
            "throttle repeated quick synthesis changes without delaying every update");
        Check(!Live.Refresh(last.AddSeconds(4),last,false) && Live.Refresh(last.AddSeconds(5),last,false),
            "refresh even if an inventory notification was missed");
        Console.WriteLine($"PASS Companion 1000 · {checks} live workshop material checks");
    }
}
