namespace EquinoxCompanion;
public sealed record SharedRoster(long Revision, DateTimeOffset Updated, SharedPerson[] People, SharedVoyage[]? Voyages = null, int ProtocolVersion = 1, SharedGardenPlan[]? GardenPlans = null, SharedGardenCare[]? GardenCare = null, SharedGardenYield[]? GardenYields = null, SharedCachedVoyage[]? CachedVoyages = null, string GardenFrame = "wood", bool GardenCornerTrim = false, SharedGardenTarget[]? GardenTargets = null, bool GardenAnimateEffects = true, GardenFavourite[]? GardenFavourites = null, GardenPlanRevision[]? GardenPlanRevisions = null, SharedSubmarineSupplies[]? SubmarineSupplies = null, SharedGardenBatchOrder[]? GardenBatchOrders = null, SharedItemLocation[]? ItemLocations = null, bool ItemLocationsTruncated = false, string ServerVersion = "", int MarketProjectionVersion = 0, SharedHouse[]? GardenHouses = null, int ItemStoragePaging = 0, string InventorySnapshot = "", Dictionary<string,FleetChestPage>? FleetStock = null, Dictionary<string,ChestWithdrawal>? ChestWithdrawals = null);
public sealed record SharedItemLocation(string OwnerId,string OwnerName,string Key,string Name,DateTimeOffset At,uint[] Items,StorageStack[]? Stacks = null,string[]? CharacterIds = null);
public sealed record SharedVoyage(string FcId, string FcName, DateTimeOffset At, SubmarineDetails[] Submarines, int? Slots = null, int[]? UnlockedSectors = null);
public sealed record SharedPerson(string Id, string Name, SharedCharacter[] Characters, SharedAccount[]? Accounts = null, bool? SeparateFloaterAccounts = null);
public sealed record SharedAccount(string Id,string Name);
public sealed record SharedCharacter(string Id, string Name, string World, string Dc, string Region, string Account, SharedHouse[] Houses, string AccountId = "", bool? NeedsBoost = null, bool? FcMember = null, string FcId = "", bool FcMaster = false, DateTimeOffset? FashionCompletedAt = null, int? FashionScore = null, DateTimeOffset? FashionObservedAt = null, DateTimeOffset? FashionCycle = null, string GameAccountKey = "", string ContentId = "", SharedHousingBid[]? HousingBids = null, int HousingBidsTotal = 0, RetainerMarketDetails? RetainerMarket = null, SharedRewardWish[]? KeyboundWishlist = null, bool? TeleportUnlocked = null, FcAccessSnapshot? FcAccess = null);
public sealed record SharedHouse(string Id, string GameHouseId, string Type, string Name, string World, string District, int Ward, int Plot, string Size, string OwnerName, string FcName, string FcTag, DateTimeOffset? LastEntry, bool Paused, string FcId = "");
public sealed record RosterResult(SharedRoster? Roster, string Status, bool NotModified = false, bool Unauthorized = false, string Receipt = "", long? ReceiptRevision = null, long? AppliedCursor = null, string DeliveryError = "");

public static class SharedHousingEligibility
{
    public static SharedRoster ShareEstateRecords(SharedRoster roster)
    {
        var houses=roster.People.SelectMany(p=>p.Characters).SelectMany(c=>c.Houses)
            .Concat(roster.GardenHouses??[]).Where(h=>h!=null&&!string.IsNullOrWhiteSpace(h.Id)).ToArray();
        var entries=houses.Where(h=>h.LastEntry.HasValue)
            .GroupBy(h=>(h.Id,h.GameHouseId,h.Type,h.World,h.FcId,h.OwnerName))
            .ToDictionary(g=>g.Key,g=>g.Max(h=>h.LastEntry));
        var companyHouses=houses.Where(h=>h.Type=="Free Company house"&&!string.IsNullOrWhiteSpace(h.FcId)&&h.FcId!="0")
            .GroupBy(h=>(h.FcId,h.World)).Where(g=>g.Select(h=>h.Id).Distinct().Count()==1)
            .ToDictionary(g=>g.Key,g=>g.MaxBy(h=>h.LastEntry)??g.First());
        SharedCharacter Link(SharedCharacter c){
            var linked=c.Houses;
            if(c.FcMember!=false && companyHouses.TryGetValue((c.FcId,c.World),out var estate) &&
                !linked.Any(h=>h.Type=="Free Company house"||h.Id==estate.Id))
                linked=[..linked,estate];
            var updated=linked.Select(h=>entries.TryGetValue((h.Id,h.GameHouseId,h.Type,h.World,h.FcId,h.OwnerName),out var last)
                && last!=h.LastEntry?h with {LastEntry=last}:h).ToArray();
            return updated.SequenceEqual(c.Houses)?c:c with {Houses=updated};
        }
        return roster with {People=roster.People.Select(p=>p with {Characters=p.Characters.Select(Link).ToArray()}).ToArray()};
    }

