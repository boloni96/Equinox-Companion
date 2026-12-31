using System.IO.Compression;
using System.Runtime.CompilerServices;
using System.Text.Json;
using EquinoxCompanion;

internal static class GatherListStart1045Tests
{
    private sealed record FakeItem(uint ItemId);

    // Mirror the native v6 import contract, including the unusual FromConfig
    // return value, which reports migrations rather than success.
    private sealed class FakeList
    {
        public string Name { get; set; } = "";
        public bool Enabled { get; set; }
        public bool Fallback { get; set; }
        public Dictionary<FakeItem,uint> Quantities { get; } = [];
        public struct Config
        {
            internal JsonElement Json;
            internal static bool FromBase64(string data,out Config cfg)
            {
                cfg=default;
                using var stream=new GZipStream(new MemoryStream(Convert.FromBase64String(data)),CompressionMode.Decompress);
                if(stream.ReadByte()!=6)return false;
                using var document=JsonDocument.Parse(stream);
                cfg.Json=document.RootElement.Clone();
                return true;
            }
        }

        public static bool FromConfig(Config cfg,out FakeList list)
        {
            var json=cfg.Json;
            list=new(){
                Name=json.GetProperty("Name").GetString()!,
                Enabled=json.GetProperty("Enabled").GetBoolean(),
                Fallback=json.GetProperty("Fallback").GetBoolean()
            };
            foreach(var item in json.GetProperty("ItemIds").EnumerateArray()){
                uint id=item.GetUInt32();
                if(json.GetProperty("EnabledItems").GetProperty(id.ToString()).GetBoolean())
                    list.Quantities.Add(new(id),json.GetProperty("Quantities").GetProperty(id.ToString()).GetUInt32());
            }
            return false;
        }
    }

    private const string Title="Equinox GC";
    private const uint Ore=100,Fish=103,Other=105;
    private sealed class Manager
    {
        internal readonly FakeList Primary=new(){Name=Title,Enabled=true,Quantities={ [new(Ore)]=150,[new(Other)]=35 }};
        internal readonly FakeList Extra=new(){Name="Second",Enabled=true,Quantities={ [new(Ore)]=80 }};
        internal readonly FakeList Backup=new(){Name="Fallback",Enabled=true,Fallback=true,Quantities={ [new(Ore)]=500 }};
        internal readonly FakeList Inactive=new(){Name="Disabled",Quantities={ [new(Fish)]=400 }};
        private readonly List<FakeList> lists;
        public IEnumerable<FakeList> Lists=>lists;
        public List<(FakeItem Item,uint Quantity)> ActiveItems { get; }=[];
        public List<(FakeItem Item,uint Quantity)> FallbackItems { get; }=[];
        internal bool RefuseList,RefuseStart,WrongTarget,Running,OwnerChanged,TargetChanged;
        internal bool Ready=true;
        internal int Starts;
        internal Manager()
        {
            lists=[Primary,Extra,Backup,Inactive];
            SetActiveItems();
        }
        public void AddList(FakeList list,object? folder=null){lists.Add(list);SetActiveItems();}
        public void DeleteList(FakeList list){lists.Remove(list);SetActiveItems();}
        public void ToggleList(FakeList list)
        {
            if(!list.Enabled && RefuseList)return;
            list.Enabled=!list.Enabled;
            if(OwnerChanged)Ready=false;
            SetActiveItems();
        }
        public void Save(){ }
        public void SetActiveItems(bool removeCompletedItems=false)
        {
            ActiveItems.Clear();
            FallbackItems.Clear();
            foreach(var group in lists.Where(l=>l.Enabled)
                .SelectMany(l=>l.Quantities.Select(p=>(l.Fallback,p.Key,p.Value)))
                .GroupBy(p=>(p.Fallback,p.Key))){
                var rows=group.Key.Fallback?FallbackItems:ActiveItems;
                uint amount=(uint)group.Sum(p=>(long)p.Value);
                if(WrongTarget && lists.Count>4 && group.Key.Key.ItemId==Fish)amount++;
                rows.Add((group.Key.Key,amount));
            }
        }
        internal uint Goal(uint id)=>ActiveItems.SingleOrDefault(p=>p.Item.ItemId==id).Quantity;
        internal bool Restored()=>lists.SequenceEqual(new[]{Primary,Extra,Backup,Inactive}) &&
            Primary.Enabled && Extra.Enabled && Backup.Enabled && !Inactive.Enabled &&
            Goal(Ore)==230 && Goal(Other)==35 && Goal(Fish)==0 && FallbackItems.Single().Quantity==500;
        internal string Start(WorkshopGatherList list,bool keep=false)=>
            GatherListStart.Start(this,list,Title,keep,()=>Ready,()=>Running,on=>{
                if(on)Starts++;
                Running=on && !RefuseStart;
                if(on && TargetChanged){WrongTarget=true;SetActiveItems();}
            });
    }

