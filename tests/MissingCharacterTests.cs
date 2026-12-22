using System.Net;
using System.Runtime.CompilerServices;
using System.Text.Json;
using EquinoxCompanion;

internal static class MissingCharacterTests
{
    [ModuleInitializer]
    internal static void Run()
    {
        static void Check(bool ok, string description)
        {
            if (!ok) throw new InvalidOperationException("Missing character review: " + description);
        }

        SharedCharacter Entry(string id, string name, string world = "Maple", string account = "a") =>
            new("ch" + id, name, world, "Test", "Region", "Account", [], AccountId: account, ContentId: id);
        var t = DateTimeOffset.UnixEpoch;
        var roster = new SharedRoster(10, t, [
            new("p", "Alex", [Entry("11", "First One"), Entry("12", "Second Two"),
                Entry("13", "Third Three", "Elm"), Entry("14", "Fourth Four", account: "b"),
                Entry("", "Unlinked Entry")]),
            new("q", "Other", [Entry("15", "Across Accounts")])
        ]);
        LoginProbeEntry first = new("11", "First One", "Maple", false);
        LoginProbeEntry other = new("99", "Temporary Floater", "Maple", false);
        MissingCharacter[] Find(LoginProbeEntry[] rows, params string[] dc) =>
            MissingCharacterPolicy.Find(roster, "p", "a", "Maple", rows, dc.ToHashSet());

        Check(MissingCharacterPolicy.Complete(["2/8", "[ Test ]", "Maple"], "Maple", [first, other]), "full list");
        Check(!MissingCharacterPolicy.Complete(["2/8", "Maple"], "Maple", [first]) &&
              !MissingCharacterPolicy.Complete(["1/8", "Elm"], "Maple", [first]) &&
              !MissingCharacterPolicy.Complete(["Maple"], "Maple", []) &&
              !MissingCharacterPolicy.Complete(["2/8", "Maple"], "Maple", [first, first]) &&
              MissingCharacterPolicy.Complete(["0/8", "Maple"], "Maple", []), "never infer missing from a loading list");
        var visitor = other with { World = "Elm" };
        Check(MissingCharacterPolicy.Complete(["1/8", "Maple"], "Maple", [first, visitor]) &&
              MissingCharacterPolicy.Complete(["0/8", "Maple"], "Maple", [visitor]) &&
              !MissingCharacterPolicy.Complete(["2/8", "Maple"], "Maple", [first, visitor]) &&
              !MissingCharacterPolicy.Complete(["1/8", "Elm"], "Maple", [first, visitor]),
              "a visitor cannot fill a missing home slot or change the displayed World");
        Check(Find([first, visitor]).Single().ContentId == "12" &&
              Find([first, visitor with { ContentId = "12" }]).Length == 0,
              "visitors still count as positive game ID evidence");
        var missing = Find([first, other]).Single();
        Check(missing.CharacterId == "ch12" && missing.ContentId == "12" && missing.PersonId == "p" &&
            missing.AccountId == "a" && missing.Name == "Second Two", "exact linked character even with slot refilled");
        var second = new LoginProbeEntry("12", "Second Two", "Maple", false);
        Check(Find([first, second, other]).Length == 0 && Find([first, second]).Length == 0,
            "deleting an unregistered floater is a no-op");
        Check(Find([first], "12").Length == 0 && Find([first, second with { Locked = true }]).Length == 0 &&
              Find([first, second with { Name = "Renamed Character" }]).Length == 0 &&
              Find([first, other with { Name = "Second Two" }]).Length == 0, "travel, lock, rename, reuse");
        Check(MissingCharacterPolicy.Find(roster, "p", "", "Maple", [first], []).Length == 0 &&
              Find([]).Length == 2, "scope and multiple missing entries");
        var gate = new MissingCharacterPolicy();
        bool Observe(int ms, string fingerprint = "list") => gate.Ready(fingerprint, t.AddMilliseconds(ms), false);
        Check(!Observe(0) && !Observe(500) && Observe(1000) && !Observe(1200, "new slot") &&
              !Observe(1500, "") && !Observe(2000) && !Observe(5000), "settle, reset on switch, invalidation and gaps");
        using var handler = new RemovalHandler();
        using var sync = new CompanionSync(handler);
        CompanionSync.RemovalResult Send() => sync.RemoveConfirmedCharacter(new string('a', 64), missing).GetAwaiter().GetResult();
        Check(!Send().Removed && handler.Valid, "an unrelated receipt cannot confirm removal");
        handler.Exact = true;
        Check(Send().Removed, "exact Journal receipt");
        Console.WriteLine("Missing character identity, temporary floaters, visitor slots, loading and removal receipts passed.");
    }

    private sealed class RemovalHandler : HttpMessageHandler
    {
        internal bool Valid, Exact;
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancel)
        {
            using var data = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(cancel));
            var body = data.RootElement;
            Valid = request.Method == HttpMethod.Post && request.RequestUri!.AbsolutePath == "/api/companion/characters/remove" &&
                request.Headers.Authorization?.Scheme == "Bearer" && body.GetProperty("confirmed").GetBoolean() &&
                body.GetProperty("personId").GetString() == "p" && body.GetProperty("accountId").GetString() == "a" &&
                body.GetProperty("characterId").GetString() == "ch12" && body.GetProperty("contentId").GetString() == "12";
            return new(HttpStatusCode.OK) { Content = new StringContent(JsonSerializer.Serialize(new {
                removed = true, revision = 11, characterId = "ch12", contentId = Exact ? "12" : "11"
            }), System.Text.Encoding.UTF8, "application/json") };
        }
    }
}