    public static bool CountsForCharacter(SharedCharacter character, SharedHouse house, IEnumerable<SharedCharacter> roster)
    {
        if (!string.Equals(character.World.Trim(), house.World.Trim(), StringComparison.OrdinalIgnoreCase)) return false;
        // FC houses are already linked to members by the website projection.
        if (house.Type == "Free Company house") return SharedHousePresentation.Owner(house,roster)?.Id==character.Id || character.FcMember!=false &&
            (string.IsNullOrEmpty(house.FcId)||string.IsNullOrEmpty(character.FcId)||house.FcId==character.FcId);
        if (house.Type != "Private house" || string.IsNullOrWhiteSpace(house.OwnerName)) return false;
        bool Matches(SharedCharacter c) => string.Equals(c.Name.Trim(), house.OwnerName.Trim(), StringComparison.OrdinalIgnoreCase) &&
            string.Equals(c.World.Trim(), house.World.Trim(), StringComparison.OrdinalIgnoreCase);
        if (!Matches(character)) return false;
        return roster.Where(Matches).Select(c => c.Id).Distinct().Take(2).Count() == 1;
    }
}

public static class SharedCharacterGrouping
{
    public static string Group(SharedCharacter character)
    {
        // Ownership takes priority; FC membership alone is never private ownership.
        var ownsHouse=character.Houses.Any(h=>h.Type is "Private house" or "Free Company house" &&
            !string.IsNullOrWhiteSpace(h.OwnerName) && string.Equals(h.OwnerName.Trim(),character.Name.Trim(),StringComparison.OrdinalIgnoreCase) &&
            string.Equals(h.World.Trim(),character.World.Trim(),StringComparison.OrdinalIgnoreCase));
        if(ownsHouse || character.FcMaster)return "Regulars";
        if(character.FcMember is true)return "Floaters";
        var needsBoost = character.NeedsBoost;
        if (needsBoost is null && character.Name.TrimStart().StartsWith("~", StringComparison.Ordinal)) needsBoost = true;
        if (needsBoost is null) return "Pending sync";
        if (needsBoost == false) return "Regulars";
        return character.FcMember is true ? "Floaters" : character.FcMember is false ? "Empty" : "Pending sync";
    }
    public static string AccountKey(SharedCharacter character) => string.IsNullOrWhiteSpace(character.AccountId) ? character.Account : character.AccountId;
}

public static class SharedHousePresentation
{
    private static string? CompanyMasterName(SharedRoster roster,string fcId,string world,string company)
    {
        if(string.IsNullOrWhiteSpace(fcId)||fcId=="0"||string.IsNullOrWhiteSpace(world))return null;
        var characters=roster.People.SelectMany(p=>p.Characters).Where(c=>c.World==world).ToArray();
        var estates=characters.SelectMany(c=>c.Houses).Concat(roster.GardenHouses??[]).Where(h=>
            h.Type=="Free Company house" && h.World==world && (h.FcId==fcId ||
            ((h.FcId==""||h.FcId=="0") && company.Length>0 && h.FcName.Equals(company,StringComparison.OrdinalIgnoreCase))));
        var names=estates.Select(h=>h.OwnerName.Trim()).Where(n=>n.Length>0)
            .Concat(characters.Where(c=>c.FcId==fcId && c.FcMaster && c.FcMember!=false).Select(c=>c.Name.Trim()))
            .Distinct(StringComparer.OrdinalIgnoreCase).Take(2).ToArray();
        return names.Length==1 ? names[0] : null;
    }

