using Dalamud.Game.Chat;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Game.ClientState.Objects.SubKinds;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.UI;
using FFXIVClientStructs.FFXIV.Client.UI.Info;
using FFXIVClientStructs.FFXIV.Component.GUI;

namespace EquinoxCompanion;
public sealed partial class Plugin
{
    private readonly GilTradeRun gilTrade = new();
    private readonly GilTradeCompletionCapture gilTradeCompletion = new();
    private ulong gilPartnerContent;
    private uint gilPartnerWorld, gilSessionWorld, gilSessionTerritory;
    private string gilPartnerName = "", gilTradePrompt = "", gilTradeNotice = "";
    private DateTimeOffset gilTradePoll;
    private readonly Queue<string> gilTradeDiagnostics = new();
    private GilTradeFrame? gilTradeLastDiagnosticFrame;
    private bool gilTradeOwned;
    private bool gilPartnerRequiresParty = true;
    private sealed record GilTradeCandidate(string Name, uint World, ulong ContentId = 0, bool Party = false);

    private unsafe GilTradeCandidate[] GilTradeCandidates(int source, string search)
    {
        IEnumerable<GilTradeCandidate> candidates;
        if (source == 0) candidates = FollowParty.Where(x => x.ContentId != 0 && x.ContentId != Player.ContentId)
            .Select(x => new GilTradeCandidate(x.Name.TextValue, x.World.RowId, x.ContentId, true)).ToArray();
        else if (source == 2)
        {
            var friends = InfoProxyFriendList.Instance(); var rows = new List<GilTradeCandidate>();
            if (friends != null) foreach (var friend in friends->CharDataSpan)
                rows.Add(new(friend.NameString, friend.HomeWorld, friend.ContentId));
            candidates = rows;
        }
        else candidates = Objects.OfType<IPlayerCharacter>().Where(x => x.EntityId != Objects.LocalPlayer?.EntityId && x.IsTargetable)
            .Select(x => new GilTradeCandidate(x.Name.TextValue, x.HomeWorld.RowId)).ToArray();
        return candidates.Where(x => x.World > 0 && !string.IsNullOrWhiteSpace(x.Name) && (source != 3 || x.Name.Contains(search.Trim(), StringComparison.OrdinalIgnoreCase)))
            .DistinctBy(x => (x.Name, x.World)).OrderBy(x => x.Name).ThenBy(x => x.World).ToArray();
    }

