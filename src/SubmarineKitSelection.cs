using K=EquinoxCompanion.SubmarineKits;

namespace EquinoxCompanion;

// Each checkmark belongs to one open slot. Filtering is reversible, but
// only visible, actionable rows contribute to a queue or delivery review.
internal sealed class SubmarineKitSelection
{
    internal string Search="";
    internal int Number,Availability;
    internal readonly HashSet<(string Fc,int Number)> Checked=[];

    internal void ResetFilters(){Search="";Number=Availability=0;}
    internal bool Matches(string company,string? holder,string? members)
    {
        string term=Search.Trim();
        return term.Length==0 || company.Contains(term,StringComparison.OrdinalIgnoreCase) ||
            holder?.Contains(term,StringComparison.OrdinalIgnoreCase)==true ||
            members?.Contains(term,StringComparison.OrdinalIgnoreCase)==true;
    }

    internal bool Shows(K.Slot slot,bool unavailable,string? members)
    {
        if(Number!=0 && slot.Number!=Number || !Matches(slot.Company,slot.Holder?.Label,members))return false;
        return Availability switch{
            1=>!unavailable && !slot.Supplied,
            2=>slot.Known && slot.Missing.Length>0,
            3=>slot.Known && slot.Missing.Length==0 && slot.CreditsMissing>0,
            4=>!slot.Known && !unavailable,
            5=>slot.Supplied,
            6=>unavailable,
            _=>true
        };
    }

    internal void Only(IEnumerable<K.Slot> available)
    {
        Checked.Clear();
        foreach(var s in available)Checked.Add((s.Fc,s.Number));
    }

    internal K.Slot[] Selected(IEnumerable<K.Slot> available)=>available
        .Where(s=>Checked.Contains((s.Fc,s.Number))).DistinctBy(s=>(s.Fc,s.Number)).ToArray();

    // Keep the complete slot list for bag reservations, and recompute the
    // exclusions on every refresh so new unlocks never join an existing draft.
    internal static void UpdateExclusions(HashSet<(string Fc,int Number)> excluded,
        IEnumerable<K.Slot> slots,IReadOnlySet<(string Fc,int Number)> allowed)
    {
        excluded.Clear();
        foreach(var s in slots)
            if(!allowed.Contains((s.Fc,s.Number)))excluded.Add((s.Fc,s.Number));
    }

    // Two FCs can be short exactly the same parts. Comparing totals alone
    // would allow a changed recipient or replacement slot to pass unnoticed.
    internal static bool Same(K.Slot[] reviewed,K.Slot[] current)
    {
        if(reviewed.Length!=current.Length)return false;
        var lookup=current.ToDictionary(s=>(s.Fc,s.Number));
        return reviewed.All(a=>lookup.TryGetValue((a.Fc,a.Number),out var b) &&
            a.Holder?.Owner==b.Holder?.Owner && a.Known==b.Known && a.Upgrade==b.Upgrade &&
            a.Donor?.Name==b.Donor?.Name && a.CreditsMissing==b.CreditsMissing &&
            a.Missing.SequenceEqual(b.Missing) && (a.FromChest?.Count??0)==(b.FromChest?.Count??0) &&
            (a.FromChest==null || a.FromChest.All(p=>b.FromChest?.GetValueOrDefault(p.Key)==p.Value)));
    }
}
