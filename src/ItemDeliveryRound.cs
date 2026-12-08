using System.Text.Json;
using Dalamud.Bindings.ImGui;

namespace EquinoxCompanion;

public sealed partial class Plugin
{
    private sealed record RoundStop(string Recipient, DeliveryItem[] Items);
    private string roundRecipientsAccount = "", roundFingerprint = "", roundAction = "", roundBoard = "";
    private string otherSupplies = "";
    private int activeRoundLeg = -1;
    private bool deliveryReading;
    private bool DeliveryWriting => deliveryRequest != null && !deliveryReading;
    private string regularSupplies = "300x Ceruleum Tank\n120x Magitek Repair Materials";
    private string floaterSupplies = "300x Ceruleum Tank\n120x Magitek Repair Materials";
    private readonly HashSet<string> roundRecipients = [];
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
        var account = CurrentDeliveryAccount();
        foreach (var session in deliverySessions.Where(s => s.Plan.Round && !s.Stopped && s.Status != "complete" && s.Plan.AccountKeys.Contains(account)))
        {
            if ((deliveryRun.Length==0 || deliveryRun==session.Id) && ImGui.Selectable($"Open delivery · {DeliveryCharacter(session.Plan.Source)?.Name} · {session.Index}/{session.Plan.Legs.Length} done##{session.Id}", roundBoard == session.Id))
                roundBoard = session.Id;
        }
        if(deliveryRun.Length==0 && ImGui.TreeNode("Past deliveries"))
        {
            foreach(var past in deliverySessions.Where(s=>s.Plan.Round && s.Plan.AccountKeys.Contains(account) && (s.Stopped || s.Status=="complete")))
                if(ImGui.Selectable($"{DeliveryCharacter(past.Plan.Source)?.Name} · {past.Index}/{past.Plan.Legs.Length} · {past.Status}##{past.Id}"))roundBoard=past.Id;
            ImGui.TreePop();
        }
        var board = deliverySessions.FirstOrDefault(s => s.Id == roundBoard && s.Plan.Round);
        if (board != null) DrawRoundBoard(board);
        if (deliveryRun.Length > 0 || !ImGui.CollapsingHeader("Plan a delivery")) return;
        ImGui.BeginDisabled(DeliveryWriting);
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
        var recipients = selected?.Select(x => x.Character)
            .DistinctBy(c => c.Id).OrderBy(c => c.Name).ToArray() ?? [];
        if (ImGui.SmallButton("Select whole account")) roundRecipients.UnionWith(recipients.Select(c => c.Id));
        ImGui.SameLine();
        if (ImGui.SmallButton("Clear selection")) roundRecipients.Clear();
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
        if (recipients.Any(c => SharedCharacterGrouping.Group(c) is not ("Regulars" or "Floaters")))
            ImGui.InputTextMultiline("Other characters", ref otherSupplies, 8000, new(-1, 55));
        ImGui.TextDisabled("One quantity x item per line. Each selected character receives that quantity.");
        var targets = recipients.Where(c => roundRecipients.Contains(c.Id)).ToArray();
        if (ImGui.Button($"Start carrier · {targets.Length} recipients"))
        {
            try
            {
                if (current == null || targets.Length == 0) throw new InvalidOperationException("Choose the receiving account and its characters.");
                var stops = targets.GroupBy(SharedCharacterGrouping.Group).SelectMany(g =>
                {
                    var items = ParseDeliveryItems(g.Key switch { "Floaters" => floaterSupplies, "Regulars" => regularSupplies, _ => otherSupplies });
                    return g.Select(c => new RoundStop(c.Id, items));
                }).ToArray();
                CheckRoundClient();
                roundAction = "create";
                DeliveryPost(new {type="createRound", plan=new {source=current.Id, stops}, clientId=deliveryClientId,
                    accountKey=account, fingerprint=roundFingerprint, characterId=current.Id, contentId=current.ContentId});
            }
            catch (Exception e) { deliveryNotice = e.Message; }
        }
        ImGui.EndDisabled();
    }

    private void CheckRoundClient()
    {
        if (!Player.IsLoaded || !config.EnableGilTrader || TraderRunning || retrievalRun.Running || organizeRunning || chestRunning || followSession.Armed)
            throw new InvalidOperationException("Log in, enable Gil & Item Trader and finish active trade or storage first.");
        roundFingerprint = RememberLoadedLoginAccount();
        if (roundFingerprint.Length == 0) throw new InvalidOperationException("Waiting for service account verification.");
        deliveryPairing = config.PairingKey;
    }

    private string RoundAccountName(string key) => DeliveryCharacters().Where(x => x.Person.Id + "/" + x.Character.AccountId == key)
        .Select(x => x.Person.Name + " / " + x.Character.Account).FirstOrDefault() ?? key;

    private string roundLabelsId="";
    private long? roundRosterRevision;
    private (string Name,string Items)[] roundLabels=[];

    private void DrawRoundBoard(DeliverySession s)
    {
        ImGui.TextWrapped($"{DeliveryCharacter(s.Plan.Source)?.Name} · {RoundAccountName(s.Plan.AccountKeys[0])} → {RoundAccountName(s.Plan.AccountKeys[1])}");
        ImGui.TextUnformatted($"{s.Index}/{s.Plan.Legs.Length} done · " + (s.Members.Count < 2 && !s.Stopped ? "Waiting for second client" : s.Status));
        if(roundLabelsId!=s.Id || roundRosterRevision!=config.SharedRoster?.Revision)
        {
            roundLabelsId=s.Id;roundRosterRevision=config.SharedRoster?.Revision;
            roundLabels=s.Plan.Legs.Select(leg=>(Name:(DeliveryCharacter(leg.To)?.Name??leg.To)+" @ "+leg.Meeting.World,
                Items:string.Join(", ",(leg.Requested??leg.Items).Select(i=>$"{i.Quantity:N0} × {SearchItemName(i.ItemId)}")))).ToArray();
        }
        for (int n = 0; n < s.Plan.Legs.Length; n++)
        {
            var label = roundLabels[n];
            var state = n < s.Index ? "Done" : n == s.Index && s.Members.Count == 2 && s.Status is "ready" or "trading" ? "Current" : "Waiting";
            var color = state == "Done" ? new System.Numerics.Vector4(.4f,.9f,.5f,1) : state == "Current" ? new System.Numerics.Vector4(.45f,.8f,1,1) : new System.Numerics.Vector4(.65f,.67f,.7f,1);
            ImGui.TextColored(color,$"{state} · {label.Name}");
            ImGui.SameLine();ImGui.TextWrapped(label.Items);
        }
        if (s.Reason is {Length:>0} && s.Status is "paused" or "stopped") ImGui.TextWrapped(s.Reason);
        if (s.Status is "complete" or "stopped") return;
        ImGui.BeginDisabled(DeliveryWriting);
        if (deliveryRun.Length == 0 && ImGui.Button("Start on this client"))
        {
            try
            {
                CheckRoundClient();
                var c = CurrentSharedCharacter();
                var account = CurrentDeliveryAccount();
                if(c==null || !s.Plan.AccountKeys.Contains(account) || (account==s.Plan.AccountKeys[0] && c.Id!=s.Plan.Source))
                    throw new InvalidOperationException("Log in on the assigned carrier or receiving account.");
                roundAction="join";
                DeliveryPost(new {type="join",id=s.Id, revision=s.Revision,clientId=deliveryClientId,accountKey=account,
                    fingerprint=roundFingerprint,characterId=c.Id,contentId=c.ContentId});
            }
            catch(Exception e){deliveryNotice=e.Message;}
        }
        if (s.Members.ContainsKey(deliveryClientId))
        {
            if(ImGui.Button("Stop delivery"))DeliveryPost(new{type="stop",id=s.Id,revision=s.Revision,clientId=deliveryClientId});
            if(s.Paused && s.Index<s.Plan.Legs.Length && ImGui.Button("Reconcile bags & resume"))
            {
                var leg=s.Plan.Legs[s.Index];
                if (Player.IsLoaded && CurrentSharedCharacter()?.Id==(CurrentDeliveryAccount()==leg.FromAccount?leg.From:leg.To))
                {
                    deliveryActionDeadline=DateTimeOffset.UtcNow.AddMinutes(15);
                    DeliveryPost(new{type="reconcile",id=s.Id,revision=s.Revision,clientId=deliveryClientId,legId=leg.Id,counts=DeliveryCounts(leg)});
                }
            }
        }
        ImGui.EndDisabled();
    }

    private void RoundReply(DeliveryReply reply)
    {
        if(roundAction.Length==0)return;
        roundAction="";
        if(reply.Session is not {Plan.Round:true} s || !s.Members.TryGetValue(deliveryClientId,out var member))
        {
            if(reply.Error.Contains("Unknown delivery action") || reply.Error.Contains("Delivery not found"))
                deliveryNotice="Deploy Journal 7.11.310 or later to enable shared account rounds.";
            return;
        }
        roundBoard=deliveryRun=deliverySelected=s.Id;
        deliveryAccount=member.AccountKey;
        deliveryTrip=deliveryTrade="";
        deliverySwitchRequested=deliveryMustReconcile=deliveryReturning=false;
        activeRoundLeg=-1;
        deliveryActionDeadline=DateTimeOffset.UtcNow.AddMinutes(15);
        if(gardenTendRoute!=null){deliveryResumeGarden=gardenTendBoard;StopTendAdventure("Paused for item delivery.");}
        deliveryNotice="Waiting for both clients.";
    }
}
