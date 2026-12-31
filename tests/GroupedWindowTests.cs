using System.Runtime.CompilerServices;
using System.Text.Json;
using EquinoxCompanion;
using Use=EquinoxCompanion.WorkshopPurpose;

internal static class GroupedWindowTests
{
    // Mirror only the public list properties used by GBR ownership checks.
    private sealed record GatherItem(uint ItemId);
    private sealed class GatherList(string name,uint quantity)
    {
        public string Name=>name;
        public bool Fallback=>false;
        public bool Enabled{get;set;}=true;
        public Dictionary<GatherItem,uint> Quantities{get;}=new(){[new(7)]=quantity};
    }
    private sealed class Manager
    {
        public List<GatherList> Lists{get;}=[];
        public Dictionary<GatherItem,uint> ActiveItems{get;}=[];
        public Dictionary<GatherItem,uint> FallbackItems{get;}=[];
        public int Saves;
        public void Save()=>Saves++;
        public void SetActiveItems()
        {
            ActiveItems.Clear();
            foreach(var list in Lists.Where(x=>x.Enabled))
                foreach(var (item,count) in list.Quantities)ActiveItems[item]=ActiveItems.GetValueOrDefault(item)+count;
        }
    }

    [ModuleInitializer] internal static void Run()
    {
        int checks=0;
        void Check(bool ok,string why)
        {
            if(!ok)throw new InvalidOperationException("Workshop group boundary · "+why);
            checks++;
        }
        static uint Item(ushort id)=>id switch{4=>21795,24=>24351,_=>0};
        static RetrievalEntry Part(uint id,int count,string group,Use purpose=Use.Upgrade)=>
            new(id,"Project",count){WorkshopGroup=group,Purpose=purpose};
        var normal=Item(4);
        var modified=Item(24);
        var q=new WorkshopQueueSave{Completed=3,Items=[
            Part(normal,10,"A",Use.Registration),Part(normal,10,"B",Use.Registration),
            Part(normal,9,"C",Use.Registration)]};
        Check(WorkshopPartPlan.GroupLength(q)==7,"compressed partial row");
        var window=WorkshopBatchPolicy.Window(q,Item,null);
        Check(window.Length==7&&window.GroupLength==7&&window.Remaining.Length==26,
            "consecutive registration groups keep their full recovery tail");
        q.Completed=10;
        Check(WorkshopPartPlan.GroupLength(q)==10,"first copy of the next group");
        q.Completed=29;
        Check(WorkshopPartPlan.GroupLength(q)==0,"no work after last group");

        q=new(){AutoFrames=true,Completed=1,Items=[
            Part(modified,2,"A"),Part(normal,2,"A",Use.FrameOriginal),
            Part(modified,1,"B"),Part(normal,1,"B",Use.FrameOriginal),
            Part(normal,1,"C",Use.Registration)]};
        var prior=q.Items.ToArray();
        window=WorkshopBatchPolicy.Window(q,Item,null);
        Check(prior.SequenceEqual(q.Items)&&window.Length==2&&window.GroupLength==3&&
            window.Remaining.Select(e=>e.WorkshopGroup).SequenceEqual(["A","A","A","B","B","C"]),
            "preview sorts within each group on a copy");
        Check(WorkshopPartPlan.Schedule(q,Item)&&q.Items.First()==(prior[0] with{Quantity=1})&&
            q.Items.Skip(1).Select(e=>e.ItemId).SequenceEqual([normal,modified,normal,modified,normal]),
            "registration and frame prerequisites never move across a group or completed prefix");
        Check(!WorkshopPartPlan.Schedule(q,Item)&&WorkshopBatchPolicy.Window(q,Item,null).Remaining.SequenceEqual(window.Remaining),
            "preview and committed order agree after repeated scheduling");

        var recipes=new Dictionary<uint,FrameRecipe>{{modified,new(normal,26511,modified)}};
        q=new(){Items=[Part(modified,3,"A"),Part(modified,2,"B")],Completed=1};
        Check(WorkshopFrames.Batch(q,recipes,999).Single().Quantity==2&&
            WorkshopFrames.Batch(q,recipes,1).Single().Quantity==1,"frame demand obeys both limits");
        var original=Part(normal,1,"A",Use.FrameOriginal) with{RecipeId=27,ReadyMaterial=true};
        var spare=Part(normal,1,"A",Use.WeeklySpare);
        var later=Part(normal,1,"B",Use.FrameOriginal);
        q=new(){Items=[Part(modified,2,"A"),spare,original,later,Part(normal,1,"A",Use.FrameOriginal)]};
        WorkshopFrames.InsertBases(q,[Part(normal,2,"",Use.General)]);
        Check(q.FrameBases==2&&q.Items[0]==original&&q.Items[1].WorkshopGroup=="A"&&
            q.Items[1].Purpose==Use.FrameOriginal,"promoted and newly inserted bases retain their own metadata");
        Check(q.Items.Sum(e=>e.Quantity)==7&&q.Items.Contains(spare)&&q.Items[^2]==later&&
            q.Items[^1].WorkshopGroup=="A","do not borrow a spare or a base beyond the first boundary");
        var saved=JsonSerializer.Deserialize<WorkshopQueueSave>(JsonSerializer.Serialize(q))!;
        Check(saved.Items.SequenceEqual(q.Items)&&WorkshopPartPlan.GroupLength(saved)==5,"round-trip group and recipe identity");

        q=new(){Items=[Part(modified,1,""),Part(normal,1,"",Use.FrameOriginal)]};
        Check(!WorkshopPartPlan.Schedule(q,Item)&&WorkshopPartPlan.GroupLength(q)==2,"legacy queue ordering");
        q.Items=[Part(modified,1,""),Part(normal,1,"",Use.Registration)];
        Check(WorkshopPartPlan.Schedule(q,Item)&&q.Items[0].Purpose==Use.Registration,"legacy registration priority");

        static bool Refused(Action action)
        {
            try{action();return false;}catch(InvalidOperationException){return true;}
        }
        var manager=new Manager();
        var user=new GatherList("Existing",3);
        var generated=new GatherList("Workshop",12);
        manager.Lists.AddRange([user,generated]);
        manager.SetActiveItems();
        var owned=new GatherListStart.OwnedRun(manager,generated,"Workshop",new(){[7]=15},new(){[7]=3},[]);
        Check(owned.Verify(manager).Single().Goal==15,"count enabled overlapping demand once");
        Check(Refused(()=>owned.DisableGenerated(new Manager()))&&generated.Enabled,"manager replacement");
        manager.Lists[1]=new GatherList("Workshop",12);
        Check(Refused(()=>owned.DisableGenerated(manager))&&manager.Lists[1].Enabled,"same-name replacement is not ours");
        manager.Lists[1]=generated;
        generated.Quantities[new(7)]=10;
        Check(Refused(()=>owned.DisableGenerated(manager))&&generated.Enabled,"do not change edited targets");
        generated.Quantities[new(7)]=12;
        manager.FallbackItems[new(9)]=3;
        Check(Refused(()=>owned.DisableGenerated(manager))&&manager.Saves==0,"fallback changed before completion");
        manager.FallbackItems.Clear();
        owned.DisableGenerated(manager);
        Check(user.Enabled&&!generated.Enabled&&manager.Saves==1&&manager.ActiveItems.Single().Value==3,
            "disable only the completed group and keep prior orders");
        var existingOnly=new GatherListStart.OwnedRun(manager,null,"",new(){[7]=3},new(){[7]=3},[]);
        existingOnly.DisableGenerated(manager);
        Check(user.Enabled&&manager.Saves==1,"no generated list leaves existing controls untouched");
        Console.WriteLine($"Grouped workshop windows · {checks} checks passed");
    }
}
