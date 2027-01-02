using Dalamud.Game.ClientState.Conditions;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.UI.Agent;
using FFXIVClientStructs.FFXIV.Client.UI.Info;

namespace EquinoxCompanion;

public sealed partial class Plugin
{
    private sealed record CollectionPage(uint Type, string House = "", int Property = 0)
    {
        internal CollectionStorageSource Source => CollectionStoragePolicy.Source(Type);
        internal string Key => House.Length == 0 ? $"bag:{Type}" : $"house:{House}:{Type}";
        internal string Label => Source switch
        {
            CollectionStorageSource.FcChest => Type == 22001 ? "FC chest crystals" : $"FC chest tab {Type - 19999}",
            CollectionStorageSource.Indoor => "indoor storeroom",
            CollectionStorageSource.Outdoor => "outdoor storeroom",
            CollectionStorageSource.Armoury => "Armoury Chest",
            CollectionStorageSource.PremiumSaddlebag => "premium saddlebag",
            _ => "saddlebag"
        };
    }

    private sealed class CollectionScan(string session, ulong owner, uint world, CollectionStorageSource sources, DateTimeOffset now)
    {
        internal readonly string Session = session;
        internal readonly ulong Owner = owner;
        internal readonly uint World = world;
        internal readonly CollectionStorageSource Sources = sources;
        internal readonly Queue<CollectionPage> Pages = [];
        internal readonly ChestSnapshotGate Gate = new();
        internal readonly CollectionSaddlebagAccess Saddlebag = new();
        internal readonly Dictionary<uint, CollectionChestAccess> ChestTabs = [];
        internal readonly CollectionChestArrival Arrival = new();
        internal DateTimeOffset ChestRequested;
        internal int ChestRequests;
        internal ulong Company;
        internal CollectionPage? Open;
        internal EstateTrip? Trip;
        internal ChestMove? Pending;
        internal ChestMove? Sampled;
        internal int Before;
        internal DateTimeOffset Next, OpenedAt, Deadline = now.AddMinutes(5);
        internal bool TravelAttempted, Opening, Closing, Walking, Full;
        internal bool FastPage => Open != null && !Closing && !Walking &&
            (Open.Source == CollectionStorageSource.FcChest || LocalStoragePolicy.Saddle(Open.Type));
        internal string Status = "Checking selected storage";
        internal readonly HashSet<string> Skipped = [];

        internal void Advance(DateTimeOffset now)
        {
            Pages.Dequeue();
            Deadline = now.AddMinutes(5);
            Gate.Reset();
        }
    }

    private CollectionScan? collectionScan;
    private readonly CollectionChestTimings collectionChestTimings=new();
    private bool CollectingChestPage => collectionScan is {FastPage:true,Open.Source:CollectionStorageSource.FcChest} scan &&
        scan.Session==deliveryRun && !scan.Full && (scan.Trip==null || !ReferenceEquals(scan.Trip,estateTrip));

    private unsafe void ObserveChestWaits(DateTimeOffset now)
    {
        if(!CollectingChestPage || collectionScan is not {Open:{} open} scan)return;
        var tab=ChestPageButton(open.Type);
        bool locked=!ReadyCompanyChestControls(out var company,out _,out _) || scan.Company!=company ||
            Player.ContentId!=scan.Owner || Player.CurrentWorld.RowId!=scan.World ||
            tab==null || !tab->IsEnabled || !tab->IsSelected || ChestAccess(open.Type)!=3;
        collectionChestTimings.Poll(now,deliveryRequest!=null,locked);
        if(locked && scan.Sampled!=null)
        {
            scan.Sampled=null;
            scan.Gate.Reset();
        }
    }