    internal sealed record FleetOwner(string Name,string? Person,string? Account)
    {
        internal string Label => Person==null ? $"FC master · {Name} · Journal link unverified" :
            $"FC master · {Name} · {Person} / {Account}";
    }

    internal static FleetOwner? ResolveFleetOwner(SharedRoster roster,string fcId,string world,string company)
    {
        var name=CompanyMasterName(roster,fcId,world,company);
        if(name==null)return null;
        var links=roster.People.SelectMany(person=>person.Characters
            .Where(c=>c.World==world && c.Name.Trim().Equals(name,StringComparison.OrdinalIgnoreCase))
            .Select(c=>(PersonId:person.Id,CharacterId:c.Id,Person:person.Name,Account:c.Account))).Distinct().Take(2).ToArray();
        return links.Length==1 ? new(name,links[0].Person,links[0].Account) : new(name,null,null);
    }

    internal static string FleetOwnerLabel(SharedRoster roster,string fcId,string world,string company) =>
        ResolveFleetOwner(roster,fcId,world,company)?.Label??"FC master unverified";

    public static SharedCharacter? CompanyMaster(SharedRoster roster,string fcId,string world,string company)
    {
        var name=CompanyMasterName(roster,fcId,world,company);
        if(name==null)return null;
        var owners=roster.People.SelectMany(p=>p.Characters).Where(c=>c.World==world &&
            c.Name.Trim().Equals(name,StringComparison.OrdinalIgnoreCase)).DistinctBy(c=>c.Id).Take(2).ToArray();
        return owners.Length==1?owners[0]:null;
    }

    public static SharedCharacter? Owner(SharedHouse house,IEnumerable<SharedCharacter> characters)
    {
        if(string.IsNullOrWhiteSpace(house.OwnerName))return null;
        var matches=characters.Where(c=>string.Equals(c.Name.Trim(),house.OwnerName.Trim(),StringComparison.OrdinalIgnoreCase)&&
            string.Equals(c.World.Trim(),house.World.Trim(),StringComparison.OrdinalIgnoreCase)).DistinctBy(c=>c.Id).Take(2).ToArray();
        return matches.Length==1?matches[0]:null;
    }

    public static string Label(SharedCharacter character, SharedHouse house, bool privateOwner)
    {
        if (!string.Equals(character.World.Trim(), house.World.Trim(), StringComparison.OrdinalIgnoreCase)) return "Shared";
        if (house.Type == "Private house") return privateOwner ? "Private" : "Shared";
        if (house.Type != "Free Company house") return "Shared";
        if (!string.IsNullOrWhiteSpace(house.OwnerName) && character.Name.Trim().Equals(house.OwnerName.Trim(),StringComparison.OrdinalIgnoreCase))return "FC";
        if (!string.IsNullOrWhiteSpace(character.FcId) && !string.IsNullOrWhiteSpace(house.FcId))
            return character.FcId == house.FcId ? "FC" : "Shared";
        // Old cached rosters may lack IDs. Only a matching FC master proves this relation.
        return !string.IsNullOrWhiteSpace(house.OwnerName) && string.Equals(character.Name.Trim(), house.OwnerName.Trim(), StringComparison.OrdinalIgnoreCase) ? "FC" : "Shared";
    }
    public static int Order(string label) => label == "Private" ? 0 : label == "FC" ? 1 : 2;
}

