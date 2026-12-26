using System.Text.Json;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.Game.UI;
using Dalamud.Bindings.ImGui;

namespace EquinoxCompanion;

public sealed partial class Plugin
{
    private sealed record CatalogueEntry(string Category, uint Id, uint ItemId, EventQuestDefinition? Quest = null);
    private CatalogueEntry[][]? collectionGroups;
    private readonly Dictionary<string, byte[]> lastUnlockFlags = [];
    private readonly Dictionary<string, int> watchedUnlockGroups = [];
    private readonly string[] watchedUnlockCategories = ["orchestrion", "mount", "minion"];
    private int nextUnlockCategory;
    private bool ranPriorityUnlock;
    private int nextCollectionGroup;
    private int priorityCollectionTurn;
    private int nextPriorityCollection;
    private readonly HashSet<uint> keyboundCollectionRefreshItems=[];
    private Dictionary<uint, uint[]>? hairstyleUnlocks;
    private DateTimeOffset collectionReadyAt;
    private ulong collectionCharacter;
    private string collectionStatus = "Waiting for loaded character collections.";

    private unsafe void ObserveCollections(DateTimeOffset now)
    {
        if (!config.SyncCollections) return;
        var state = UIState.Instance();
        var actor = ReadActor();
        if (!SyncValidation.ActorReady(actor) || state == null || !state->PlayerState.IsLoaded) return;
        if (collectionCharacter != Player.ContentId)
        {
            lastUnlockFlags.Clear();
            nextUnlockCategory = 0;
            ranPriorityUnlock = false;
            collectionCharacter = Player.ContentId;keyboundCollectionRefreshItems.Clear();
            collectionReadyAt = now.AddSeconds(15);
            nextOrdinaryQuest = 0; nextCollectionGroup = 0; priorityCollectionTurn = 0; nextPriorityCollection = 0;
            return;
        }
        if (now < collectionReadyAt) return;
        if (collectionGroups is null) return;
        if (collectionGroups.Length == 0) return;
        ObserveCompletedOrdinaryQuests(actor, now);
        var segmentIndex = -1;
        var refreshRequested = keyboundCollectionRefreshItems.Count > 0;
        if(refreshRequested){
            var requested=Array.FindIndex(collectionGroups,g=>g.Any(e=>keyboundCollectionRefreshItems.Contains(e.ItemId)));
            if(requested>=0){segmentIndex=requested;foreach(var entry in collectionGroups[requested])keyboundCollectionRefreshItems.Remove(entry.ItemId);}
            else keyboundCollectionRefreshItems.Clear();
        }
        ReadOnlySpan<byte> UnlockFlags(string category) => category switch
        {
            "mount" => state->PlayerState.UnlockedMounts,
            "minion" => state->UnlockedCompanions,
            _ => state->PlayerState.UnlockedOrchestrionRolls
        };

        // Share collection ticks with ordinary scans, even while rewards are being learned in succession.
        if (segmentIndex < 0 && !ranPriorityUnlock)
        {
            for (var i = 0; i < watchedUnlockCategories.Length; i++)
            {
                var index = (nextUnlockCategory + i) % watchedUnlockCategories.Length;
                var category = watchedUnlockCategories[index];
                if (!watchedUnlockGroups.TryGetValue(category, out var groupIndex)) continue;
                if (lastUnlockFlags.TryGetValue(category, out var previous) && UnlockFlags(category).SequenceEqual(previous)) continue;
                segmentIndex = groupIndex;
                nextUnlockCategory = (index + 1) % watchedUnlockCategories.Length;
                break;
            }
        }
        ranPriorityUnlock = segmentIndex >= 0;
        if (segmentIndex < 0)
        {
            segmentIndex = nextCollectionGroup++ % collectionGroups.Length;
            // Interleave saved adventure quests with the full catalogue. A seasonal
            // quest must not wait for every historical festival segment to cycle.
            var watched = config.CachedAdventures.SelectMany(b => b.Stops).SelectMany(s => s.Tasks)
                .Where(t => t.Rule?.Kind == "event").SelectMany(t => t.Rule?.Quests ?? [])
                .Append(71004u).ToHashSet(); // All Saints' Wake 2026 final quest, game sheet.
            var priority = collectionGroups.Select((g, i) => (g, i))
                .Where(x => x.g.Any(e => e.Category == "quest" && watched.Contains(e.Id) || e.Category == "framerkit" && e.ItemId == 51997)).Select(x => x.i).ToArray();
            if (priority.Length > 0 && priorityCollectionTurn++ % 2 == 0)
            {
                nextCollectionGroup--;
                segmentIndex = priority[nextPriorityCollection++ % priority.Length];
            }
        }
        var group = collectionGroups[segmentIndex];
        var unlocked = new List<uint>(); var obtained = new List<uint>(); var known = new List<uint>();
        var inventory = InventoryManager.Instance();
        foreach (var entry in group)
        {
            uint hairstyleLink = 0;
            if (entry.Category == "hairstyle")
            {
                // Catalogue IDs vary by appearance. The learned item is mapped only when
                // every matching game row agrees on the same unlock link.
                if (entry.ItemId == 0 || !hairstyleUnlocks!.TryGetValue(entry.ItemId, out var links) || links.Length != 1) continue;
                hairstyleLink = links[0];
            }
            var framerUnlocked=entry.Category=="framerkit"?ReadFramerKitUnlock(entry.ItemId):null;
            if(entry.Category=="framerkit"&&framerUnlocked==null)continue;
            known.Add(entry.Id);
            var owned = entry.Category switch
            {
                "hairstyle" => state->IsUnlockLinkUnlocked(hairstyleLink),
                "mount" => state->PlayerState.IsMountUnlocked(entry.Id),
                "minion" => state->IsCompanionUnlocked(entry.Id),
                "orchestrion" => state->PlayerState.IsOrchestrionRollUnlocked(entry.Id),
                "emote" => state->IsEmoteUnlocked((ushort)entry.Id),
                "barding" => state->Buddy.CompanionInfo.IsBuddyEquipUnlocked(entry.Id),
                "card" => state->IsTripleTriadCardUnlocked((ushort)entry.Id),
                "ornament" => state->PlayerState.IsOrnamentUnlocked(entry.Id),
                "framerkit" => framerUnlocked==true,
                "quest" => QuestManager.IsQuestComplete(entry.Id),
                _ => false
            };
            if (owned) unlocked.Add(entry.Id);
            if (entry.ItemId > 0 && inventory != null && inventory->GetInventoryItemCount(entry.ItemId) > 0) obtained.Add(entry.Id);
        }
        if (known.Count == 0) return;
        KeepDiscovery(new(Guid.NewGuid().ToString("N"), "collection.observed", now, actor, null,
            Collection: new(group[0].Category, known.ToArray(), unlocked.ToArray(), obtained.ToArray(),
                group[0].Quest is null?0:segmentIndex+1,
                group[0].Quest is null?null:group.Select(x=>x.Quest!).ToArray(),
                group[0].Category=="quest"&&QuestManager.Instance()!=null?known.Where(id=>QuestManager.Instance()->IsQuestAccepted(id)).ToArray():null)));
        if (watchedUnlockGroups.ContainsKey(group[0].Category))
            lastUnlockFlags[group[0].Category] = UnlockFlags(group[0].Category).ToArray();
        collectionStatus = $"{group[0].Category}: {unlocked.Count}/{group.Length} unlocked · {obtained.Count} reward items held";
    }