    private void ObserveConfirmedChest(ChestMove move,ChestStack[] bags,DateTimeOffset now)
    {
        collectionChestTimings.Confirmed(now);
        if(collectionScan is not {} scan || scan.Session!=deliveryRun || scan.Owner!=chestOwner ||
           scan.World!=chestWorld || scan.Company!=chestCompany || scan.Open?.Type!=move.Source.Container)return;
        scan.Next=now;
        if(!TryReadReadyCompanyChest(out var company,out var page,out var slots) || company!=scan.Company ||
           ChestAccess(page)!=3)return;
        var held=CollectionStoragePolicy.Count(bags,new(move.Source.Item,move.Source.Hq));
        if(CollectionStoragePolicy.SeedChest(scan.Gate,scan.Pending,move,chestMoves,scan.Before,held,
            scan.Owner,company,scan.World,page,slots,now))
        {
            scan.Sampled=move;
            scan.Next=now.AddMilliseconds(200);
        }
    }
    private sealed record CollectionResume(string Session, ulong Owner, uint World, ulong Company,
        CollectionStorageSource Sources, CollectionPage Page);
    private CollectionResume? collectionResume;

    private unsafe CollectionScan BeginCollectionScan(CollectionStorageSource selected, DateTimeOffset now)
    {
        collectionChestTimings.Reset();
        var scan = new CollectionScan(deliveryRun, Player.ContentId, Player.CurrentWorld.RowId, selected, now);
        foreach (var type in Enum.GetValues<InventoryType>().Select(t => (uint)t).Distinct().Order())
            if ((LocalStoragePolicy.Armoury(type) || LocalStoragePolicy.Saddle(type)) &&
                (selected & CollectionStoragePolicy.Source(type)) != 0)
                scan.Pages.Enqueue(new(type));

        if (selected.HasFlag(CollectionStorageSource.FcChest))
        {
            var fc = InfoProxyFreeCompany.Instance();
            ulong.TryParse(CurrentSharedCharacter()?.FcId, out var saved);
            if (fc != null && fc->Id != 0 && saved != 0 && saved != fc->Id)
                throw new InvalidOperationException("FC membership changed. Refresh the donor's journal before collecting.");
            scan.Company = fc != null && fc->Id != 0 ? fc->Id : saved;
            if (scan.Company == 0) scan.Skipped.Add("no verified FC");
            else
                foreach (var page in new uint[] { 20000, 20001, 20002, 20003, 20004, 22001 })
                    scan.Pages.Enqueue(new(page));
        }

        if ((selected & (CollectionStorageSource.Indoor | CollectionStorageSource.Outdoor)) != 0)
            AddCollectionHouses(scan);
        // Resume at the capacity-limited page after a trade, never at an old slot.
        // An Alt unload may have switched characters in the meantime.
        if (collectionResume is {} savedPage && savedPage.Session == scan.Session &&
            savedPage.Owner == scan.Owner && savedPage.World == scan.World && savedPage.Company == scan.Company &&
            savedPage.Sources == selected && scan.Pages.Contains(savedPage.Page))
        {
            while (scan.Pages.Peek() != savedPage.Page) scan.Pages.Dequeue();
        }
        collectionResume = null;
        return scan;
    }

    private unsafe void AddCollectionHouses(CollectionScan scan)
    {
        // Journal entries select destinations only. Never withdraw from a tenant's
        // house or from placed furnishings. Confirm permissions again on every move.
        var homes = HousingStorageCatalog.ForCharacter(config.SharedRoster,
            DiscoveryReads().HousingStorage(), scan.Owner.ToString());
        var personal = AddressOf(EstateDestinationHouse(1));
        var company = AddressOf(EstateDestinationHouse(2));
        foreach (var home in homes)
        {
            var property = home.Id == personal?.HouseId ? 1 : home.Id == company?.HouseId ? 2 : 0;
            foreach (var place in home.Locations.OrderBy(l => HousingStorageCatalog.Inside(l.Key)).ThenBy(l => l.Key))
            {
                if (!TryLocalStorageKey(place.Key, out var type) || !LocalStoragePolicy.Storeroom(type) ||
                    (scan.Sources & CollectionStoragePolicy.Source(type)) == 0) continue;
                var page = new CollectionPage(type, home.Id, property);
                if (property == 0 && (!HousingStorageUiActive() ||
                    CollectionHouse(page) is not { Apartment: true } and not { Room: > 0 })) continue;
                scan.Pages.Enqueue(page);
            }
        }
        if (!scan.Pages.Any(p => p.House.Length > 0)) scan.Skipped.Add("no recorded private or FC storeroom");
        else if (HousingStorageUiActive())
        {
            // Finish a currently open room before a trip makes it unavailable.
            var ordered = scan.Pages.OrderByDescending(p => p.House.Length > 0 && CollectionHouse(p) != null).ToArray();
            scan.Pages.Clear();
            foreach (var page in ordered) scan.Pages.Enqueue(page);
        }
    }

