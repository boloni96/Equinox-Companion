using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.UI;
using FFXIVClientStructs.FFXIV.Client.UI.Agent;
using FFXIVClientStructs.FFXIV.Component.GUI;
using Lumina.Excel.Sheets;
using Lumina.Text.ReadOnly;

namespace EquinoxCompanion;

public sealed partial class Plugin
{
    private const uint DiveCredit = SubmarineKits.Credit;
    private static readonly uint[] SharkRegistrationParts = SubmarineKits.Basic;
    private bool RegistrationVisit=>fleetTour?.CatchingUp!=true || fleetWatch?.Run is {} timed && timed==fleetTour;

    // Workshop ownership is separate from FC membership. A live visit or the
    // enabled entry at our own FC house also works before the first deployment.
    private DateTimeOffset nextFirstSlotCheck;
    private (ulong Actor,string Company,DateTimeOffset Since) emptyWorkshopSample;
    private unsafe void ObserveFirstWorkshop(DateTimeOffset now)
    {
        var previous=nextFirstSlotCheck;
        nextFirstSlotCheck=now.AddMilliseconds(500);
        var sample=emptyWorkshopSample;
        emptyWorkshopSample=default;
        if(!Player.IsLoaded || Player.HomeWorld.RowId!=Player.CurrentWorld.RowId)return;
        var h=HousingManager.Instance();
        if(h==null || h->CurrentTerritory==null || !h->CurrentTerritory->IsLoaded())return;
        var type=h->GetCurrentHousingTerritoryType();
        bool workshop=type==HousingTerritoryType.Workshop && OwnFleetWorkshop();
        if(!workshop && (type!=HousingTerritoryType.Indoor || Targets.Target is not {} door ||
            !IsWorkshopDoor(door) || !WorkshopEntranceAvailable(h)))return;
        var member=CurrentSharedCharacter();
        if(member==null || member.FcMember==false || !SubmarineProgression.HasCompany(member.FcId))return;
        var fc=member.FcId;
        if(workshop){
            foreach(ref var v in h->WorkshopTerritory->Submersible.Data)
                if(v.RegisterTime!=0){ClearFirstSubmarineOffer(fc);return;}
            var menu=SellerAddon("SelectString");
            bool offer=menu!=null && menu->IsReady && IsVoyagePanel(Targets.Target) &&
                TransportChoices(menu).Any(entry=>SubmarineVoyagePolicy.RegistrationOffer(entry,0));
            // Don't treat the transient all-zero array on a zone change as a new fleet.
            emptyWorkshopSample=sample.Actor==Player.ContentId && sample.Company==fc &&
                now-previous<TimeSpan.FromSeconds(1)?sample:(Player.ContentId,fc,now);
            if(!offer && now-emptyWorkshopSample.Since<TimeSpan.FromSeconds(2))return;
        }
        var scope=LoginPairingScope();
        if(scope.Length==0 || config.FirstSubmarineOffers.ContainsKey(scope+":"+fc))return;
        if(GetFleetView()?.Index is not {} index || submarineDisplayCache.Busy ||
            !index.UnverifiedFirst.ContainsKey(fc))return;
        config.FirstSubmarineOffers[scope+":"+fc]=now;
        firstOfferRevision++;kitRefresh=default;SaveConfiguration();
    }

    private unsafe bool WorkshopEntranceAvailable(HousingManager* housing)
    {
        var menu=KeyboundAddon("SelectString");
        if(menu==null || !menu->IsVisible || !menu->IsReady ||
            AddressOf(EstateDestinationHouse(2)) is not {} own ||
            ReadEstateInterior(housing) is not {} here || !HouseRouteBook.Reached(own,here,false))return false;
        var expected=DataManager.GetExcelSheet<NativeEventQuestText>(name:"custom/001/CmnDefHousingPersonalRoomEntrance_00178")
            .GetRowOrDefault(11)?.Text??"";
        if(string.IsNullOrWhiteSpace(expected))return false;
        var entries=HelperChoices(menu,"SelectString").Select((text,i)=>(text,i))
            .Where(x=>NativeEventPolicy.Prompt(expected,x.text)).ToArray();
        return entries.Length==1 && FleetChoiceEnabled(menu,entries[0].i)==true;
    }

    private void ClearFirstSubmarineOffer(string fc)
    {
        if(firstKitPlans.Remove(fc))kitRefresh=default;
        if(!config.FirstSubmarineOffers.Remove(LoginPairingScope()+":"+fc))return;
        firstOfferRevision++;kitRefresh=default;SaveConfiguration();
    }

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
                ClearFirstSubmarineOffer(run.Fc);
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

    private sealed record PartProbe(uint Menu,uint Item,int[] Rows,ChestStack[] Copies)
    {
        public int Cursor;
        public bool Hovering;
        public SubmarinePartCopies.Tip Before;
    }

