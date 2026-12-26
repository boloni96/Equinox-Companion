using EquinoxCompanion;
using System.Runtime.CompilerServices;

internal static class CollectionPolicyTests
{
    [ModuleInitializer]
    internal static void Verify()
    {
        static void Check(bool ok,string label){if(!ok)throw new Exception("Collection "+label);}
        static uint Category(uint item)=>item==405?2u:1u;
        var list=new RetrievalPreset("Entrust Everything",[new(400,"A",1),new(405,"B",1)],
            SendCategories:[1],Entrust:new(new(){{400,3}},new(),[402]));
        var plans=new[]{
            CollectionRule.Snapshot(list,Category),
            CollectionRule.Snapshot(new("Crystals",[new(3,"Crystal",1)]),Category),
            CollectionRule.Snapshot(new("Special",[new(400,"A",10),new(402,"C",1)],Quality:RetrievalQuality.HqOnly,
                Entrust:new(new(){{400,6}},new(),[])),Category)
        };
        var policy=new CollectionPolicy(new("second",128,plans));
        int Keep(TradeItemKey key)=>policy.Keep(key,Category);
        Check(Keep(new(400,true))==6 && Keep(new(400,false))==3,"strict reserve by quality");
        Check(Keep(new(405,false))<0 && Keep(new(402,true))<0 && Keep(new(500,false))<0,"filters cannot expand or undo protection");
        Check(Keep(new(3,false))==0,"crystal plan included");
        Dictionary<TradeItemKey,int> stock=new(){[new(400,true)]=12,[new(402,true)]=12,[new(3,false)]=900};
        Check(CollectionPolicy.Reserve(10,6,5,0)==1,"carry the full relay quantity even with a larger Alt Keep");
        Check(CollectionPolicy.Reserve(2,20,5,15)==15,"unselected inventory stays untouched");
        Check(CollectionPolicy.Reserve(-1,20,5,15)==-1 && CollectionPolicy.Reserve(2,4,5,0)==-1,"reject protected and missing relay items");
        var selected=CollectionPolicy.Select(stock,Keep,false,new Dictionary<TradeItemKey,int>{{new(400,true),4}});
        Check(selected.Length==1 && selected[0]==new DeliveryItem(400,true,4),"unchecked bags preserve existing stock");
        var all=CollectionPolicy.Select(stock,Keep,true,new Dictionary<TradeItemKey,int>());
        Check(all.Length==2 && all.Sum(i=>i.Quantity)==906,"deduplicate and preserve Keep");
        TradeBagSlot[] bags=[new(0,0,400,true,97,99,true),new(1,1,0,false,0,0,false),new(2001,1,3,false,9998,9999,true)];
        var fit=CollectionPolicy.Fit([new(400,true,150),new(400,false,20),new(3,false,5)],bags,_=>99);
        Check(fit.SequenceEqual(new DeliveryItem[]{new(400,true,101),new(3,false,1)}),"capacity accounts for stacks, quality, shared free slots and crystals");
        Check(ItemTradePlan.CanReceiveManifest(fit.Select(i=>new TradeItemAmount(i.ItemId,i.Hq,i.Quantity)).ToArray(),bags,_=>99),"trade manifest fits");
        Check(CollectionPolicy.Fit([new(400,false,8)],bags.Where(b=>b.Item!=0).ToArray(),_=>99).Length==0,"full bags need a handoff");
        Console.WriteLine("PASS collection plan selection, exclusions, Keep, cargo and carrier capacity");
    }
}
