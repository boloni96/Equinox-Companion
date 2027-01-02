using Dalamud.Game.ClientState.Conditions;
using FFXIVClientStructs.FFXIV.Client.UI;
using FFXIVClientStructs.FFXIV.Client.UI.Agent;
using FFXIVClientStructs.FFXIV.Component.GUI;

namespace EquinoxCompanion;

public sealed partial class Plugin
{
    private static unsafe bool VisibleLoginButton(AtkComponentButton* button) =>
        button != null && button->IsEnabled && button->OwnerNode != null &&
        button->OwnerNode->AtkResNode.IsVisible();

    private unsafe string LoginButtonLabel(AtkComponentButton* button)
    {
        if (!VisibleLoginButton(button)) return "";
        var labels = TravelNodeText(&button->AtkComponentBase.UldManager);
        return string.Join(" ", labels).Trim();
    }

    // Called only from a live, logged-out assigned switch or the login stage
    // of a completed DC transfer. Never replay a transfer or a workshop action.
    private unsafe LoginRecoveryAction CheckLoginRecovery(LoginNetworkRecovery recovery,
        DateTimeOffset now, bool confirmed, int slot, string name, out string status)
    {
        status = "";
        bool queue = false;
        var dialogue = SellerAddon("Dialogue");
        var select = (AddonSelectOk*)SellerAddon("SelectOk");
        var lobby = AgentLobby.Instance();
        var screen = LoginSurface.None;
        AtkUnitBase* modal = null;
        AtkComponentButton* button = null;
        var prompt = "";
        bool lost=dialogue!=null && select==null && LostServerDialogue(dialogue);
        if (!lost && (Conditions[ConditionFlag.BetweenAreas] || Conditions[ConditionFlag.BetweenAreas51] ||
            Conditions[ConditionFlag.LoggingOut]))
            screen = LoginSurface.Blocked;
        else if (dialogue != null || select != null)
        {
            screen = LoginSurface.Blocked;
            if (dialogue != null && select == null)
            {
                modal = dialogue;
                button = dialogue->GetComponentButtonById(4);
                var layout = &dialogue->UldManager;
                if (layout->NodeList != null && layout->NodeListCount is > 2 and <= 256)
                {
                    var body = layout->NodeList[2];
                    if (body != null && body->Type == NodeType.Text && body->IsVisible())
                        prompt = TravelMenuText(((AtkTextNode*)body)->NodeText.StringPtr) ?? "";
                }
                if(lost)prompt="Connection with the server was lost.";
                else if (prompt.Length == 0) prompt = string.Join(" ", TravelNodeText(layout));
            }
            else if (select != null && dialogue == null)
            {
                modal = (AtkUnitBase*)select;
                button = select->OkButton;
                prompt = select->PromptText == null ? "" : TravelMenuText(select->PromptText->NodeText.StringPtr) ?? "";
                if (prompt.Length == 0) prompt = TravelValueText(modal, 0);
                queue = LoginNetworkRecovery.IsQueue(prompt);
            }
            var label = LoginButtonLabel(button);
            if (label.Length == 0 && select != null && modal != null) label = TravelValueText(modal, 1);
            if (queue) screen = LoginSurface.Queue;
            else if (modal != null && VisibleLoginButton(button) && SellerAddon("SelectYesno") == null &&
                     (lobby == null || lobby->ServiceAccountIndex < 0 || lobby->ServiceAccountIndex == slot) &&
                     LoginNetworkRecovery.IsNetworkOk(prompt, label))
                screen = LoginSurface.NetworkOk;
            else status = $"Login for {name} · check the open game message.";
        }
        else if (confirmed || recovery.Pending)
        {
            if (SellerAddon("SelectYesno") != null || SellerAddon("ContextMenu") != null ||
                SellerAddon("TitleConnect") != null || SellerAddon("_CharaSelectWorldServer") != null)
                screen = LoginSurface.Blocked;
            else if (SellerAddon("SelectString") != null) screen = LoginSurface.Account;
            else if (SellerAddon("TitleDCWorldMap") != null) screen = LoginSurface.DataCenter;
            else if (SellerAddon("_CharaSelectListMenu") != null)
            {
                if (lobby != null && !lobby->TemporaryLocked && lobby->ServiceAccountIndex >= 0 && lobby->WorldId != 0)
                    screen = LoginSurface.List;
            }
            else
            {
                var title = SellerAddon("_TitleMenu");
                if (title != null && VisibleLoginButton(title->GetComponentButtonById(5))) screen = LoginSurface.Title;
            }
        }

        var action = recovery.Observe(now, confirmed, screen);
        if (action == LoginRecoveryAction.Review)
        {
            RecordTravelPrompt("Login retry limit reached", new { name, slot, recovery.Attempts, screen = screen.ToString() });
            throw new InvalidOperationException($"Login interrupted after {recovery.Attempts} retries for {name}. Check the connection and game message.");
        }
        if (action == LoginRecoveryAction.PressOk)
        {
            if (!NativeEventButton(modal, button))
            {
                status = $"Waiting for the connection error OK button · {name}";
                return LoginRecoveryAction.Wait;
            }
            recovery.Acknowledged(now);
            RecordTravelPrompt("Login connection error acknowledged", new { name, slot, prompt, recovery.Attempts, recovery.RetryAt });
            action = LoginRecoveryAction.Wait;
        }
        if (action == LoginRecoveryAction.Retry)
        {
            status = $"Retrying login for {name} · {recovery.Attempts}/{LoginNetworkRecovery.Limit}";
            RecordTravelPrompt("Retrying interrupted login", new { name, slot, recovery.Attempts, screen = screen.ToString() });
        }
        else if (queue) status = $"Login accepted for {name} · waiting in the game queue.";
        else if (recovery.Pending)
        {
            var seconds = (int)Math.Ceiling((recovery.RetryAt - now).TotalSeconds);
            status = seconds > 0 ? $"Connection interrupted · retry {recovery.Attempts}/{LoginNetworkRecovery.Limit} for {name} in {seconds}s"
                : $"Waiting for the login menu to retry {name}.";
        }
        else if (screen == LoginSurface.Title) status = $"Back at title · preparing to retry {name}.";
        return action;
    }