    private unsafe SubmarinePartCopies.Tip PartTooltip(string expected)
    {
        var detail=AgentItemDetail.Instance();
        if(detail==null)return default;
        var window=SellerAddon("ItemDetail");
        bool visible=window!=null && window->IsVisible && window->IsReady;
        bool binding=false;
        if(visible && detail->TypeOrId is not (>=48 and <=51)){
            var labels=TravelNodeText(&window->UldManager).Select(t=>t.Trim()).ToArray();
            binding=labels.Any(t=>t.Equals(expected,StringComparison.OrdinalIgnoreCase)) &&
                labels.Any(t=>t.Equals("Binding",StringComparison.OrdinalIgnoreCase) ||
                    t.Equals("Bound",StringComparison.OrdinalIgnoreCase));
        }
        return new(detail->ItemId,detail->TypeOrId,detail->Index,visible,binding);
    }

    // The component menu does not promise bag order. Only mixed copies need
    // a probe. No callbacks that equip parts are sent while testing a row.
    private unsafe int BoundPartRow(FleetRun run,AtkUnitBase* picker,uint part,string expected,int[] rows,ChestStack[] copies)
    {
        var list=((AddonContextIconMenu*)picker)->AtkComponentList240;
        if(list==null || list->ListLength!=picker->AtkValues[4].UInt || !list->IsItemInteractionEnabled)return -1;
        var probe=run.Probe;
        if(probe==null)
            run.Probe=probe=new(picker->Id,part,rows,copies);
        int row=rows[probe.Cursor%rows.Length];
        if(!probe.Hovering){
            if(!list->IsItemVisible(row)){list->ScrollToItem((short)row);return -1;}
            probe.Before=PartTooltip(expected);
            list->DispatchItemEvent(row,AtkEventType.ListItemRollOver);
            probe.Hovering=true;
            fleetMessage=$"Checking binding · {expected} · row {row+1}";
            return -1;
        }
        var tip=PartTooltip(expected);
        bool verified=!list->GetItemDisabledState(row) &&
            (list->HoveredItemIndex<0 || list->HoveredItemIndex==row) &&
            SubmarinePartCopies.BoundTip(part,probe.Before,tip,copies);
        list->DispatchItemEvent(row,AtkEventType.ListItemRollOut);
        probe.Hovering=false;
        if(verified){
            LogVoyage(run.Vessel,$"Bound copy confirmed · {expected} · row {row+1}");
            return row;
        }
        if(++probe.Cursor>=rows.Length*2){
            RecordTravelPrompt("Unverified submarine part tooltip",new{part,rows,copies,probe.Before,tip});
            EndFleet($"Couldn't verify the bound {expected}. Enable item tooltips and resume with the same operator and bag counts.");
        }
        return -1;
    }

    private unsafe bool PickVesselPart(AtkUnitBase* picker,uint part)
    {
        if(!picker->IsReady || picker->AtkValues==null || picker->AtkValuesCount<5 ||
            picker->AtkValues[4].Type!=AtkValueType.UInt)return false;
        var expected=DataManager.GetExcelSheet<Item>().GetRow(part).Name.ExtractText();
        if(string.IsNullOrWhiteSpace(expected) || fleetRun is not {} run ||
            !FleetBagsLoaded() || StorageOperationsPending())return false;
        uint count=picker->AtkValues[4].UInt;
        if(count is 0 or >140 || 13+8*(count-1)>=picker->AtkValuesCount)return false;
        var matches=new List<int>();
        for(int i=0;i<count;i++)
            if(string.Equals(FleetText(picker,13+8*i),expected,StringComparison.OrdinalIgnoreCase))matches.Add(i);
        if(matches.Count==0)return false;
        var copies=FrameBags().Where(s=>s.Item==part).ToArray();
        if(run.Probe is {} active && (active.Menu!=picker->Id || active.Item!=part ||
            !active.Rows.SequenceEqual(matches) || !active.Copies.SequenceEqual(copies))){
            EndFleet($"Inventory or menu changed while checking {expected}. Verify both copies and resume.");
            return false;
        }
        if(copies.Length==0 || copies.Any(s=>!SubmarinePartCopies.Single(s)))return false;
        int index=SubmarinePartCopies.Mixed(copies,part)?
            BoundPartRow(run,picker,part,expected,matches.ToArray(),copies):matches[0];
        if(index<0)return false;
        run.Probe=null;
        AtkValue* args=stackalloc AtkValue[5];
        new Span<AtkValue>(args,5).Clear();
        args[1].SetInt(index);
        args[2].SetUInt(part);
        picker->FireCallback(5,args,true);
        return true;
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