    private void ObserveCompletedOrdinaryQuests(Actor actor, DateTimeOffset now)
    {
        if (ordinaryQuestGroups.Length == 0) return;
        var group = ordinaryQuestGroups[nextOrdinaryQuest];
        nextOrdinaryQuest = (nextOrdinaryQuest + 1) % ordinaryQuestGroups.Length;
        var completed = group.Where(id => QuestManager.IsQuestComplete(id)).ToArray();
        if (completed.Length == 0) return;

        // Stable segment IDs allow each positive observation to be compared with
        // its previous snapshot, even after new quests are added to the game.
        var segment = 489 + (int)((group[0] & 0xffff) / 128);
        var observation = new SyncEvent(Guid.NewGuid().ToString("N"), "collection.observed", now, actor, null,
            Collection: new("quest", completed, completed, [], segment));
        RefreshObservationIndex();
        if (observations.LastDiscovery(observation)?.Collection?.Unlocked.SequenceEqual(completed) == true) return;
        KeepDiscovery(observation);
    }

    private static unsafe bool? ReadSubmarineRepair(int index)
    {
        var inventory=InventoryManager.Instance();if(inventory==null)return null;
        var container=inventory->GetInventoryContainer(InventoryType.HousingInteriorPlacedItems2);
        if(container==null||!container->IsLoaded||container->Size<index*5+4)return null;
        var repair=false;
        for(var part=0;part<4;part++){var item=container->GetInventorySlot(index*5+part);if(item==null||item->ItemId==0)return null;repair|=item->Condition==0;}
        return repair;
    }
    private unsafe int[]? ReadSubmarineStains(int index, ushort[] parts, out int[]? condition)
    {
        condition=null;
        var inventory=InventoryManager.Instance();if(inventory==null)return null;
        var container=inventory->GetInventoryContainer(InventoryType.HousingInteriorPlacedItems2);
        if(container==null||!container->IsLoaded||container->Size<index*5+4)return null;
        var stains=new int[4];
        var health=new int[4];
        for(var part=0;part<4;part++)
        {
            var item=container->GetInventorySlot(index*5+part);
            if(item==null||item->ItemId==0)return null;
            var definition=DataManager.GetExcelSheet<Lumina.Excel.Sheets.Item>().GetRowOrDefault(item->ItemId);
            // Never borrow colours from unrelated or not-yet-loaded equipment.
            if(definition is null||definition.Value.AdditionalData.RowId!=parts[part])return null;
            stains[part]=item->GetStain(0);
            health[part]=item->Condition;
        }
        condition=health;
        return stains;
    }

