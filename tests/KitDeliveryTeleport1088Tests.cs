using System.Runtime.CompilerServices;
using Supply = EquinoxCompanion.SubmarineDelivery;

namespace EquinoxCompanion;

internal static class KitDeliveryTeleport1088Tests
{
    [ModuleInitializer]
    internal static void Run()
    {
        int checks=0;
        void Check(bool ok,string why)
        {
            if(!ok)throw new InvalidOperationException("Kit delivery Teleport · "+why);
            checks++;
        }
        const string fc="1234";
        var c=new SharedCharacter("one","Member","Siren","Aether","NA","Alt",[],"alt",
            FcMember:true,FcId:fc,GameAccountKey:"service",ContentId:"123",TeleportUnlocked:false);
        var locked=new Supply.Contact(c,"sir/alt","Sir / Alt"){PersonId="sir"};
        var ready=locked with{Character=c with{TeleportUnlocked=true}};
        var unknown=locked with{Character=c with{TeleportUnlocked=null}};
        var master=locked with{Character=c with{Id="other",ContentId="234",FcMaster=true}};
        var source=new Supply.Contact(c with{Id="first",ContentId="999",GameAccountKey="main",TeleportUnlocked=true},
            "sir/main","Sir / Main"){PersonId="sir"};
        Check(!locked.CanDeliverTo(fc) && locked.CanReceive(fc),"travel restriction leaves workshop permissions alone");
        Check(ready.CanDeliverTo(fc) && unknown.CanDeliverTo(fc),"unverified and unlocked floaters retain access");
        Check(master.CanDeliverTo(fc) && !ready.CanDeliverTo("5678"),"FC and grouping checks remain independent");
        var key=(fc,1);
        var assignments=new Dictionary<(string Fc,int Number),Supply.Recipient>{{key,ready.Pick}};
        var resolved=Supply.ResolveRecipients(assignments,[locked,master]);
        Check(resolved[key]=="" && assignments[key]==locked.Pick,"unavailable saved recipient stays explicit without reassignment");
        Check(Supply.ResolveRecipients(assignments,[ready,master])[key]==ready.Id,"unlock restores the prior assignment");
        var selection=new Supply.Selection(assignments);
        bool rejected=false;
        try{selection.Set(key,locked);}catch(InvalidOperationException){rejected=true;}
        Check(rejected && selection.Count==0 && assignments[key]==locked.Pick,"locked recipient cannot enter the round");
        Check(Supply.PreferredRelay(source,[locked],locked.Id,locked.Id,[locked.Id])=="","locked relay is not proposed automatically");
        Console.WriteLine($"PASS · {checks} kit delivery Teleport checks");
    }
}
