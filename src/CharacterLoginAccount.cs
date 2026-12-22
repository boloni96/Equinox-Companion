using FFXIVClientStructs.FFXIV.Client.UI.Agent;
namespace EquinoxCompanion;

public sealed partial class Plugin
{
    private readonly CharacterLoginAccountState characterLoginAccount = new();
    private readonly SquareEnixLoginState squareEnixLogin = new();
    private readonly LoginAccountLinks loginAccountLinks = new();
    private SharedRoster? loginWitnessRoster;
    private ulong loginWitnessCharacter;
    private string loginWitnessPairing = "";
    private SharedRoster? loginResolvedRoster;
    private string loginResolvedPairing = "";
    private ulong[] loginLobbyCharacters = [];
    private SharedRoster? loginLobbyRoster;
    private string loginLobbyPairing = "";

    private void RefreshLoginAccountWitnesses()
    {
        var roster = config.SharedRoster;
        var scope = LoginPairingScope();
        if (ReferenceEquals(roster, loginResolvedRoster) && scope == loginResolvedPairing) return;
        loginResolvedRoster = roster; loginResolvedPairing = scope;
        if (loginAccountLinks.Refresh(scope, roster, config.LoginAccountGroups)) SaveConfiguration();
    }

    private void ObserveLoginAccountWitness(ulong contentId)
    {
        var roster = config.SharedRoster;
        if (contentId == 0) return;
        var scope = LoginPairingScope();
        if (contentId == loginWitnessCharacter && ReferenceEquals(roster, loginWitnessRoster) && scope == loginWitnessPairing) return;
        loginWitnessCharacter = contentId; loginWitnessRoster = roster; loginWitnessPairing = scope;
        if (loginAccountLinks.Observe(scope, roster, contentId.ToString(System.Globalization.CultureInfo.InvariantCulture), config.LoginAccountGroups))
            SaveConfiguration();
    }

    private void ObserveLoginAccountList(ulong[] contentIds)
    {
        var roster = config.SharedRoster;
        var scope = LoginPairingScope();
        if (ReferenceEquals(roster, loginLobbyRoster) && scope == loginLobbyPairing && contentIds.SequenceEqual(loginLobbyCharacters)) return;
        loginLobbyCharacters = contentIds; loginLobbyRoster = roster; loginLobbyPairing = scope;
        if (loginAccountLinks.ObserveMany(scope, roster,
            contentIds.Select(id => id.ToString(System.Globalization.CultureInfo.InvariantCulture)), config.LoginAccountGroups)) SaveConfiguration();
    }
    private string loginPairingKey = "", loginPairingScope = "";
    private DateTimeOffset characterAccountProbeAt;
    private SharedRoster? characterAccountRoster;
    private string characterAccountPairing = "";
    private int characterAccountIndex = -1;
    private CharacterLoginMode characterAccountMode;
    private (string PersonId, string PersonName, string AccountId, string AccountName) characterAccountScope;
    private readonly SelectedRegistrationAccount selectedRegistrationAccount=new();
    private DateTimeOffset nextLoginObservation;
    private string observedLoginFingerprintInput = "", observedLoginFingerprintPairing = "", observedLoginFingerprint = "";

    private void UpdateLoginAccount(DateTimeOffset now)
    {
        if (now < nextLoginObservation) return;
        nextLoginObservation = now.AddMilliseconds(250);
        RefreshLoginAccountWitnesses();
        RememberLoadedLoginAccount();
        // A ready character list can identify a fresh client before the first
        // Switch button click. This path is cached and never initiates travel.
        if (!Player.IsLoaded && !Client.IsLoggedIn){
            if(VisibleFollowAddon("SelectString") && AvailableLoginServiceSlots().Any()){
                selectedRegistrationAccount.Clear();
                registrationListSlot=-1;
                registrationList=[];
                registrationScreen=[];
            }
            else CaptureRegistrationScreen();
            CurrentCharacterSwitchScope(ReadCharacterLoginMode());
        }
        UpdateMissingCharacterReview(now);
    }