    private unsafe Address? CollectionHouse(CollectionPage page)
    {
        var manager = HousingManager.Instance();
        if (manager == null || manager->CurrentTerritory == null || !manager->CurrentTerritory->IsLoaded()) return null;
        var inside = manager->IsInside();
        if (inside != (page.Source == CollectionStorageSource.Indoor)) return null;
        var address = AddressOf(inside ? manager->GetCurrentIndoorHouseId() : manager->GetCurrentHouseId());
        return address is { Workshop: false } && address.HouseId == page.House &&
            address.WorldId == Player.HomeWorld.RowId ? address : null;
    }

    private void StartCollectionJourney(CollectionScan scan, int property, int mode, string label, DateTimeOffset now)
    {
        if (scan.TravelAttempted || estateTrip != null || estateHomeReturn != null || nativeHousingTrip != null ||
            nativeWorldTrip != null || WorkflowTransitionBusy(now)) return;
        scan.TravelAttempted = true;
        StartEstateTravelCommand((property, mode, label), refreshYard: true);
        scan.Trip = estateTrip;
        scan.Next = now.AddSeconds(3);
    }

    private unsafe bool CollectionTabSelectable(uint page)
    {
        var button = ChestPageButton(page);
        return button != null && button->IsEnabled;
    }

    private void ObserveMissingCollectionChest(CollectionScan scan, CollectionChestObstacle issue, DateTimeOffset now)
    {
        // Never skip a transfer, an open chest, a moving character or a loading area.
        bool idle = scan.Pending == null && !chestRunning && !StorageOperationsPending() &&
            Objects.LocalPlayer != null && !independentMoving && !workshopWalking &&
            !VisibleFollowAddon("FreeCompanyChest") && !WorkflowTravelActive() &&
            (issue != CollectionChestObstacle.NoMembership || !WorkflowTransitionBusy(now));
        if (!scan.Arrival.Unavailable(issue, idle, now)) return;
        string reason = issue switch
        {
            CollectionChestObstacle.NoMembership => "no live FC membership",
            CollectionChestObstacle.NoRoute => "no reachable FC chest or workshop route",
            _ => "FC chest interaction unavailable"
        };
        SkipCollectionChest(scan, reason, now);
    }

    private static void SkipCollectionChest(CollectionScan scan, string reason, DateTimeOffset now)
    {
        if (CollectionChestArrival.SkipPages(scan.Pages, p => p.Type) == 0) return;
        scan.Deadline = now.AddMinutes(5);
        scan.Gate.Reset();
        scan.Arrival.Reset();
        scan.Skipped.Add(reason);
        scan.Status = "Skipped FC chest · " + reason + " · continuing collection";
    }

