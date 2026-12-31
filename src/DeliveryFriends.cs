using Dalamud.Bindings.ImGui;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Game.ClientState.Objects.SubKinds;
using FFXIVClientStructs.FFXIV.Client.Game.Group;
using FFXIVClientStructs.FFXIV.Client.System.String;
using FFXIVClientStructs.FFXIV.Client.UI;
using FFXIVClientStructs.FFXIV.Client.UI.Agent;
using FFXIVClientStructs.FFXIV.Client.UI.Info;
using NativeCharacter = FFXIVClientStructs.FFXIV.Client.Game.Character.Character;
using OnlineStatus = FFXIVClientStructs.FFXIV.Client.UI.Info.InfoProxyCommonList.CharacterData.OnlineStatus;

namespace EquinoxCompanion;

public sealed partial class Plugin
{
    private sealed class DeliveryFriendCheck
    {
        public readonly DeliveryFriendAttempt Attempt = new();
        public byte PreviousSearch;
        public bool PreviousMatch;
        public uint SearchWorld;
    }

    private string deliveryFriendSession = "", deliveryFriendMessage = "";
    private readonly Dictionary<(ulong Actor, ulong Partner), DeliveryFriendCheck> deliveryFriends = [];
    private readonly Dictionary<(ulong Actor, ulong Partner), DateTimeOffset> deliveryFriendCooldowns = [];

    private void DrawDeliveryFriendOption()
    {
        var enabled = config.DeliveryFriendRequests;
        if (ImGui.Checkbox("Send and accept friend requests with delivery partners", ref enabled))
        {
            config.DeliveryFriendRequests = enabled;
            deliveryHeartbeat = default;
            SaveConfiguration();
        }
        WorkshopInfoHover("If Player Search or approval fails, delivery uses its usual route.");
        if (!enabled) return;
        ImGui.TextWrapped("Enable on both clients. Only current handoff partners can be added.");
        if (deliveryFriendSession == deliveryRun && deliveryRun.Length > 0 && deliveryFriendMessage.Length > 0)
            ImGui.TextWrapped(deliveryFriendMessage);
    }

    private bool VerifiedDeliveryFriend(DeliveryMember member, SharedCharacter character, string account,
        string pinnedContent, DateTimeOffset now) =>
        member.AccountKey == account && !string.IsNullOrEmpty(member.Fingerprint) &&
        member.Fingerprint == character.GameAccountKey &&
        DeliveryFriendAttempt.Verified(member.FriendRequests, now, member.Seen,
            member.AccountKey, member.CharacterId, member.ContentId,
            RoundAccount(character.Id), character.Id, character.ContentId, pinnedContent);

