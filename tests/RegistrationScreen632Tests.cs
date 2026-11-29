using System.Runtime.CompilerServices;
using EquinoxCompanion;
internal static class RegistrationScreen632Tests
{
    [ModuleInitializer]
    internal static void Run(){
        var cherry=new Actor("11","Cherry Sparkle",1,1,"Kraken","Kraken");
        var pretty=cherry with {ContentId="12",Name="Pretty Optimistic"};
        var isuka=cherry with {ContentId="13",Name="Isuka Oshidari"};
        var c=new SharedCharacter("p","Pretty Optimistic","Kraken","","","ALT",[],AccountId:"alt",ContentId:"0");
        var i=c with {Id="i",Name=isuka.Name,ContentId=isuka.ContentId};
        var roster=new SharedRoster(1,DateTimeOffset.UtcNow,[new("equ","EQUINOX",[c,i])]);
        var screen=new[]{cherry,pretty,isuka};
        if(CharacterRegistrationPolicy.ScreenAccounts(roster,cherry,screen).Single()!=("equ","alt"))
            throw new Exception("Character list lost its common Journal account");
        if(CharacterRegistrationPolicy.ScreenAccounts(roster,cherry,[pretty,isuka]).Length!=0)
            throw new Exception("A different login used an old list");
        roster=roster with{People=[new("equ","EQUINOX",[c,i with{AccountId="main"}])]};
        if(CharacterRegistrationPolicy.ScreenAccounts(roster,cherry,screen).Length!=2)
            throw new Exception("Conflicting screen accounts were merged");
    }
}