    private unsafe bool ReadyCollectionChest(CollectionScan scan, CollectionPage page, DateTimeOffset now,
        out ChestStack[] slots)
    {
        slots = [];
        var fc = InfoProxyFreeCompany.Instance();
        if (fc == null || fc->Id == 0)
        {
            scan.ChestTabs.Clear();
            scan.Gate.Reset();
            scan.Status = "Waiting for the donor's live FC membership";
            ObserveMissingCollectionChest(scan, CollectionChestObstacle.NoMembership, now);
            return false;
        }
        if (fc->Id != scan.Company)
            throw new InvalidOperationException("The donor's live FC no longer matches. No chest transfer sent.");
        var addon = SellerAddon("FreeCompanyChest");
        if (addon == null)
        {
            scan.ChestTabs.Clear();
            scan.Gate.Reset();
            scan.Status = "Opening the donor's FC chest";
            if (Objects.LocalPlayer is not {} player || WorkflowTransitionBusy(now))
            {
                scan.Arrival.Reset();
                return false;
            }
            if (scan.ChestRequests >= 2)
            {
                if (now - scan.ChestRequested < TimeSpan.FromSeconds(10)) return false;
                // The game accepted two interactions but never opened a chest.
                // No move was submitted. Leave other selected storage in the queue.
                if (!VisibleFollowAddon("FreeCompanyChest"))
                    SkipCollectionChest(scan, "FC chest did not open", now);
                return false;
            }
            var chest = FindWorkshopChest(player.Position);
            var workshop = OwnFleetWorkshop();
            if (chest != null && (workshop || TargetWithinInteractionRange(chest)))
            {
                scan.Walking = workshop;
                if (workshop && !ApproachWorkshopTarget(chest, 4, now))
                {
                    scan.Arrival.Reset();
                    return false;
                }
                if (HousingInteract(chest))
                {
                    scan.Arrival.Reset();
                    scan.Walking = false;
                    scan.ChestRequests++;
                    scan.ChestRequested = now;
                    scan.Next = now.AddSeconds(3);
                }
                else ObserveMissingCollectionChest(scan, CollectionChestObstacle.FailedInteraction, now);
            }
            else if (!workshop && !scan.TravelAttempted &&
                     AddressOf(EstateDestinationHouse(2)) is { Apartment: false } plot && plot.WorldId == scan.World)
            {
                scan.Arrival.Reset();
                StartCollectionJourney(scan, 2, 3, "inside the FC workshop", now);
            }
            else ObserveMissingCollectionChest(scan, CollectionChestObstacle.NoRoute, now);
            return false;
        }
        scan.Arrival.Reset();
        scan.ChestRequests = 0;
        scan.Status = "Checking " + page.Label;
        if (!ReadyCompanyChestControls(out var company, out _, out _))
        {
            scan.ChestTabs.Clear();
            scan.Gate.Reset();
            return false;
        }
        if (company != scan.Company) throw new InvalidOperationException("Unexpected FC chest.");

        // Observe the remaining tabs together, including crystals. Several
        // denied pages should cost one settling period, even when opened on gil.
        var action = CollectionTabAction.Wait;
        foreach (var candidate in scan.Pages)
        {
            if (candidate.Source != CollectionStorageSource.FcChest) break;
            var type = candidate.Type;
            if (!scan.ChestTabs.TryGetValue(type, out var gate))
                scan.ChestTabs[type] = gate = new();
            var state = gate.Observe(type, true, ChestAccess(type), CollectionTabSelectable(type), now);
            if (type == page.Type) action = state;
        }
        if (action != CollectionTabAction.Select)
        {
            scan.Gate.Reset();
            if (action is CollectionTabAction.SkipDenied or CollectionTabAction.SkipUnavailable)
            {
                var why = action == CollectionTabAction.SkipDenied ? "no withdrawal rights" : "tab unavailable";
                scan.Skipped.Add(page.Label + " (" + why + ")");
                scan.Status = "Skipped " + page.Label + " · " + why;
                scan.Advance(now);
            }
            return false;
        }
        if (!ChestPageSelected(page.Type, now) ||
            !TryReadReadyCompanyChest(out company, out var current, out slots) ||
            current != page.Type || company != scan.Company)
        {
            scan.Gate.Reset();
            return false;
        }
        return scan.Gate.Observe(scan.Owner, company, scan.World, current, slots, now);
    }

