using System.Runtime.CompilerServices;
using System.Text.Json;
using EquinoxCompanion;

internal static class PlanLibrary1080Tests
{
    [ModuleInitializer]
    internal static void Run()
    {
        int checks = 0;
        void Check(bool good,string reason)
        {
            if (!good) throw new InvalidOperationException("Plan library · " + reason);
            checks++;
        }
        var publisher = new PlanPublisher { Enabled = true, Label = "Sir" };
        string owner = PlanLibrary.Hash(publisher.Key), other = PlanLibrary.Hash("Goddess");
        string id = Guid.NewGuid().ToString("N"), body = "{\"Name\":\"Ore\"}";
        var source = new LibrarySource("plan",id,"Ore","Sir",body,PlanLibrary.Hash(body));
        var remote = new LibraryEntry(owner,"plan",id,"Ore","Sir",source.Hash,1);
        var theirs = remote with { Owner = other, Author = "Goddess" };
        HashSet<string> keep = [source.Slot];
        var write = PlanLibrary.Next(publisher,[source],keep,[theirs],owner,out var conflicts,out _);
        Check(write?.Expected == "" && write.Payload == body && conflicts == 0,"other owner's ID never blocks creation");
        var request = new LibraryRequest(1,publisher.Key,null,write);
        var reply = new LibraryReply(1,owner,[remote,theirs]);
        Check(PlanLibrary.Valid(request,reply) && !PlanLibrary.Valid(request,reply with { Entries = [theirs] }),"verify create receipt");
        var requestJson = JsonSerializer.Serialize(request,new JsonSerializerOptions(JsonSerializerDefaults.Web));
        Check(requestJson.Contains("\"ownerKey\"") && requestJson.Contains("\"expected\":\"\""),"wire casing");
        Check(!PlanLibrary.Valid(request,reply with { Owner = other }) &&
            !PlanLibrary.Valid(request,reply with { Entries = [remote,remote] }), "reject wrong owner and duplicates");
        var read = request with { Change = null, Read = new(other,"plan",id,source.Hash) };
        Check(PlanLibrary.Valid(read,reply with { Payload = body }) &&
            !PlanLibrary.Valid(read,reply with { Payload = body + " " }) &&
            !PlanLibrary.Valid(read,reply with { Payload = body, Entries = [remote] }),"exact cross-client preview");
        Check(PlanLibrary.Next(publisher,[source],keep,reply.Entries,owner,out _,out bool adopted) == null &&
            adopted && publisher.Confirmed[source.Slot] == source.Hash,"lost response reconciled");
        const string nextBody = "{\"Name\":\"New\"}";
        var next = source with { Name = "New", Payload = nextBody, Hash = PlanLibrary.Hash(nextBody) };
        Check(PlanLibrary.Next(publisher,[next],keep,reply.Entries,owner,out _,out _)?.Expected == source.Hash,"rename updates original");
        var newer = remote with { Hash = PlanLibrary.Hash("changed elsewhere") };
        Check(PlanLibrary.Next(publisher,[next],keep,[newer],owner,out conflicts,out _) == null && conflicts == 1,"stale edit");
        Check(PlanLibrary.Next(publisher,[],new HashSet<string>(),[newer],owner,out conflicts,out _) == null && conflicts == 1,"stale delete");
        Check(PlanLibrary.Next(publisher,[],keep,reply.Entries,owner,out _,out _) == null,"retain temporarily invalid source");
        publisher.Enabled = false;
        Check(PlanLibrary.Next(publisher,[source],keep,reply.Entries,owner,out _,out _) is {Payload:null} deletion &&
            deletion.Expected == source.Hash,"unshare only acknowledged source");
        Check(PlanLibrary.Next(publisher,[],keep,[theirs],owner,out _,out bool removed) == null &&
            removed && publisher.Confirmed.Count == 0,"confirmed removal leaves recipient alone");

        publisher.Removing = true;
        Check(PlanLibrary.Next(publisher,[],keep,reply.Entries,owner,out _,out _) is {Payload:null} lost &&
            lost.Id == remote.Id,"explicit stop cleans up an unacknowledged upload");
        MarketShoppingBook book = new();
        book.Add("Ore",[new("Ore",15),new("Coal",2)]);
        var original = book.Active!;
        book.Purchase(original,"Coal",2);
        book.Add("Waiting",[new("Cotton",7)]);
        var selected = book.Active;
        var copy = book.CopyOutstanding(original);
        Check(book.Active == selected && original != copy && copy.Id != original.Id && copy.Items.Single() == new MarketShoppingRequest("Ore",15),
            "copy only outstanding rows without changing selected list");
        book.Purchase(copy,"Ore",1);
        Check(copy.Items.Single().Quantity == 14 && original.Items.First().Quantity == 15,"independent shopping receipts");
        Check(book.Request().Changes.Any(c => c.ListId == copy.Id && c.Action == "create"),"copy uses existing live sync");
        Console.WriteLine($"Shared plan library · {checks} checks passed");
    }
}
