using EquinoxCompanion;
using System.Runtime.CompilerServices;

internal static class DeliveryTeleport1088Tests
{
    [ModuleInitializer]
    internal static void Run()
    {
        int count=0;
        void Check(bool ok,string name)
        {
            if(!ok)throw new InvalidOperationException("Delivery Teleport · "+name);
            count++;
        }
        SharedCharacter Character(string name,string content,char account,bool? unlocked) =>
            new(name,name,"Siren","Aether","NA",account.ToString(),[],AccountId:account.ToString(),
                NeedsBoost:true,FcMember:true,FcId:"120",GameAccountKey:new string(account,64),
                ContentId:content,TeleportUnlocked:unlocked);
        var person=new SharedPerson("p","Sir",[]);
        var main=Character("Main","10",'a',true) with {FcMaster=true};
        var alt=Character("Alt","11",'b',true);
        var locked=Character("Locked","12",'a',false);
        var unknown=Character("Unknown","13",'a',null);
        var ready=Character("Ready","14",'b',true);
        Check(DeliveryTeleport.Blocked(locked) && DeliveryTeleport.Note(locked)=="Teleport locked",
            "a floater in the carrier's own FC must have Teleport");
        Check(!DeliveryTeleport.Blocked(unknown) && DeliveryTeleport.Note(unknown)=="Teleport unverified",
            "missing evidence is not a confirmed lock");
        Check(!DeliveryTeleport.Blocked(ready) && DeliveryTeleport.Note(ready)=="",
            "progression flag does not override Teleport");
        Check(!DeliveryTeleport.Blocked(locked with {FcMaster=true}),"FC master is not a floater");
        Check(DeliveryTeleport.Eligible([locked,unknown,ready]).SequenceEqual(new[]{unknown,ready}),
            "select all and saved recipients exclude known locks");
        CollectionParticipants Review(SharedCharacter carrier,params string[] selected) =>
            CollectionParticipants.Review(new[]{main,carrier,locked,unknown,ready}.Select(c=>(person,c)).ToArray(),
                main,carrier,selected.ToHashSet(),new HashSet<string>{"Siren"});
        var mixed=Review(alt,locked.Id,ready.Id,unknown.Id);
        Check(mixed.Blocked=="" && mixed.Donors.Length==2 && mixed.Skipped.Single().Contains("Teleport locked"),
            "only locked donors are omitted");
        Check(Review(alt,locked.Id).Blocked.Length>0,"stale selection cannot become an Alt-only handoff");
        Check(Review(alt).Blocked=="","intentional Alt-only handoff");
        Check(Review(alt with {TeleportUnlocked=false},ready.Id).Blocked.Contains("Teleport locked"),
            "a locked carrier blocks creation");
        Console.WriteLine($"Delivery Teleport · {count} checks passed");
    }
}