    private unsafe bool ReadyCollectionLocal(CollectionScan scan, CollectionPage page, DateTimeOffset now,
        out ChestStack[] slots)
    {
        slots = [];
        var saddle = LocalStoragePolicy.Saddle(page.Type);
        var housing = LocalStoragePolicy.Storeroom(page.Type);
        if (housing)
        {
            if (page.Property != 0 && AddressOf(EstateDestinationHouse(page.Property))?.HouseId != page.House)
                throw new InvalidOperationException("The donor's estate changed. Refresh recorded storerooms.");
            scan.Status = $"Open {page.Label} at the donor's {(page.Property == 2 ? "FC" : "private")} estate";
            if (CollectionHouse(page) == null)
            {
                if (page.Property != 0 && !HousingStorageUiActive())
                    StartCollectionJourney(scan, page.Property, page.Source == CollectionStorageSource.Indoor ? 2 : 0,
                        page.Label, now);
                return false;
            }
            var manager = HousingManager.Instance();
            if (manager == null) return false;
            if (!manager->HasHousePermissions())
            {
                scan.Skipped.Add("storerooms without furnishing rights");
                scan.Advance(now);
                return false;
            }
        }
        if (saddle)
        {
            var visible = SellerAddon("InventoryBuddy") != null || SellerAddon("InventoryBuddy2") != null;
            var action = scan.Saddlebag.Observe(visible, !visible && WorkflowTransitionBusy(now), now);
            if (action != SaddlebagAction.Read)
            {
                scan.Gate.Reset();
                scan.OpenedAt = default;
                scan.Status = "Checking the donor's " + page.Label + " access";
                if (action == SaddlebagAction.Open)
                {
                    var agents = AgentModule.Instance();
                    var agent = agents == null ? null : agents->GetAgentByInternalId(AgentId.InventoryBuddy);
                    if (agent != null && !agent->IsAgentActive()) agent->Show();
                    scan.Next = now.AddSeconds(1);
                }
                else if (action == SaddlebagAction.Skip)
                {
                    // No shared window, so none of the remaining saddlebag pages can be read.
                    // Pending transfers are always settled before ReadyCollectionLocal runs.
                    var count = CollectionStoragePolicy.SkipClosedSaddlebags(scan.Pages, p => p.Type);
                    scan.Skipped.Add("unavailable saddlebag window");
                    scan.Status = "Saddlebag unavailable on this donor · continuing collection";
                    Log.Information("Item collection skipped {Count} saddlebag pages. The window did not open.", count);
                    scan.Gate.Reset();
                    scan.Deadline = now.AddMinutes(5);
                    scan.Next = now.AddSeconds(1);
                }
                return false;
            }
        }
        if (housing && !HousingStorageUiActive())
        {
            if (!scan.Opening && !WorkflowTransitionBusy(now))
            {
                var agents = AgentModule.Instance();
                var agent = agents == null ? null : agents->GetAgentByInternalId(AgentId.Housing);
                if (agent != null)
                {
                    scan.Opening = true;
                    agent->Show();
                    scan.Next = now.AddSeconds(1);
                }
            }
            return false;
        }
        if (scan.OpenedAt == default) scan.OpenedAt = now;
        scan.Status = "Reading " + page.Label;
        if (housing && now - scan.OpenedAt < TimeSpan.FromSeconds(3)) return false;
        var inv = InventoryManager.Instance();
        var container = inv == null ? null : inv->GetInventoryContainer((InventoryType)page.Type);
        if (container == null || !container->IsLoaded || container->Items == null || container->Size is <= 0 or > 200)
        {
            scan.Gate.Reset();
            if (now - scan.OpenedAt >= TimeSpan.FromSeconds(5))
            {
                if (housing) scan.Status = "Open the recorded " + page.Label + " in Furnishings to continue";
                else
                {
                    scan.Skipped.Add("unavailable " + page.Label);
                    scan.Advance(now);
                }
            }
            return false;
        }
        RequireLocalStorage(page.Key, page.Type);
        slots = ReadChestContainer(page.Type);
        return !saddle && !housing || scan.Gate.Observe(scan.Owner, 0, scan.World, page.Type, slots, now);
    }

