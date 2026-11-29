using System.Runtime.CompilerServices;
using EquinoxCompanion;

internal static class RegistrationHistory631Tests
{
    [ModuleInitializer]
    internal static void Run(){
        var now=DateTimeOffset.UtcNow;
        var key=new string('a',64);
        var scope=new string('b',64);
        var actor=new Actor("123","Existing Character",1,1,"Kraken","Kraken");
        var roster=new SharedRoster(1,now,[new("person","Person",[],[new("main","MAIN"),new("alt","ALT")])]);
        var saved=new CharacterRegistration("person","alt",AccountKey:key,PairingScope:scope);
        var registration=new SyncEvent("reg","character.registered",now,actor,null,Registration:saved);
        var evidence=CharacterRegistrationPolicy.HistoryDestinations(roster,scope,key,[],[registration]);
        if(CharacterRegistrationPolicy.Destination(roster,key,priorRegistrations:evidence)?.Account!="alt")
            throw new Exception("Prior registered service account was lost");
        if(CharacterRegistrationPolicy.HistoryDestinations(roster,scope,new string('c',64),[],[registration]).Length!=0)
            throw new Exception("Another service account supplied a registration");
        if(CharacterRegistrationPolicy.Destination(roster,key,priorRegistrations:evidence.Append(("person","main")))!=null)
            throw new Exception("Conflicting registration evidence was accepted");
    }
}