    // Registration only reads the visible rows. A login queue can lock navigation
    // and open a modal while leaving the same character list on screen.
    private Actor[] registrationScreen=[];
    private SharedRoster? registrationListRoster;
    private int registrationScreenMemberSlot=-1;
    private string registrationScreenMemberScope="";
    private unsafe void CaptureRegistrationScreen(){
        var list=KeyboundAddon("_CharaSelectListMenu");
        var lobby=AgentLobby.Instance();
        if(list==null || !list->IsReady || !list->IsVisible || lobby==null)return;
        var rows=lobby->LobbyData.CharaSelectEntries;
        if(rows.LongCount is <=0 or >512)return;
        var actors=new List<Actor>();
        foreach(var item in rows){
            var row=item.Value;
            if(row==null || row->ContentId==0 || row->HomeWorldId==0 ||
                (row->LoginFlags & CharaSelectCharacterEntryLoginFlags.Locked)!=0)continue;
            var world=DataManager.GetExcelSheet<Lumina.Excel.Sheets.World>().GetRowOrDefault(row->HomeWorldId)?.Name.ToString();
            if(string.IsNullOrWhiteSpace(world)||string.IsNullOrWhiteSpace(row->NameString))continue;
            actors.Add(new(row->ContentId.ToString(System.Globalization.CultureInfo.InvariantCulture),
                row->NameString,row->HomeWorldId,row->HomeWorldId,world,world));
        }
        if(actors.Count==0)return;
        registrationListScope=LoginPairingScope();
        registrationListSlot=lobby->ServiceAccountIndex;
        var roster=config.SharedRoster;
        if(!ReferenceEquals(registrationListRoster,roster) || !registrationScreen.SequenceEqual(actors) ||
            registrationScreenMemberSlot!=registrationListSlot || registrationScreenMemberScope!=registrationListScope){
            registrationListRoster=roster;registrationScreenMemberSlot=registrationListSlot;registrationScreenMemberScope=registrationListScope;
            if(roster!=null)foreach(var actor in actors){
                if(CharacterRegistrationPolicy.Find(roster,actor) is {} member &&
                    (!ulong.TryParse(member.ContentId,out var id)||id==0||member.ContentId==actor.ContentId))
                    RememberRegistrationMember(registrationListScope,registrationListSlot,member.Id);
            }
        }
        registrationScreen=actors.ToArray();
        registrationList=actors.Select(a=>ulong.Parse(a.ContentId,System.Globalization.CultureInfo.InvariantCulture)).ToArray();
        selectedRegistrationAccount.Observe(registrationListScope,registrationListSlot);
    }

    private unsafe string RememberLoadedLoginAccount()
    {
        // Capture session identity independently of profile scans, network sync,
        // window visibility and the 15-second character-progress grace period.
        var local = Objects.LocalPlayer;
        if (!Client.IsLoggedIn || !Player.IsLoaded || Player.ContentId == 0 || local is null) return "";
        var native = (FFXIVClientStructs.FFXIV.Client.Game.Character.Character*)local.Address;
        if (native == null || native->ContentId != Player.ContentId) return "";
        var index = CurrentLoginServiceAccount();
        selectedRegistrationAccount.Observe(LoginPairingScope(),index);
        characterLoginAccount.Remember(config.PairingKey, index, native->ContentId);
        RememberCharacterServiceSlot(native->ContentId.ToString(System.Globalization.CultureInfo.InvariantCulture),index);
        ObserveLoginAccountWitness(native->ContentId);
        if (config.PairingKey.Length != 64 || native->AccountId == 0 || index < 0) return "";
        var identity = $"equinox-account-v1:{native->AccountId}:{index}";
        if (identity != observedLoginFingerprintInput || config.PairingKey != observedLoginFingerprintPairing)
        {
            observedLoginFingerprintInput = identity;
            observedLoginFingerprintPairing = config.PairingKey;
            observedLoginFingerprint = Convert.ToHexString(System.Security.Cryptography.HMACSHA256.HashData(
                System.Text.Encoding.UTF8.GetBytes(config.PairingKey), System.Text.Encoding.UTF8.GetBytes(identity))).ToLowerInvariant();
        }
        if(!config.ObservedServiceAccountIndices.TryGetValue(observedLoginFingerprint,out var savedIndex)||savedIndex!=index){
            config.ObservedServiceAccountIndices[observedLoginFingerprint]=index;SaveConfiguration();
        }
        var characterKey=LoginPairingScope()+":"+native->ContentId.ToString(System.Globalization.CultureInfo.InvariantCulture);
        if(config.ObservedCharacterAccountKeys.GetValueOrDefault(characterKey)!=observedLoginFingerprint){
            config.ObservedCharacterAccountKeys[characterKey]=observedLoginFingerprint;SaveConfiguration();
        }
        ObserveSquareEnixLogin(observedLoginFingerprint);
        return observedLoginFingerprint;
    }

