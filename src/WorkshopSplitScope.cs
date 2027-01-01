namespace EquinoxCompanion;

// The queue and its receipts stay in their original order. Only the purchase
// projection is filtered. Execution may end at a group, never jump over one.
internal sealed record WorkshopSplitScope(RetrievalEntry[] Parts,string[] Labels,bool Prefix,bool All)
{
    internal sealed record Block(string Label,int Start,int Count);
    internal string Through => !Prefix ? throw new InvalidOperationException("Only consecutive groups starting here can run.")
        : All ? "" : Labels[^1];
    // A shopping selection need not limit production. An ungrouped tail
    // still requires a hard stop after the last real group.
    internal string RunEnd(bool stop,string lastGrouped="")=>
        stop || !Prefix ? Through : lastGrouped;
    internal string Summary => All ? "All remaining" : Labels.Length switch
    {
        1 => Labels[0],
        2 => Labels[0]+" + "+Labels[1],
        _ => Prefix ? "Through "+Labels[^1] : $"{Labels.Length} selected groups"
    };

    // WorkshopWindow.Remaining already expands compressed quantities and
    // excludes the completed prefix. Frames may change the number of copies.
    internal static Block[] Blocks(RetrievalEntry[] remaining)
    {
        var blocks=new List<Block>();
        var seen=new HashSet<string>(StringComparer.Ordinal);
        for(int i=0;i<remaining.Length;)
        {
            string label=remaining[i].WorkshopGroup;
            // Manual projects can be appended to a grouped queue. Keep them
            // outside the picker and require an explicit stop before them.
            if(i>0 && string.IsNullOrWhiteSpace(label) &&
                remaining.Skip(i).All(e=>string.IsNullOrWhiteSpace(e.WorkshopGroup)))break;
            if(string.IsNullOrWhiteSpace(label) || !seen.Add(label))
                throw new InvalidOperationException("Keep ungrouped projects separate and check for repeated batch names.");
            int end=i+1;
            while(end<remaining.Length && remaining[end].WorkshopGroup==label)end++;
            blocks.Add(new(label,i,end-i));
            i=end;
        }
        if(blocks.Count==0)throw new InvalidOperationException("No unfinished groups.");
        return blocks.ToArray();
    }

    internal static WorkshopSplitScope Run(RetrievalEntry[] remaining,string through)
    {
        var groups=Blocks(remaining);
        int end=string.IsNullOrEmpty(through)?groups.Length-1:Array.FindIndex(groups,g=>g.Label==through);
        if(end<0)throw new InvalidOperationException("The selected end group is no longer pending. Choose batches again.");
        int count=groups[end].Start+groups[end].Count;
        if(string.IsNullOrEmpty(through) && count!=remaining.Length)
            throw new InvalidOperationException("Choose batches to stop before the ungrouped projects.");
        return new(remaining[..count],groups.Take(end+1).Select(g=>g.Label).ToArray(),true,count==remaining.Length);
    }

    internal static WorkshopSplitScope Pick(RetrievalEntry[] remaining,IReadOnlySet<string> selected)
    {
        var groups=Blocks(remaining);
        var chosen=groups.Where(g=>selected.Contains(g.Label)).ToArray();
        if(chosen.Length==0 || chosen.Length!=selected.Count)
            throw new InvalidOperationException("Select at least one current group.");
        bool prefix=chosen[^1]==groups[chosen.Length-1];
        return new(chosen.SelectMany(g=>remaining.Skip(g.Start).Take(g.Count)).ToArray(),
            chosen.Select(g=>g.Label).ToArray(),prefix,chosen.Sum(g=>g.Count)==remaining.Length);
    }

    internal WorkshopSupply[][] Supplies(IReadOnlyDictionary<uint,WorkshopProject> projects,
        WorkshopPhase? phase,string currentGroup)=>
        WorkshopLivePolicy.Supplies(Parts,Parts.Length,projects,Labels[0]==currentGroup?phase:null);

    internal static bool Reached(string current,string next,string through)=>
        !string.IsNullOrEmpty(through) && current==through && current!=next;
}
