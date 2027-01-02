namespace EquinoxCompanion;

// Read the saved order directly, including completed and ungrouped projects.
// A compressed row can straddle the completion point. Only the counts split.
internal static class WorkshopSplitProgress
{
    internal sealed record Group(string Label,int Start,int Count,int Done,RetrievalEntry[] Parts);

    internal static Group[] Groups(WorkshopQueueSave q)
    {
        var rows=q.Items;
        if(rows is not {Length:>0})return [];
        static string Label(RetrievalEntry row)=>string.IsNullOrWhiteSpace(row.WorkshopGroup)?"":row.WorkshopGroup;
        var groups=new List<Group>();
        int completed=Math.Max(0,q.Completed),start=0;
        for(int i=0;i<rows.Length;)
        {
            int first=i,count=0;
            string label=Label(rows[i]);
            do
            {
                int units=rows[i++].Quantity;
                if(units<=0 || units>int.MaxValue-start-count)return [];
                count+=units;
            }while(i<rows.Length && Label(rows[i])==label);
            groups.Add(new(label,start,count,Math.Clamp(completed-start,0,count),rows[first..i]));
            start+=count;
        }
        return groups.ToArray();
    }

    internal sealed record GroupReading(long Left,double? ActiveSeconds);

    // Later loads can have completely different sizes. Only the active
    // list's remaining count changes between plans, including after rejoin.
    internal static GroupReading? GroupTime(int listId,int[] counts,WorkshopEstimate? clock,ulong owner,int? later)
    {
        if(later is not >=0 || clock==null || clock.Pause.Length!=0 ||
            Artisan(listId,counts,clock,owner) is not {} current || current.Total+later.Value>int.MaxValue)return null;
        long left=clock.Left+later.Value;
        double? seconds=left==0?0:clock.PerHour is double pace && pace>0?left*3600d/pace:null;
        return new(left,seconds);
    }

    // ArtisanProgress samples the expanded craft list as "ID/Count". The
    // current recipe index alone cannot tell how many crafts have finished.
    internal static (long Done,long Total)? Artisan(int listId,int[] counts,WorkshopEstimate? clock,ulong owner)
    {
        if(owner==0 || listId<=0 || clock==null || clock.Owner!=owner || clock.Kind!="Artisan" ||
            counts is not {Length:>0} || counts.Any(n=>n<=0))return null;
        long total=counts.Sum(n=>(long)n);
        if(total>int.MaxValue || clock.Key!=listId+"/"+total || clock.Left<0 || clock.Left>total)return null;
        return (total-clock.Left,total);
    }
}
