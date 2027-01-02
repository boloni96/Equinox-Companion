namespace EquinoxCompanion;

// A selection pins a revision. A later edit must never change a running transfer.
internal sealed record LinkedPlanSelection(string Key, string Hash, string Label);

internal sealed class LinkedPlanRow(LibraryEntry entry)
{
    internal LibraryEntry Entry { get; } = entry;
    internal LibraryRead Read { get; } = new(entry.Owner, entry.Kind, entry.Id, entry.Hash);
    internal string Key { get; } = entry.Owner + "/" + entry.Id;
    internal string Label { get; } = $"{entry.Name} · {entry.Author}";
    internal RetrievalPreset? Plan { get; set; }
    internal string Error { get; set; } = "";
}

// Remote plans stay in this session's index. Only an explicit local copy
// belongs in RetrievalPresets, where assignments and gear protection look.
internal sealed class LinkedPlanIndex
{
    private Dictionary<string, LinkedPlanRow> byKey = new(StringComparer.Ordinal);
    private readonly HashSet<string> remoteNames = new(StringComparer.OrdinalIgnoreCase);
    internal string LocalLabel(string name) => remoteNames.Contains(name) ? name + " · local" : name;
    internal LinkedPlanRow[] Rows { get; private set; } = [];

    internal LinkedPlanRow? Find(string key) => byKey.GetValueOrDefault(key);

    internal void Update(IEnumerable<LibraryEntry> entries, string viewer)
    {
        var next = new Dictionary<string, LinkedPlanRow>(StringComparer.Ordinal);
        foreach (var entry in entries)
        {
            if (entry.Kind != "plan" || entry.Owner == viewer) continue;
            var old = Find(entry.Owner + "/" + entry.Id);
            if (old != null && old.Entry == entry)
            {
                next.TryAdd(old.Key, old);
                continue;
            }
            var row = new LinkedPlanRow(entry);
            if (old != null && old.Read == row.Read)
            {
                row.Plan = old.Plan;
                row.Error = old.Error;
            }
            next.TryAdd(row.Key, row);
        }
        remoteNames.Clear();
        foreach (var row in next.Values) remoteNames.Add(row.Entry.Name);
        byKey = next;
        Rows = [.. next.Values];
    }

    // The wire layer verifies the payload digest before decoding. Check that
    // this callback still matches the latest owner, kind, ID and revision.
    internal bool Resolve(LibraryRead read, RetrievalPreset? plan, string error)
    {
        if (Find(read.Owner + "/" + read.Id) is not { } row || row.Read != read) return false;
        row.Plan = plan;
        row.Error = error;
        return true;
    }

    // Read only selected plans. Never issue one download per menu item.
    internal LibraryRead? Needed(string? pending, LinkedPlanSelection? current, HashSet<string> collection, HashSet<string>? delivery=null)
    {
        LibraryRead? Missing(string key) => Find(key) is { Plan: null, Error.Length: 0 } row ? row.Read : null;
        if (pending != null && Missing(pending) is { } choice) return choice;
        if (current != null && Missing(current.Key) is { } active) return active;
        foreach (var key in collection)
            if (Missing(key) is { } chosen) return chosen;
        if (delivery != null)
            foreach (var key in delivery)
                if (Missing(key) is { } requested) return requested;
        return null;
    }

    internal void Clear()
    {
        byKey.Clear();
        remoteNames.Clear();
        Rows = [];
    }
}