    private void RememberCharacterServiceSlot(string contentId,int index)
    {
        if(LoginPairingScope().Length!=64||!ulong.TryParse(contentId,out var id)||id==0||index is <0 or >15)return;
        var key=LoginPairingScope()+":"+contentId;
        if(config.ObservedCharacterServiceAccounts.GetValueOrDefault(key,-1)==index)return;
        config.ObservedCharacterServiceAccounts[key]=index;SaveConfiguration();
    }

    private string RecordedCharacterAccountKey(SharedCharacter target,string personId,string accountId)
    {
        var local=config.ObservedCharacterAccountKeys.GetValueOrDefault(LoginPairingScope()+":"+target.ContentId,"");
        if(local.Length==64&&local.All(char.IsAsciiHexDigit))return local;
        if(PendingCurrentLoginRegistration() is {} pending&&pending.Character.Id==target.Id&&pending.Person.Id==personId&&pending.Character.AccountId==accountId)
            return pending.Character.GameAccountKey.Length==64?pending.Character.GameAccountKey:SquareEnixLoginState.AccountKey(config.SharedRoster,personId,accountId);
        return SquareEnixLoginState.TargetAccountKey(config.SharedRoster,target,personId,accountId);
    }

    private int RecordedCharacterServiceSlot(SharedCharacter target)
    {
        var scope=CharacterSwitchScope(target.Id);
        var key=RecordedCharacterAccountKey(target,scope.PersonId,scope.AccountId);
        var members=string.IsNullOrEmpty(scope.AccountId)?[]:config.SharedRoster?.People.FirstOrDefault(p=>p.Id==scope.PersonId)?.Characters.Where(c=>c.AccountId==scope.AccountId).Select(c=>c.ContentId).ToArray()??[];
        return CurrentLoginIdentification.RecordedServiceSlot(LoginPairingScope(),target.ContentId,key,members,
            config.ObservedCharacterServiceAccounts,config.ObservedServiceAccountIndices);
    }

    private unsafe int CurrentLoginServiceAccount()
    {
        var lobby = AgentLobby.Instance();
        var index=lobby != null ? (int)lobby->ServiceAccountIndex : -1;
        var selected=selectedRegistrationAccount.Slot(LoginPairingScope());
        if(Player.IsLoaded && Client.IsLoggedIn && selected>=0)
            return selected;
        if(index is >=0 and <=15)return index;
        // Lobby selection can be cleared after entering the game. Recover only
        // from this loaded character's observed slot, scoped to the pairing.
        if(!Client.IsLoggedIn||!Player.IsLoaded||Player.ContentId==0||LoginPairingScope().Length!=64)return -1;
        var local=Objects.LocalPlayer;
        if(local==null)return -1;
        var native=(FFXIVClientStructs.FFXIV.Client.Game.Character.Character*)local.Address;
        if(native==null||native->ContentId!=Player.ContentId)return -1;
        var saved=config.ObservedCharacterServiceAccounts.GetValueOrDefault(LoginPairingScope()+":"+Player.ContentId.ToString(System.Globalization.CultureInfo.InvariantCulture),-1);
        if(saved is >=0 and <=15)return saved;
        var current=CurrentSharedCharacter();
        // A fresh client can also recover the slot from the paired account
        // fingerprint, without assuming that every login uses slot zero.
        if(current!=null&&native->AccountId!=0){
            var scope=CharacterSwitchScope(current.Id);
            var accountKey=RecordedCharacterAccountKey(current,scope.PersonId,scope.AccountId);
            for(var candidate=0;candidate<16;candidate++){
                var identity=$"equinox-account-v1:{native->AccountId}:{candidate}";
                var fingerprint=Convert.ToHexString(System.Security.Cryptography.HMACSHA256.HashData(
                    System.Text.Encoding.UTF8.GetBytes(config.PairingKey),System.Text.Encoding.UTF8.GetBytes(identity))).ToLowerInvariant();
                if(fingerprint==accountKey)return candidate;
            }
        }
        return current==null?-1:RecordedCharacterServiceSlot(current);
    }

