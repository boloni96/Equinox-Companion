using System.Runtime.CompilerServices;
using A=EquinoxCompanion.SubmarineJobOptimizer;
using B=EquinoxCompanion.SubmarineBuildSearch;
using P=EquinoxCompanion.SubmarineProgression;

internal static class TrainingReserve1051Tests
{
    [ModuleInitializer] internal static void Run()
    {
        int checks=0;
        void Check(bool ok,string text){
            if(!ok)throw new InvalidOperationException("EXP reserve · "+text);
            checks++;
        }
        // Make one delivered part valuable only to EXP until the rest of the
        // gil kit arrives. A complete-route search alone would miss the claim.
        foreach(ushort part in P.GilKit()){
            var parts=new B.Part[41];
            for(ushort id=1;id<=4;id++)parts[id]=new(id,1,5,0,0,0,0,0,1);
            parts[part]=new(part,50,20,0,150,0,0,0,6);
            var chart=new A.Chart(parts,[
                new(0,1,default,0,0,0,0),new(1,1,default,10,600,1,100),new(2,1,default,180,600,1,2000)],
                [new(new("OJ",1200,10000),[1],[0,0,0,0,0])]);
            A.Vessel Vessel(int slot)=>new(slot,new(90,80,100,100,0,0,0),[3,4,1,2]);
            A.Vessel[] ships=[Vessel(0),Vessel(1),Vessel(2),Vessel(3)];
            var bags=new int[41];bags[part]=1;
            var chest=new int[41];chest[part]=1;
            var items=new A.Stock(bags,chest,5,true);
            var pair=new A.Request(chart,ships[0],ships[2],items,true,false){
                GilPriority=3,GilPairs=[(0,2),(1,3)],Fleet=ships,Home=4,ProtectStarterKits=true};
            Check(A.Live(pair with{ProtectStarterKits=false}).Pick?.Level.Parts.Contains(part)==true,
                "unreserved EXP would spend the loose part");
            Check(A.Live(pair).Pick==null && A.Shopping([pair],4,items).Length==0,
                "paired EXP leaves the two incomplete kits untouched");
            var solo=pair with{Gil=ships[2],SoloOrder="Level up"};
            Check(A.Live(solo).Pick==null,"solo EXP cannot spend either copy");
            var extra=chest.ToArray();extra[part]++;
            Check(A.Live(pair with{Items=items with{Chest=extra}}).Pick?.Level.Parts.Contains(part)==true,
                "a third free copy can improve EXP without costing a gil job");
            Check(chest[part]==1 && bags[part]==1,"reservation calculation leaves physical stock unchanged");
        }
        Console.WriteLine($"Training reserves 1051 · {checks} checks passed");
    }
}
