using System.Runtime.CompilerServices;
using EquinoxCompanion;

internal static class SharedWorkshopQueueTests
{
    [ModuleInitializer]
    internal static void Run()
    {
        int checks = 0;
        void Check(bool ok, string reason)
        {
            if (!ok) throw new InvalidOperationException("Shared workshop queues · " + reason);
            checks++;
        }

        var projects = new Dictionary<uint, WorkshopProject>
        {
            [10] = new(1, 10, "Hull", []),
            [20] = new(2, 20, "Stern", [])
        };
        var source = new WorkshopQueueSave
        {
            Character = 111, World = 42, House = "Private workshop", Name = "Main", LibraryId = Guid.NewGuid().ToString("N"),
            Completed = 25, PendingCollection = 10, PendingDeposit = 20, FrameBases = 1,
            SplitPause = new() { PendingList = "Personal gathering" },
            BatchCheckpoint = new() { Character = 111 }, QuickSynthesisAll = true, SplitGcVisit = true,
            UpgradeBatches = [new(DateTimeOffset.UnixEpoch,
                [new("private-fc", "Private sub", 0, 777, [], [])], [], [], [], [])],
            Items = [
                new(10, "Sender name", 40) { Purpose = WorkshopPurpose.Registration, WorkshopGroup = "Kits 1–10" },
                new(20, "Sender name", 100) { Purpose = WorkshopPurpose.FrameOriginal, WorkshopGroup = "FC 1" },
                new(10, "Sender name", 80) { Purpose = WorkshopPurpose.Upgrade, WorkshopGroup = "FC 1" }
            ]
        };
        var encoded = SharedWorkshopTemplate.Encode(source);
        Check(!new[] { "Private", "private-fc", "Sender name", "Pending", "Character", "House",
            "Personal gathering", "SplitGcVisit", "BatchCheckpoint", "UpgradeBatches", "LibraryId", source.LibraryId }.Any(s => encoded.Contains(s)),
            "local state and bindings never leave the source");
        var template = SharedWorkshopTemplate.Decode(encoded, projects);
        Check(template.Completed == 25 && template.Items.Sum(i => i.Quantity) == 220 &&
            template.Items.Select(i => i.Name).SequenceEqual(new[] { "Hull", "Stern", "Hull" }),
            "ordered 220-project snapshot using local catalogue names");
        var config = new Configuration();
        var active = WorkshopQueueBook.Active(config, 222);
        active.AutoFramesDisabled = true;
        active.PendingCollection = 20;
        var copy = template.SaveCopy(config, 222);
        var second = template.SaveCopy(config, 222);
        Check(copy.Name == "Main (2)" && second.Name == "Main (3)" && copy.Character == 222 &&
            copy.LibraryId != source.LibraryId && copy.LibraryId != second.LibraryId &&
            config.SavedWorkshopQueues.Count == 2 && config.WorkshopQueues.Single() == active &&
            active.PendingCollection == 20, "independent inactive copies leave the active queue untouched");
        Check(copy.Completed == 0 && copy.House == "" && copy.World == 0 && copy.FrameBases == 0 &&
            copy.SplitPause == null && copy.BatchCheckpoint == null && copy.UpgradeBatches.Length == 0 &&
            !copy.SplitGcVisit && !copy.QuickSynthesisAll && !copy.AutoFrames && WorkshopQueueBook.CanSwitch(copy),
            "start fresh with local frame preference and no pending jobs");
        Check(copy.Items[2].Purpose == WorkshopPurpose.Upgrade && WorkshopPartPlan.GroupLength(copy) == 40,
            "purpose and split groups survive");
        copy.Items[0] = copy.Items[0] with { Quantity = 1 };
        Check(second.Items[0].Quantity == 40 && source.Items[0].Quantity == 40, "no shared mutable row arrays");

        var original = new RetrievalEntry(10, "Hull", 1);
        var old = new WorkshopQueueSave
        {
            Items = [original with { Quantity = 2 }],
            UpgradeBatches = [new(DateTimeOffset.UnixEpoch, [], [], [original], [original], [])]
        };
        var recovered = SharedWorkshopTemplate.Decode(SharedWorkshopTemplate.Encode(old), projects);
        Check(recovered.Items.Length == 2 && recovered.Items[0].Purpose == WorkshopPurpose.FrameOriginal &&
            recovered.Items[1].Purpose == WorkshopPurpose.Upgrade, "legacy purposes recovered before dropping receipts");

        foreach (var invalid in new[]
        {
            "null", "{", encoded.Replace("\"Item\":10", "\"Item\":0"),
            encoded.Replace("\"Item\":10", "\"Item\":999"),
            encoded.Replace("\"Purpose\":2", "\"Purpose\":77"),
            encoded.Replace("\"Quantity\":40", "\"Quantity\":0"),
            encoded.Replace("\"Quantity\":40", "\"Quantity\":999"),
            encoded.Replace("\"Completed\":25", "\"Completed\":221"),
            encoded.Replace("Main", "##unsafe"), encoded.Replace("FC 1", "FC##1"),
            encoded.Insert(1, "\"Character\":99,")
        })
        {
            try { SharedWorkshopTemplate.Decode(invalid, projects); }
            catch (ArgumentException) { checks++; continue; }
            throw new InvalidOperationException("Accepted an invalid shared workshop queue");
        }
        Console.WriteLine($"PASS shared workshop queues · {checks} checks");
    }
}
