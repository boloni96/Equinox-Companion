using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Windowing;
using FFXIVClientStructs.FFXIV.Client.UI.Agent;

namespace EquinoxCompanion;

public sealed partial class Plugin
{
    private sealed record MissingList(string Pairing, string Fingerprint, bool Empty, MissingCharacter[] Candidates);
    private readonly MissingCharacterPolicy missingGate = new();
    private MissingCharacterWindow missingWindow = null!;
    private MissingCharacter? missingReview;
    private MissingList? missingList;
    private bool missingReady;
    private readonly HashSet<MissingCharacter> missingDeferred = [];
    private readonly HashSet<(string Pairing, string Character, string Content)> missingRemoved = [];
    private string missingError = "";
    private (string Pairing, MissingCharacter Target, Task<CompanionSync.RemovalResult> Task)? pendingRemoval;

    private unsafe MissingList? ReadMissingCharacterList()
    {
        var roster = config.SharedRoster;
        if (roster == null || !config.SyncEnabled || LoginPairingScope().Length != 64 ||
            Player.IsLoaded || Client.IsLoggedIn || nativeWorldTrip != null || loginMenuReturn.Active ||
            (assignedLogin != null && assignedLoginSent) || ReadCharacterLoginMode(true) != CharacterLoginMode.CharacterSelect ||
            VisibleFollowAddon("_CharaSelectWorldServer") || VisibleFollowAddon("ContextMenu") ||
            !TryReadCurrentLoginCharacters(out var current)) return null;
        var menu = SellerAddon("_CharaSelectListMenu");
        var lobby = AgentLobby.Instance();
        if (menu == null || lobby == null || lobby->ServiceAccountIndex is < 0 or > 15 ||
            lobby->WorldId == 0 || TravelDc(lobby->WorldId) == 0 ||
            ((assignedLogin != null || titleLoginProbe.Active) && loginWorldPending != 0 && loginWorldPending != lobby->WorldId)) return null;
        var world = WorldName(lobby->WorldId) ?? "";
        var native = lobby->LobbyData.CharaSelectEntries;
        if (native.LongCount > 16 || (!TryReadReadyLoginList(out var rows) && native.LongCount != 0) ||
            rows.Length != native.LongCount || !MissingCharacterPolicy.Complete(TravelNodeText(&menu->UldManager), world, rows)) return null;
        foreach (var item in native)
        {
            var row = item.Value;
            if (row == null || CharacterLoginWorldPolicy.ListWorld(row->HomeWorldId, row->CurrentWorldId,
                TravelDc(row->HomeWorldId), TravelDc(row->CurrentWorldId), TravelRegion(row->HomeWorldId),
                TravelRegion(row->CurrentWorldId)) != lobby->WorldId) return null;
        }

        // Require actual mapped IDs on this login. Slot numbers and list size alone cannot identify an account.
        var slot = lobby->ServiceAccountIndex;
        var known = new CharacterLoginAccountState().Resolve(roster, config.PairingKey, slot, current);
        var displayed = CurrentCharacterSwitchScope(CharacterLoginMode.CharacterSelect, true);
        if (current.Length == 0 && rows.Length == 0 && displayed.AccountId.Length > 0)
            known = (displayed.PersonId, displayed.AccountId);
        if (known is not {} account || (displayed.AccountId.Length > 0 &&
            (displayed.PersonId != account.Person || displayed.AccountId != account.Account))) return null;
        var present = new HashSet<string>();
        foreach (var entry in lobby->LobbyData.LobbyUIClient.CurrentDataCenterCharacters)
            if (entry.ContentId != 0 && entry.DeletedFlag == 0)
                present.Add(entry.ContentId.ToString(System.Globalization.CultureInfo.InvariantCulture));
        var candidates = MissingCharacterPolicy.Find(roster, account.Person, account.Account, world, rows, present);
        if (candidates.Length == 0) return null;
        var pairing = LoginPairingScope();
        var fingerprint = System.Text.Json.JsonSerializer.Serialize(new {
            pairing, slot, account.Person, account.Account, world, rows, present = present.Order(), candidates
        });
        return new(pairing, fingerprint, MissingCharacterPolicy.HomeSlots(world, rows) == 0, candidates);
    }

    private bool ExpectedOnDisplayedWorld(MissingCharacter target)
    {
        var c = config.SharedRoster?.People.FirstOrDefault(p => p.Id == target.PersonId)?.Characters
            .FirstOrDefault(x => x.Id == target.CharacterId && x.ContentId == target.ContentId && x.AccountId == target.AccountId);
        return c != null && LastLoginWorld(c) == target.World;
    }