    [ModuleInitializer] internal static void Run()
    {
        int checks=0;
        void Check(bool ok,string why)
        {
            if(!ok)throw new InvalidOperationException("GBR start · "+why);
            checks++;
        }
        var plan=WorkshopGatherList.Build([new(Ore,"Ore",420),new(Fish,"Fish",9)],true,_=>true,
            id=>id==Ore?new(50,30):default);
        var single=new Manager();
        var probe=WorkshopGatherList.Build([new(Ore,"Ore",420),new(Fish,"Fish",9),new(Other,"Vendor",20)],
            true,id=>id!=Other,_=>default);
        var counted=GatherListStart.WithLiveCounts(single,probe,t=>t.Id!=Ore?0:t.Count?80:50);
        Check(counted.Materials.SequenceEqual(plan.Materials) && counted.Skipped is [{ItemId:Other}] &&
            single.Restored() && single.Starts==0,"native counts include only GBR-visible inventory and keep skipped items");
        var name=single.Start(plan);
        var created=single.Lists.Single(l=>l.Enabled);
        Check(single.Running && single.Starts==1 && created.Name==name && !created.Fallback,"one active normal list");
        Check(!string.IsNullOrWhiteSpace(name) && !name.Equals(Title,StringComparison.OrdinalIgnoreCase) &&
            single.Primary.Name==Title && single.Lists.Count()==5,"name collision preserves prior list");
        Check(!single.Primary.Enabled && !single.Extra.Enabled && !single.Backup.Enabled && !single.Inactive.Enabled &&
            single.FallbackItems.Count==0,"isolate even fallback lists");
        Check(single.Goal(Ore)==500 && single.Goal(Fish)==9 && single.Goal(Other)==0,"absolute targets include counted stock once");
        var clock=GatherEstimateReader.Measure(GatherEstimateReader.Targets(single,"ActiveItems")!,t=>t.Id==Ore?80:0);
        single.Running=false;
        single.SetActiveItems();
        single.Running=true;
        var resumed=GatherEstimateReader.Measure(GatherEstimateReader.Targets(single,"ActiveItems")!,t=>t.Id==Ore?100:0);
        Check(single.Lists.Single(l=>l.Enabled)==created && clock.Key==resumed.Key && clock.Left-resumed.Left==20,
            "normal list and timer identity survive pause and later storage progress");

        var mixed=new Manager();
        string mixedName=mixed.Start(plan,true);
        var topUp=mixed.Lists.Single(l=>l.Name==mixedName);
        Check(mixed.Running && mixed.Primary.Enabled && mixed.Extra.Enabled && mixed.Backup.Enabled &&
            !mixed.Inactive.Enabled && topUp.Enabled,"preserve existing enabled flags when requested");
        Check(topUp.Quantities[new(Ore)]==270 && mixed.Goal(Ore)==500 && mixed.Goal(Fish)==9 &&
            mixed.Goal(Other)==35 && mixed.FallbackItems.Single().Quantity==500,"top up overlapping primary targets only");
        Check(mixed.Primary.Quantities[new(Ore)]==150 && mixed.Extra.Quantities[new(Ore)]==80 &&
            plan.Materials.Single(m=>m.Source.ItemId==Ore).Target==500,"do not rewrite the prior lists or source plan");
        var covered=new Manager();
        var small=WorkshopGatherList.Build([new(Ore,"Ore",200)],true,_=>true,_=>default);
        Check(covered.Start(small,true)=="" && covered.Running && covered.Starts==1 && covered.Restored(),
            "existing higher goals start without an empty or duplicate list");

        void Reject(Manager m,string reason,bool attempted=false)
        {
            bool running=m.Running;
            try{m.Start(plan);}
            catch(InvalidOperationException){
                Check(m.Restored() && m.Running==running && m.Starts==(attempted?1:0),reason);
                return;
            }
            throw new InvalidOperationException("GBR start accepted · "+reason);
        }
        Reject(new(){Ready=false},"busy character");
        Reject(new(){Running=true},"active gathering keeps running");
        Reject(new(){RefuseList=true},"list validation failure restores previous state");
        Reject(new(){WrongTarget=true},"mismatched active quantities prevent start");
        Reject(new(){OwnerChanged=true},"character change during activation stops before launch");
        Reject(new(){RefuseStart=true},"start refusal restores original flags and targets",true);
        Reject(new(){TargetChanged=true},"changed targets after launch stop gathering and restore lists",true);
        Console.WriteLine($"GBR list start 1045 · {checks} checks passed");
    }
}
