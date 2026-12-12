namespace EquinoxCompanion;
internal readonly record struct BidTableLayout(float RowHeight, float HeaderAndScroll, float ResultsReserve)
{
    public static BidTableLayout Measure(float text, float frame, float padding, float scrollbar, float spacing)
    {
        var row = MathF.Ceiling(frame + 2 * padding);
        // Reserve the frozen header and the horizontal scrollbar even before ImGui knows the column widths.
        var overhead = MathF.Ceiling(text + 2 * padding) + MathF.Ceiling(scrollbar) + 2;
        // Leave room for the plot count, filter controls and two results.
        return new(row, overhead, text + 3 * spacing + 3 * row + scrollbar);
    }

    public float Height(int count, float available, bool history)
    {
        if (count <= 0) return 0;
        if (history) return Math.Max(HeaderAndScroll + RowHeight, available - 8);
        var fits = (int)MathF.Floor((available - ResultsReserve - HeaderAndScroll) / RowHeight);
        return HeaderAndScroll + RowHeight * Math.Clamp(fits, 1, Math.Min(count, 6));
    }
}

public static class BidHistoryPolicy
{
    // A fetched historical snapshot cannot override the current roster's result.
    // Unacknowledged local observations may confirm an unresolved record, but
    // an older "entered" record must never undo a confirmed server outcome.
    public static SharedHousingBid Prefer(SharedHousingBid existing,SharedHousingBid incoming,bool currentServer)
        =>currentServer||incoming.At>=existing.At&&existing.Status=="entered"?incoming:existing;
    public static string Key(SharedHousingBid b)=>$"{b.WorldId}|{b.District}|{b.Ward}|{b.Plot}|{b.Entry}|{b.CycleStart}";
}
