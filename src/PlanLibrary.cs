using System.Security.Cryptography;
using System.Text;

namespace EquinoxCompanion;

public sealed class PlanPublisher
{
    // This key is a per-pairing write capability, never a public publisher ID.
    public string Key { get; set; } = Guid.NewGuid().ToString("N");
    public bool Removing { get; set; }
    public bool Enabled { get; set; }
    public string Label { get; set; } = "";
    public Dictionary<string, string> Confirmed { get; set; } = [];
}

internal sealed record LibraryEntry(string Owner, string Kind, string Id, string Name, string Author, string Hash, long Updated)
{
    public string Slot => Kind + "/" + Id;
}
internal sealed record LibraryRead(string Owner, string Kind, string Id, string Hash);
internal sealed record LibraryChange(string Kind, string Id, string Name, string Author, string Expected, string? Payload);
internal sealed record LibraryRequest(int Version, string OwnerKey, LibraryRead? Read, LibraryChange? Change);
internal sealed record LibraryReply(int Version, string Owner, LibraryEntry[] Entries, string? Payload = null);
internal sealed record LibraryResult(LibraryReply? Reply, string Error = "", bool Refresh = false);
internal sealed record LibrarySource(string Kind, string Id, string Name, string Author, string Payload, string Hash)
{
    internal string Slot => Kind + "/" + Id;
    internal LibraryChange Change(string expected) => new(Kind, Id, Name, Author, expected, Payload);
}

internal static class PlanLibrary
{
    internal static string Hash(string text) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text))).ToLowerInvariant();
    internal static bool Hex(string? text, int length) => text?.Length == length &&
        text.All(c => c is >= '0' and <= '9' or >= 'a' and <= 'f');
    internal static bool Label(string? text, int max) => !string.IsNullOrWhiteSpace(text) &&
        text.Length <= max && !text.Any(char.IsControl) && !text.Contains("##");

    internal static bool Valid(LibraryRequest request, LibraryReply reply)
    {
        if (reply.Version != 1 || reply.Owner != Hash(request.OwnerKey) ||
            reply.Entries is not { Length: <= 1200 }) return false;
        HashSet<(string, string)> seen = [];
        foreach (var entry in reply.Entries)
            if (entry == null || !Hex(entry.Owner,64) || !Hex(entry.Id,32) ||
                entry.Kind is not ("plan" or "queue" or "shop") || !Hex(entry.Hash,64) ||
                !Label(entry.Name,120) || !Label(entry.Author,100) ||
                entry.Updated is < 0 or > 253402300799999 || !seen.Add((entry.Owner,entry.Slot))) return false;
        if (request.Read is { } read)
            return reply.Payload is { } body && Encoding.UTF8.GetByteCount(body) <= 1_500_000 &&
                Hash(body) == read.Hash && reply.Entries.Any(e => Matches(read,e));
        if (request.Change is { } write)
        {
            var result = reply.Entries.FirstOrDefault(e => e.Owner == reply.Owner &&
                e.Kind == write.Kind && e.Id == write.Id);
            return write.Payload == null ? result == null : result != null &&
                result.Hash == Hash(write.Payload) && result.Name == write.Name && result.Author == write.Author;
        }
        return reply.Payload == null;
    }

    internal static bool Matches(LibraryRead read, LibraryEntry entry) =>
        read.Owner == entry.Owner && read.Kind == entry.Kind && read.Id == entry.Id && read.Hash == entry.Hash;

    // An open second instance can still have an old local config. Never overwrite
    // or prune a newer revision just because this instance polled the index.
    internal static LibraryChange? Next(PlanPublisher publisher, IEnumerable<LibrarySource> sources,
        IReadOnlySet<string> retained, LibraryEntry[] entries, string owner, out int conflicts, out bool saved)
    {
        conflicts = 0;
        saved = false;
        var mine = entries.Where(e => e.Owner == owner && e.Kind != "shop").ToDictionary(e => e.Slot);
        var known = publisher.Confirmed;
        // Stop sharing is an explicit request to retire this publisher's
        // index, including uploads whose confirmation was lost in transit.
        if (!publisher.Enabled && publisher.Removing)
            foreach (var row in mine.Values) saved |= known.TryAdd(row.Slot,row.Hash);
        LibraryChange? next = null;
        foreach (var slot in known.Keys.ToArray())
        {
            if (publisher.Enabled && retained.Contains(slot)) continue;
            if (!mine.TryGetValue(slot, out var old)) { saved |= known.Remove(slot); continue; }
            if (known[slot] != old.Hash) { conflicts++; continue; }
            next ??= new(old.Kind,old.Id,old.Name,old.Author,old.Hash,null);
        }
        if (!publisher.Enabled) return next;
        foreach (var local in sources)
        {
            string previous = known.GetValueOrDefault(local.Slot) ?? "";
            var remote = mine.GetValueOrDefault(local.Slot);
            if (remote?.Hash == local.Hash)
            {
                if (previous != local.Hash) { known[local.Slot] = local.Hash; saved = true; }
                if (remote.Author != local.Author || remote.Name != local.Name) next ??= local.Change(local.Hash);
                continue;
            }
            if ((remote?.Hash ?? "") != previous) { conflicts++; continue; }
            next ??= local.Change(previous);
        }
        return next;
    }
}
