using EquinoxCompanion;
using System.Runtime.CompilerServices;
using System.Text.Json;

internal static class AdventureRewards943Tests
{
    [ModuleInitializer] internal static void Run()
    {
        static void Check(bool yes,string message){
            if(!yes)throw new InvalidOperationException("Adventure rewards · "+message);
        }
        var rule=new AdventureTaskRule("reward",Cid:"owner",ItemId:52640);
        var bell=new AdventureTask("task","Sleigh Bell · Obtained","Character",true,false,"Held",true,rule,"inventory");
        var other=bell with{Id="second",Rule=rule with{Cid="other",ItemId=111}};
        var chair=bell with{Id="chair",Rule=rule with{ItemId=222}};
        var quest=bell with{Id="quest",Rule=rule with{Kind="event",ItemId=333}};
        AdventureBoard Board(AdventureTask entry)=>new("id","generation","now","multi","Event",
            [new AdventureStop("World","Player","",1,[entry,chair,quest,other])],0,1);
        var board=Board(bell);
        var changes=new HashSet<uint>();
        AdventureTaskPresentation.QueueRewardChanges([board],"owner",[222,100],[111,333,52640,100],changes);
        Check(changes.SetEquals(new uint[]{222,52640}),"only matching actor and actual reward gains/losses");
        changes.Clear();
        AdventureTaskPresentation.QueueRewardChanges([board],"owner",[222,52640],[52640,222],changes);
        Check(changes.Count==0,"unchanged holdings");
        var learned=bell with{RewardState="unlocked"};
        Check(AdventurePolicy.Reconcile([board],[Board(learned)],false)[0]!=board,"same completion, new ownership status");
        Check(AdventureTaskPresentation.RewardLabel(learned)=="Unlocked"&&
            AdventureTaskPresentation.RewardLabel(bell)=="In inventory"&&AdventureTaskPresentation.RewardLabel(quest)=="","state labels");
        Check(AdventureTaskPresentation.RewardLabel(bell with{RewardState="unlocked-inventory"})=="Unlocked + in inventory","spare copy");
        var old=JsonSerializer.Deserialize<AdventureTask>("""{"Id":"legacy","Label":"Event","Group":"Owner","Done":true,"ServerConfirmed":true,"Rule":{"Kind":"reward"}}""")!;
        Check(AdventureTaskPresentation.RewardLabel(old)=="Collected"&&
            AdventureTaskPresentation.RewardHint(old).Contains("unknown"),"older servers do not prove item use");
        Check(AdventureTaskPresentation.Split(bell.Label,"reward").Label=="Sleigh Bell","copy keeps original clean name");
        Console.WriteLine("PASS 943 · reward ownership labels, character isolation, collection priority and legacy tasks");
    }
}
