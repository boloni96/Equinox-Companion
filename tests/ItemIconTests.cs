using System.Runtime.CompilerServices;
using EquinoxCompanion;

internal static class ItemIconTests
{
    private sealed class Bags:IRetrievalPort
    {
        internal int Count;
        public bool ContextMatches=>true;
        public bool Prepare()=>true;
        public bool Select(ulong id)=>true;
        public bool OpenInventory(ulong id)=>true;
        public RetrievalSlot[] Read(ulong id)=>[new(7,1,10000,3,true)];
        public int Held(uint item)=>Count;
        public bool Withdraw(ulong id,RetrievalSlot slot,int quantity)=>true;
        public bool Close(ulong id)=>true;
        public void Release(){}
    }

    [ModuleInitializer] internal static void Run()
    {
        int checks=0,reads=0;
        void Check(bool ok,string label)
        {
            if(!ok)throw new InvalidOperationException("Item icons · "+label);
            checks++;
        }
        var icons=new ItemIconIndex(id=>{reads++;return id==7?70u:0u;});
        uint Lookup(uint raw,Dictionary<uint,uint>? catalog=null)=>icons.Resolve(ItemIconIndex.BaseItem(raw),catalog);
        Check(Lookup(0)==0&&Lookup(2_000_007)==0&&Lookup(uint.MaxValue)==0&&reads==0,"empty and invalid slots");
        Check(Lookup(7)==70&&Lookup(1_000_007)==70&&Lookup(500_007)==70&&reads==1,"base ID cached before Organizer loads");
        Check(Lookup(8)==0&&Lookup(8)==0&&reads==2,"unavailable icon cached");
        var catalog=new Dictionary<uint,uint>{{7,77},{8,80},{9,90}};
        Check(Lookup(8,catalog)==80&&Lookup(9,catalog)==90&&Lookup(7,catalog)==77&&reads==2,"late catalog takes precedence");
        catalog[7]=0;
        Check(Lookup(7,catalog)==70&&reads==2,"catalog gap uses cached game row");

        DeliveryItem[] requested=[new(7,false,5),new(7,true,3),new(8,false,1)];
        string Name(DeliveryItem i)=>i.Hq?"HQ":"NQ";
        var exact=DeliveryDisplayLine.Create("Handoff",requested,Name);
        Check(exact.Entries.Select(e=>e.Item).SequenceEqual(requested)&&exact.Entries[1].Text=="3 × HQ","offer preserves order, identity and HQ");
        var partial=DeliveryDisplayLine.Create("Stop",requested,Name,i=>i.ItemId==8?1:i.Hq?null:2);
        Check(partial.Heading=="Stop · Saved · need"&&partial.Entries.Length==2&&partial.Entries[0].Text=="3 × NQ"&&
            partial.Entries[1].Item==requested[1]&&partial.Entries[1].Text=="? (up to 3) × HQ","known shortage, unknown count and stocked item");
        var full=DeliveryDisplayLine.Create("",requested,Name,i=>i.Quantity,true);
        Check(full.Heading=="Live · stocked"&&full.Entries.Length==0,"live stocked target");
        Check(requested[0].Quantity==5&&requested[1].Quantity==3,"summary does not change the plan");

        var bags=new Bags();
        var run=new RetrievalRun(bags);
        var now=DateTimeOffset.UtcNow;
        run.Start([1],[new(7,"Item",1)],true,now);
        Check(run.ActiveSlot==null,"no withdrawal before inventory read");
        for(int i=0;i<4;i++)run.Tick(now);
        Check(run.ActiveSlot is {ItemId:7,Hq:true,Slot:3},"correct HQ item before withdrawal");
        run.Tick(now);
        Check(run.ActiveSlot?.ItemId==7,"pending receipt");
        bags.Count=1;run.Tick(now);
        Check(run.ActiveSlot==null,"no stale withdrawal after confirmation");
        run.Stop("Stopped");
        Check(run.ActiveSlot==null,"no stale withdrawal after stopping");
        Console.WriteLine($"PASS 940 · {checks} cases for item icons, delivery amounts and active withdrawals");
    }
}
