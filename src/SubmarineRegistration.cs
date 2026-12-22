using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.UI;
using FFXIVClientStructs.FFXIV.Component.GUI;
using Lumina.Excel.Sheets;
using Lumina.Text.ReadOnly;

namespace EquinoxCompanion;

public sealed partial class Plugin
{
    private const uint DiveCredit = SubmarineKits.Credit;
    private static readonly uint[] SharkRegistrationParts = SubmarineKits.Basic;
    private bool RegistrationVisit=>fleetTour?.CatchingUp!=true || fleetWatch?.Run is {} timed && timed==fleetTour;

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
                run.NewVessels.Add(name);
                run.BridgeCost=0;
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
        if(!run.PartPickerRequested && picker==null && panel!=null){
            RequestVesselPart(panel,slot);
            run.PartPickerRequested=true;
        }else if(run.PartPickerRequested && picker!=null && panel!=null && PickVesselPart(picker,part))
            run.PartChoiceSent=true;
        fleetNext = now.AddSeconds(1);
    }

    private static unsafe void RequestVesselPart(AtkUnitBase* panel,int slot)
    {
        AtkValue* args=stackalloc AtkValue[6];
        new Span<AtkValue>(args,6).Clear();
        args[0].SetInt(2);
        args[1].SetInt(1);
        args[2].SetInt(slot);
        panel->FireCallback(6,args,true);
    }

    private unsafe bool PickVesselPart(AtkUnitBase* picker,uint part)
    {
        if(!picker->IsReady || picker->AtkValues==null || picker->AtkValuesCount<5 ||
            picker->AtkValues[4].Type!=AtkValueType.UInt)return false;
        var expected=DataManager.GetExcelSheet<Item>().GetRow(part).Name.ExtractText();
        if(string.IsNullOrWhiteSpace(expected))return false;
        for(int i=0;i<picker->AtkValues[4].UInt && 13+8*i<picker->AtkValuesCount;i++){
            if(!string.Equals(FleetText(picker,13+8*i),expected,StringComparison.OrdinalIgnoreCase))continue;
            AtkValue* args=stackalloc AtkValue[5];
            new Span<AtkValue>(args,5).Clear();
            args[1].SetInt(i);
            args[2].SetUInt(part);
            picker->FireCallback(5,args,true);
            return true;
        }
        return false;
    }

    private bool CanSupplyUpgrade(int cost)=>config.AutoUpgradeSharkBridge && cost>=3 &&
        SubmarineKits.CanSwap(config.AutoRegisterSubmarines,cost,RetrievalHeld(DiveCredit),
            RetrievalHeld(SubmarineKits.Hull),RetrievalHeld(SubmarineKits.Stern),RetrievalHeld(SubmarineKits.Bow),
            RetrievalHeld(SubmarineKits.Shark),RetrievalHeld(SubmarineKits.Unkiu));

    private unsafe bool BridgeCandidate(FleetRun run,DateTimeOffset now)
    {
        if(!RegistrationVisit || run.Only!=null || !OwnFleetWorkshop() || !IsVoyagePanel(Targets.Target) ||
            !Player.IsLoaded || Player.ContentId!=run.Owner || CurrentSharedCharacter() is not {} actor ||
            actor.FcId!=run.Fc || !FleetOperator(actor).Registration || !FleetBagsLoaded() ||
            StorageOperationsPending() || !CanSupplyUpgrade(run.BridgeCost))return false;
        var workshop=HousingManager.Instance()->WorkshopTerritory;
        var active=workshop->Submersible.DataPointers[4].Value;
        ref var sub=ref workshop->Submersible.Data[run.VesselSlot];
        if(active==null || active->NameString!=run.Vessel || active->RegisterTime!=sub.RegisterTime ||
            sub.NameString!=run.Vessel || sub.RegisterTime==0 || sub.ReturnTime>now.ToUnixTimeSeconds() ||
            (sub.ReturnTime!=0 && !run.Collected.Contains(run.Vessel)) ||
            !SubmarineKits.AllShark(sub.HullId,sub.SternId,sub.BowId,sub.BridgeId) ||
            !BridgeFits(sub.RankId) || active->BridgeId!=2)return false;
        int registered=0;
        foreach(ref var boat in workshop->Submersible.Data)if(boat.RegisterTime!=0)registered++;
        return registered*2+1==run.BridgeCost && ReadSubmarineStains(run.VesselSlot,[3,4,1,2],out _)!=null;
    }

    private unsafe void TickBridgeChange(FleetRun run,DateTimeOffset now,Action<FleetStep,string> step)
    {
        if(!OwnFleetWorkshop() || CurrentSharedCharacter()?.FcId!=run.Fc || !IsVoyagePanel(Targets.Target)){
            EndFleet("Bridge change stopped · workshop or character changed");return;
        }
        var workshop=HousingManager.Instance()->WorkshopTerritory;
        ref var sub=ref workshop->Submersible.Data[run.VesselSlot];
        if(sub.RegisterTime!=run.BridgeRegistration || sub.NameString!=run.Vessel){
            EndFleet("Bridge change stopped · vessel changed");return;
        }
        var panel=SellerAddon("CompanyCraftSupply");
        var picker=SellerAddon("ContextIconMenu");
        if(SellerAddon("SelectYesno")!=null || SellerAddon("SelectOk")!=null)return;
        if(run.BridgeClosing){
            if(panel!=null || picker!=null)return;
            var menu=SellerAddon("SelectString");
            if(menu==null)return;
            var options=TransportChoices(menu);
            int quit=options.FindIndex(x=>x.Trim().TrimEnd('.').Equals("Quit",StringComparison.OrdinalIgnoreCase));
            if(options.Any(x=>x.StartsWith("Deploy submersible",StringComparison.OrdinalIgnoreCase))){
                if(FleetChoiceEnabled(menu,quit)!=true)return;
                SelectTravelChoice(menu,quit);fleetNext=now.AddSeconds(1);
            }else if(!options.Any(x=>SubmarineVoyagePolicy.IsVesselEntry(x,run.Vessel)))return;
            // Re-enter through the ordinary registration path. It checks the live
            // price and all four Shark parts again before selecting any component.
            run.Attempted.Remove(run.Vessel);
            run.Vessel="";run.BridgeCost=0;run.RegistrationBlocked=false;
            run.RoutePrepared=run.SupplyPlanned=false;
            step(FleetStep.Select,"Registering with the recovered Shark bridge");
            return;
        }
        if(run.BridgeSent){
            if(picker!=null || !FleetBagsLoaded() || StorageOperationsPending())return;
            if(!SubmarineKits.ReceivedBridge(0,run.UnkiuBefore,RetrievalHeld(SubmarineKits.Shark),
                RetrievalHeld(SubmarineKits.Unkiu),sub.BridgeId) ||
                ReadSubmarineStains(run.VesselSlot,[3,4,1,6],out _)==null)return;
            LogVoyage(run.Vessel,"SSSU verified · recovered the Shark bridge for registration");
            RefreshFleetBudget(now);kitRefresh=default;
            if(panel!=null)FleetCallback(panel,5);
            run.BridgeClosing=true;fleetNext=now.AddSeconds(1);
            return;
        }
        if(panel==null || !panel->IsReady || !BridgeCandidate(run,now))return;
        if(!run.BridgePicker && picker==null){
            RequestVesselPart(panel,3);
            run.BridgePicker=true;fleetNext=now.AddSeconds(1);
        }else if(run.BridgePicker && picker!=null){
            run.UnkiuBefore=RetrievalHeld(SubmarineKits.Unkiu);
            if(!PickVesselPart(picker,SubmarineKits.Unkiu))return;
            run.BridgeSent=true;
            step(FleetStep.UpgradeBridge,"Verifying equipped Unkiu bridge and returned Shark bridge");
        }
    }
}