    private bool HandleAssignedRecovery(AssignedLogin run, DateTimeOffset now)
    {
        var action = CheckLoginRecovery(run.Network, now, assignedLoginConfirmed, run.ServiceAccount,
            run.Target.Name, out var status);
        if (status.Length > 0) characterTravelStatus = status;
        if (action == LoginRecoveryAction.Continue) return false;
        if (action == LoginRecoveryAction.Retry)
        {
            if (AssignedIdentity(run) == null)
                throw new InvalidOperationException("Character or account changed during login recovery.");
            // Forget all UI selections, but retain the original operator, account,
            // delivery owner, verification checks, logout state and retry budget.
            assignedVisitingReturnFromDc = 0;
            assignedDcSent = assignedServiceSent = assignedLoginSent = assignedLoginConfirmed = assignedAccountReturnSent = false;
            loginWorldChecked.Clear();
            loginWorldPending = loginWorldSample = 0;
            loginWorldNext = loginWorldSentAt = loginWorldStableAt = default;
            run.ListGate.Ready(-1, now);
            run.RequestedAt = default;
        }
        if (run.Network.RenewWindow(now, run.Deadline, assignedLoginConfirmed, action))
        {
            assignedLogin = run with { Deadline = now.AddMinutes(5) };
            characterSwitchUntil = assignedLogin.Deadline;
            if (fleetTour is {} tour && tour.Switching == run.Target.Id) tour.Deadline = now.AddMinutes(6);
            if (ventureRun is { Stage: VStage.Switch } ventures && ventures.Target.Id == run.Target.Id)
                ventures.Deadline = now.AddMinutes(6);
            // Renew only the task that requested this switch. A queue or a
            // recognized network recovery never restarts an expired task.
            if (houseEntryRun is { Phase: HouseEntryPhase.Login } houses && run.Network.OwnsAdventure(houses) &&
                houses.Pairing == run.Pairing && houses.Queue.TryPeek(out var house) &&
                house.Character.Id == run.Target.Id && now < houses.Deadline)
                houses.Deadline = now.AddMinutes(6);
            if (retainerAdventure is { Step: RetainerStep.Switch } retainers && run.Network.OwnsAdventure(retainers) &&
                retainers.Pairing == run.Pairing && retainers.Stops.TryPeek(out var stop) &&
                stop.Character == run.Target.Id && now < retainers.Deadline)
                retainers.Deadline = now.AddMinutes(6);
            if (gardenAdventureSwitchSent && gardenConnectionKey == run.Pairing && gardenTendRoute != null &&
                gardenTendRoute.TryPeek(out var work) && run.Network.OwnsAdventure(work) &&
                work.Character == run.Target.Id && now < gardenTendDeadline)
                gardenTendDeadline = now.AddMinutes(10);
            if (run.DeliveryOwner.Length > 0 && !deliveryReturning && !deliveryMustReconcile && now < deliveryActionDeadline &&
                deliverySessions.FirstOrDefault(s => s.Id == deliveryRun) is { Stopped: false, Paused: false } session &&
                session.Status is ("ready" or "trading") && session.Members.TryGetValue(deliveryClientId, out var member) &&
                member.AccountKey == deliveryAccount && session.Plan.Legs.ElementAtOrDefault(session.Index) is {} leg &&
                LoginNetworkRecovery.OwnsDeliverySwitch(run.DeliveryOwner, deliveryRun, run.Pairing, deliveryPairing,
                    deliverySwitchRequested, run.Target.Id, member.AccountKey == leg.FromAccount ? leg.From :
                        member.AccountKey == leg.ToAccount ? leg.To : null))
                deliveryActionDeadline = now.AddMinutes(15);
        }
        return true;
    }
}
