using System.Net;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using EquinoxCompanion;

internal static class ShoppingConnection990Tests
{
    [ModuleInitializer]
    internal static void Run() => CheckConnection().GetAwaiter().GetResult();

    private static async Task CheckConnection()
    {
        var handler = new Journal();
        using var sync = new CompanionSync(handler);
        var book = new MarketShoppingBook();
        book.Connect(new(), "test");
        book.Add("Balmung Clay", [new("Kamacite Ore", 41)]);
        var pending = book.Request();
        var old = await sync.ShareShoppingLists(Journal.TestKey, pending);
        if (old.Reply != null || !old.Error.Contains("7.11.346") || book.PendingCount != 1)
            throw new Exception("The upgrade prompt must keep local shopping changes.");
        var result = await sync.ShareShoppingLists(Journal.TestKey, book.Request());
        if (result.Reply == null || !book.Accept(pending, result.Reply) || book.PendingCount != 0 ||
            book.Active?.Items.Single().Quantity != 41 || handler.Calls != 2)
            throw new Exception("Shopping sync must retry the same creation and read the Journal response.");
        Console.WriteLine("PASS 990 · shopping HTTP pairing, migration prompt, wire format and retry");
    }

    private sealed class Journal : HttpMessageHandler
    {
        internal static readonly string TestKey = new('a', 64);
        internal int Calls;
        private string? previous;

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            if (request.Method != HttpMethod.Post ||
                request.RequestUri?.AbsolutePath != "/api/companion/shopping-lists" ||
                request.Headers.Authorization?.ToString() != "Bearer " + TestKey)
                throw new Exception("Invalid shopping request");
            var body = await request.Content!.ReadAsStringAsync(token);
            if (body.Contains(TestKey)) throw new Exception("Unexpected key in payload");
            if (++Calls == 1)
            {
                previous = body;
                return new(HttpStatusCode.Forbidden);
            }
            if (body != previous) throw new Exception("Unstable request on retry");
            using var document = JsonDocument.Parse(body);
            var root = document.RootElement;
            var edit = root.GetProperty("changes")[0];
            var id = edit.GetProperty("listId").GetString();
            if (root.GetProperty("version").GetInt32() != 1 || root.GetProperty("revision").GetInt64() != -1 ||
                edit.GetProperty("opId").GetString() != id || edit.GetProperty("action").GetString() != "create" ||
                edit.GetProperty("items")[0].GetProperty("quantity").GetInt32() != 41)
                throw new Exception("Unexpected list creation payload");
            var lists = new[] { new { id, name = "Balmung Clay", items = new[] { new { name = "Kamacite Ore", quantity = 41 } } } };
            var data = JsonSerializer.Serialize(new { version = 1, revision = 1, accepted = new[] { id }, lists });
            return new(HttpStatusCode.OK) { Content = new StringContent(data, Encoding.UTF8, "application/json") };
        }
    }
}