    private unsafe bool WaitForDeliveryFriend(DeliverySession s, DeliveryLeg leg, bool sending, DateTimeOffset now,
        IPlayerCharacter? nearby = null)
    {
        if (!config.DeliveryFriendRequests || s.Id != deliveryRun || s.Stopped || s.Paused ||
            s.Status != "ready" || leg.Started || leg.Armed.Count != 0 || TraderRunning ||
            s.Members.Count != 2 || !s.Members.TryGetValue(deliveryClientId, out var local) ||
            leg.FromAccount == leg.ToAccount || !Player.IsLoaded || Player.ContentId == 0 ||
            assignedLogin != null || WorkflowTravelActive() || roundWalking || followSession.Armed ||
            Conditions[ConditionFlag.BetweenAreas] || Conditions[ConditionFlag.BetweenAreas51] ||
            Conditions[ConditionFlag.LoggingOut] || Conditions[ConditionFlag.InCombat] ||
            Conditions[ConditionFlag.BoundByDuty] || VisibleFollowAddon("SelectYesno") ||
            VisibleFollowAddon("Trade") || VisibleFollowAddon("TeleportHousingFriend"))
            return false;

        var remote = s.Members.First(x => x.Key != deliveryClientId).Value;
        var actor = DeliveryCharacter(sending ? leg.From : leg.To);
        var partner = DeliveryCharacter(sending ? leg.To : leg.From);
        if (actor == null || partner == null || actor.ContentId != Player.ContentId.ToString() ||
            local.Fingerprint == remote.Fingerprint || local.AccountKey != deliveryAccount ||
            !VerifiedDeliveryFriend(local, actor, sending ? leg.FromAccount : leg.ToAccount,
                sending ? leg.FromContentId : leg.ToContentId, now) ||
            !VerifiedDeliveryFriend(remote, partner, sending ? leg.ToAccount : leg.FromAccount,
                sending ? leg.ToContentId : leg.FromContentId, now) ||
            !ulong.TryParse(partner.ContentId, out var id) || id == Player.ContentId)
            return false;

        EnsureBidWorlds();
        var identity = new DeliveryFriendIdentity(id, partner.Name,
            bidWorlds!.FirstOrDefault(w => w.Name == partner.World).Id);
        if (!identity.Valid(partner.World) || BidWorldName(Player.HomeWorld.RowId) != actor.World)
            return false;

        if (deliveryFriendSession != s.Id)
        {
            deliveryFriends.Clear();
            deliveryFriendSession = s.Id;
            deliveryFriendMessage = "";
            foreach (var previous in deliveryFriendCooldowns.Where(p => p.Value <= now).ToArray())
                deliveryFriendCooldowns.Remove(previous.Key);
        }
        var pair = (Player.ContentId, id);
        if (!deliveryFriends.TryGetValue(pair, out var check))
        {
            deliveryFriendMessage = "";
            if (deliveryFriendCooldowns.GetValueOrDefault(pair) > now) return false;
            deliveryFriends[pair] = check = new();
        }
        if (check.Attempt.Done) return false;
        try
        {
            var visitor = s.Plan.Collection != null ? !sending : sending;
            nearby ??= GilTradePartner();
            if (nearby != null && (nearby.Address == 0 ||
                !identity.Matches(((NativeCharacter*)nearby.Address)->ContentId,
                    nearby.Name.TextValue, nearby.HomeWorld.RowId))) return false;
            uint world = Player.CurrentWorld.RowId;
            var meetingWorld = s.Plan.Collection != null
                ? (visitor ? remote : local).Location?.World ?? leg.Meeting.World : leg.Meeting.World;
            if (world == 0 || nearby == null && BidWorldName(world) != meetingWorld) return false;

            var friends = InfoProxyFriendList.Instance();
            var search = InfoProxySearch.Instance();
            var state = DeliveryFriendship(friends, identity);
            var slot = nearby == null ? DeliveryPartySlot(identity) : 0;
            var found = search != null && check.SearchWorld == world &&
                (!check.PreviousMatch || search->CurrentRequestId != check.PreviousSearch) &&
                DeliverySearchMatches(search, identity, world);
            var action = check.Attempt.Step(now, state, visitor, nearby != null || slot != 0, found,
                search != null && !VisibleFollowAddon("PlayerSearchCondition"));
            string who = partner.Name + " @ " + partner.World;
            switch (action)
            {
                case DeliveryFriendAction.Refresh:
                    if (friends == null || !friends->RequestData())
                    {
                        check.Attempt.Stop();
                        deliveryFriendMessage = $"Friend list unavailable for {who}. Continuing delivery.";
                        return false;
                    }
                    if (!visitor && nearby == null && slot == 0 && !check.Attempt.Submitted) return false;
                    break;
                case DeliveryFriendAction.Search:
                    check.PreviousSearch = search->CurrentRequestId;
                    check.PreviousMatch = DeliverySearchMatches(search, identity, world);
                    check.SearchWorld = world;
                    DeliveryFriendCommand(identity.Search());
                    break;
                case DeliveryFriendAction.Invite:
                case DeliveryFriendAction.Accept:
                    // This is the only submission for this pair in this run, even
                    // after a character swap, a trade retry or a round trip.
                    deliveryFriendCooldowns[pair] = now.AddHours(1);
                    DeliveryFriendCommand(action == DeliveryFriendAction.Accept, nearby, slot, identity, partner.World);
                    break;
                case DeliveryFriendAction.Continue:
                    if (state == DeliveryFriendState.Friends)
                        deliveryFriendMessage = $"Friends with {who}.";
                    else if (check.Attempt.Submitted || check.Attempt.Searched || state == DeliveryFriendState.Unavailable)
                        deliveryFriendMessage = $"Friendship with {who} was not confirmed. Continuing delivery.";
                    return false;
            }
            deliveryNotice = deliveryFriendMessage = check.Attempt.Submitted
                ? $"Waiting for friendship with {who} to be confirmed."
                : $"Checking friend status for {who}.";
            return true;
        }
        catch (Exception)
        {
            check.Attempt.Stop();
            deliveryFriendMessage = "Friend lookup unavailable. Continuing delivery.";
            return false;
        }
    }

