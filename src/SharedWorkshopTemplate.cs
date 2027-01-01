using System.Text.Json;
using System.Text.Json.Serialization;

namespace EquinoxCompanion;

// Transfer the project order, including completed copies for a fresh run.
// Neither direction deserializes a WorkshopQueueSave from another client.
internal sealed record SharedWorkshopTemplate(string Name, int Completed, RetrievalEntry[] Items)
{
    [JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
    private sealed record Row(uint Item, int Quantity, WorkshopPurpose Purpose, string Group);
    [JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
    private sealed record Document(int Version, string Name, int Completed, Row[] Projects);

    private static void Validate(Document data)
    {
        if (data.Version != 1 || string.IsNullOrWhiteSpace(data.Name) ||
            data.Name.Length > WorkshopQueueBook.MaxName || data.Name.Any(char.IsControl) ||
            data.Name.Contains("##") || data.Projects is not { Length: > 0 and <= 999 })
            throw new ArgumentException("Invalid shared workshop queue.");
        int total = 0;
        foreach (var row in data.Projects)
        {
            if (row == null || row.Item == 0 || row.Quantity is < 1 or > 999 || !Enum.IsDefined(row.Purpose) ||
                row.Group is not { Length: <= 120 } || row.Group.Any(char.IsControl) || row.Group.Contains("##"))
                throw new ArgumentException("Check the workshop project quantities and group labels.");
            total += row.Quantity;
        }
        if (total > 999 || data.Completed < 0 || data.Completed > total)
            throw new ArgumentException("Invalid workshop project or collection count.");
    }

    internal static string Encode(WorkshopQueueSave queue)
    {
        var data = new Document(1, queue.Name, queue.Completed, queue.Items.Select(e =>
            new Row(e.ItemId, e.Quantity, e.Purpose, e.WorkshopGroup ?? "")).ToArray());
        Validate(data);
        // Older queues may merge different purposes into the same project.
        // Recover just the labels here, leaving all FC and fit receipts local.
        if (queue.UpgradeBatches.Length != 0 && data.Projects.Any(p => p.Purpose == WorkshopPurpose.General))
        {
            var copies = WorkshopPartPlan.Assignments(queue);
            int index = 0;
            var rows = new List<Row>();
            foreach (var row in data.Projects)
            {
                int end = index + row.Quantity;
                while (index < end)
                {
                    int start = index;
                    var purpose = copies[index++].Purpose;
                    while (index < end && copies[index].Purpose == purpose) index++;
                    rows.Add(row with { Quantity = index - start, Purpose = purpose });
                }
            }
            data = data with { Projects = rows.ToArray() };
        }
        return JsonSerializer.Serialize(data);
    }

    internal static SharedWorkshopTemplate Decode(string payload, IReadOnlyDictionary<uint, WorkshopProject> projects)
    {
        if (string.IsNullOrWhiteSpace(payload) || payload.Length > 1_500_000)
            throw new ArgumentException("Invalid shared workshop queue.");
        Document data;
        try
        {
            data = JsonSerializer.Deserialize<Document>(payload) ?? throw new JsonException();
        }
        catch (JsonException)
        {
            throw new ArgumentException("Cannot read this shared workshop queue.");
        }
        Validate(data);
        var items = new RetrievalEntry[data.Projects.Length];
        for (int i = 0; i < items.Length; ++i)
        {
            var row = data.Projects[i];
            if (!projects.TryGetValue(row.Item, out var project))
                throw new ArgumentException($"Item {row.Item} is missing from this workshop catalogue.");
            items[i] = new RetrievalEntry(row.Item, project.Name, row.Quantity)
                { Purpose = row.Purpose, WorkshopGroup = row.Group };
        }
        return new(data.Name.Trim(), data.Completed, items);
    }

    internal WorkshopQueueSave SaveCopy(Configuration config, ulong character)
    {
        if (character == 0) throw new InvalidOperationException("Log in to copy a workshop queue.");
        var queues = WorkshopQueueBook.For(config, character);
        var used = queues.Select(q => q.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        string name = Name;
        for (int n = 2; used.Contains(name); n++)
        {
            var suffix = $" ({n})";
            int length = Math.Min(Name.Length, WorkshopQueueBook.MaxName - suffix.Length);
            if (char.IsHighSurrogate(Name[length - 1])) length--;
            name = Name[..length].TrimEnd() + suffix;
        }
        var copy = new WorkshopQueueSave
        {
            Character = character, Name = name, Items = [.. Items], LibraryId = Guid.NewGuid().ToString("N"),
            AutoFramesDisabled = queues[0].AutoFramesDisabled
        };
        config.SavedWorkshopQueues.Add(copy);
        return copy;
    }
}
