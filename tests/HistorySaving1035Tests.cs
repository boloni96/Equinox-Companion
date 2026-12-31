using System.Runtime.CompilerServices;
using EquinoxCompanion;

internal static class HistorySaving1035Tests
{
    [ModuleInitializer] internal static void Run()
    {
        int checks=0;
        void Check(bool ok,string label)
        {
            if(!ok)throw new InvalidOperationException("Configuration history · "+label);
            checks++;
        }
        var dir=Path.Combine(Path.GetTempPath(),"eq-history-"+Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        var path=Path.Combine(dir,"settings.json");
        var original=Path.Combine(dir,"reference.json");
        var cache=new ConfigurationFile.HistoryCache();
        const int block=ConfigurationFile.HistoryCache.BlockSize;
        var actor=new Actor("7","Étoile ✨",3,4,"Shirogane","World");
        var at=DateTimeOffset.Parse("2026-12-31T03:00:00+00:00");
        SyncEvent Item(int i)=>new(i.ToString(),"storage.observed",at.AddSeconds(i),actor,null,
            Storage:new("bag:1","Line\n\"two\" · 日本語",[100,200],
                [new(100,i+1,true,"HQ",[new(1,1,false,true)]),new(200,1,false,"NQ")]));
        var cfg=new Configuration{
            Discoveries=Enumerable.Range(0,3*block).Select(Item).ToList(),
            WorkshopQueues=[new(){Character=7,World=3,House="fc",Items=[new(21792,"Bow",4)],Completed=1}],
            RetrievalPresets=[new("Plan",[new(200,"NQ",2)])],
            SentEvents=["a","b"]
        };
        byte[]? previous=null;
        void Compare(string stage,int expected)
        {
            var snap=cfg.Snapshot();
            ConfigurationFile.Save(original,snap);
            ConfigurationFile.Save(path,snap,cache);
            var data=File.ReadAllBytes(path);
            Check(data.SequenceEqual(File.ReadAllBytes(original)),stage+" · byte-for-byte legacy output");
            Check(cache.Hits==expected,stage+" · reused the right blocks");
            if(previous!=null)Check(previous.SequenceEqual(File.ReadAllBytes(path+".companion-backup")),stage+" · previous file intact");
            previous=data;
            var restored=ConfigurationFile.Load(path)!;
            Check(restored.Discoveries.Select(r=>r.Id).SequenceEqual(cfg.Discoveries.Select(r=>r.Id)) &&
                  restored.WorkshopQueues.Single().Completed==cfg.WorkshopQueues.Single().Completed &&
                  restored.RetrievalPresets.Single().Items.Single().Quantity==2 &&
                  restored.SentEvents.Count==cfg.SentEvents.Count,stage+" · full state restored");
        }
        try
        {
            Compare("first save",0);
            Compare("unchanged",3);
            cfg.WorkshopQueues.Single().Completed=2;
            cfg.SentEvents.Add("receipt");
            cfg.Discoveries.Add(Item(1000));
            Compare("append and update progress",3);
            cfg.Discoveries[block+7]=Item(998) with{Id=cfg.Discoveries[block+7].Id};
            Compare("same ID with replaced contents",1);
            cfg.Discoveries.Reverse();
            Compare("reordered",0);
            cfg.Discoveries.RemoveRange(block,cfg.Discoveries.Count-block);
            Compare("shortened",1);
            cfg.Discoveries.Clear();
            Compare("empty collection",0);
            Check(cache.Bytes==0,"release unused cache");
            cfg.Discoveries=Enumerable.Range(0,block*8).Select(Item).ToList();
            var data=cfg.Snapshot();
            ConfigurationFile.Save(path,data,cache);
            long before=GC.GetAllocatedBytesForCurrentThread();
            ConfigurationFile.Save(original,data);
            long legacy=GC.GetAllocatedBytesForCurrentThread()-before;
            before=GC.GetAllocatedBytesForCurrentThread();
            ConfigurationFile.Save(path,data,cache);
            long warm=GC.GetAllocatedBytesForCurrentThread()-before;
            Check(cache.Hits==8 && File.ReadAllBytes(path).SequenceEqual(File.ReadAllBytes(original)),"repeated save with eight blocks");
            Console.WriteLine($"History saving 1035 · {checks} checks passed · 512 records, writer allocations {legacy:N0} bytes original / {warm:N0} warm");
        }
        finally{Directory.Delete(dir,true);}
    }
}
