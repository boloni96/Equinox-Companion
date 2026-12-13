using EquinoxCompanion;

internal static class AdventureFashionSyncTests
{
    [System.Runtime.CompilerServices.ModuleInitializer]
    internal static void Run()
    {
        var view=new AdventureViewState();
        var empty=new AdventureBoard("weekly","generation","","multi","Fashion",[],0,1,Protocol:2);
        AdventureStop Stop(string world,bool done)=>new(world,"","",0,
            [new(world,"Fashion Report","",done,false,ServerConfirmed:done,Rule:new("fashion",Cid:world))],world,[world]);
        var filled=empty with{Stops=[Stop("A",true),Stop("B",false),Stop("C",false)]};
        var fresh=view.Apply(AdventurePolicy.Reconcile([view.Apply(empty)],[filled],false).Single());
        if(fresh.Index!=0 || AdventurePolicy.FashionWork(fresh)!=(2,3,1))
            throw new Exception("An empty cached round must accept new duties at the same revision");
        var moved=view.Move(fresh,2);
        if(AdventurePolicy.FashionWork(moved)!=(2,3,1))throw new Exception("Next open duty wraps");
        var scored=filled with{Stops=[Stop("A",true),Stop("B",true),Stop("C",false)]};
        var updated=view.Apply(AdventurePolicy.Reconcile([moved],[scored],true).Single());
        if(updated.Index!=2 || !updated.Stops[1].Tasks[0].ServerConfirmed || AdventurePolicy.FashionWork(updated)!=(1,3,2))
            throw new Exception("Same-revision scoring refresh must preserve the local stop");
        if(AdventurePolicy.FashionWork(updated with{Stops=[Stop("A",true)],Index=0})!=(0,1,-1))
            throw new Exception("A completed selection has no next unfinished duty");
        Console.WriteLine("PASS Fashion duties, same-revision scoring, local stop and next unfinished navigation");
    }
}
