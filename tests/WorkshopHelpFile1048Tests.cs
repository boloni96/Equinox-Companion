using System.Runtime.CompilerServices;
using EquinoxCompanion;

internal static class WorkshopHelpFile1048Tests
{
    public sealed record Stock(int Bought, int Left);

    [ModuleInitializer]
    internal static void Run()
    {
        int checks = 0;
        void Check(bool ok, string why)
        {
            if (!ok) throw new InvalidOperationException("Shared workshop file · " + why);
            checks++;
        }
        static bool Blocked(Action action)
        {
            try { action(); return false; }
            catch (InvalidOperationException) { return true; }
        }

        var folder = Directory.CreateTempSubdirectory("equinox-workshop-");
        try
        {
            var path = Path.Combine(folder.FullName, "plans", "stock.json");
            Stock? Read() => WorkshopHelpFile.Read<Stock>(path);
            Stock? Edit(Func<Stock?, Stock?> edit) => WorkshopHelpFile.Update(path, edit);
            Check(Read() == null && Edit(x => x) == null && !File.Exists(path), "missing files stay absent");
            var initial = new Stock(0, 439);
            Check(Edit(_ => initial) == initial && Read() == initial, "persist initial quantities");
            Check(Edit(x => x) == initial && !File.Exists(path + ".companion-backup"),
                "reads and unchanged edits never rewrite the data");

            bool entered = false;
            using (var guard = new FileStream(path + ".lock", FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            {
                Check(Blocked(() => Read()), "contended reads cannot report an absent plan");
                Check(Blocked(() => Edit(x => { entered = true; return x; })) && !entered,
                    "contended edits fail before touching the plan");
            }
            Stock Buy(Stock? stock, int count) => new(stock!.Bought + count, stock.Left - count);
            Edit(x =>
            {
                Check(Blocked(() => Edit(y => Buy(y, 8))), "lock covers read through commit");
                return Buy(x, 133);
            });
            Check(Edit(x => Buy(x, 8)) == new Stock(141, 298) && Read() == new Stock(141, 298),
                "second client retries from committed quantities");
            Check(Blocked(() => Edit(_ => null)) && Read() == new Stock(141, 298),
                "a null replacement cannot delete existing data");
            Check(Blocked(() => WorkshopHelpFile.Update<object>(path, _ => typeof(Stock))) &&
                Read() == new Stock(141, 298), "serialization failure preserves the last committed plan");

            foreach (var invalid in new[] { "", "{", "null" })
            {
                File.WriteAllText(path, invalid);
                Check(Blocked(() => Read()) && Blocked(() => Edit(_ => initial)) &&
                    File.ReadAllText(path) == invalid, "invalid content is never treated as missing");
            }
            Console.WriteLine($"Shared workshop file 1048 · {checks} checks passed");
        }
        finally { folder.Delete(true); }
    }
}
