using System.Runtime.CompilerServices;
using EquinoxCompanion;

internal static class GcMaterials1032Tests
{
    [ModuleInitializer] internal static void Run()
    {
        int checks=0;
        void Check(bool ok,string why)
        {
            if(!ok)throw new InvalidOperationException("GC materials · "+why);
            checks++;
        }
        var output=new GcRequest(9,1100,6,false,false,0,0,2);
        var ore=new GcRequest(16,1101,10,false,false,0,0,3);
        var needs=GcRequestPolicy.Combine("main",[("main",[output]),("alt",[output,ore])]);
        Check(needs[1100]==10 && needs[1101]==7,"deduct the recipient's bags, reserve the carrier's own items");
        var recipes=new Dictionary<uint,RetrievalRecipe[]>{
            [1100]=[new(123,1100,2,[new(1101,"Ore",3),new(1102,"Flux",1)],"Blacksmith")]};
        var plan=CraftingPreparation.Build(needs.Select(x=>new RetrievalEntry(x.Key,x.Key==1100?"Tool":"Ore",x.Value)),
            recipes,new Dictionary<uint,int>{{1100,2},{1101,4}},new Dictionary<uint,int>{{1100,2},{1101,5},{1102,1}},true);
        Check(plan.Steps.Single().Crafts==3 && plan.Withdraw.Single(x=>x.ItemId==1100).Quantity==2,
            "allocate stored outputs before expanding the recipe");
        int calls=0;
        var split=GcMaterialSplit.Split(plan,id=>{calls++;return id==1101;});
        Check(calls==2 && split.Gather.Single()==new RetrievalEntry(1101,"Ore",7),
            "merge provisioning and crafting demand before deducting supply once");
        Check(split.Buy.Single()==new RetrievalEntry(1102,"Flux",2),"shop only for the ungatherable remainder");
        var list=WorkshopGatherList.Build(split.Gather,true,_=>true,_=>new(4,5));
        Check(list.Materials.Single().Target==16,"restore only the inventory counted by GBR");
        Check(GcMaterialSplit.SameNeeds(plan,plan with {Steps=plan.Steps.ToArray()}) &&
            !GcMaterialSplit.SameNeeds(plan,plan with {Missing=[]}) &&
            !GcMaterialSplit.SameNeeds(plan,plan with {Steps=[]}) &&
            !GcMaterialSplit.SameNeeds(plan,plan with {Withdraw=[]}),"reject stale shortages, recipes or withdrawals");
        Check(GcMaterialSplit.ShoppingPages([]).Length==0,"no shopping list for a complete plan");
        var pages=GcMaterialSplit.ShoppingPages(Enumerable.Range(1,MarketShopping.MaxItems+1)
            .Select(i=>new RetrievalEntry((uint)(i+1000),"Item "+i,i)));
        Check(pages.Length==2 && pages[0].Length==MarketShopping.MaxItems && pages[1].Single().Quantity==MarketShopping.MaxItems+1,
            "split large shopping lists at the market limit");
        var saved=new MarketShoppingList{Name="Daily #2",Items=[new("Done",0),new("Flux",2)]};
        Check(GcMaterialSplit.SamePage(saved,"Daily",[new("Flux",2)]) &&
            !GcMaterialSplit.SamePage(saved,"Daily",[new("Flux",3)]) &&
            !GcMaterialSplit.SamePage(saved,"Different",[new("Flux",2)]),"reuse only identical outstanding shopping quantities");
        Console.WriteLine($"GC materials 1032 · {checks} checks passed");
    }
}
