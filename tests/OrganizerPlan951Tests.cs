using System.Runtime.CompilerServices;
using EquinoxCompanion;

internal static class OrganizerPlan951Tests
{
    [ModuleInitializer] internal static void Run()
    {
        static void Check(bool ok, string reason) {
            if (!ok) throw new InvalidOperationException("Organizer plan editing · " + reason);
        }
        const string name = "Entrust Everything";
        var rows = new OrganizerPlanRows();
        var list = Enumerable.Range(1, 3745).Select(i => new RetrievalEntry((uint)i, $"Item {i}", 1)).ToArray();
        list[2291] = new(2292, "Dark Chestnut Log", 4, 71, true);
        list[3744] = new(3745, "Chestnut Lumber", 12);
        var original = list;
        Check(ReferenceEquals(rows.Search(list, "  "), list), "empty search");
        var match = rows.Search(list, " log   CHest ");
        Check(match.Length == 1 && match[0] == list[2291], "case, spaces and word order");
        Check(ReferenceEquals(match, rows.Search(list," log   CHest ")), "unchanged search is cached");
        Check(rows.Search(list, "#2292").Single() == list[2291], "ID");
        Check(rows.Search(list, "chestnut").Length == 2 && rows.Search(list,"unused").Length == 0, "substring and no match");

        var lookups = 0;
        uint Category(uint id) { lookups++; return id % 2; }
        HashSet<uint> categories = [1];
        var visible = rows.Transfer(list, true, categories, Category);
        Check(visible.Length == 1873 && !visible.Contains(list[2291]), "transfer categories still apply");
        Check(rows.Search(list, "Chestnut Log").Length == 1, "hidden category is searchable");
        Check(ReferenceEquals(visible,rows.Transfer(list, true, categories, Category)) && lookups == 3745, "no rescan per frame");
        categories.Clear(); categories.Add(0);
        Check(rows.Transfer(list,true,categories,Category).Length == 1872, "same number of categories, different set");
        Check(rows.Transfer(list,false,categories,Category).Length == 3745, "filter off");

        HashSet<uint> selected = [2292,3745];
        Dictionary<uint,uint> recipes = new() { [2292] = 71, [3745] = 42 };
        var entrust = new EntrustSelection(new() { [2292] = 10, [3745] = 5 }, new() { [7] = 12 }, [3745]);
        ChestStack[] bags = [new(0,0,2292,70,false,999), new(0,1,2292,30,true,999), new(0,2,3745,15,false,999)];
        Dictionary<uint,int> Entrusted(RetrievalEntry[] items) =>
            entrust.Amounts(items.Select(e => e.ItemId), bags, RetrievalQuality.Any, Category, []);
        Check(Entrusted(list).Single().Value == 90, "100 in bags minus Keep in bags 10");
        var edit = RemovedPlanItem.Remove(name,list,2292,selected,recipes,entrust)!;
        list = edit.After;
        Check(list.Length == 3744 && !selected.Contains(2292) && !recipes.ContainsKey(2292) && !entrust.Keep.ContainsKey(2292), "single removal");
        Check(Entrusted(list).Count == 0 && entrust.Protected.Single() == 3745 && entrust.CategoryKeep[7] == 12, "no transfer of removed or protected item");
        Check(rows.Search(list,"Chestnut Log").Length == 0 && rows.Transfer(list,true,categories,Category).Length==1871, "edits refresh both views");
        Check(!edit.Undo("Crystals",ref list,selected,recipes,entrust) && !edit.CanUndo(name,list.ToArray()), "no undo across plans or replacements");
        Check(edit.Undo(name,ref list,selected,recipes,entrust), "undo last removal");
        Check(ReferenceEquals(original,list) && list[2291].Quantity == 4 && list[2291].ReadyMaterial && selected.Contains(2292)
              && recipes[2292] == 71 && entrust.Keep[2292] == 10 && Entrusted(list)[2292] == 90, "original order, recipe, selection, keep and quantities restored");
        Check(!edit.CanUndo(name,list) && recipes[3745] == 42 && entrust.Keep[3745] == 5, "one undo only and unrelated values intact");
        RetrievalEntry[] single = [new(2,"Water Rock",5)];
        var last = RemovedPlanItem.Remove(null,single,2,selected,recipes,null)!;
        single = last.After;
        Check(single.Length == 0 && last.Undo(null,ref single,selected,recipes,null) && single.Length == 1 && !selected.Contains(2), "undo last unselected item");
        Console.WriteLine("PASS 951 Organizer saved plans · 3,745 items, search, category isolation, Keep in bags and undo");
    }
}
