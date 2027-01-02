using System.Runtime.CompilerServices;
using System.Text.Json;
using EquinoxCompanion;

internal static class SubmarinePartTabTests
{
    [ModuleInitializer] internal static void Run()
    {
        int checks=0;
        void Check(bool ok,string reason)
        {
            if(!ok)throw new InvalidOperationException("Replaced part tabs · "+reason);
            checks++;
        }

        var defaults=JsonSerializer.Deserialize<Configuration>("{}")!;
        var saved=JsonSerializer.Deserialize<Configuration>("""{"WorkshopChestTab":1,"EntrustReplacedSubmarineParts":false}""")!;
        Check(defaults.EntrustReplacedSubmarineParts && defaults.WorkshopChestTab==2,"on and tab 2 by default");
        Check(!saved.EntrustReplacedSubmarineParts && saved.WorkshopChestTab==1,"preserve both saved settings");
        uint[] pages=[20000,20001,20002,20003,20004];
        var order=SubmarinePartReturns.DepositPages(defaults.WorkshopChestTab,pages,0);
        Check(order.SequenceEqual(new uint[]{20001,20002,20003,20004,20000}),"start over from tab 2 after loot");
        Check(pages.SequenceEqual(new uint[]{20000,20001,20002,20003,20004}),"keep the loot order intact");
        Check(SubmarinePartReturns.DepositPages(5,pages,0).SequenceEqual(new uint[]{20004,20000,20001,20002,20003}),
            "custom tab wraps once");
        Check(SubmarinePartReturns.DepositPages(2,[20000,20002,20003,22001],1<<2).SequenceEqual(new uint[]{20003,20000}),
            "skip locked, unavailable and crystal tabs");
        Check(SubmarinePartReturns.DepositPages(4,[20000,20001,20002],0).SequenceEqual(new uint[]{20000,20001,20002}),
            "use only unlocked tabs on a smaller FC chest");
        Check(SubmarinePartReturns.DepositPages(2,[],0).Length==0,"no permission never adds a tab");

        var plan=new VoyageExchange(7,0,-1,12,0,"Sub","",[3,4,1,2],[],
            [new(0,0,3,7),new(0,1,4,8)],new(){{3,0},{4,0},{7,1},{8,1}},true);
        var parts=new SubmarinePartReturns();
        var first=new ChestStack(0,1,1003,1,false,1,false);
        var second=first with{Item=1004,Slot=2};
        parts.Begin(plan,[first with{Item=1007},second with{Item=1008}]);
        parts.Complete(plan,[first,second],id=>1000u+id);
        var none=new Dictionary<uint,int>();
        var slot=new ChestStack(order[0],0,0,0,false,0);
        Check(parts.Next([first,second],[slot with{Item=888,Quantity=1}],order[0],none,_=>false,out bool full)==null &&
            full && parts.Pending==null && parts.Left==2,"full first tab leaves both parts untouched");
        slot=slot with{Container=order[1]};
        var move=parts.Next([first,second],[slot],order[1],none,_=>false,out _)!;
        var placed=slot with{Item=first.Item,Quantity=1};
        Check(move.Destination.Container==20002 && parts.Confirm(move,first with{Item=0,Quantity=0},placed),
            "confirm first part in tab 3");
        Check(parts.Next([second],[placed],order[1],none,_=>false,out full)==null && full && parts.Left==1,
            "the first part filled the last slot in tab 3");
        slot=slot with{Container=order[2]};
        move=parts.Next([second],[slot],order[2],none,_=>false,out _)!;
        Check(move.Destination.Container==20003 && parts.Confirm(move,second with{Item=0,Quantity=0},
            slot with{Item=second.Item,Quantity=1}) && parts.Left==0 && parts.Deposited==2,"continue to tab 4 once");
        Console.WriteLine($"PASS · {checks} Auto Submarines replaced part tab checks");
    }
}
