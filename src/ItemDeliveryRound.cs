using System.Text.Json;
using Dalamud.Bindings.ImGui;

namespace EquinoxCompanion;

public sealed partial class Plugin
{
    private sealed record RoundStop(string Recipient, DeliveryItem[] Items);
    private sealed record AccountDeliveryRound(string Carrier, string Client, string FirstSession,
        string ReceivingAccount, RoundStop[] Stops);

    private AccountDeliveryRound? deliveryRound;
    private string roundRecipientsAccount = "", roundCode = "", roundFingerprint = "";
    private string regularSupplies = "300x Ceruleum Tank\n120x Magitek Repair Materials";
    private string floaterSupplies = "300x Ceruleum Tank\n120x Magitek Repair Materials";
    private readonly HashSet<string> roundRecipients = [];
    private int roundIndex;
    private bool roundCreating, roundJoining;
    private DateTimeOffset roundWaitUntil, roundNextJoin;
    private string roundSession = "";
    private string RoundAccount(string id) => DeliveryCharacters()
        .Where(x => x.Character.Id == id && x.Character.AccountId.Length > 0)
        .Select(x => x.Person.Id + "/" + x.Character.AccountId).FirstOrDefault() ?? "";

    private DeliveryItem[] ParseDeliveryItems(string text)
    {
        var parsed = MarketShopping.Parse(text);
        if (parsed.Errors.Length > 0) throw new InvalidOperationException(string.Join("\n", parsed.Errors));
        var names = parsed.Items.Select(x => x.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var sheet = DataManager.GetExcelSheet<Lumina.Excel.Sheets.Item>(Dalamud.Game.ClientLanguage.English);
        var items = sheet.Where(row => row.RowId > 1 && !row.IsUntradable && names.Contains(row.Name.ToString()))
            .ToLookup(row => row.Name.ToString(), StringComparer.OrdinalIgnoreCase);
        return parsed.Items.Select(x => items[x.Name].ToArray() is [var row]
            ? new DeliveryItem(row.RowId, false, x.Quantity)
            : throw new InvalidOperationException("Unknown, ambiguous or untradable item: " + x.Name)).ToArray();
    }

    private void DrawDeliveryRound()
    {
        if (!ImGui.CollapsingHeader("Account supply round")) return;
        if (deliveryRound != null)
        {
            ImGui.TextWrapped($"Recipient {roundIndex + 1}/{deliveryRound.Stops.Length} · {DeliveryCharacter(deliveryRound.Stops[roundIndex].Recipient)?.Name}");
            if (roundCode.Length > 0 && ImGui.Button("Copy round code")) ImGui.SetClipboardText(roundCode);
            if (ImGui.Button("Stop round on this client")) StopIndicatorDelivery();
            return;
        }
        ImGui.BeginDisabled(deliveryRun.Length > 0 || deliveryRequest != null);
        var current = CurrentSharedCharacter();
        ImGui.TextWrapped("Carrier: " + (current?.Name ?? "Log in on the carrier to create a round."));
        var currentAccount = CurrentDeliveryAccount();
        var accounts = DeliveryCharacters().Where(x => x.Character.AccountId.Length > 0)
            .GroupBy(x => x.Person.Id + "/" + x.Character.AccountId).Where(x => x.Key != currentAccount).ToArray();
        string Label(IGrouping<string,(SharedPerson Person, SharedCharacter Character)> group) =>
            group.First().Person.Name + " / " + group.First().Character.Account;
        var selected = accounts.FirstOrDefault(x => x.Key == roundRecipientsAccount);
        if (ImGui.BeginCombo("Receiving account", selected == null ? "Choose account" : Label(selected)))
        {
            foreach (var group in accounts)
                if (ImGui.Selectable(Label(group) + "##round" + group.Key, group == selected))
                {
                    roundRecipientsAccount = group.Key;
                    roundRecipients.Clear();
                }
            ImGui.EndCombo();
        }
        var recipients = selected?.Select(x => x.Character).Where(c => SharedCharacterGrouping.Group(c) is "Regulars" or "Floaters")
            .DistinctBy(c => c.Id).OrderBy(c => c.Name).ToArray() ?? [];
        foreach (var group in recipients.GroupBy(SharedCharacterGrouping.Group))
        {
            ImGui.PushID(group.Key);
            if (ImGui.SmallButton("Select all " + group.Key)) roundRecipients.UnionWith(group.Select(c => c.Id));
            ImGui.SameLine();
            if (ImGui.SmallButton("Clear")) roundRecipients.ExceptWith(group.Select(c => c.Id));
            if (ImGui.TreeNode("Choose characters"))
            {
                foreach (var character in group)
                {
                    var use = roundRecipients.Contains(character.Id);
                    if (ImGui.Checkbox($"{character.Name} @ {character.World}##{character.Id}", ref use))
                    {
                        if (use) roundRecipients.Add(character.Id); else roundRecipients.Remove(character.Id);
                    }
                }
                ImGui.TreePop();
            }
            ImGui.PopID();
        }
        ImGui.InputTextMultiline("Per regular", ref regularSupplies, 8000, new(-1, 55));
        ImGui.InputTextMultiline("Per floater", ref floaterSupplies, 8000, new(-1, 55));
        ImGui.TextDisabled("One quantity x item per line. Each selected character receives that quantity.");
        var targets = recipients.Where(c => roundRecipients.Contains(c.Id)).ToArray();
        if (ImGui.Button($"Start carrier · {targets.Length} recipients"))
        {
            try
            {
                if (current == null || targets.Length == 0) throw new InvalidOperationException("Choose the receiving account and its characters.");
                var stops = targets.GroupBy(SharedCharacterGrouping.Group).SelectMany(g =>
                {
                    var items = ParseDeliveryItems(g.Key == "Floaters" ? floaterSupplies : regularSupplies);
                    return g.Select(c => new RoundStop(c.Id, items));
                }).ToArray();
                BeginDeliveryRound(new(current.Id, deliveryClientId, "", roundRecipientsAccount, stops), true);
            }
            catch (Exception e) { deliveryNotice = e.Message; }
        }
        ImGui.Separator();
        if (ImGui.Button("Join on receiving client from clipboard"))
        {
            try
            {
                var code = ImGui.GetClipboardText()?.Trim() ?? "";
                if (!code.StartsWith("EQROUND1.", StringComparison.Ordinal) || code.Length > 500000)
                    throw new InvalidOperationException("Copy the carrier's round code first.");
                var round = JsonSerializer.Deserialize<AccountDeliveryRound>(Convert.FromBase64String(code[9..]), DeliveryJson);
                if (round == null || string.IsNullOrWhiteSpace(round.FirstSession)) throw new InvalidOperationException("Invalid round code.");
                BeginDeliveryRound(round, false);
            }
            catch (Exception e) { deliveryNotice = e.Message; }
        }
        ImGui.EndDisabled();
    }

    private void BeginDeliveryRound(AccountDeliveryRound round, bool carrier)
    {
        if (!config.EnableGilTrader || !Player.IsLoaded || TraderRunning || retrievalRun.Running || organizeRunning || chestRunning || followSession.Armed)
            throw new InvalidOperationException("Log in, enable Gil & Item Trader and finish active trading or storage first.");
        var account = CurrentDeliveryAccount();
        var source = RoundAccount(round.Carrier);
        if (source.Length == 0 || source == round.ReceivingAccount || account != (carrier ? source : round.ReceivingAccount)
            || round.ReceivingAccount.Length == 0 || round.Stops.Length == 0 || round.Stops.Select(s => s.Recipient).Distinct().Count() != round.Stops.Length
            || round.Stops.Any(s => RoundAccount(s.Recipient) != round.ReceivingAccount || s.Items.Length == 0 ||
                s.Items.Any(i => i.ItemId <= 1 || i.Quantity is < 1 or > MarketShopping.MaxQuantity)))
            throw new InvalidOperationException("The selected round does not match this client's account and paired roster.");
        var fingerprint = RememberLoadedLoginAccount();
        if (fingerprint.Length == 0) throw new InvalidOperationException("Wait for the current service account to be verified.");
        if (carrier)
        {
            deliveryClientId = Guid.NewGuid().ToString("N");
            round = round with {Client = deliveryClientId};
        }
        deliveryRound = round;
        roundIndex = 0;
        roundCode = "";
        roundFingerprint = fingerprint;
        deliveryAccount = account;
        deliveryPairing = config.PairingKey;
        roundSession = round.FirstSession;
        roundWaitUntil = DateTimeOffset.UtcNow.AddMinutes(15);
        roundNextJoin = default;
        if (carrier) CreateRoundSession();
        else deliveryNotice = "Waiting for the carrier's first handoff.";
    }

    private void CreateRoundSession()
    {
        var round = deliveryRound!;
        var stop = round.Stops[roundIndex];
        roundCreating = true;
        DeliveryPost(new {type = "create", plan = new {source = round.Carrier, recipient = stop.Recipient,
            intermediary = "", preferredHouse = deliveryPreferred, materiaHouse = deliveryMateria, items = stop.Items}});
    }

    private void EndRound(string reason)
    {
        deliveryRound = null;
        roundJoining = roundCreating = false;
        deliveryNotice = reason;
    }

    private void RoundReply(DeliveryReply reply)
    {
        if (deliveryRound == null) return;
        if (roundCreating)
        {
            roundCreating = false;
            if (reply.Session == null) { EndRound("Could not create handoff. " + reply.Error); return; }
            roundSession = reply.Session.Id;
            if (roundIndex == 0)
            {
                deliveryRound = deliveryRound with {FirstSession = roundSession};
                roundCode = "EQROUND1." + Convert.ToBase64String(JsonSerializer.SerializeToUtf8Bytes(deliveryRound, DeliveryJson));
            }
        }
        if (!roundJoining) return;
        roundJoining = false;
        if (reply.Session?.Members.ContainsKey(deliveryClientId) != true)
        {
            deliveryNotice = "Waiting to join handoff. " + reply.Error;
            deliveryPoll = default;
            return;
        }
        deliveryRun = roundSession;
        deliverySelected = deliveryRun;
        deliveryTrip = deliveryTrade = "";
        deliverySwitchRequested = deliveryMustReconcile = deliveryReturning = false;
        deliveryActionDeadline = DateTimeOffset.UtcNow.AddMinutes(15);
        if (gardenTendRoute != null) { deliveryResumeGarden = gardenTendBoard; StopTendAdventure("Paused for item delivery."); }
    }

    private bool MatchesRoundStop(DeliverySession session, AccountDeliveryRound round)
    {
        var stop = round.Stops[roundIndex];
        return session.Plan.Source == round.Carrier && session.Plan.Recipient == stop.Recipient
            && session.Plan.Legs is [var leg] && leg.From == round.Carrier && leg.To == stop.Recipient
            && leg.FromAccount == RoundAccount(round.Carrier) && leg.ToAccount == round.ReceivingAccount
            && leg.Items.OrderBy(i => i.ItemId).SequenceEqual(stop.Items.OrderBy(i => i.ItemId));
    }

    private void JoinRoundSession(DateTimeOffset now)
    {
        var round = deliveryRound!;
        if (now > roundWaitUntil) { EndRound("Timed out waiting for the next handoff."); return; }
        if (now < roundNextJoin || !Player.IsLoaded) return;
        roundNextJoin = now.AddSeconds(2);
        var carrier = round.Client == deliveryClientId;
        var candidates = deliverySessions.Where(s => roundSession.Length > 0 ? s.Id == roundSession :
            s.Members.ContainsKey(round.Client) && !s.Stopped && s.Status != "complete" && MatchesRoundStop(s, round)).ToArray();
        if (candidates.Length == 0) return;
        var session = candidates[0];
        if (candidates.Length != 1 || !MatchesRoundStop(session, round) || session.Stopped || session.Status == "complete")
        { EndRound("Handoff changed or already ended. Check its receipts before starting another round."); return; }
        if (!carrier && !session.Members.ContainsKey(round.Client)) return;
        roundSession = session.Id;
        var current = CurrentSharedCharacter();
        if (current == null || CurrentDeliveryAccount() != deliveryAccount || RememberLoadedLoginAccount() != roundFingerprint
            || (carrier && current.Id != round.Carrier))
        { EndRound("This client's character or service account changed."); return; }
        roundJoining = true;
        DeliveryPost(new {type = "join", id = session.Id, revision = session.Revision, clientId = deliveryClientId,
            accountKey = deliveryAccount, fingerprint = roundFingerprint, characterId = current.Id, contentId = current.ContentId});
    }

    private bool AdvanceDeliveryRound()
    {
        if (deliveryRound == null) return false;
        if (roundIndex + 1 == deliveryRound.Stops.Length) { EndRound("All recipient handoffs confirmed."); return false; }
        roundIndex++;
        roundSession = deliveryRun = deliveryTrip = deliveryTrade = "";
        roundWaitUntil = DateTimeOffset.UtcNow.AddMinutes(15);
        if (deliveryRound.Client == deliveryClientId) CreateRoundSession();
        else deliveryPoll = default;
        return true;
    }
}