    private bool CollectionCopyAllowed(ChestStack stack)
    {
        if(!stack.CanDeposit || OrganizerGearProtected(stack.Item))return false;
        // ReadChestContainer normalizes dedicated crystal slots by index,
        // including clients that expose the base ID as zero in the raw slot.
        return CrystalStorage.IsContainer(stack.Container)
            ? CrystalStorage.IsItem(stack.Item) && stack.Slot==stack.Item-2 && !stack.Hq && stack.Quantity>0
            : InventoryTradeFilterAllows(stack,1);
    }

    // Both Organizer planners re-read live pages after the initial selection.
    // Reject even another copy of the same item if the planned slot has changed.
    private void ValidateCollectionMove(ChestMove next)
    {
        if (collectionScan is not {} scan) return;
        if (!CollectingDelivery || scan.Session != deliveryRun || scan.Pending != next ||
            scan.Owner != chestOwner || scan.World != chestWorld ||
            (!localStorageRunning && scan.Company != chestCompany) ||
            (localStorageRunning && (scan.Open?.Key != localStorageKey || VenturePacking)) ||
            !CollectionCopyAllowed(next.Source))
            throw new InvalidOperationException("The selected storage copy or destination changed. No withdrawal sent.");
    }

    private ChestStack[] CollectionBags(uint page) =>
        page == 22001 ? ReadChestContainer(2001) : new uint[] { 0, 1, 2, 3 }.SelectMany(ReadChestContainer).ToArray();

    private void BeginCollectionMove(CollectionScan scan, CollectionPage page, ChestMove move,
        ChestStack[] slots, ChestStack[] bags, DateTimeOffset now)
    {
        var item = move.Source.Item;
        var quality = move.Source.Hq ? RetrievalQuality.HqOnly : RetrievalQuality.NqOnly;
        scan.Before = CollectionStoragePolicy.Count(bags, new(item, move.Source.Hq));
        if (page.Source == CollectionStorageSource.FcChest)
        {
            retrievalError = "";
            StartChest(0, explicitGoals: new() { [item] = checked(scan.Before + move.Quantity) },
                explicitPages: [page.Type], explicitQuality: quality);
            if (!chestRunning)
                throw new InvalidOperationException(retrievalError.Length > 0 ? retrievalError : "FC chest withdrawal unavailable.");
            // This exact page just passed the scan's stability check.
            // TickChest still re-reads every slot and restarts settling on any difference.
            chestPageSample = slots;
            scan.Sampled=null;
            collectionChestTimings.Start(now,page.Type,item);
        }
        else
        {
            StartLocalStorage(page.Key, false, [item]);
            localStorageQuality = quality;
            localStorageFilter = 1;
            localStorageRemaining[item] = move.Quantity;
            foreach (var other in slots)
                if (other.Slot != move.Source.Slot) localStorageVisited.Add((page.Type, other.Slot));
        }
        scan.Pending = move;
        scan.Status = "Withdrawing " + SearchItemName(item) + " from " + page.Label;
    }

