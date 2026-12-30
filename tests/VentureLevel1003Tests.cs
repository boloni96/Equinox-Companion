using System.Runtime.CompilerServices;
using System.Text.Json;
using EquinoxCompanion;
using Prep=EquinoxCompanion.VentureLevelPreparation;

internal static class VentureLevel1003Tests
{
    [ModuleInitializer] internal static void Run()
    {
        int checks=0;
        void Check(bool ok,string label)
        {
            if(!ok)throw new InvalidOperationException("Venture leveling · "+label);
            checks++;
        }

        static SupplyOwner Owner(int combat,int gathering)
        {
            var levels=new int[19];
            levels[1]=levels[5]=combat;
            levels[16]=levels[17]=levels[18]=gathering;
            return new(1,9,2000,90000,levels);
        }
        static VentureProfile At(int job,int level,uint task=0,long timer=0)=>
            new(new VentureRetainer("1","Retainer",job,level,task,timer,0,0,0));
        var waiting=new VentureOrder(false,VentureMode.Level,"saved","progress");
        var host=Owner(91,1);
        var trainee=At(5,1);
        var active=Prep.Enable(trainee,waiting,host,false);
        Check(active==(waiting with{Enabled=true,QuickAtTen=true}),"enable leveling without replacing the class, plan or reset");
        Check(active.EffectiveMode(9)==VentureMode.Level && active.EffectiveMode(10)==VentureMode.Quick &&
            active.EffectiveMode(35)==VentureMode.Quick,"switch exactly at level ten");
        Check(active.RecheckAfterReward(1) && active.RecheckAfterReward(9) && !active.RecheckAfterReward(10),
            "re-read after collection even if several levels could be gained");
        Check(!(active with{Enabled=false}).RecheckAfterReward(9),"disabled orders do not trigger reward checks");
        var plain=waiting with{Enabled=true};
        Check(plain.EffectiveMode(10)==VentureMode.Level && !plain.RecheckAfterReward(9),
            "existing level-only orders keep leveling");
        foreach(var mode in new[]{VentureMode.Plan,VentureMode.Repeat,VentureMode.Collect,VentureMode.Quick})
        {
            var existing=active with{Mode=mode};
            Check(existing.EffectiveMode(10)==mode && !existing.RecheckAfterReward(9) &&
                Prep.Inspect(trainee,existing with{Enabled=false},host,false)==LevelPreparation.Unchanged &&
                Prep.Enable(trainee,existing with{Enabled=false},host,false)==(existing with{Enabled=false}),
                "leave "+mode+" orders untouched");
        }
        var wire=JsonSerializer.Serialize(active);
        Check(JsonSerializer.Deserialize<VentureOrder>(wire)==active,"paired order round trip keeps the level-ten option");
        Check(!JsonSerializer.Serialize(plain).Contains(nameof(VentureOrder.QuickAtTen)),
            "ordinary assignments retain their existing wire format");
        var legacy=JsonSerializer.Deserialize<VentureOrder>("""{"Enabled":true,"Mode":3,"Plan":"saved","Reset":"progress"}""");
        Check(legacy==plain,"old paired orders default to level only");

        void Skip(VentureProfile profile,SupplyOwner? owner,LevelPreparation reason,bool held=false)
        {
            Check(Prep.Inspect(profile,waiting,owner,held)==reason &&
                Prep.Enable(profile,waiting,owner,held)==waiting,"preserve blocked order · "+reason);
        }
        Skip(At(0,0),host,LevelPreparation.Unchanged);
        Skip(trainee,host,LevelPreparation.OnHold,true);
        Skip(new VentureProfile(trainee.Row,"Retainer inventory"),host,LevelPreparation.CheckBell);
        Skip(trainee,null,LevelPreparation.CheckBell);
        Skip(At(16,1),Owner(91,0),LevelPreparation.CheckBell);
        Skip(At(5,0),host,LevelPreparation.CheckBell);
        Skip(At(5,92),host,LevelPreparation.CheckBell);
        Skip(At(5,5,7,0),host,LevelPreparation.CheckBell);
        Skip(At(16,1),host,LevelPreparation.OwnerCap);
        Skip(At(17,3),Owner(91,9),LevelPreparation.OwnerCap);
        Check(Prep.Inspect(trainee,plain,host,false)==LevelPreparation.Ready &&
            Prep.Enable(trainee,plain,host,false)==active,"add the switch to an enabled Level order without toggling it");
        Check(Prep.Inspect(trainee,active,host,false)==LevelPreparation.Unchanged &&
            Prep.Enable(trainee,active,host,false)==active,"do not offer an enrolled trainee again");
        Check(Prep.Enable(At(16,1),plain,host,false)==plain &&
            Prep.Enable(trainee,plain,host,true)==plain,"enabled blocked retainers are untouched");
        Check(Prep.Enable(At(16,9),waiting,Owner(91,10),false)==active,"owner level ten permits the transition");
        var quick=waiting with{Enabled=true,Mode=VentureMode.Quick};
        Check(Prep.Enable(At(16,10),waiting,Owner(91,10),false)==quick,"Quick can start at the owner's level-ten cap");
        Check(Prep.Enable(At(5,35,VenturePolicy.Quick,1700000000),plain,host,false)==quick,
            "enabled level 35 with an existing completed Quick goes straight to Quick");
        Check(Prep.Enable(At(1,9,7,2100000000),plain,host,false)==active,
            "allow enrollment during a running venture");

        // Report mix: 10 existing Quick, 16 new combat trainees, one level 35
        // with a completed venture, and 30 gatherers with level-one owner jobs.
        int unchanged=0,blocked=0,ready=0,leveling=0,immediate=0,alreadyEnabled=0;
        for(int i=0;i<57;i++)
        {
            var owner=i<10?Owner(100,100):host;
            var order=i<10?quick:waiting;
            var profile=i switch
            {
                <10=>At(16,100,VenturePolicy.Quick,1700000000),
                <25=>At(5,1),25=>At(1,1),26=>At(5,35,7,1700000000),
                <41=>At(16,1),<54=>At(17,1),_=>At(18,1)
            };
            var result=Prep.Inspect(profile,order,owner,false);
            var next=Prep.Enable(profile,order,owner,false);
            var updated=i is >=10 and <27?plain:order;
            if(updated.Enabled && Prep.Inspect(profile,updated,owner,false)==LevelPreparation.Ready &&
                Prep.Enable(profile,updated,owner,false)==next)alreadyEnabled++;
            if(result==LevelPreparation.Unchanged && next==order)unchanged++;
            if(result==LevelPreparation.OwnerCap && next==order)blocked++;
            if(result==LevelPreparation.Ready && next.Enabled)
            {
                ready++;
                if(next==active)leveling++;
                if(next==quick)immediate++;
            }
        }
        Check(unchanged==10 && blocked==30 && ready==17 && leveling==16 && immediate==1,
            "preserve ten Quick and thirty owner-capped retainers, start sixteen trainees and one immediate Quick");
        Check(alreadyEnabled==17,"after combat retainers are enabled, preview the same 17 without touching gatherers or Quick");
        Console.WriteLine($"PASS Companion 1003 · {checks} retainer leveling checks");
    }
}