    private string LoginPairingScope()
    {
        if (loginPairingKey == config.PairingKey) return loginPairingScope;
        loginPairingKey = config.PairingKey;
        return loginPairingScope = config.PairingKey.Length == 64
            ? Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(config.PairingKey))).ToLowerInvariant() : "";
    }

    private void ObserveSquareEnixLogin(string accountKey)
    {
        if (squareEnixLogin.Observe(LoginPairingScope(), accountKey, config.SquareEnixLoginGroups)) SaveConfiguration();
    }

    private CharacterLoginRelationship LoginRelationship(SharedCharacter character,
        (string PersonId, string PersonName, string AccountId, string AccountName) from,
        (string PersonId, string PersonName, string AccountId, string AccountName) to)
    {
        var relationship = squareEnixLogin.Relationship(LoginPairingScope(), RecordedCharacterAccountKey(character,to.PersonId,to.AccountId), config.SquareEnixLoginGroups,
            from.PersonId, from.AccountId, to.PersonId, to.AccountId);
        if (relationship != CharacterLoginRelationship.Unverified) return relationship;
        return loginAccountLinks.Recognizes(LoginPairingScope(), config.SharedRoster, character, to.PersonId, to.AccountId, config.LoginAccountGroups)
            ? CharacterLoginRelationship.SameSquareEnixLogin : CharacterLoginRelationship.Unverified;
    }

    private bool CharacterLoginNeedsConfirmation(SharedCharacter character,
        (string PersonId, string PersonName, string AccountId, string AccountName) from,
        (string PersonId, string PersonName, string AccountId, string AccountName) to) =>
        LoginRelationship(character, from, to) == CharacterLoginRelationship.Unverified;

    private unsafe (string PersonId, string PersonName, string AccountId, string AccountName) CurrentCharacterSwitchScope(CharacterLoginMode mode, bool refresh = false)
    {
        RefreshLoginAccountWitnesses();
        if (Player.IsLoaded)
        {
            RememberLoadedLoginAccount();
            return CharacterSwitchScope(CurrentSharedCharacter()?.Id ?? "");
        }
        if (mode is not (CharacterLoginMode.Title or CharacterLoginMode.CharacterSelect))
            return CharacterSwitchScope("");
        var roster = config.SharedRoster;
        var lobby = AgentLobby.Instance();
        if (lobby == null) return CharacterSwitchScope("");
        var now = DateTimeOffset.UtcNow;
        if (!refresh && now < characterAccountProbeAt && ReferenceEquals(roster, characterAccountRoster)
            && config.PairingKey == characterAccountPairing && lobby->ServiceAccountIndex == characterAccountIndex && mode == characterAccountMode)
            return characterAccountScope;
        characterAccountProbeAt = now.AddMilliseconds(500);
        characterAccountRoster = roster;
        characterAccountPairing = config.PairingKey;
        characterAccountIndex = lobby->ServiceAccountIndex;
        characterAccountMode = mode;
        characterAccountScope = CharacterSwitchScope("");

        ulong[]? contentIds = null;
        if (mode == CharacterLoginMode.CharacterSelect)
        {
            var entries = lobby->LobbyData.CharaSelectEntries;
            // Bound the native read, and ignore characters locked to this account.
            if (entries.LongCount is < 0 or > 512) return CharacterSwitchScope("");
            var ids = new List<ulong>();
            foreach (var entry in entries)
            {
                var character = entry.Value;
                if (character != null && character->ContentId != 0 && (character->LoginFlags & CharaSelectCharacterEntryLoginFlags.Locked) == 0)
                    ids.Add(character->ContentId);
            }
            contentIds = ids.ToArray();
            ObserveLoginAccountList(contentIds);
        }
        if (roster is null) return characterAccountScope;
        var scope = mode == CharacterLoginMode.Title
            ? characterLoginAccount.ResolveTitle(roster, config.PairingKey)
            : characterLoginAccount.Resolve(roster, config.PairingKey, lobby->ServiceAccountIndex, contentIds);
        if (scope is not {} known) return CharacterSwitchScope("");
        if (contentIds is not null)
        {
            var ids = contentIds.Select(id => id.ToString(System.Globalization.CultureInfo.InvariantCulture)).ToHashSet();
            var keys = roster.People.SelectMany(p => p.Characters).Where(c => ids.Contains(c.ContentId))
                .Select(c => RecordedCharacterAccountKey(c,known.Person,known.Account)).Where(k => !string.IsNullOrEmpty(k)).Distinct().Take(2).ToArray();
            if (keys.Length == 1) ObserveSquareEnixLogin(keys[0]);
            else if (keys.Length == 0) ObserveSquareEnixLogin(SquareEnixLoginState.AccountKey(roster, known.Person, known.Account));
        }
        var person = roster.People.FirstOrDefault(p => p.Id == known.Person);
        var account = person?.Characters.FirstOrDefault(c => c.AccountId == known.Account);
        return characterAccountScope = person is not null && account is not null
            ? (person.Id, person.Name, account.AccountId, account.Account)
            : CharacterSwitchScope("");
    }
}


