using Dalamud.Bindings.ImGui;

namespace EquinoxCompanion;

public sealed partial class Plugin
{
    private sealed record DeliveryRecovery(DeliveryReconnectKey Key, string Source, DateTimeOffset Deadline, bool Requested = false);
    private DeliveryRecovery? deliveryRecovery;

    private bool DeliveryDisconnected(DateTimeOffset now) =>
        deliveryRun.Length > 0 && !deliveryReturning && deliveryLastContact != default &&
        now - deliveryLastContact > TimeSpan.FromSeconds(15);

    // Pause the trip to the meeting and this delivery's trade. Leave the
    // login process alone, including manual switches and an accepted login queue.
    private void HoldDeliveryWork(string reason)
    {
        StopCollectionWork();
        ResetRoundApproach();
        if (itemTrade.Running && itemTrade.DeliveryOwned) StopItemTrade(reason);
        if (deliveryTrip.Length > 0)
        {
            if(!CollectingDelivery)try { Pi.GetIpcSubscriber<object>("Lifestream.Abort").InvokeAction(); } catch { }
            goSeeHomeTrip = null;
            StopNativeHousing(reason);
        }
        deliveryTrip = deliveryTrade = "";
    }

    private void CancelDeliveryLogin(string reason)
    {
        deliveryRecovery = null;
        if (assignedLogin is {} login && DeliveryReconnectKey.CanCancelLogin(deliveryRun, login.DeliveryOwner))
            CancelAssignedLogin(reason);
        deliverySwitchRequested = false;
        roundLoginProof = null;
    }

    private DeliveryReconnectKey? RecoveryTarget(DeliverySession s)
    {
        if (s.Id != deliveryRun || deliveryPairing != config.PairingKey || s.Stopped ||
            s.Status is "stopped" or "complete" || s.Plan.Legs.ElementAtOrDefault(s.Index) is not {} leg ||
            !s.Members.TryGetValue(deliveryClientId, out var member) || member.AccountKey != deliveryAccount ||
            member.Fingerprint != roundFingerprint || roundFingerprint.Length == 0 || roundServiceSlot is < 0 or > 15)
            return null;
        var id = DeliveryReconnectKey.Target(deliveryAccount, leg.FromAccount, leg.From, leg.ToAccount, leg.To);
        if (id.Length == 0 || RoundAccount(id) != deliveryAccount || DeliveryCharacter(id) is not {} target ||
            !ulong.TryParse(target.ContentId, out var cid) || cid == 0) return null;
        var sender = deliveryAccount == leg.FromAccount;
        var expected = sender ? leg.FromContentId : leg.ToContentId;
        if ((s.Plan.Relay || expected.Length > 0) && expected != target.ContentId) return null;
        return new(s.Id, s.Index, leg.Id, leg.Attempt, deliveryAccount, roundServiceSlot, id, target.ContentId, sender);
    }

    private void DrawDeliveryRecovery(DeliverySession s)
    {
        if (deliveryRun != s.Id || s.Stopped || s.Index >= s.Plan.Legs.Length) return;
        var now = DateTimeOffset.UtcNow;
        var paused = s.Paused || s.Status == "paused" || deliveryMustReconcile || DeliveryDisconnected(now);
        // A game-only disconnect can leave Journal online and reporting ready.
        if (!paused && (Player.IsLoaded || assignedLogin != null || nativeWorldTrip != null ||
            ReadCharacterLoginMode() is not (CharacterLoginMode.Title or CharacterLoginMode.CharacterSelect))) return;
        if (RecoveryTarget(s) is not {} key || DeliveryCharacter(key.Character) is not {} target)
        {
            ImGui.TextWrapped("Waiting for this client's assigned character and original service account.");
            return;
        }
        var leg = s.Plan.Legs[s.Index];
        var review = DeliveryReconnectKey.NeedsReview(leg.Started, leg.Attempt, leg.Receipts.Count);
        var loggedIn = Player.IsLoaded && Player.ContentId.ToString() == key.ContentId;
        var other = DeliveryCharacter(key.Sending ? leg.To : leg.From)?.Name ?? "the other client";
        ImGui.Separator();
        var role=s.Plan.Collection!=null?(key.Sending?"Donor":"Carrier"):(key.Sending?"Carrier":"Receiver");
        ImGui.TextWrapped($"{role} · {target.Name} @ {target.World} · service account {key.Slot + 1}");
        if (deliveryRecovery != null)
        {
            ImGui.TextWrapped(assignedLogin != null ? characterTravelStatus : deliveryNotice);
            if (ImGui.SmallButton("Cancel reconnect"))
            {
                if (deliveryRecovery.Requested) CancelDeliveryLogin("Delivery reconnect cancelled.");
                deliveryRecovery = null;
                deliveryNotice = "Reconnect cancelled. Delivery remains paused.";
            }
        }
        else if (assignedLogin != null || titleLoginProbe.Active)
            ImGui.TextWrapped(characterTravelStatus);
        else if (deliveryReconcile != null)
            ImGui.TextWrapped("Checking both inventory records with Journal…");
        else if (loggedIn && s.Resumed?.GetValueOrDefault(deliveryClientId) == true)
            ImGui.TextWrapped("Bags checked. Waiting for " + other + " to resume.");
        else
        {
            if (loggedIn && leg.Started && leg.Reconciliation?.ContainsKey(deliveryClientId)==true)
                ImGui.TextWrapped("Bags checked. Waiting for "+other+" to reconcile. Keep your bags unchanged.");
            else if (review)
                ImGui.TextWrapped("Items may have moved. Reconcile bags on both clients before resuming.");
            else
                ImGui.TextWrapped($"Resume here and on {other}’s client. Both inventories are checked before trading.");
            if (loggedIn && review)
            {
                ImGui.BeginDisabled(!s.Paused || DeliveryWriting || DeliveryDisconnected(now) || deliveryMustReconcile);
                if (ImGui.Button("Reconcile bags & resume")) ReconcileRound(s, false);
                ImGui.EndDisabled();
            }
            else
            {
                var label = loggedIn ? "Check bags & resume" :
                    (review ? "Reconnect as " : "Reconnect & resume · ") + target.Name;
                if (ImGui.Button(label))
                {
                    deliveryRecovery = new(key, Player.IsLoaded ? Player.ContentId.ToString() : "", now.AddMinutes(8));
                    deliveryMustReconcile = true;
                    deliveryPoll = default;
                    deliveryNotice = "Waiting for the paused delivery to sync with Journal.";
                }
            }
        }
        ImGui.Separator();
    }