    private void ConfirmCollectionMove(CollectionScan scan, ChestMove move, Action<TradeItemKey, int> credited,
        DateTimeOffset now)
    {
        var key = new TradeItemKey(move.Source.Item, move.Source.Hq);
        var page = move.Source.Container;
        var receipt = CollectionStoragePolicy.Source(page) == CollectionStorageSource.FcChest
            ? move.Quantity : localStorageWithdrawn.GetValueOrDefault(key.Item);
        var held = CollectionStoragePolicy.Count(CollectionBags(page), key);
        if (chestStatus.StartsWith("Stopped", StringComparison.OrdinalIgnoreCase) ||
            !CollectionStoragePolicy.Confirmed(scan.Before, held, move.Quantity, chestMoves, receipt))
            throw new InvalidOperationException($"Check the donor's bags before retrying. {chestStatus}");
        scan.Pending = null;
        scan.Deadline = now.AddMinutes(5);
        if(scan.Sampled!=move)scan.Gate.AfterWithdrawal(move);
        scan.Sampled=null;
        credited(key, held - scan.Before);
    }

    private unsafe bool CloseCollectionPage(CollectionScan scan, DateTimeOffset now)
    {
        if (scan.Open is not {} page) return true;
        if (scan.Walking && workshopWalking)
        {
            StopIndependentWalk("Finished approaching collection chest");
            workshopWalking = false;
        }
        scan.Walking = false;
        var open = page.Source switch
        {
            CollectionStorageSource.FcChest => SellerAddon("FreeCompanyChest") != null,
            CollectionStorageSource.Saddlebag or CollectionStorageSource.PremiumSaddlebag =>
                SellerAddon("InventoryBuddy") != null || SellerAddon("InventoryBuddy2") != null,
            CollectionStorageSource.Indoor or CollectionStorageSource.Outdoor => HousingStorageUiActive(),
            _ => false
        };
        if (open)
        {
            scan.Status = "Close " + page.Label + " to continue delivery";
            if (!scan.Closing)
            {
                scan.Closing = true;
                if (page.Source == CollectionStorageSource.FcChest) CloseSellerAddon("FreeCompanyChest");
                else if (LocalStoragePolicy.Saddle(page.Type))
                {
                    CloseSellerAddon("InventoryBuddy");
                    CloseSellerAddon("InventoryBuddy2");
                }
                else
                {
                    CloseSellerAddon("HousingGoods");
                    var module = AgentModule.Instance();
                    var agent = module == null ? null : module->GetAgentByInternalId(AgentId.Housing);
                    if (agent != null && agent->IsAgentActive()) agent->Hide();
                }
                scan.Next = now.AddSeconds(1);
            }
            return false;
        }
        scan.Open = null;
        scan.Opening = scan.Closing = scan.TravelAttempted = false;
        scan.OpenedAt = default;
        scan.Trip = null;
        return true;
    }

    private void StopCollectionStorage()
    {
        if (collectionScan is not {} scan) return;
        collectionScan = null;
        if (scan.Pending != null && chestRunning && chestOwner == scan.Owner)
            StopChest("Stopped: item collection cancelled. Check bags before retrying.");
        if (scan.Trip != null && ReferenceEquals(estateTrip, scan.Trip)) StopEstateTravel("Item collection stopped");
        if (Player.IsLoaded && Player.ContentId == scan.Owner) CloseCollectionPage(scan, DateTimeOffset.UtcNow);
    }

