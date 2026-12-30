using System.Runtime.CompilerServices;
using EquinoxCompanion;
using Prep=EquinoxCompanion.VentureLevelPreparation;
using Choice=EquinoxCompanion.VentureQuickChoice;

internal static class VentureQuick1010Tests
{
    [ModuleInitializer] internal static void Run()
    {
        int checks=0;
        void Check(bool ok,string label)
        {
            if(!ok)throw new InvalidOperationException("Venture Quick · "+label);
            checks++;
        }
        static SupplyOwner Owner(int archer,int miner)
        {
            var levels=new int[19];
            levels[5]=archer;
            levels[16]=miner;
            return new(1,9,2000,90000,levels);
        }
        static VentureProfile Profile(int job,int level,uint task=0,long timer=0,string source="")=>
            new(new VentureRetainer($"{job}-{level}","Retainer",job,level,task,timer),source);
        var owner=Owner(90,1);
        var trainee=Profile(5,1);
        var miner=Profile(16,1);
        var ready=Profile(5,10);
        var off=new VentureOrder(false,VentureMode.Plan,"Saved order","reset-id");
        var on=off with{Enabled=true};
        void Blocked(VentureProfile profile,SupplyOwner? host,Choice expected,string label,bool held=false)
        {
            var choice=Prep.QuickChoice(profile,host,held);
            Check(choice==expected && Prep.AssignQuick(off,true,choice)==off &&
                Prep.AssignQuick(on,false,choice)==on,label+" preserves enabled and disabled orders");
        }
        Blocked(Profile(0,0),owner,Choice.NoClass,"No class");
        Blocked(miner,owner,Choice.OwnerCap,"Owner's Miner is only level one");
        Blocked(Profile(16,9),Owner(90,9),Choice.OwnerCap,"Owner's Miner is below ten");
        Blocked(trainee,null,Choice.CheckBell,"Unknown owner");
        Blocked(miner,Owner(90,0),Choice.CheckBell,"No recorded Miner cap");
        Blocked(trainee,owner with{Levels=[]},Choice.CheckBell,"Missing owner level data");
        Blocked(Profile(5,0),owner,Choice.CheckBell,"Unknown retainer level");
        Blocked(Profile(5,1,source:"Retainer inventory"),owner,Choice.CheckBell,"Unverified trainee");
        Blocked(Profile(5,10,source:"Market history"),owner,Choice.CheckBell,"Unverified level ten");
        Blocked(Profile(5,9,7,0),owner,Choice.CheckBell,"Unknown trainee return");
        Blocked(Profile(5,90,VenturePolicy.Quick,0),owner,Choice.CheckBell,"Unknown Quick return");
        Blocked(trainee,owner,Choice.OnHold,"Trainee on hold",true);
        Blocked(ready,owner,Choice.OnHold,"Ready retainer on hold",true);

        var train=Prep.QuickChoice(trainee,owner,false);
        var quick=Prep.QuickChoice(ready,owner,false);
        Check(train==Choice.Train && Prep.QuickChoice(Profile(16,9),Owner(90,10),false)==Choice.Train,
            "training is possible through level nine when the owner can reach ten");
        Check(quick==Choice.Ready && Prep.QuickChoice(ready,null,false)==Choice.Ready &&
            Prep.QuickChoice(Profile(16,35,VenturePolicy.Quick,1_800_000_000),Owner(90,0),false)==Choice.Ready,
            "a verified level ten or higher needs no owner cap to choose Quick");
        var disabled=Prep.AssignQuick(off,off.Enabled,train);
        Check(disabled is {Enabled:false,Mode:VentureMode.Level,QuickAtTen:true} &&
            !disabled.RecheckAfterReward(9),"choosing Quick on an individual disabled trainee keeps it off");
        var enabled=Prep.AssignQuick(off,true,train);
        Check(enabled is {Enabled:true,Mode:VentureMode.Level,QuickAtTen:true} &&
            enabled.EffectiveMode(9)==VentureMode.Level && enabled.RecheckAfterReward(9) &&
            enabled.EffectiveMode(10)==VentureMode.Quick && !enabled.RecheckAfterReward(10),
            "explicitly enabling the trainee switches at ten after a reward");
        Check(Prep.AssignQuick(disabled,false,quick) is {Enabled:false,Mode:VentureMode.Quick,QuickAtTen:false} &&
            Prep.AssignQuick(enabled,true,quick) is {Enabled:true,Mode:VentureMode.Quick,QuickAtTen:false},
            "ready retainers go directly to Quick and clear the training flag");
        var orders=new[]{trainee,miner,ready}.Select(p=>Prep.AssignQuick(off,true,Prep.QuickChoice(p,owner,false))).ToArray();
        Check(orders[0] is {Enabled:true,Mode:VentureMode.Level,QuickAtTen:true} && orders[1]==off &&
            orders[2] is {Enabled:true,Mode:VentureMode.Quick,QuickAtTen:false},
            "Archer 90 and Miner 1 bulk selection trains one, preserves the capped Miner and sends one straight to Quick");
        var direct=on with{Mode=VentureMode.Quick};
        Check(Prep.ShowQuickOrder(direct) && Prep.NeedsQuickTraining(direct,1) &&
            !Prep.NeedsQuickTraining(direct,10) && Prep.ShowQuickOrder(enabled) &&
            !Prep.ShowQuickOrder(on) && !Prep.ShowQuickOrder(on with{Mode=VentureMode.Collect}),
            "preparation includes already configured and direct Quick orders, while leaving other modes alone");
        var batch=Enumerable.Repeat(trainee,16).Append(Profile(5,35)).Concat(Enumerable.Repeat(miner,30))
            .Where(_=>Prep.ShowQuickOrder(direct)).Select(p=>Prep.QuickChoice(p,owner,false)).ToArray();
        Check(batch.Count(c=>c==Choice.Train)==16 && batch.Count(c=>c==Choice.Ready)==1 &&
            batch.Count(c=>c==Choice.OwnerCap)==30,"mixed group still offers all 17 eligible orders");
        Check(Prep.AssignQuick(direct,true,Choice.Ready)==direct && Prep.AssignQuick(enabled,true,Choice.Train)==enabled,
            "no new plan reset for an already configured assignment");
        Console.WriteLine($"PASS Companion 1010 · {checks} venture Quick checks");
    }
}
