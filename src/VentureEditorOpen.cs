namespace EquinoxCompanion;

internal enum EditorOpenAction { Wait, Retry, Keep }

// Only for opening the sale editor, before any listing can be submitted.
// The caller verifies the same item, slot, owner, retainer and sale list.
internal sealed class VentureEditorOpen
{
    private const string Rejection="You cannot put this item up for sale";
    private DateTimeOffset? opened,rejected;
    private bool retried,kept;

    internal void Start(DateTimeOffset now)
    {
        opened=now;
        rejected=null;
        retried=kept=false;
    }

    internal void Reject(string message,DateTimeOffset now)
    {
        if(opened is not {} start || now<start || kept || rejected!=null)return;
        // Chat and the error toast can both report the same failed attempt.
        var text=message.Trim();
        if(text.Equals(Rejection,StringComparison.OrdinalIgnoreCase) ||
            text.Equals(Rejection+".",StringComparison.OrdinalIgnoreCase))rejected=now;
    }

    internal EditorOpenAction Check(DateTimeOffset now,bool editorPresent,bool unchanged)
    {
        if(editorPresent || !unchanged || opened is not {} start)return EditorOpenAction.Wait;
        if(kept)return EditorOpenAction.Keep;
        if(rejected is {} at ? now-at<TimeSpan.FromSeconds(2) : now-start<TimeSpan.FromSeconds(6))
            return EditorOpenAction.Wait;
        if(retried)
        {
            kept=true;
            return EditorOpenAction.Keep;
        }
        retried=true;
        opened=now;
        rejected=null;
        return EditorOpenAction.Retry;
    }
}
