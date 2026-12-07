using System.Numerics;
using System.Security.Cryptography;
using System.Text;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Windowing;
namespace EquinoxCompanion;
public sealed partial class Plugin
{
    private NewCharacterWindow registrationWindow=null!;
    private string registrationSession="",registrationPerson="",registrationPersonName="",registrationNewAccount="",registrationFreshKey="";
    private bool registrationDeferred,registrationNewPersonMode,registrationNewAccountMode;
    private SyncEvent? registrationSnapshot;
    private DateTimeOffset registrationStartedAt;
    private SharedRoster? registrationMatchedRoster;
    private Actor? registrationMatchedActor;
    private ulong[] registrationList=[];
    private string registrationListScope="";
    private int registrationListSlot=-1;
    private readonly Dictionary<(string Scope,int Slot),HashSet<string>> registrationSlots=[];
    private void RememberRegistrationMember(string scope,int slot,string character){
        if(scope.Length!=64||slot is <0 or >15||string.IsNullOrEmpty(character))return;
        if(!registrationSlots.TryGetValue((scope,slot),out var members))registrationSlots[(scope,slot)]=members=[];
        members.Add(character);
    }
    private DateTimeOffset nextRegistrationMatch;
    private string registrationReason="";
    private string manualRegistrationSession="",waitingRegistrationId="";
    private bool registrationRosterRequested,registrationRosterInFlight,registrationRosterReady,registrationPickerReady;
    private void OpenCharacterRegistration()
    {
        if(!Player.IsLoaded || Player.ContentId==0){PrintEquinox("[Equinox] Log in as the character you want to register.");return;}
        if(!config.SyncEnabled || !config.SyncCharacterDetails || config.PairingKey.Length!=64){
            PrintEquinox("[Equinox] Registration requires a paired Journal with sync and character details enabled.");return;
        }
        manualRegistrationSession=config.PairingKey+":"+Player.ContentId;waitingRegistrationId="";
        registrationRosterRequested=true;registrationRosterReady=false;registrationPickerReady=false;
        registrationDeferred=false;registrationSnapshot=null;registrationReason="";
        nextRosterRead=default;nextCharacterRefresh=default;nextDiscovery=default;nextSync=default;
        minimizedLaunchers.Remove("New Character");
        registrationWindow.IsOpen=true;
    }
    private readonly Dictionary<(string Scope,int Slot),(string Person,string Account)> registrationChoices=[];
    private SharedRoster? registrationHistoryRoster;
    private string registrationHistoryKey="",registrationHistoryScope="",registrationHistoryTail="";
    private (string Person,string Account)[] registrationPrior=[];

