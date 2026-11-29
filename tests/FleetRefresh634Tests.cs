using System.Runtime.CompilerServices;
using EquinoxCompanion;

internal static class FleetRefresh634Tests
{
    [ModuleInitializer]
    internal static void Run(){
        var cache=new BackgroundDisplayProjection<string>(keepVisibleDuringRefresh:true);
        var source=new object();
        if(cache.Get(source,"1",()=>()=>"first")!=null)throw new Exception("Unexpected initial fleet");
        if(!SpinWait.SpinUntil(()=>!cache.Busy,5000)||cache.Get(source,"1",()=>()=>"unused")!="first")
            throw new Exception("First fleet unavailable");
        using var finish=new ManualResetEventSlim();
        try{
            if(cache.Get(source,"2",()=>()=>{finish.Wait();return "next";})!="first" ||
                cache.Get(source,"2",()=>()=>"unused")!="first")throw new Exception("Visible fleet disappeared during refresh");
        }finally{finish.Set();}
        if(!SpinWait.SpinUntil(()=>!cache.Busy,5000)||cache.Get(source,"2",()=>()=>"unused")!="next")
            throw new Exception("Refreshed fleet was not displayed");
    }
}
