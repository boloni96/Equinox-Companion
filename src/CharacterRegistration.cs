using System.Text.RegularExpressions;
namespace EquinoxCompanion;
public sealed record CharacterRegistration(string PersonId,string AccountId,string PersonName="",string AccountName="",string AccountKey="",string Dc="",string Region="",string PairingScope="");
public static class CharacterRegistrationPolicy
{
    public static bool Valid(CharacterRegistration? r) => r is not null && Regex.IsMatch(r.PersonId??"","^[A-Za-z0-9_-]{1,100}$") && Regex.IsMatch(r.AccountId??"","^[A-Za-z0-9_-]{1,100}$") && new[]{r.PersonName,r.AccountName,r.Dc,r.Region}.All(s=>s is not null&&s.Length<=100&&!s.Any(char.IsControl)) && (r.AccountKey==""||Regex.IsMatch(r.AccountKey??"","^[a-f0-9]{64}$"));
    public static (SharedPerson Person,SharedCharacter Character)? PendingLogin(SharedRoster roster,Actor actor,CharacterRegistration? registration,string scope)
    {
        if(scope.Length!=64||registration?.PairingScope!=scope||!Valid(registration)||!ulong.TryParse(actor.ContentId,out var id)||id==0)return null;
        // Confirmed roster membership takes precedence over historical registration.
        if(roster.People.Any(p=>p.Characters.Any(c=>c.ContentId==actor.ContentId)))return null;
        var people=roster.People.Where(p=>p.Id==registration!.PersonId).Take(2).ToArray();
        if(people.Length!=1)return null;
        var person=people[0];
        var account=person.Accounts?.FirstOrDefault(a=>a.Id==registration!.AccountId)?.Name
            ??person.Characters.FirstOrDefault(c=>c.AccountId==registration!.AccountId)?.Account;
        if(account==null)return null;
        return(person,new SharedCharacter("companion-character-"+actor.ContentId,actor.Name,actor.HomeWorldName??"",registration!.Dc,registration.Region,account,[],AccountId:registration.AccountId,GameAccountKey:registration.AccountKey,ContentId:actor.ContentId));
    }
    public static SharedCharacter? Find(SharedRoster roster,Actor actor)
    {
        SharedCharacter? stable=null,named=null;var stableCount=0;var nameCount=0;
        var generatedId="companion-character-"+actor.ContentId;
        var name=actor.Name.Trim();var world=actor.HomeWorldName?.Trim();
        foreach(var person in roster.People)foreach(var c in person.Characters){
            if(c.ContentId==actor.ContentId||c.Id==generatedId){stable=c;stableCount++;}
            if(string.Equals(c.Name.Trim(),name,StringComparison.OrdinalIgnoreCase)&&string.Equals(c.World.Trim(),world,StringComparison.OrdinalIgnoreCase)){named=c;nameCount++;}
        }
        return stableCount==1?stable:nameCount==1?named:null;
    }
    public static (string Person,string Account)? Destination(SharedRoster roster,string key,
        string scope="",IReadOnlyDictionary<string,string>? localKeys=null,ulong newId=0,ulong[]? visibleCharacters=null,IReadOnlySet<string>? slotWitnesses=null)
    {
        var hasKey=Regex.IsMatch(key??"","^[a-f0-9]{64}$");
        var sameList=newId!=0 && visibleCharacters?.Contains(newId)==true;
        if(!hasKey&&!sameList&&slotWitnesses is not {Count:>0})return null;
        var matches=new HashSet<(string Person,string Account)>();
        foreach(var person in roster.People)foreach(var character in person.Characters){
            var local=scope.Length==64 && character.ContentId.Length>0
                ?localKeys?.GetValueOrDefault(scope+":"+character.ContentId):null;
            var fromList=sameList && ulong.TryParse(character.ContentId,out var id) && visibleCharacters!.Contains(id);
            if(!fromList && slotWitnesses?.Contains(character.Id)!=true && !(hasKey&&(character.GameAccountKey==key||local==key)))continue;
            if(string.IsNullOrEmpty(character.AccountId))return null;
            if(hasKey && ((!string.IsNullOrEmpty(local)&&local!=key) ||
                (!string.IsNullOrEmpty(character.GameAccountKey)&&character.GameAccountKey!=key)))return null;
            matches.Add((person.Id,character.AccountId));
        }
        return matches.Count==1?matches.Single():null;
    }
}