    private unsafe SubmarineDetails? ReadWorkshopVessel(string fc, int slot, DateTimeOffset now,
        string? expectedName = null, long collected = 0, bool launching = false)
    {
        var manager = HousingManager.Instance();
        if (manager == null || manager->WorkshopTerritory == null || slot is < 0 or > 3) return null;
        ref var s = ref manager->WorkshopTerritory->Submersible.Data[slot];
        if (s.RegisterTime == 0 || s.RankId == 0 || string.IsNullOrWhiteSpace(s.NameString) ||
            (expectedName != null && s.NameString != expectedName)) return null;
        ushort[] parts = [s.HullId, s.SternId, s.BowId, s.BridgeId];
        var route = s.CurrentExplorationPoints.ToArray();
        // Do not carry an old bar across a registration, rank or voyage change.
        if (s.NextLevelExp > 0 && s.CurrentExp < s.NextLevelExp)
        {
            var key = fc + "/" + slot;
            var reading = new Configuration.RankReading(s.RegisterTime, s.RankId, s.ReturnTime, s.CurrentExp, s.NextLevelExp);
            if (config.FleetRankReadings.GetValueOrDefault(key) != reading)
            {
                config.FleetRankReadings[key] = reading;
                SaveConfiguration();
            }
        }
        var stains = ReadSubmarineStains(slot, parts, out var health);
        if (health != null && config.FleetWear.Observe(fc, slot, s.RegisterTime, parts,
            route.Select(id => (uint)id).ToArray(), s.ReturnTime, health, now.ToUnixTimeSeconds(), collected, launching))
        {
            voyageBudgetText.Clear();
            SaveConfiguration();
        }
        return new(slot, s.NameString, s.RankId, s.ReturnTime, s.RegisterTime, parts, route,
            health?.Contains(0) ?? ReadSubmarineRepair(slot), stains);
    }

    // Auto Submarines must capture these transitions even with activity sync off.
    private void CaptureFleetWear(FleetRun run, DateTimeOffset now, bool collected = false, bool launching = false)
        => ObserveSafely("submarine wear", () => ReadWorkshopVessel(run.Fc, run.VesselSlot, now,
            run.Vessel, collected ? run.ReportReturn : 0, launching));

    private unsafe void ObserveActivities(DateTimeOffset now)
    {
        if (!config.SyncActivities) return;
        var actor = ReadActor();
        if (!SyncValidation.ActorReady(actor)) return;
        ObserveSubmarineSupplies(actor,now);
        var manager = HousingManager.Instance();
        if (manager == null || manager->WorkshopTerritory == null || manager->CurrentTerritory == null || !manager->CurrentTerritory->IsLoaded()) return;
        var owned = HousingManager.GetOwnedHouseId(FFXIVClientStructs.FFXIV.Client.Game.EstateType.FreeCompanyEstate);
        var here = manager->WorkshopTerritory->HouseId;
        if (owned.Id == 0 || owned.Id == ulong.MaxValue || here.WorldId != owned.WorldId || here.WardIndex != owned.WardIndex || here.PlotIndex != owned.PlotIndex || here.TerritoryTypeId != owned.TerritoryTypeId) return;
        var fcId = CurrentSubmarineFc(actor);
        if (fcId is null) return;
        if (IsVoyagePanel(Targets.Target) || VoyageRouteOpen())
            ObserveFleetSectorUnlocks(fcId, now);
        var subs = new List<SubmarineDetails>();
        for (var i=0;i<4;i++)
        {
            if (ReadWorkshopVessel(fcId, i, now) is { } vessel) subs.Add(vessel);
        }
        // An unloaded panel is not evidence that all vessels have been deleted.
        if (subs.Count > 0) KeepDiscovery(new(Guid.NewGuid().ToString("N"), "submarines.observed", now, actor, null, Voyage: new(fcId,subs.ToArray(),1 + SubmarineVoyagePolicy.SlotSectors.Count(HousingManager.IsSubmarineExplorationExplored),config.FleetUnlockedSectors.GetValueOrDefault(fcId)?.Select(id=>(int)id).ToArray())));
    }

}