public sealed record SharedGardenPlan(string HouseId, string HouseName, string World, string District, int Ward, int Plot, int Batch, string Target, DateTimeOffset At, SharedGardenBed[] Beds, string GameHouseId = "", int Capacity = 1, DateTimeOffset? CompletedAt = null, int PhysicalPatch = 0, GardenPlanDefinition? Definition = null);
public sealed record SharedGardenBed(int Bed, string Crop, string Soil, string Status, string ActualCrop, string ActualSoil, DateTimeOffset? Planted, DateTimeOffset? Watered, double Days, bool Ready, DateTimeOffset? NextTend = null, DateTimeOffset? HarvestAt = null, int Order = 0, int ReplantOrder = 0, string StarterSoil = "", bool CheckExisting = false, string PlantEvent = "", DateTimeOffset? ObservedAt = null, DateTimeOffset? LastClearedAt = null, string TendedBy = "", double? WiltHours = null, DateTimeOffset? LastFertilized = null, DateTimeOffset? DeadConfirmedAt = null, bool KeepMature = false, bool Queued = false, DateTimeOffset? WiltedAt = null, DateTimeOffset? GrowingObservedAt = null);

public static class SharedGardenLocation
{
    public static string? Match(Address? address, IEnumerable<SharedGardenPlan> plans)
    {
        if (address is null || address.Apartment || address.Room != 0 || string.IsNullOrWhiteSpace(address.WorldName) || string.IsNullOrWhiteSpace(address.DistrictName)) return null;
        static string Norm(string? value) => (value ?? "").Trim().Replace("The ", "", StringComparison.OrdinalIgnoreCase).ToLowerInvariant();
        var matches = plans.Where(p => Norm(p.World) == Norm(address.WorldName) && Norm(p.District) == Norm(address.DistrictName) && p.Ward == address.Ward && p.Plot == address.Plot &&
            (string.IsNullOrWhiteSpace(p.GameHouseId) || string.Equals(p.GameHouseId, address.HouseId, StringComparison.OrdinalIgnoreCase))).Select(p => p.HouseId).Distinct().Take(2).ToArray();
        return matches.Length == 1 ? matches[0] : null;
    }
}

public sealed record SharedGardenCare(string HouseId, string GameHouseId, string HouseName, string World, string District, int Ward, int Plot, int Batch, string[] CharacterIds, SharedGardenCareBed[] Beds, int PhysicalPatch = 0, GardenPlanDefinition? Definition = null);
public sealed record SharedGardenCareBed(int Bed, bool Ready, bool KeepMature, DateTimeOffset? Watered, DateTimeOffset? NextTend, DateTimeOffset? HarvestAt, DateTimeOffset? DeathAt = null, double? WiltHours = null, string Crop = "", string Soil = "", DateTimeOffset? Planted = null, DateTimeOffset? ObservedAt = null, string TendedBy = "", DateTimeOffset? DeadConfirmedAt = null, bool Empty = false, DateTimeOffset? LastClearedAt = null, DateTimeOffset? LastFertilized = null, DateTimeOffset? WiltedAt = null, DateTimeOffset? GrowingObservedAt = null);
public sealed record GardenChatNotice(string HouseId,string HouseName,int Batch,string Kind,DateTimeOffset? DeathAt);
public static class GardenCareStatus
{
    public static string WebsiteUrl(string houseId,int batch) => "https://equinoxjournal.pages.dev/#house="+Uri.EscapeDataString(houseId)+"&section=gardening&batch="+Math.Clamp(batch,1,3);
    private static string Label(string kind) => kind switch {"dead"=>"Dead crop confirmed","harvest"=>"Ready to harvest","wilt"=>"Wilting · tend urgently","tend"=>"Tending due","check maturity" or "maturing"=>"Maturing",_=>"Check tending"};
    // Current UIColor rows: 43 green, 37 blue, 32 orange, 17 red.
    public static ushort ChatColor(string kind,DateTimeOffset? deathAt,DateTimeOffset now) => kind=="dead"?(ushort)17:kind=="harvest"?(ushort)43:kind is "tend" or "check care"?(deathAt is {} deadline&&deadline<=now.AddHours(4)?(ushort)32:(ushort)37):(ushort)32;
    public static (string Text,ushort Color)[] ChatSummary(IEnumerable<GardenChatNotice> values,DateTimeOffset now)
    {
        return values.GroupBy(x=>(x.Kind,Color:ChatColor(x.Kind,x.DeathAt,now)))
            .OrderBy(g=>g.Key.Kind=="dead"?0:g.Key.Color==32?1:g.Key.Kind=="harvest"?2:3)
            .SelectMany(g=>g.GroupBy(x=>x.HouseId).Select(h=>(BatchMessage(h.First().HouseName,g.Key.Kind,h.Select(x=>(x.Batch,x.DeathAt)),now).Replace("[Equinox] ",""),g.Key.Color))).ToArray();
    }
    public static string HouseLabel(SharedHouse? house, SharedGardenCare care)
    {
        var owner=house?.Type=="Free Company house"
            ? "FC"+(string.IsNullOrWhiteSpace(house.FcName)?"":": "+house.FcName)
            : !string.IsNullOrWhiteSpace(house?.OwnerName)?"Owner: "+house.OwnerName:"Owner not recorded";
        return $"{owner} · {care.World} · {care.District} W{care.Ward} P{care.Plot}";
    }
    public static string Message(string houseName, string kind, IEnumerable<int> batches, DateTimeOffset? deathAt = null, DateTimeOffset? now = null)
    {
        var label = Label(kind);
        var countdown = "";
        if (now is not null && kind is "tend" or "check care")
        {
            var minutes = deathAt is null ? -1 : (int)Math.Ceiling((deathAt.Value-now.Value).TotalMinutes);
            countdown = deathAt is null ? " [death timer unknown]" : minutes <= 0 ? " [death risk - check now]" : $" [~{minutes/60:00}h:{minutes%60:00}m to die]";
        }
        return $"[Equinox] {label} at '{houseName}': Batch {string.Join(", ", batches.Distinct().Order())}.{countdown}";
    }

