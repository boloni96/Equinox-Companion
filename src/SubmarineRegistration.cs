using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.UI;
using FFXIVClientStructs.FFXIV.Component.GUI;
using Lumina.Excel.Sheets;
using Lumina.Text.ReadOnly;

namespace EquinoxCompanion;

public sealed partial class Plugin
{
    private const uint DiveCredit = 22317;
    // Workshop equipment slots are ordered hull, stern, bow, bridge.
    private static readonly uint[] SharkRegistrationParts = [21794, 21795, 21792, 21793];

    private string? registrationDenialText;
    private bool IsRegistrationDenial(string text)
    {
        registrationDenialText ??= DataManager.GetExcelSheet<LogMessage>().GetRowOrDefault(4136)?.Text.ExtractText();
        return !string.IsNullOrWhiteSpace(text) && (text.Trim() == registrationDenialText ||
            text.Trim() == "You are not authorized to register or dismantle company airships or submersibles.");
    }

    private unsafe bool HandleRegistrationDenial(FleetRun run, Action<FleetStep, string> step)
    {
        if (run.RegistrationBlocked || run.Step is not (FleetStep.Register or FleetStep.Select)) return false;
        var ok = (AddonSelectOk*)SellerAddon("SelectOk");
        bool deniedPrompt = ok != null && ok->PromptText != null &&
            IsRegistrationDenial(TravelMenuText(ok->PromptText->NodeText.StringPtr) ?? "");
        if (!run.RegistrationDenied && !deniedPrompt) return false;
        if (deniedPrompt && !NativeEventButton((AtkUnitBase*)ok, ok->OkButton)) return true;
        run.RegistrationBlocked = true;
        LogVoyage("", "Skipped registration · this character lacks FC registration permission");
        step(FleetStep.Recover, "Checking existing submarines after registration was denied");
        return true;
    }

    private string? MissingRegistrationSupplies(int cost)
    {
        var credits = RetrievalHeld(DiveCredit);
        var missing = new List<string>();
        if (credits < cost) missing.Add($"{cost - credits} more Dive Credit(s)");
        foreach (var id in SharkRegistrationParts)
            if (RetrievalHeld(id) == 0) missing.Add(DataManager.GetExcelSheet<Item>().GetRow(id).Name.ExtractText());
        return missing.Count == 0 ? null : "Missing " + string.Join(", ", missing);
    }

    private unsafe void TickRegistration(FleetRun run, DateTimeOffset now, Action<FleetStep, string> step)
    {
        if (!config.AutoRegisterSubmarines || CurrentSharedCharacter() is not {} character || character.FcId != run.Fc || !FleetOperator(character).Registration || !IsVoyagePanel(Targets.Target))
        {
            EndFleet("Registration stopped · settings, target or FC changed");
            return;
        }
        if (run.RegistrationConfirmed)
        {
            foreach (ref var sub in HousingManager.Instance()->WorkshopTerritory->Submersible.Data)
            {
                var name = sub.NameString;
                if (sub.RegisterTime == 0 || string.IsNullOrWhiteSpace(name) || run.BeforeRegistration.Contains(name)) continue;
                config.VoyageOrders[run.Fc + "/" + name] = "Level up + unlock";
                run.SupplyPlanned=false;
                VoyageEdited();
                LogVoyage(name, $"Registered · {run.RegistrationCost} Dive Credit(s) · Level up + unlock");
                RefreshFleetBudget(now);
                step(FleetStep.Select, "Checking the updated submarine roster");
                return;
            }
            return;
        }
        var prompt = (AddonSelectYesno*)SellerAddon("SelectYesno");
        if (prompt != null)
        {
            if (!run.RegistrationSubmitted || prompt->PromptText == null || prompt->YesButton == null) return;
            var actual = new ReadOnlySeStringSpan(prompt->PromptText->NodeText.AsSpan()).ExtractText();
            var expected = VoyageText.EvaluateFromAddon(6886, [new((uint)run.RegistrationCost)]).ExtractText();
            // Some clients append an item listing below the localized question.
            if (!SubmarineVoyagePolicy.MatchesRepairPrompt(actual, expected)
                && !(expected.Length > 0 && actual.StartsWith(expected + "\n", StringComparison.Ordinal))
                && !(expected.Length > 0 && actual.StartsWith(expected + "\r\n", StringComparison.Ordinal))) return;
            if (RetrievalHeld(DiveCredit) < run.RegistrationCost) return;
            var check = prompt->ConfirmCheckBox;
            if (check != null && !check->IsChecked && !prompt->YesButton->IsEnabled)
            {
                var button = &check->AtkComponentButton;
                if (button->AtkComponentBase.OwnerNode == null || !button->IsEnabled) return;
                check->SetChecked(true);
                if (!NativeEventButton((AtkUnitBase*)prompt, button)) check->SetChecked(false);
                return;
            }
            if (!prompt->YesButton->IsEnabled) return;
            run.RegistrationConfirmed = true;
            FleetCallback((AtkUnitBase*)prompt, 0);
            step(FleetStep.Register, "Verifying new submarine registration");
            return;
        }
        if (run.RegistrationSubmitted) return;
        var panel = SellerAddon("CompanyCraftSupply");
        var picker = SellerAddon("ContextIconMenu");
        if (run.PartChoiceSent)
        {
            if (picker != null || panel == null) return;
            run.PartPickerRequested = false;
            run.PartChoiceSent = false;
            run.RegistrationPart++;
        }
        if (run.RegistrationPart == SharkRegistrationParts.Length)
        {
            if (panel != null && picker == null && NativeEventButton(panel, panel->GetComponentButtonById(41)))
            {
                run.RegistrationSubmitted = true;
                step(FleetStep.Register, "Waiting for the submarine registration confirmation");
            }
            return;
        }
        int slot = run.RegistrationPart;
        uint part = SharkRegistrationParts[slot];
        AtkValue* args = stackalloc AtkValue[6];
        new Span<AtkValue>(args, 6).Clear();
        if (picker == null)
        {
            if (panel == null) return;
            args[0].SetInt(2);
            args[1].SetInt(1);
            args[2].SetInt(slot);
            run.PartPickerRequested = true;
            panel->FireCallback(6, args, true);
        }
        else
        {
            if (!run.PartPickerRequested || picker->AtkValues == null || picker->AtkValuesCount < 5 || picker->AtkValues[4].Type != AtkValueType.UInt) return;
            var expected = DataManager.GetExcelSheet<Item>().GetRow(part).Name.ExtractText();
            for (int i = 0; i < picker->AtkValues[4].UInt && 13 + 8*i < picker->AtkValuesCount; i++)
            {
                if (!string.Equals(FleetText(picker, 13 + 8*i), expected, StringComparison.OrdinalIgnoreCase)) continue;
                args[1].SetInt(i);
                args[2].SetUInt(part);
                picker->FireCallback(5, args, true);
                run.PartChoiceSent = true;
                break;
            }
        }
        fleetNext = now.AddSeconds(1);
    }
}
