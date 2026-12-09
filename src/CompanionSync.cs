using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
namespace EquinoxCompanion;

public sealed record SyncEvent(string Id, string Kind, DateTimeOffset At, Actor Actor, Address? Address, int? Patch = null, int? Bed = null, PlantDetails? Plant = null, HouseDetails? House = null, CharacterDetails? Character = null, CropDetails? Crop = null, CollectionDetails? Collection = null, FashionDetails? Fashion = null, VoyageDetails? Voyage = null, GardenTargetDetails? GardenTarget = null, StorageDetails? Storage = null, FreeCompanyDetails? Company = null, CachedVoyage? CachedVoyage = null, GardenPlanChange? PlanEdit = null, SubmarineSupplies? Supplies = null, CharacterRegistration? Registration = null, GardenBatchOrderChange? BatchOrder = null, LotteryBid? Lottery = null, LotteryResult? LotteryResult = null, SharedEstateObservation? SharedEstates = null, RetainerMarketDetails? Market = null, uint? HarvestItemId = null)
{
    // At is the original occurrence/observation time; a resend never refreshes it.
    // Imported third-party cache data has no known game observation time.
    public DateTimeOffset? ObservedAt => Kind == "submarines.cached" ? null : At;
}
public sealed record GardenTargetDetails(uint Argument, float X, float Y, float Z);
public sealed record StorageDetails(string Key, string Name, uint[] Items, StorageStack[]? Stacks = null, int? WithdrawalMask = null);
public sealed record StorageStack(uint ItemId,int Quantity,bool Hq,string Name,StoragePosition[]? Positions = null,bool? Bound = null,bool? Tradable = null);
public sealed record StoragePosition(int Slot,int Quantity,bool? Bound=null,bool? Tradable=null);
public sealed record EventQuestReward(uint ItemId, string Name);
public sealed record EventQuestDefinition(uint Id, string Name, uint FestivalId, string FestivalName, int MinLevel, uint[] PreviousQuests, EventQuestReward[] Rewards);
public sealed record CollectionDetails(string Category, uint[] Known, uint[] Unlocked, uint[] Obtained, int Segment = 0, EventQuestDefinition[]? QuestDefinitions = null, uint[]? Accepted = null);
public sealed record FashionDetails(int Score, int Remaining, int ThemeId, string Cycle);
public sealed record SubmarineDetails(int Slot, string Name, int Rank, long ReturnTime, uint RegisterTime, ushort[] Parts, [property: System.Text.Json.Serialization.JsonConverter(typeof(SubmarineRouteJson))] byte[] Route, bool? NeedsRepair = null, int[]? Stains = null);
public sealed record VoyageDetails(string FcId, SubmarineDetails[] Submarines, int? Slots = null, int[]? UnlockedSectors = null);
public sealed record SyncResult(string[] Accepted, string Status, bool Retry, long? UploadedCursor = null);
public sealed partial class CompanionSync : IDisposable
{
    private readonly HttpClient client;
    public CompanionSync():this(new HttpClientHandler { AllowAutoRedirect=false }) { }
    internal CompanionSync(HttpMessageHandler handler){client=new(handler){Timeout=TimeSpan.FromSeconds(20)};}
    private readonly CancellationTokenSource cancel = new();
    private static readonly JsonSerializerOptions Json = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase, PropertyNameCaseInsensitive = true };
    internal static int UploadBytes(SyncEvent[] events)=>JsonSerializer.SerializeToUtf8Bytes(new { events, sentAt=DateTimeOffset.UtcNow },Json).Length;
    public async Task<SyncResult> Send(string key, SyncEvent[] events)
    {
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, "https://equinoxjournal.pages.dev/api/companion/events");
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key);
            AddInstallationHeader(request);
            request.Content = JsonContent.Create(new { events, sentAt = DateTimeOffset.UtcNow }, options: Json);
            using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancel.Token);
            if (!response.IsSuccessStatusCode)
                return new([], response.StatusCode switch {
                    HttpStatusCode.Unauthorized => "Pairing key invalid or revoked. Pair again on the website.",
                    HttpStatusCode.Forbidden => "Website refused the connection. Local records are kept.",
                    HttpStatusCode.NotFound => "Deploy the Companion website update first.",
                    HttpStatusCode.TooManyRequests => "Website busy; retrying later.",
                    _ => $"Website returned HTTP {(int)response.StatusCode}; local records are kept."
                }, true);
            await response.Content.LoadIntoBufferAsync(65536);
            return SyncReceipt.Parse(await response.Content.ReadAsStringAsync(cancel.Token), events.Select(x => x.Id));
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException)
        { return new([], ex switch { TaskCanceledException => "Upload cancelled or timed out; local records are kept for retry.", JsonException => "Website returned invalid upload JSON; local records are kept for retry.", HttpRequestException http => $"Upload connection failed ({http.HttpRequestError}); local records are kept for retry.", _ => "Connection unavailable; local records are kept for retry." }, true); }
    }
    private string? rosterETag;
    private string? rosterETagKey;
    public async Task<RosterResult> ReadRoster(string key, long? revision)
    {
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, "https://equinoxjournal.pages.dev/api/companion/roster");
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key);
            AddInstallationHeader(request);
            if (revision is not null && rosterETagKey == key && rosterETag is not null)
                request.Headers.TryAddWithoutValidation("If-None-Match", rosterETag);
            using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancel.Token);
            if (response.StatusCode == HttpStatusCode.NotModified) return WithRosterReceipt(new(null, "Shared profiles up to date.", true),response);
            if (response.StatusCode == HttpStatusCode.Unauthorized) return new(null, "Shared profiles: pairing key invalid or revoked.", Unauthorized: true);
            if (response.StatusCode == HttpStatusCode.NotFound) return new(null, "Shared profiles are not available on this server yet. Check the Journal deployment.");
            if (!response.IsSuccessStatusCode) return new(null, $"Shared profiles unavailable (HTTP {(int)response.StatusCode}); showing saved copy.");
            var roster = JsonSerializer.Deserialize<SharedRoster>(await ReadProfileBody(response,16000000,cancel.Token), Json);
            if (roster is null || roster.People is null || roster.People.Length > 100 || roster.People.Any(p => p is null || p.Characters is null || p.Accounts is {Length:>100} || p.Accounts?.Any(a=>a is null||string.IsNullOrWhiteSpace(a.Id)||string.IsNullOrWhiteSpace(a.Name))==true || p.Characters.Any(c => c is null || c.Houses is null)))
                return new(null, "Invalid shared profile response; showing saved copy.");
            if(roster.People.SelectMany(p=>p.Characters).Any(c=>c.HousingBids is {Length:>40}||c.HousingBids?.Any(b=>b is null||b.WorldId is <1 or >65535||b.At.Year<2020||!HousingLottery.Valid(new(b.District,b.Ward,b.Plot,b.Entry,b.Buyer,b.FcId,b.Status=="claimed"?"entered":b.Status,b.CycleStart,b.Evidence)))==true))
                return new(null,"Invalid shared housing bids; showing saved copy.");
            if (roster.CachedVoyages is { Length: > 2000 } || roster.CachedVoyages?.Any(v=>v is null || v.CharacterId is null || v.CharacterName is null || v.World is null || v.FcName is null || v.ImportedAt.Year<2020 || v.ImportedAt>DateTimeOffset.UtcNow.AddMinutes(5) || !AutoRetainerCache.Valid(v.Data,DateTimeOffset.UtcNow)) == true)
                return new(null,"Invalid AutoRetainer cache response; showing saved copy.");
            if (roster.Voyages is { Length: > 1000 } || roster.Voyages?.Any(v=>v is null || v.Submarines is null || v.Submarines.Length>4 || v.Submarines.Any(s=>s is null || s.Name is null || s.ReturnTime<0 || s.ReturnTime>DateTimeOffset.UtcNow.AddDays(30).ToUnixTimeSeconds())) == true)
                return new(null,"Invalid shared voyage response; showing saved copy.");
            if (roster.GardenPlans is { Length: > 1000 } || roster.GardenPlans?.Any(p => p is null || p.Beds is null || p.Beds.Length > 8 || p.Batch < 1 || p.Batch > 20 || p.Beds.Any(b => b is null || b.Bed < 1 || b.Bed > 8 || b.Crop is null || b.Soil is null || b.Days < 0 || b.Days > 365)) == true)
                return new(null, "Invalid garden plan response; showing saved copy.");
            if(roster.GardenBatchOrders is {Length:>1000} || roster.GardenBatchOrders?.Any(o=>o is null||!GardenBatchOrdering.Valid(new(o.HouseId,o.Order,o.At)))==true || roster.GardenBatchOrders?.Select(o=>o.HouseId).Distinct().Count()!=roster.GardenBatchOrders?.Length)
                return new(null,"Invalid garden batch order response; showing saved copy.");
            if (roster.GardenCare is { Length: > 1000 } || roster.GardenCare?.Any(g => g is null || g.CharacterIds is null || g.Beds is null || g.Beds.Length > 8 || g.Beds.Any(b => b is null || b.Bed < 1 || b.Bed > 8)) == true)
                return new(null, "Invalid garden care response; showing saved copy.");
            if(roster.SubmarineSupplies is {Length:>2000} || roster.SubmarineSupplies?.Any(s=>s is null||string.IsNullOrWhiteSpace(s.CharacterId)||s.ObservedAt.Year<2020||s.ObservedAt>DateTimeOffset.UtcNow.AddMinutes(5)||!SubmarineSupplyStatus.Valid(s.Data))==true)
                return new(null,"Invalid submarine supply response; showing saved copy.");
            // Inventory pages refresh independently; never hold fresh house/profile data behind them.
            rosterETag = response.Headers.ETag?.ToString();
            rosterETagKey = key;
            return WithRosterReceipt(new(SharedHousingEligibility.ShareEstateRecords(roster), "Shared profiles updated."),response);
        }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException or JsonException or InvalidOperationException or ProfileReadException or IOException)
        { return new(null, ProfileFailure("Shared profiles",ex)+"; showing saved copy."); }
    }

    public void Dispose() { cancel.Cancel(); client.Dispose(); cancel.Dispose(); }
}

// Preserve legacy base64 caches while sending the numeric array required by the API.
public sealed class SubmarineRouteJson : System.Text.Json.Serialization.JsonConverter<byte[]>
{
    public override byte[] Read(ref Utf8JsonReader reader, Type type, JsonSerializerOptions options)
    {
        if(reader.TokenType==JsonTokenType.String)return reader.GetBytesFromBase64();
        if(reader.TokenType!=JsonTokenType.StartArray)throw new JsonException("Expected submarine route array.");
        var result=new List<byte>();
        while(reader.Read()&&reader.TokenType!=JsonTokenType.EndArray){if(result.Count>=5)throw new JsonException("Too many route sectors.");result.Add(reader.GetByte());}
        return result.ToArray();
    }
    public override void Write(Utf8JsonWriter writer, byte[] value, JsonSerializerOptions options)
    {writer.WriteStartArray();foreach(var sector in value)writer.WriteNumberValue(sector);writer.WriteEndArray();}
}