    // One click authorizes one login for the current handoff. Never start
    // a second login while the game is loading or while a queue is open.
    private void UpdateDeliveryRecovery(DeliverySession s, DateTimeOffset now)
    {
        if (deliveryRecovery is not {} pending || now < deliveryTick) return;
        deliveryTick = now.AddMilliseconds(500);
        var key = pending.Key;
        void End(string message) { deliveryRecovery = null; deliveryNotice = message; }
        if (now >= pending.Deadline || key != RecoveryTarget(s) || DeliveryCharacter(key.Character) is not {} target)
        {
            if (pending.Requested) CancelDeliveryLogin("Delivery reconnect ended.");
            End("Reconnect expired or the handoff changed. Check the current assignment.");
            return;
        }
        if (!s.Paused || DeliveryWriting) return;
        if (assignedLogin != null || titleLoginProbe.Active || loginMenuReturn.Active)
        {
            deliveryNotice = characterTravelStatus;
            return;
        }
        if (pending.Requested && assignedLoginError.Length > 0)
        {
            End(assignedLoginError);
            return;
        }
        if (!config.EnableGilTrader || TraderRunning || retrievalRun.Running || organizeRunning ||
            chestRunning || followSession.Armed || nativeWorldTrip != null || LifestreamBusy())
        {
            deliveryNotice = "Enable Gil & Item Trader and finish the active trade, travel or storage action to reconnect.";
            return;
        }
        var mode = ReadCharacterLoginMode(true);
        var busy = mode == CharacterLoginMode.Unavailable || now < characterSwitchUntil || NavigationArrivalPending(now);
        var step = key.Next(busy, pending.Requested, pending.Source, Player.IsLoaded ? Player.ContentId.ToString() : "");
        if (step == DeliveryLoginStep.Wait)
        {
            deliveryNotice = "Waiting for the title menu, character list or character to finish loading.";
            return;
        }
        if (step == DeliveryLoginStep.Changed)
        {
            End("The assigned character did not load. Check the login screen and retry.");
            return;
        }
        if (step == DeliveryLoginStep.Login)
        {
            if (mode == CharacterLoginMode.InGame &&
                (CurrentDeliveryAccount() != key.Account || CurrentLoginServiceAccount() != key.Slot))
            {
                End("Return to the title screen to reconnect on the original service account.");
                return;
            }
            if (!HasRecentWorldStatus(now)) { deliveryNotice = WorldStatusWait(now); return; }
            WorkflowPauses.Update(true, now);
            var ok = mode == CharacterLoginMode.InGame ? StartAssignedCharacterSwitch(target) :
                StartAssignedMenuLogin(target, key.Slot);
            if (!ok || assignedLogin == null) { End(characterTravelStatus); return; }
            assignedLogin.DeliveryOwner = s.Id;
            deliverySwitchRequested = true;
            deliveryRecovery = pending with { Requested = true };
            deliveryNotice = "Reconnecting as " + target.Name + ".";
            return;
        }
        var loaded = CurrentSharedCharacter();
        if (loaded == null || CurrentLoginServiceAccount() < 0) { deliveryNotice = "Verifying the logged-in character."; return; }
        if (!key.MatchesLogin(CurrentDeliveryAccount(), CurrentLoginServiceAccount(), loaded.Id, loaded.ContentId))
        {
            End("The logged-in character or service account does not match this delivery.");
            return;
        }
        var leg = s.Plan.Legs[s.Index];
        if (DeliveryReconnectKey.NeedsReview(leg.Started, leg.Attempt, leg.Receipts.Count))
        {
            End("Reconnected. Reconcile bags on both clients to check what was transferred.");
            return;
        }
        if (s.Resumed?.GetValueOrDefault(deliveryClientId) == true)
        {
            End("Bags already checked. Waiting for the other client.");
            return;
        }
        if (ReconcileRound(s, true)) deliveryRecovery = null;
    }
}