    private unsafe bool TickCollectionStorage(DateTimeOffset now, CollectionStorageSource selected,
        Func<TradeItemKey, int> remaining, Action<TradeItemKey, int> credited, out bool full, out string status)
    {
        full = false;
        status = "Waiting for the donor to load";
        if (selected == CollectionStorageSource.None && collectionScan == null) return true;
        if (!Player.IsLoaded || Player.ContentId == 0 || Conditions[ConditionFlag.BetweenAreas] ||
            Conditions[ConditionFlag.BetweenAreas51]) return false;
        if (!config.EnableRetriever) throw new InvalidOperationException("Enable Organizer for collection withdrawals.");
        var scan = collectionScan ??= BeginCollectionScan(selected, now);
        if (scan.Session != deliveryRun || Player.ContentId != scan.Owner ||
            Player.CurrentWorld.RowId != scan.World || scan.Sources != selected)
            throw new InvalidOperationException("The donor, world or selected storage changed during collection.");
        status = scan.Status;
        if (now > scan.Deadline) throw new InvalidOperationException("Collection timed out. " + status);
        if (now < scan.Next) return false;
        scan.Next = now.AddMilliseconds(scan.FastPage ? 200 : 250);
        if (scan.Trip != null && ReferenceEquals(scan.Trip, estateTrip))
        {
            status = estateTravelStatus;
            return false;
        }
        if (scan.Pending is {} move)
        {
            if (chestRunning) { status = chestStatus; return false; }
            ConfirmCollectionMove(scan, move, credited, now);
            if (CollectionStoragePolicy.Source(move.Source.Container) != CollectionStorageSource.FcChest &&
                !LocalStoragePolicy.Saddle(move.Source.Container)) return false;
            // First post-receipt sample only. A second matching read is mandatory.
        }
        if (chestRunning || organizeRunning || retrievalRun.Running || gearRouting || armoireRunning ||
            craftingWithdrawalPending || sellerRun.Running || TraderRunning || retainerGilRunning)
            throw new InvalidOperationException("Finish the other inventory operation before item collection.");
        if (Conditions[ConditionFlag.InCombat] || Conditions[ConditionFlag.BoundByDuty] || HelperInCutscene())
            throw new InvalidOperationException("Collection requires a donor outside combat, duties and cutscenes.");
        var manager = InventoryManager.Instance();
        if (manager == null) { scan.Gate.Reset(); return false; }
        foreach (var transaction in manager->PendingOperations)
        {
            if (transaction.IsEmpty) continue;
            scan.ChestTabs.Clear();
            scan.Gate.Reset();
            scan.Arrival.Reset();
            return false;
        }

        var page = scan.Full || scan.Pages.Count == 0 ? null : scan.Pages.Peek();
        if (scan.Open is {} previous && (page == null || page.House != previous.House ||
            page.Source != previous.Source && !(LocalStoragePolicy.Saddle(page.Type) && LocalStoragePolicy.Saddle(previous.Type))))
        {
            if (!CloseCollectionPage(scan, now)) { status = scan.Status; return false; }
        }
        if (page == null)
        {
            full = scan.Full;
            if (full) collectionResume = new(scan.Session, scan.Owner, scan.World, scan.Company,
                scan.Sources, scan.Pages.Peek());
            status = full ? "Trade to free donor capacity" : "Storage checked";
            if (scan.Skipped.Count > 0)
            {
                status += " · Skipped " + string.Join(", ", scan.Skipped);
                Log.Information("Item collection: {Status}", status);
            }
            collectionScan = null;
            return true;
        }
        if (scan.Open != page)
        {
            scan.Open = page;
            chestTabMissingSince = chestTabRetryAt = default;
        }
        if ((page.House.Length > 0 || page.Source == CollectionStorageSource.FcChest) &&
            Player.HomeWorld.RowId != scan.World)
            throw new InvalidOperationException("Return the donor to their home world to collect from estates or the FC chest.");
        ChestStack[] slots;
        var ready = page.Source == CollectionStorageSource.FcChest
            ? ReadyCollectionChest(scan, page, now, out slots)
            : ReadyCollectionLocal(scan, page, now, out slots);
        status = scan.Status;
        if (!ready) return false;
        RefreshGearSetProtection();
        var bags = CollectionBags(page.Type);
        var next = CollectionStoragePolicy.Next(selected, page.Type, slots, bags, remaining,
            CollectionCopyAllowed, out var blocked, out var partial);
        if (next != null) BeginCollectionMove(scan, page, next, slots, bags, now);
        else if (blocked) scan.Full = true;
        else
        {
            if (partial) scan.Skipped.Add("local stacks above the plan limit");
            scan.Advance(now);
        }
        status = scan.Status;
        return false;
    }
}