    public static string BatchMessage(string houseName, string kind, IEnumerable<(int Batch, DateTimeOffset? DeathAt)> batches, DateTimeOffset now)
    {
        var label = Label(kind);
        var parts = batches.GroupBy(x => x.Batch).OrderBy(x => x.Key).Select(group =>
        {
            var deadline = group.Any(x => x.DeathAt is null) ? null : group.Min(x => x.DeathAt);
            var minutes = deadline is null ? -1 : (int)Math.Ceiling((deadline.Value-now).TotalMinutes);
            var time = deadline is null ? "timer unknown" : minutes <= 0 ? "death risk - check now" : $"~{minutes/60:00}h:{minutes%60:00}m";
            return $"Batch {group.Key}" + (kind is "tend" or "check care" ? $" [{time}]" : "");
        });
        return $"[Equinox] {label} at '{houseName}': {string.Join(", ", parts)}.";
    }
    public static string? Due(SharedGardenCareBed bed, DateTimeOffset now)
    {
        if (bed.Empty) return null;
        if (bed.Ready) return bed.KeepMature ? null : "harvest";
        if(bed.DeadConfirmedAt is {} dead&&dead<=now&&(bed.Watered is null||bed.Watered<=dead)&&(bed.Planted is null||bed.Planted<=dead))return "dead";
        if(bed.WiltedAt is {} wilt&&wilt<=now&&(bed.Watered is null||bed.Watered<=wilt)&&(bed.Planted is null||bed.Planted<=wilt))return "wilt";
        var next = GardenTiming.FirstTendDue(bed.Planted,bed.Watered,now) ? bed.Planted : bed.Watered?.AddHours(12) ?? bed.NextTend;
        if (next is null) return "check care";
        if (next <= now) return "tend";
        return GardenTiming.MaturityEstimateDue(bed.HarvestAt,bed.GrowingObservedAt,now) ? "check maturity" : null;
    }
}

public sealed record SharedGardenYield(string HouseId, int Batch, string Actual, string Planned, string Seeds);

public sealed record SharedRewardWish(string Name,bool Wanted,bool Obtained);
