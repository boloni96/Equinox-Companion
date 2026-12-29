using EquinoxCompanion;
using System.Runtime.CompilerServices;

internal static class ShoppingRequests991Tests
{
    [ModuleInitializer]
    internal static void Run()
    {
        var book = new MarketShoppingBook();
        book.Connect(new(), "second-client");
        MarketShoppingList ListFor(int id, int count) => new()
        {
            Id = id.ToString("x32"), Name = "Goddess",
            Items = [new("Gelato Flesh", count), new("Peacock Ore", 72)]
        };
        void Read(long revision, params MarketShoppingList[] incoming)
        {
            if (!book.Accept(book.Request(), new(1, revision, [], incoming)))
                throw new InvalidOperationException("List request rejected");
        }
        Read(2, ListFor(1, 157), ListFor(2, 357));
        var first = book.Active!;
        if (first.Id != 2.ToString("x32") || first.Items[0].Quantity != 357 ||
            first.Items[1].Quantity != 72 || book.NewestShared != first ||
            first.Name == book.Lists[1].Name)
            throw new InvalidOperationException("First sync should show the newest list and distinguish repeated names.");
        Read(3, ListFor(1, 157), ListFor(2, 257), ListFor(3, 20));
        var next = book.NewestShared;
        if (book.Active != first || first.Items[0].Quantity != 257 || next?.Items[0].Quantity != 20)
            throw new InvalidOperationException("A new request must not switch the active list.");
        book.Select(next);
        Read(4, ListFor(1, 157), ListFor(2, 257), ListFor(3, 12));
        if (book.NewestShared != null || book.Active != next || next.Items[0].Quantity != 12 || book.PendingCount != 0)
            throw new InvalidOperationException("Quantity changes must not create new requests or echo the selection.");
        Console.WriteLine("PASS 991 · newest shared request, duplicate names, exact quantities and independent selection");
    }
}
