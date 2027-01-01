using System.Runtime.CompilerServices;
using EquinoxCompanion;

internal static class AutomationReconnect1070Tests
{
    [ModuleInitializer] internal static void Run()
    {
        int checks=0;
        void Check(bool ok,string scenario)
        {
            if(!ok)throw new InvalidOperationException("Automation reconnect · "+scenario);
            checks++;
        }
        ReconnectKind Owner(bool v=false,bool visit=false,bool fleet=false,bool tour=false,bool shop=false,
            bool move=false,bool travel=false,bool daily=false,bool gather=false,bool craft=false,bool back=false)=>
            AutomationReconnectPolicy.Choose(v,visit,fleet,tour,shop,move,travel,daily,gather,craft,back);
        Check(Owner()==ReconnectKind.None,"manual play and passive watchers");
        Check(Owner(v:true)==ReconnectKind.Venture,"retainer or GC tour");
        Check(Owner(fleet:true,tour:true,shop:true)==ReconnectKind.Fleet,"preempting submarine");
        Check(Owner(tour:true,shop:true)==ReconnectKind.FleetTour,"return between operators");
        Check(Owner(v:true,shop:true)==ReconnectKind.Venture,"preempting retainer tour");
        Check(Owner(v:true,visit:true,shop:true,move:true,travel:true)==ReconnectKind.Workshop,"split GC trip");
        Check(Owner(shop:true,gather:true)==ReconnectKind.Workshop,"gathering a split load");
        Check(Owner(shop:true,craft:true)==ReconnectKind.Workshop,"Artisan sublist");
        Check(Owner(shop:true,move:true)==ReconnectKind.Workshop,"split storage detour");
        Check(Owner(shop:true,travel:true)==ReconnectKind.Workshop,"workshop station trip");
        Check(Owner(daily:true,travel:true)==ReconnectKind.DailyOrders,"daily request");
        Check(Owner(move:true,travel:true)==ReconnectKind.Transfer,"delivery approach");
        Check(Owner(travel:true)==ReconnectKind.Travel,"estate journey");
        Check(Owner(gather:true)==ReconnectKind.Gathering && Owner(craft:true)==ReconnectKind.Crafting,"GC lists");
        Check(Owner(back:true,travel:true)==ReconnectKind.ArtisanReturn,"original crafting spot");
        for(int mask=0;mask<32;mask++)
            Check(AutomationReconnectPolicy.CanRestore((mask&1)!=0,(mask&2)!=0,(mask&4)!=0,(mask&8)!=0,
                (mask&16)!=0)==(mask==23),"login, account, ready, changing zones and inventory "+mask);
        Check(AutomationReconnectPolicy.Grace(false,false,TimeSpan.FromMilliseconds(360)),"empty then populated error window");
        Check(!AutomationReconnectPolicy.Grace(true,false,TimeSpan.Zero) &&
            !AutomationReconnectPolicy.Grace(false,true,TimeSpan.Zero) &&
            !AutomationReconnectPolicy.Grace(false,false,TimeSpan.FromSeconds(8)),"grace is bounded and excludes intentional logout");
        var token=new object();
        Check(AutomationReconnectPolicy.SameOwner(token,token) && !AutomationReconnectPolicy.SameOwner(null,null) &&
            !AutomationReconnectPolicy.SameOwner(token,new object()),"stopped or replaced owner");
        Check(AutomationReconnectPolicy.ValidTarget(21,408,21,0) && AutomationReconnectPolicy.ValidTarget(21,408,21,408) &&
            !AutomationReconnectPolicy.ValidTarget(0,408,0,408) && !AutomationReconnectPolicy.ValidTarget(21,408,22,408) &&
            !AutomationReconnectPolicy.ValidTarget(21,408,21,407),"queue identity including new queue before first visit");
        for(int i=0;i<8;i++)
            Check(AutomationReconnectPolicy.ReturnToWorkshop((i&1)>0,(i&2)>0,ReconnectKind.Workshop,(i&4)>0)==(i==5),
                "return only for a task that was inside and still needs room "+i);
        Check(!AutomationReconnectPolicy.ReturnToWorkshop(true,false,ReconnectKind.Travel,true),"no workshop detour on other travel");
        (uint,int)[] plan=[(2,6),(3,8),(2,3)];
        Check(AutomationReconnectPolicy.Subset(plan,[(2,5),(3,4)]) && AutomationReconnectPolicy.Subset(plan,[]),"partial or finished craft");
        Check(!AutomationReconnectPolicy.Subset(plan,[(2,5),(2,5)]) && !AutomationReconnectPolicy.Subset(plan,[(9,1)]) &&
            !AutomationReconnectPolicy.Subset(plan,[(2,0)]),"no extra crafts, replaced recipes or invalid counts");
        Console.WriteLine($"PASS automation reconnect 1070 · {checks} checks");
    }
}