    private static unsafe DeliveryFriendState DeliveryFriendship(InfoProxyFriendList* friends, DeliveryFriendIdentity peer)
    {
        if (friends == null || friends->EntryCount > 200 || friends->CharData == null && friends->EntryCount != 0)
            return DeliveryFriendState.Unavailable;
        var state = DeliveryFriendState.Missing;
        foreach (var row in friends->CharDataSpan)
        {
            if (row.ContentId != peer.ContentId && (row.HomeWorld != peer.HomeWorld || row.NameString != peer.Name))
                continue;
            if (state != DeliveryFriendState.Missing || !peer.Matches(row.ContentId, row.NameString, row.HomeWorld))
                return DeliveryFriendState.Unavailable;
            state = row.WaitingForFriendListApproval || (row.State & OnlineStatus.WaitingForFriendListApproval) != 0
                ? DeliveryFriendState.Pending : DeliveryFriendState.Friends;
        }
        return state == DeliveryFriendState.Missing && friends->EntryCount == 200
            ? DeliveryFriendState.Unavailable : state;
    }

    private static unsafe bool DeliverySearchMatches(InfoProxySearch* search, DeliveryFriendIdentity peer, uint world)
    {
        if (search->CharData == null || search->EntryCount is 0 or > 200) return false;
        bool found = false;
        foreach (var row in search->CharDataSpan)
        {
            if (row.ContentId != peer.ContentId && row.NameString != peer.Name) continue;
            if (found || !peer.Matches(row.ContentId, row.NameString, row.HomeWorld) ||
                row.CurrentWorld != world || (row.State & (OnlineStatus.Busy | OnlineStatus.Disconnected)) != 0)
                return false;
            found = true;
        }
        return found;
    }

    private static unsafe int DeliveryPartySlot(DeliveryFriendIdentity peer)
    {
        // Numeric placeholders follow the displayed order, which can differ
        // from the native party array. Verify both immediately before use.
        var groups = GroupManager.Instance();
        var hud = AgentHUD.Instance();
        if (groups == null || hud == null || hud->PartyMemberCount is < 2 or > 8) return 0;
        var row = groups->MainGroup.GetPartyMemberByContentId(peer.ContentId);
        if (row == null || !peer.Matches(row->ContentId, row->NameString, row->HomeWorld)) return 0;
        for (int i = 1; i < hud->PartyMemberCount; i++)
            if (hud->PartyMembers[i].ContentId == peer.ContentId) return i + 1;
        return 0;
    }

    private static unsafe void DeliveryFriendCommand(bool accept, IPlayerCharacter? nearby, int slot,
        DeliveryFriendIdentity peer, string world)
    {
        var command = accept ? "/friendlist accept " : "/friendlist add ";
        if (nearby == null)
        {
            // Only a new exact Search result or the matching pending friend
            // row can reach the world-qualified name path.
            DeliveryFriendCommand(command + (slot != 0 ? $"<{slot}>" : $"\"{peer.Name}@{world}\""));
            return;
        }
        var previous = Targets.Target;
        try
        {
            Targets.Target = nearby;
            if (Targets.Target?.Address != nearby.Address || Targets.SoftTarget != null) return;
            DeliveryFriendCommand(command + "<t>");
        }
        finally
        {
            if (Targets.Target?.Address == nearby.Address) Targets.Target = previous;
        }
    }

    private static unsafe void DeliveryFriendCommand(string text)
    {
        var ui = UIModule.Instance();
        if (ui == null) return;
        using var command = new Utf8String();
        command.SetString(text);
        ui->ProcessChatBoxEntry(&command, 0, false);
    }
}