    private SharedCharacter? registrationMatchedCharacter;
    private readonly HashSet<string> registrationNotified=[];
    private bool RegistrationNeedsRoster => Player.IsLoaded && (registrationSession!=config.PairingKey+":"+Player.ContentId || registrationFreshKey!=config.PairingKey || registrationWindow.IsOpen || registrationRosterRequested || DiscoveryReads().Kind("character.registered").Any(e=>e.Kind=="character.registered"&&e.Actor.ContentId==Player.ContentId.ToString()&&e.Registration?.PairingScope==RegistrationScope&&!registrationNotified.Contains(e.Id)));
    private string registrationScopeKey="",registrationScopeHash="";
    private string RegistrationScope {get{if(registrationScopeKey!=config.PairingKey){registrationScopeKey=config.PairingKey;registrationScopeHash=Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(registrationScopeKey))).ToLowerInvariant();}return registrationScopeHash;}}
    private void UpdateCharacterRegistration(DateTimeOffset now)
    {
        if(!Player.IsLoaded||Player.ContentId==0||!config.SyncEnabled||!config.SyncCharacterDetails||config.PairingKey.Length!=64){registrationWindow.IsOpen=false;registrationSession="";minimizedLaunchers.Remove("New Character");return;}
        var session=config.PairingKey+":"+Player.ContentId;
        bool manual=manualRegistrationSession==session;
        if(!manual)manualRegistrationSession="";
        if(session!=registrationSession){minimizedLaunchers.Remove("New Character");registrationSession=session;registrationStartedAt=now;nextDiscovery=default;nextCharacterRefresh=default;registrationDeferred=false;registrationPerson="";registrationPersonName="";registrationNewAccount="";registrationNewPersonMode=false;registrationNewAccountMode=false;registrationSnapshot=null;registrationWindow.IsOpen=false;nextRosterRead=default;}
        if(manual){
            registrationWindow.IsOpen=true;
            if(!registrationRosterReady)return;
        }
        if(now<characterReadyAt||registrationFreshKey!=config.PairingKey||config.SharedRoster is not {ProtocolVersion:>=14} roster)return;
        var measured=System.Diagnostics.Stopwatch.GetTimestamp();
        var actor=ReadActor();
        RecordPerformanceElapsed("Registration: character identity",measured);
        if(!SyncValidation.ActorReady(actor))return;
        measured=System.Diagnostics.Stopwatch.GetTimestamp();
        var reads=DiscoveryReads();
        RecordPerformanceElapsed("Registration: observation index",measured);
        measured=System.Diagnostics.Stopwatch.GetTimestamp();
        var pending=reads.Kind("character.registered").LastOrDefault(e=>e.Kind=="character.registered"&&e.Actor.ContentId==actor.ContentId&&e.Registration?.PairingScope==RegistrationScope);
        RecordPerformanceElapsed("Registration: pending history",measured);
        measured=System.Diagnostics.Stopwatch.GetTimestamp();
        if(!ReferenceEquals(registrationMatchedRoster,roster)||registrationMatchedActor!=actor){
            registrationMatchedCharacter=CharacterRegistrationPolicy.Find(roster,actor);
            registrationMatchedRoster=roster;registrationMatchedActor=actor;
            if(registrationMatchedCharacter is {} member)
                RememberRegistrationMember(RegistrationScope,CurrentLoginServiceAccount(),member.Id);
        }
        var known=registrationMatchedCharacter;
        RecordPerformanceElapsed("Registration: roster match",measured);
        if(known is not null){
            if(manual){
                PrintEquinox($"[Equinox] {known.Name} is in the paired Journal · {roster.People.First(p=>p.Characters.Contains(known)).Name} / {known.Account}.");
                manualRegistrationSession="";
            }
            registrationWindow.IsOpen=false;minimizedLaunchers.Remove("New Character");
            if(pending is not null&&registrationNotified.Add(pending.Id))PrintEquinox($"[Equinox] {known.Name} added to the Journal · {roster.People.First(p=>p.Characters.Contains(known)).Name} / {known.Account}.");
            return;
        }
        if(manual && pending!=null && !observations.Acknowledged(pending.Id)){
            waitingRegistrationId=pending.Id;
            registrationReason="Registration is queued for "+actor.Name+". "+syncStatus;
            registrationPickerReady=false;
            return;
        }
        if(manual && waitingRegistrationId.Length>0){
            waitingRegistrationId="";registrationRosterReady=false;registrationRosterRequested=true;nextRosterRead=default;
            return;
        }
        if(!manual && pending is not null){registrationWindow.IsOpen=false;minimizedLaunchers.Remove("New Character");return;}
        measured=System.Diagnostics.Stopwatch.GetTimestamp();
        registrationSnapshot=reads.Kind("character.updated").LastOrDefault(e=>e.Kind=="character.updated"&&e.Actor.ContentId==actor.ContentId&&e.At>=registrationStartedAt&&e.At>=characterReadyAt.AddSeconds(-15)&&SyncValidation.CharacterReady(e.Character));
        RecordPerformanceElapsed("Registration: character history",measured);
        if(manual && registrationSnapshot==null && pending!=null && SyncValidation.CharacterReady(pending.Character))
            registrationSnapshot=pending;
        if(registrationSnapshot is null)return;
        if(manual){
            registrationReason=pending==null?"Choose this character’s Journal person and account.":"The earlier registration was received, but this character is absent from the refreshed roster. Choose the person and account to retry.";
            registrationPickerReady=true;
            return;
        }
        if(now<nextRegistrationMatch)return;
        nextRegistrationMatch=now.AddSeconds(1);
        var key=registrationSnapshot.Character!.AccountKey;
        var observed=config.ObservedCharacterAccountKeys.GetValueOrDefault(RegistrationScope+":"+actor.ContentId,"");
        if(string.IsNullOrEmpty(key))key=observed;
        var tail=config.Discoveries.LastOrDefault()?.Id??"";
        if(!ReferenceEquals(registrationHistoryRoster,roster) || registrationHistoryKey!=key || registrationHistoryScope!=RegistrationScope ||
            registrationHistoryTail!=tail){
            registrationHistoryRoster=roster;registrationHistoryKey=key;registrationHistoryScope=RegistrationScope;registrationHistoryTail=tail;
            registrationPrior=CharacterRegistrationPolicy.HistoryDestinations(roster,RegistrationScope,key,
                reads.Kind("character.updated"),reads.Kind("character.registered"));
        }
        var slot=CurrentLoginServiceAccount();
        var screen=registrationListScope==RegistrationScope ? registrationScreen : [];
        var accounts=CharacterRegistrationPolicy.ScreenAccounts(roster,actor,screen);
        if(accounts.Length==1 && accounts[0].Account.Length>0){
            SubmitCharacterRegistration(accounts[0].Person,accounts[0].Account,observedKey:observed.Length>0?observed:key);
            return;
        }
        IEnumerable<(string Person,string Account)> candidates=registrationPrior;
        if(slot>=0 && registrationChoices.TryGetValue((RegistrationScope,slot),out var choice) &&
            roster.People.Any(p=>p.Id==choice.Person && (p.Accounts?.Any(a=>a.Id==choice.Account)==true ||
                p.Characters.Any(c=>c.AccountId==choice.Account))))candidates=candidates.Append(choice);
        if(accounts.Length==0 && (observed.Length==0 || key==observed) &&
            CharacterRegistrationPolicy.Destination(roster,key,RegistrationScope,config.ObservedCharacterAccountKeys,
                Player.ContentId,registrationListScope==RegistrationScope?registrationList:null,
                registrationSlots.GetValueOrDefault((RegistrationScope,slot)),candidates) is {} destination){
            SubmitCharacterRegistration(destination.Person,destination.Account,observedKey:key);return;
        }
        registrationReason=slot>=0?$"Service account {slot+1} selected. ":"Service-account number unavailable. ";
        registrationReason+=accounts.Length>1?"Characters on this list belong to different Journal accounts.":registrationPrior.Length>1 || (observed.Length>0&&key!=observed)?"Account records disagree.":
            screen.Any(a=>a.ContentId==actor.ContentId)?$"Read {screen.Length} characters. No linked Journal account found.":"No matching character-select list captured.";
        if(!registrationDeferred)registrationWindow.IsOpen=true;
    }
    private void SubmitCharacterRegistration(string personId,string accountId,string personName="",string accountName="",string? observedKey=null)
    {
        var snapshot=registrationSnapshot;
        if(snapshot is null||!Player.IsLoaded||snapshot.Actor.ContentId!=Player.ContentId.ToString()||registrationSession!=config.PairingKey+":"+Player.ContentId)return;
        var world=DataManager.GetExcelSheet<Lumina.Excel.Sheets.World>().GetRowOrDefault(snapshot.Actor.HomeWorldId);
        var dc=world?.LogicalDc();
        var region=dc?.Region.RowId switch {1=>"Japan",2=>"North America",3=>"Europe",4=>"Oceania",_=>""};
        var registration=new CharacterRegistration(personId,accountId,personName.Trim(),accountName.Trim(),observedKey??snapshot.Character?.AccountKey??"",dc?.Name.ToString()??"",region,RegistrationScope);
        if(!CharacterRegistrationPolicy.Valid(registration))return;
        KeepDiscovery(snapshot with {Id=Guid.NewGuid().ToString("N"),Kind="character.registered",At=DateTimeOffset.UtcNow,Registration=registration},true);
        var slot=CurrentLoginServiceAccount();
        if(slot>=0 && observedKey==null)registrationChoices[(RegistrationScope,slot)]=(personId,accountId);
        manualRegistrationSession="";nextSync=default;nextRosterRead=default;registrationWindow.IsOpen=false;minimizedLaunchers.Remove("New Character");
        var person=config.SharedRoster?.People.FirstOrDefault(p=>p.Id==personId);
        var displayPerson=person?.Name??registration.PersonName;
        var displayAccount=person?.Accounts?.FirstOrDefault(a=>a.Id==accountId)?.Name
            ??person?.Characters.FirstOrDefault(c=>c.AccountId==accountId)?.Account??registration.AccountName;
        PrintEquinox($"[Equinox] Sending {snapshot.Actor.Name} to your Journal · {(string.IsNullOrWhiteSpace(displayPerson)?personId:displayPerson)} / {(string.IsNullOrWhiteSpace(displayAccount)?accountId:displayAccount)}. It will retry automatically if the connection is unavailable.");
    }
    private sealed class NewCharacterWindow:Window
    {
        private readonly Plugin p;
        public NewCharacterWindow(Plugin p):base("Character not linked to Journal###EquinoxNewCharacter",ImGuiWindowFlags.None){Size=new Vector2(500,320);SizeCondition=ImGuiCond.FirstUseEver;this.p=p;RespectCloseHotkey=false;SizeConstraints=new(){MinimumSize=new Vector2(430,200),MaximumSize=new Vector2(650,650)};}
        public override void OnClose()=>p.MeasureWindow(WindowName,OnCloseMeasured,"OnClose");
        private void OnCloseMeasured(){p.registrationDeferred=true;p.manualRegistrationSession="";}
        public override void PostDraw()=>p.MeasureWindow(WindowName,PostDrawMeasured,"PostDraw");
        private void PostDrawMeasured()=>HandleNativeCollapse(this,()=>p.MinimizeLauncher("New Character"));
        public override void Draw()=>p.MeasureWindow(WindowName,DrawMeasuredContent);
        private void DrawMeasuredContent()=>p.DrawWindowWithLauncher(DrawContent);
        private void DrawContent()
        {
            var snapshot=p.registrationSnapshot;var roster=p.config.SharedRoster;
            if(p.manualRegistrationSession.Length>0 && !p.registrationPickerReady){
                ImGui.TextUnformatted(Player.CharacterName);
                if(!p.registrationRosterReady)ImGui.TextWrapped(p.rosterReadFailed?p.rosterStatus:"Checking the paired Journal roster…");
                else ImGui.TextWrapped(p.registrationReason.Length>0?p.registrationReason:"Reading character details…");
                if(ImGui.Button("Refresh"))p.OpenCharacterRegistration();
                return;
            }
            if(snapshot is null||roster is null||!Player.IsLoaded||snapshot.Actor.ContentId!=Player.ContentId.ToString()){IsOpen=false;return;}
            ImGui.TextUnformatted(snapshot.Actor.Name);ImGui.TextWrapped(HomeLocation(snapshot.Actor));ImGui.Separator();
            ImGui.TextWrapped(p.registrationReason);
            ImGui.TextWrapped("Choose Person, then Account. Selecting the account sends automatically.");
            if(ImGui.BeginCombo("Person",p.registrationNewPersonMode?"New Person":roster.People.FirstOrDefault(x=>x.Id==p.registrationPerson)?.Name??(p.registrationPersonName.Length>0?p.registrationPersonName:"Choose Person"))){
                foreach(var person in roster.People)if(ImGui.Selectable(person.Name+"##"+person.Id)){p.registrationPerson=person.Id;p.registrationPersonName="";p.registrationNewPersonMode=false;p.registrationNewAccountMode=false;p.registrationNewAccount="";}
                if(ImGui.Selectable("+ New Person")){p.registrationPerson="";p.registrationPersonName="";p.registrationNewPersonMode=true;p.registrationNewAccountMode=false;}
                ImGui.EndCombo();
            }
            if(p.registrationNewPersonMode){
                if(ImGui.InputText("Person name (Enter)",ref p.registrationPersonName,100,ImGuiInputTextFlags.EnterReturnsTrue)&&!string.IsNullOrWhiteSpace(p.registrationPersonName)&&!p.registrationPersonName.Any(char.IsControl)){p.registrationPerson="companion-person-"+Guid.NewGuid().ToString("N");p.registrationNewPersonMode=false;}
            }else if(p.registrationPerson.Length>0){
                var person=roster.People.FirstOrDefault(x=>x.Id==p.registrationPerson);
                var accounts=person?.Accounts??person?.Characters.Select(c=>new SharedAccount(c.AccountId,c.Account)).DistinctBy(a=>a.Id).ToArray()??[];
                if(ImGui.BeginCombo("Account",p.registrationNewAccountMode?"New Account":"Choose Account")){
                    foreach(var a in accounts)if(ImGui.Selectable(a.Name+"##"+a.Id))p.SubmitCharacterRegistration(p.registrationPerson,a.Id,p.registrationPersonName);
                    if(ImGui.Selectable("+ New Account")){p.registrationNewAccountMode=true;p.registrationNewAccount="";}
                    ImGui.EndCombo();
                }
                if(p.registrationNewAccountMode&&ImGui.InputText("Account name (Enter to send)",ref p.registrationNewAccount,100,ImGuiInputTextFlags.EnterReturnsTrue)&&!string.IsNullOrWhiteSpace(p.registrationNewAccount))p.SubmitCharacterRegistration(p.registrationPerson,"companion-account-"+Guid.NewGuid().ToString("N"),p.registrationPersonName,p.registrationNewAccount);
            }
            if(ImGui.Button("Later")){p.registrationDeferred=true;IsOpen=false;}
            ImGui.TextDisabled("Reopen with /equinox register.");
        }
    }
}