    private void UpdateMissingCharacterReview(DateTimeOffset now)
    {
        if (pendingRemoval is {} request && request.Task.IsCompleted)
        {
            pendingRemoval = null;
            var result = request.Task.GetAwaiter().GetResult();
            if (request.Pairing == LoginPairingScope())
            {
                nextRosterRead = default;
                characterTravelStatus = result.Message;
                if (result.Removed)
                {
                    missingRemoved.Add((request.Pairing, request.Target.CharacterId, request.Target.ContentId));
                    missingReview = null;
                    missingWindow.IsOpen = false;
                }
                else if (missingReview == request.Target) missingError = result.Message;
            }
        }
        if (Player.IsLoaded && missingList == null) return;
        var list = ReadMissingCharacterList();
        if (list?.Fingerprint != missingList?.Fingerprint)
        {
            missingDeferred.Clear();
            missingReview = null;
            missingError = "";
            missingWindow.IsOpen = false;
        }
        missingList = list;
        missingReady = missingGate.Ready(list?.Fingerprint ?? "", now, list?.Empty ?? false);
        if (!missingReady || list == null || pendingRemoval != null || assignedLogin != null || titleLoginProbe.Active) return;
        if (missingReview != null && !missingWindow.IsOpen)
        {
            missingDeferred.Add(missingReview);
            missingReview = null;
        }
        if (missingReview != null) return;
        foreach (var target in list.Candidates)
        {
            if (missingDeferred.Contains(target) || missingRemoved.Contains((list.Pairing, target.CharacterId, target.ContentId))) continue;
            if (!ExpectedOnDisplayedWorld(target)) { missingDeferred.Add(target); continue; }
            OpenMissingReview(target);
            break;
        }
    }

    private void OpenMissingReview(MissingCharacter target)
    {
        missingError = "";
        missingReview = target;
        missingWindow.IsOpen = true;
    }

    // Intercept a search only on its own verified World. Other searches, including visiting
    // characters, keep their usual routing. Never advance a delivery or claim a login succeeded.
    private bool CheckMissingLogin(string contentId, AssignedLogin? login, DateTimeOffset now)
    {
        var id = login?.Target.Id ?? titleLoginProbe.Target?.Id;
        if (missingList is not {} list || list.Candidates.FirstOrDefault(c =>
            c.CharacterId == id && c.ContentId == contentId && c.Linked) is not {} target ||
            missingDeferred.Contains(target) || !ExpectedOnDisplayedWorld(target)) return false;
        if (ReadMissingCharacterList()?.Fingerprint != list.Fingerprint) return false;
        if (!missingReady) return now - loginWorldStableAt < TimeSpan.FromSeconds(4);
        var reason = $"{target.Name} is missing from {target.World} on {target.Person} / {target.Account}. Check the Journal entry.";
        if (login != null) CancelAssignedLogin(reason);
        else StopTitleLoginCheck(reason);
        if (pendingRemoval == null && !missingRemoved.Contains((list.Pairing, target.CharacterId, target.ContentId)))
            OpenMissingReview(target);
        return true;
    }

    private void ConfirmMissingRemoval(MissingCharacter target)
    {
        if (pendingRemoval != null || !target.Linked || target != missingReview || !missingReady ||
            missingList is not {} list || !list.Candidates.Contains(target) ||
            ReadMissingCharacterList()?.Fingerprint != list.Fingerprint || !ExpectedOnDisplayedWorld(target))
        {
            missingError = "The list changed. Wait for the correct character list and check again.";
            return;
        }
        pendingRemoval = (list.Pairing, target, sync.RemoveConfirmedCharacter(config.PairingKey, target));
    }

    private sealed class MissingCharacterWindow : Window
    {
        private readonly Plugin plugin;
        public MissingCharacterWindow(Plugin plugin) : base("Missing character###EquinoxMissingCharacter", ImGuiWindowFlags.None)
        {
            this.plugin = plugin;
            Size = new Vector2(480, 255);
            SizeCondition = ImGuiCond.FirstUseEver;
            SizeConstraints = new() { MinimumSize = new Vector2(395, 210), MaximumSize = new Vector2(750, 550) };
        }

        public override void Draw() => plugin.MeasureWindow(WindowName, DrawReview);
        private void DrawReview()
        {
            if (plugin.missingReview is not {} target) return;
            ImGui.TextUnformatted($"{target.Name} @ {target.World}");
            ImGui.TextUnformatted($"{target.Person} / {target.Account}");
            ImGui.TextUnformatted($"Game ID  {target.ContentId}");
            ImGui.Separator();
            ImGui.TextWrapped("This character is in Journal but missing from the game's character list. Did you delete this character in FFXIV?");
            ImGui.TextWrapped("Remove the Journal entry only if you deleted the character. If they moved or are visiting, keep the entry.");
            ImGui.Spacing();
            if (plugin.pendingRemoval != null) { ImGui.TextUnformatted("Waiting for Journal…"); return; }
            if (ImGui.Button("Keep in Journal")) { IsOpen = false; return; }
            ImGui.SameLine();
            if (ImGui.Button("Yes, remove from Journal")) plugin.ConfirmMissingRemoval(target);
            if (plugin.missingError.Length > 0) ImGui.TextWrapped(plugin.missingError);
        }
    }
}