    private void TraceGilTrade(string message)
    {
        gilTradeDiagnostics.Enqueue($"{DateTimeOffset.Now:HH:mm:ss.fff} · {message}");
        while (gilTradeDiagnostics.Count > 40) gilTradeDiagnostics.Dequeue();
    }
    private void ObserveGilTradeCompletion(ILogMessage message) { gilTradeCompletion.Observe(message.LogMessageId, DateTimeOffset.UtcNow); itemTradeCompletion.Observe(message.LogMessageId, DateTimeOffset.UtcNow); }
    private IPlayerCharacter? GilTradePartner()
    {
        if (gilPartnerRequiresParty && (gilPartnerContent == 0 || !FollowParty.Any(x => x.ContentId == gilPartnerContent &&
            x.World.RowId == gilPartnerWorld && x.Name.TextValue == gilPartnerName))) return null;
        var matches = Objects.OfType<IPlayerCharacter>().Where(x => x.Name.TextValue == gilPartnerName && x.HomeWorld.RowId == gilPartnerWorld && x.IsTargetable && x.EntityId != Objects.LocalPlayer?.EntityId).Take(2).ToArray();
        return matches.Length == 1 ? matches[0] : null;
    }
    private unsafe GilTradeFrame ReadGilTradeFrame()
    {
        var inv = InventoryManager.Instance();
        var partner = GilTradePartner(); var self = Objects.LocalPlayer;
        var trade = SellerAddon("Trade");
        var open = trade != null || Conditions[ConditionFlag.TradeOpen];
        var yesno = (AddonSelectYesno*)SellerAddon("SelectYesno");
        var confirmation = yesno != null && yesno->PromptText != null &&
            GilTradeNative.PromptMatches(yesno->PromptText->NodeText.ToString(), gilTradePrompt);
        var ready = Player.IsLoaded && self != null && inv != null && !Conditions[ConditionFlag.InCombat] &&
            !Conditions[ConditionFlag.Unconscious] && !Conditions[ConditionFlag.BetweenAreas] && !Conditions[ConditionFlag.BetweenAreas51] &&
            !Conditions[ConditionFlag.LoggingOut] && !Conditions[ConditionFlag.Casting] && !Conditions[ConditionFlag.OccupiedSummoningBell] &&
            !Conditions[ConditionFlag.WatchingCutscene] && !Conditions[ConditionFlag.WatchingCutscene78] && !Conditions[ConditionFlag.OccupiedInCutSceneEvent] &&
            !Conditions[ConditionFlag.OccupiedInEvent] && !Conditions[ConditionFlag.OccupiedInQuestEvent] &&
            sellerRun?.Running != true && !HelperTravelBusy && !followSession.Armed && !followStopPending && !followStopUnconfirmed;
        if (TraderRunning) ready &= Player.CurrentWorld.RowId == gilSessionWorld && Client.TerritoryType == gilSessionTerritory;
        var nearby = self != null && partner != null && DeliveryTradePosition.Nearby(self.Position, partner.Position);
        var items = false; uint local = 0, remote = 0;
        var offersReady = false;
        if (trade != null && trade->IsReady && inv != null)
        {
            var stage = AtkStage.Instance();
            var numbers = stage == null ? null : stage->GetNumberArrayData(NumberArrayType.Trade);
            offersReady = GilTradeNative.Offers(inv, numbers, out items, out local, out remote);
        }
        var correctName = inv != null && inv->TradePartnerNameString == gilPartnerName;
        var inventoryBusy = false;
        // A lost item menu can be retried inside an open trade. Read live operations there too.
        if (inv != null)
            foreach (var operation in inv->PendingOperations)
                if (!operation.IsEmpty) { inventoryBusy = true; break; }
        return new(Player.IsLoaded ? Player.ContentId : 0, ready, nearby, partner?.EntityId ?? 0, inv == null ? 0 : inv->GetGil(),
            open, inv == null || !correctName ? 0 : inv->TradePartnerEntityId, items, local, remote,
            inv == null ? 0 : (int)inv->TradeLocalState, inv == null ? 0 : (int)inv->TradeRemoteState,
            inv == null || inv->TradeIsSyncPending, confirmation,
            yesno != null && !confirmation || SellerAddon("SelectOk") != null || SellerAddon("SelectString") != null || SellerAddon("SelectIconString") != null,
            offersReady, gilTradeCompletion.Completed(Player.IsLoaded ? Player.ContentId : 0,
                gilTrade.PartnerEntity, gilTrade.ThisTrade, DateTimeOffset.UtcNow), inventoryBusy);
    }
    private unsafe void StartGilTrade()
    {
        if (gilItemsMode) { StartItemTrade(); return; }
        if (TraderRunning) return;
        gilTradeNotice = "";
        TraceGilTrade($"{(gilReceive ? "Receive" : "Send")} pressed · requested {gilTotal:N0} gil · {gilPartnerName} @ {WorldName(gilPartnerWorld)} · {(gilPartnerRequiresParty ? "party" : "nearby player")}");
        void Reject(string reason) { gilTradeNotice = reason; TraceGilTrade("Not started · " + reason); }
        if(retainerGilRunning||organizeRunning||retrievalRun.Running||chestRunning){Reject("Finish the retainer/chest transfer first.");return;}
        if (!config.EnableGilTrader) { Reject("Enable Gil & Item Trader first."); return; }
        try {
        gilTradePrompt = DataManager.GetExcelSheet<Lumina.Excel.Sheets.Addon>().GetRowOrDefault(102223)?.Text.ExtractText() ?? "";
        if (string.IsNullOrWhiteSpace(gilTradePrompt)) { Reject("The game's trade confirmation text is unavailable."); return; }
        if (followSession.Armed) { Reject("Stop active following before starting a trade."); return; }
        gilSessionWorld = Player.CurrentWorld.RowId; gilSessionTerritory = Client.TerritoryType;
        var frame = ReadGilTradeFrame();
        if (!gilTrade.Start(!gilReceive, (uint)Math.Max(0, gilTotal), frame, DateTimeOffset.UtcNow)) {
            Reject(gilTrade.Status);
            TraceGilTrade($"Start state · ready {frame.Ready} · nearby {frame.PartnerNearby} · wallet {frame.Wallet:N0} · trade open {frame.TradeOpen} · other dialog {frame.OtherDialog}");
            return;
        }
        gilTradeOwned = false; gilTradePoll = default; gilTradeLastDiagnosticFrame = null; gilTradeCompletion.Clear();
        TraceGilTrade($"Started {(gilReceive ? "receiving" : $"sending {gilTotal:N0}")} · {gilPartnerName} @ {WorldName(gilPartnerWorld)}");
        } catch (Exception ex) { Reject("Could not read the game's trade state. See Details."); Log.Error(ex, "Gil Trader could not start"); TraceGilTrade(ex.GetType().Name); }
    }
    private unsafe void CancelOwnedGilTrade()
    {
        var inv = InventoryManager.Instance();
        if (gilTradeOwned && Player.IsLoaded && Player.ContentId == gilTrade.Character && inv != null &&
            inv->TradePartnerEntityId == gilTrade.PartnerEntity && inv->TradePartnerNameString == gilPartnerName &&
            (Conditions[ConditionFlag.TradeOpen] || SellerAddon("Trade") != null || (int)inv->TradeLocalState == 2)) inv->RefuseTrade();
        gilTradeOwned = false;
    }
    private void StopGilTrade(string reason)
    {
        StopItemTrade(reason);
        if (!gilTrade.Running) return;
        gilTrade.Stop(reason);RequestStorageRefresh();
        gilTradeCompletion.Clear();
        try { CancelOwnedGilTrade(); } catch (Exception ex) { Log.Warning(ex, "Gil Trader cancellation could not be confirmed"); }
        TraceGilTrade(gilTrade.Status);
    }
    private unsafe void UpdateGilTrader(DateTimeOffset now)
    {
        UpdateItemTrader(now);
        if (!gilTrade.Running || now < gilTradePoll) return;
        gilTradePoll = now.AddMilliseconds(gilTrade.Sending && gilTrade.Stage == GilTradeStage.Between ? 100 : 150);
        try
        {
            if (!config.EnableGilTrader) { StopGilTrade("Gil & Item Trader disabled."); return; }
            if (!gilTraderWindow.IsOpen && !minimizedLaunchers.Contains("Gil Trader")) { StopGilTrade("Gil & Item Trader closed."); return; }
            var frame = ReadGilTradeFrame(); var before = gilTrade.Stage; var trades = gilTrade.Trades;
            if (frame != gilTradeLastDiagnosticFrame)
            {
                TraceGilTrade($"{before} · offer {frame.LocalGil:N0}/{frame.RemoteGil:N0} gil · native states {frame.LocalState}/{frame.RemoteState} · open {frame.TradeOpen} · ready {frame.TradeReady} · syncing {frame.SyncPending} · inventory busy {frame.InventoryBusy} · items {frame.ItemsPresent} · confirmation {frame.Confirmation} · completed receipt {frame.CompletionObserved} · wallet {frame.Wallet:N0}");
                gilTradeLastDiagnosticFrame = frame;
            }
            if (frame.TradeOpen && frame.TradePartner == gilTrade.PartnerEntity && frame.Character == gilTrade.Character) gilTradeOwned = true;
            var action = gilTrade.Step(frame, now);
            if (trades != gilTrade.Trades) { RequestStorageRefresh(); gilTradeCompletion.Clear(); TraceGilTrade($"Completed trade {gilTrade.Trades} · total {gilTrade.Done:N0} gil"); }
            if (action != GilTradeAction.None)
            {
                var inv = InventoryManager.Instance();
                if (inv == null) { StopGilTrade("The game's trade manager is unavailable."); return; }
                // All reads and actions stay on the framework thread. Nothing is
                // queued for a later frame after identity/amount checks have passed.
                switch (action)
                {
                    case GilTradeAction.Request:
                        if (GilTradePartner() is not { } target || target.EntityId != gilTrade.PartnerEntity)
                        { StopGilTrade("Selected player changed or moved away."); return; }
                        gilTradePoll = now.AddMilliseconds(75);
                        Targets.Target = target; gilTradeOwned = true; inv->SendTradeRequest(target.EntityId); break;
                    case GilTradeAction.SetGil: inv->SetTradeGilAmount(gilTrade.ThisTrade); break;
                    case GilTradeAction.LockOffer:
                        var addon = SellerAddon("Trade");
                        if (!GilTradeNative.TradeButtonEvent(addon, out var click)) { StopGilTrade("The game's Trade button is unavailable; no confirmation was sent."); return; }
                        gilTradeCompletion.Arm(gilTrade.Character, gilTrade.PartnerEntity, gilTrade.ThisTrade, now);
                        var data = new AtkEventData(); addon->ReceiveEvent(click.State.EventType, (int)click.Param, &click, &data); break;
                    case GilTradeAction.Confirm:
                        var dialog = (AddonSelectYesno*)SellerAddon("SelectYesno");
                        if (dialog == null || dialog->PromptText == null || dialog->YesButton == null || !dialog->YesButton->IsEnabled ||
                            !GilTradeNative.PromptMatches(dialog->PromptText->NodeText.ToString(), gilTradePrompt))
                        { StopGilTrade("Trade confirmation is no longer available."); return; }
                        dialog->FireCallbackInt(0); break;
                }
                TraceGilTrade($"{action} · {gilTrade.ThisTrade:N0} gil · native states {frame.LocalState}/{frame.RemoteState}");
            }
            if (!gilTrade.Running)
            {
                RequestStorageRefresh();
                gilTradeCompletion.Clear();
                CancelOwnedGilTrade(); TraceGilTrade(gilTrade.Status);
                PrintEquinox( "Gil & Item Trader · " + gilTrade.Status);
            }
            else if (before != gilTrade.Stage && action == GilTradeAction.None) TraceGilTrade(gilTrade.Status);
        }
        catch (Exception ex)
        {
            StopGilTrade("Stopped: the game's trade state could not be read safely.");
            errorJournal.Record("gil-trader", "Gil Trader stopped; no automatic retry.", exceptionType: ex.GetType().Name);
            Log.Error(ex, "Gil Trader stopped");
        }
    }
}
