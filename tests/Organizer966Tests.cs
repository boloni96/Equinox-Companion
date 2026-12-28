using System.Runtime.CompilerServices;
using EquinoxCompanion;

internal static class Organizer966Tests
{
    [ModuleInitializer] internal static void Run()
    {
        int checks=0;
        void Check(bool ok,string reason){
            if(!ok)throw new InvalidOperationException("Bulk plan edit · "+reason);
            checks++;
        }
        const string name="Workshop supplies";
        const int count=8_904, max=RetainerRetrieval.MaxQuantity;
        var items=Enumerable.Range(1,count).Select(i=>new RetrievalEntry((uint)i,"Material "+i,1)).ToArray();
        items[1]=new(2,"Copper Ore",7,71,true){Purpose=WorkshopPurpose.Upgrade};
        items[^1]=new(count,"Iron Ore",2);
        var view=new OrganizerPlanRows();
        var ore=view.Search(items,"ore");
        var all=PlanAmountEdit.Create(name,items,null,items,7)!;
        Check(all.Changed==count-1 && all.After.Length==count && all.After.All(e=>e.Quantity==7),
            "all rows including the final page, counting only changes");
        Check(ReferenceEquals(all.Before,items) && items[0].Quantity==1 && items[^1].Quantity==2 &&
            all.After.SequenceEqual(items.Select(e=>e with{Quantity=7})),"order, metadata and original quantities");
        Check(all.CanUndo(name,all.After,null) && !all.CanUndo("Other",all.After,null) &&
            !all.CanUndo(name,all.After.ToArray(),null),"undo is tied to the current plan and item snapshot");
        var current=all.After;
        EntrustSelection? active=null;
        Check(!all.Undo("Other",ref current,ref active) && ReferenceEquals(current,all.After) &&
            all.Undo(name,ref current,ref active) && current.SequenceEqual(items) &&
            !all.Undo(name,ref current,ref active),"undo restores mixed amounts exactly once");
        Check(PlanAmountEdit.Create(name,all.After,null,all.After,7)==null &&
            PlanAmountEdit.Create(name,items,null,view.Search(items,"missing"),5)==null,"no changes or no matches");
        var scoped=PlanAmountEdit.Create(null,items,null,ore,max)!;
        Check(scoped.Changed==2 && scoped.After[1].Quantity==max && scoped.After[^1].Quantity==max &&
            scoped.After.Count(e=>e.Quantity==1)==count-2,"unsaved list changes only search matches");

        var settings=new EntrustSelection(new(){{2,4},{5,9}},new(){{20,6}},[2]);
        var keep=PlanAmountEdit.Create(name,items,settings,ore,8)!;
        var updated=keep.AfterEntrust!;
        Check(keep.Changed==1 && keep.After.SequenceEqual(items) && updated.Keep[count]==8 &&
            updated.Keep[2]==4 && updated.Keep[5]==9 && updated.CategoryKeep[20]==6 &&
            updated.Protected.Single()==2,"scoped Keep skips protected items and preserves category rules");
        Check(ReferenceEquals(keep.BeforeEntrust,settings) && !settings.Keep.ContainsKey(count) &&
            keep.CanUndo(name,keep.After,updated) && !keep.CanUndo(name,keep.After,updated with{}),
            "undo preserves the original Keep map and rejects replacement settings");
        var reset=PlanAmountEdit.Create(name,keep.After,updated,keep.After,0)!;
        var cleared=reset.AfterEntrust!;
        Check(reset.Changed==2 && cleared.Keep[2]==4 && cleared.Keep.GetValueOrDefault(5u)==0 &&
            cleared.Keep.GetValueOrDefault((uint)count)==0 && updated.Keep[count]==8 &&
            PlanAmountEdit.Create(name,reset.After,cleared,reset.After,0)==null,"zero resets editable Keep amounts");
        current=reset.After;
        active=cleared;
        Check(reset.Undo(name,ref current,ref active) && ReferenceEquals(active,updated) &&
            current.SequenceEqual(items),"undo restores original Keep settings without changing item quantities");
        void Invalid(EntrustSelection? entrust,int amount){
            try{PlanAmountEdit.Create(name,items,entrust,items,amount);}
            catch(ArgumentOutOfRangeException){checks++;return;}
            throw new InvalidOperationException("Bulk plan edit accepted an invalid amount");
        }
        Invalid(null,0);Invalid(null,max+1);Invalid(settings,-1);Invalid(settings,max+1);

        var path=Path.Combine(Path.GetTempPath(),"bulk-plan-"+Guid.NewGuid().ToString("N")+".json");
        try{
            var config=new Configuration{RetrievalPresets=[new(name,all.After,Multiplier:2,PlanId:"bulk"),
                new("Entrust",keep.After,Entrust:updated,PlanId:"keep")]};
            ConfigurationFile.Save(path,config.Snapshot());
            var saved=ConfigurationFile.Load(path)!.RetrievalPresets;
            Check(saved[0].Items.SequenceEqual(all.After) && saved[0].Multiplier==2 && saved[0].PlanId=="bulk" &&
                saved[1].Entrust!.Keep[count]==8 && saved[1].Entrust!.Protected.Single()==2,"save and reopen both plans");
        }finally{File.Delete(path);}
        Console.WriteLine($"PASS 966 Organizer · {checks} checks · {count} rows · bulk quantity, Keep, search and undo");
    }
}
