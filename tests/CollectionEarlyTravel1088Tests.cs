using System.Runtime.CompilerServices;
using Policy = EquinoxCompanion.CollectionTravelPolicy;
using Step = EquinoxCompanion.CollectionTravelPolicy.Step;

namespace EquinoxCompanion;

internal static class CollectionEarlyTravel1088Tests
{
    [ModuleInitializer]
    internal static void Run()
    {
        int checks=0;
        void Check(bool ok,string reason)
        {
            if(!ok)throw new InvalidOperationException("Early collection travel · "+reason);
            checks++;
        }
        var now=DateTimeOffset.UnixEpoch.AddHours(1);
        Policy.Target? Hint(string venue,string leg="leg-4",int attempt=0,int age=4,string? location=null,uint zone=0)=>
            Policy.Resolve("leg-4",0,leg,attempt,venue,now.AddSeconds(-age),now,"Siren",location,zone);

        Check(Hint("")==null && Hint("market")==null,"no guessed meeting or market fallback");
        Check(Hint("world","leg-3")==null && Hint("estate",attempt:1)==null,"ignore a different leg or attempt");
        Check(Hint("world",age:12)==null && Hint("world",age:-1)==null && Hint("world",age:11)!=null,
            "reject stale and future observations");
        Check(Hint("current",zone:133)==null && Hint("current",location:"Siren")==null &&
            Hint("current",location:"Siren",zone:65536)==null,"public hints require both a world and valid zone");
        var home=Hint("world",location:"Other",zone:133)!.Value;
        Check(home.World=="Siren" && Policy.Next(home,"Siren",128,true,null,false)==Step.Wait,
            "a world-only hint never teleports locally");
        var estate=Hint("estate")!.Value;
        bool visit=NativeTravelPolicy.UsesWorldVisit(1,2,2,2);
        Check(visit && Policy.Next(estate,"Rafflesia",128,visit,null,false)==Step.Visit,
            "a same-region World Visit can select Siren in a different data center");
        Check(Policy.Next(estate,"Rafflesia",128,NativeTravelPolicy.UsesWorldVisit(1,2,2,3),null,false)==Step.Wait &&
            Policy.Next(estate,"Rafflesia",128,false,null,false)==Step.Wait,"no logout or unavailable visit");
        Check(Policy.Next(estate,"Rafflesia",128,true,"Siren",false)==Step.Wait,"one visit attempt per leg");
        Check(Policy.Next(estate,"Siren",128,false,"Siren",false)==Step.Estate,
            "after world arrival a fresh estate hint permits the outdoor approach");
        Check(Policy.Next(estate,"Siren",128,false,"Siren",true)==Step.Wait,"no repeated estate route");
        var house=new SharedHouse("h","1","Free Company house","House","Siren","The Goblet",17,55,
            "Medium","Owner","Company","Tag",null,false,"12345");
        Check(Policy.Estate("Siren","12345",[house,house])==house,"duplicate references resolve to The Goblet W17 P55");
        Check(Policy.Estate("Siren","12345",[house,house with{Plot=54}])==null,"ambiguous addresses wait");
        Check(Policy.Estate("Siren","12345",[house with{World="Other"},house with{FcId="12346"},
            house with{Type="Private house"},house with{Plot=61},house with{Ward=0}])==null,
            "never substitute a private, unrelated or invalid address");
        Check(Policy.Estate("Siren","0",[house with{FcId="0"}])==null,"unknown FC is insufficient");
        var area=Hint("current",location:"Other",zone:128)!.Value;
        Check(area.World=="Other" && Policy.Next(area,"Other",129,false,null,false)==Step.Teleport,
            "a donor away from home uses the observed public zone");
        Check(Policy.Next(area,"Other",128,false,null,false)==Step.Wait &&
            Policy.Next(area,"Other",129,false,null,true)==Step.Wait,"already there or already attempted");
        Check(Policy.Next(area,"Siren",129,true,"Siren",false)==Step.Wait,"do not chase a changed destination");
        var market=Hint("current",location:"Siren",zone:133)!.Value;
        Check(Policy.Next(market,"Siren",128,false,null,false)==Step.Market,"Old Gridania uses its Aethernet route");
        Console.WriteLine($"PASS · {checks} early collection travel checks");
    }
}
