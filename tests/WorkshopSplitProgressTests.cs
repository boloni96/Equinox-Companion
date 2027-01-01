using System.Runtime.CompilerServices;
using EquinoxCompanion;
using Progress=EquinoxCompanion.WorkshopSplitProgress;

internal static class WorkshopSplitProgressTests
{
    [ModuleInitializer] internal static void Run()
    {
        int checks=0;
        void Check(bool ok,string reason)
        {
            if(!ok)throw new InvalidOperationException("Big Split progress · "+reason);
            checks++;
        }

        const string kits="Kits 1–10",fc="FC 1 · Haven";
        RetrievalEntry[] rows=[
            new(11,"Hull",10){WorkshopGroup=kits, Purpose=WorkshopPurpose.Registration},
            new(12,"Bridge",10){WorkshopGroup=kits, Purpose=WorkshopPurpose.Registration},
            new(21,"Original",2){WorkshopGroup=fc, Purpose=WorkshopPurpose.FrameOriginal, ExtraFrameOriginal=true},
            new(22,"Modified",4){WorkshopGroup=fc, Purpose=WorkshopPurpose.Upgrade},
            new(32,"Manual",3),new(33,"Other",1)];
        var original=rows.ToArray();
        var q=new WorkshopQueueSave{Items=rows,Completed=23,SplitThroughGroup=fc};
        var groups=Progress.Groups(q);
        Check(groups.Length==3,"include every block, even after the selected range");
        Check(groups[0] is {Label:kits,Start:0,Count:20,Done:20},"completed kits");
        Check(groups[1] is {Label:fc,Start:20,Count:6,Done:3},"partial compressed row and extra originals");
        Check(groups[2] is {Label:"",Start:26,Count:4,Done:0},"ungrouped tail");
        Check(groups[1].Parts.SequenceEqual(rows[2..4]) && groups[1].Parts[0].ExtraFrameOriginal,
            "preserve compressed quantities and frame metadata");
        Check(q.Items==rows && q.Items.SequenceEqual(original) && q.Completed==23 && q.SplitThroughGroup==fc,
            "projection leaves the saved queue untouched");
        q.Completed=20;
        Check(Progress.Groups(q)[1].Done==0,"at the exact group boundary");
        q.Completed=28;
        Check(Progress.Groups(q)[2].Done==2,"partial ungrouped tail");
        q.Completed=30;
        Check(Progress.Groups(q).All(g=>g.Done==g.Count),"all groups complete");
        q.Items=[rows[0],rows[2],rows[1]];
        Check(Progress.Groups(q) is [{Label:kits},{Label:fc},{Label:kits,Start:12}],
            "non-adjacent equal labels stay separate");
        Check(Progress.Groups(new()).Length==0,"empty queue");
        Check(Progress.Groups(new(){Items=[rows[0] with{Quantity=int.MaxValue},rows[1]]}).Length==0,
            "corrupt totals do not wrap");

        WorkshopEstimate Clock(long left,string key="27/15",string kind="Artisan",ulong owner=7)=>
            new(owner,kind,key,left,DateTimeOffset.UnixEpoch);
        int[] counts=[2,10,3];
        Check(Progress.Artisan(27,counts,Clock(15),7) is (0L,15L),"new list");
        Check(Progress.Artisan(27,counts,Clock(4),7) is (11L,15L),"craft units across recipes");
        Check(Progress.Artisan(27,counts,Clock(0),7) is (15L,15L),"list complete");
        Check(Progress.Artisan(27,counts,null,7)==null,"no sample");
        Check(Progress.Artisan(27,counts,Clock(4,owner:8),7)==null,"another character");
        Check(Progress.Artisan(27,counts,Clock(4,owner:0),0)==null,"unknown character");
        Check(Progress.Artisan(27,counts,Clock(4,kind:"GBR"),7)==null,"another activity");
        Check(Progress.Artisan(27,counts,Clock(4,"28/15"),7)==null,"another list");
        Check(Progress.Artisan(27,counts,Clock(4,"27/16"),7)==null,"same ID but different craft count");
        Check(Progress.Artisan(0,counts,Clock(4,"0/15"),7)==null,"no active list");
        Check(Progress.Artisan(27,counts,Clock(-1),7)==null && Progress.Artisan(27,counts,Clock(16),7)==null,
            "out of range samples");
        Check(Progress.Artisan(27,[],Clock(0,"27/0"),7)==null &&
            Progress.Artisan(27,[0,15],Clock(1),7)==null,"empty or invalid recipe counts");
        Check(Progress.Artisan(27,[int.MaxValue,1],Clock(1),7)==null,"impossible expanded list length");
        Console.WriteLine($"PASS Big Split progress · {checks} checks");
    }
}
