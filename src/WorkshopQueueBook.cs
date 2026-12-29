namespace EquinoxCompanion;

// The active slot stays in its original location in the character's config.
// Swap entire records so progress, workshop binding and fit receipts stay together.
internal static class WorkshopQueueBook
{
    internal const int MaxName=60;

    internal static bool ReleaseDisabledDeposits(Configuration config)
    {
        if (config.WorkshopDepositParts) return false;
        bool changed = false;
        foreach (var queue in (config.WorkshopQueues ?? []).Concat(config.SavedWorkshopQueues ?? []))
            if (queue != null) changed |= WorkshopPolicy.ReleaseDisabledDeposit(queue, enabled:false);
        return changed;
    }

    internal static WorkshopQueueSave Active(Configuration c,ulong owner)
    {
        var selected=c.WorkshopQueues.FirstOrDefault(q=>q.Character==owner);
        if(selected!=null)return selected;
        selected=new(){Character=owner};
        c.WorkshopQueues.Add(selected);
        return selected;
    }

    internal static WorkshopQueueSave[] For(Configuration c,ulong owner)=>
        [Active(c,owner),..c.SavedWorkshopQueues.Where(q=>q.Character==owner)];

    internal static bool CanSwitch(WorkshopQueueSave q)=>
        q.ReadyToCollect==0 && q.PendingCollection==0 && q.PendingDeposit==0 && q.DepositInFlight==0;

    private static int Check(Configuration c,WorkshopQueueSave q)
    {
        int index=c.WorkshopQueues.FindIndex(x=>x.Character==q.Character);
        if(q.Character==0 || index<0 || c.WorkshopQueues[index]!=q)
            throw new InvalidOperationException("The selected queue has changed. Reopen the queue menu.");
        if(!CanSwitch(q))throw new InvalidOperationException("Finish collecting or storing the current part first.");
        return index;
    }

    private static string Validate(Configuration c,ulong owner,string value,WorkshopQueueSave? except=null)
    {
        var name=value.Trim();
        if(name.Length is 0 or >MaxName || name.Any(char.IsControl) || name.Contains("##"))
            throw new InvalidOperationException($"Enter a queue name of up to {MaxName} characters without ##.");
        if(For(c,owner).Any(q=>q!=except && string.Equals(q.Name,name,StringComparison.OrdinalIgnoreCase)))
            throw new InvalidOperationException("This character already has a queue with that name.");
        return name;
    }

    internal static void Rename(Configuration c,WorkshopQueueSave current,string name)
    {
        Check(c,current);
        current.Name=Validate(c,current.Character,name,current);
    }

    internal static void Select(Configuration c,WorkshopQueueSave current,WorkshopQueueSave next)
    {
        int slot=Check(c,current);
        if(next==current)return;
        int index=c.SavedWorkshopQueues.IndexOf(next);
        if(index<0 || next.Character!=current.Character || !CanSwitch(next))
            throw new InvalidOperationException("Choose another queue belonging to this character.");
        next.AutoFramesDisabled=current.AutoFramesDisabled;
        c.SavedWorkshopQueues[index]=current;
        c.WorkshopQueues[slot]=next;
    }

    // Only manually added rows can move. Older saved upgrade batches could
    // label their rows General, so recover the individual purposes first.
    internal static IEnumerable<(int Row,RetrievalEntry Entry)> Movable(WorkshopQueueSave q)
    {
        if(!CanSwitch(q) || q.FrameBases!=0)yield break;
        var parts=WorkshopPartPlan.Assignments(q);
        int start=0;
        for(int i=0;i<q.Items.Length;i++){
            var item=q.Items[i];
            int end=start+item.Quantity;
            int first=Math.Max(start,q.Completed);
            start=end;
            if(first>=end || item.Purpose!=WorkshopPurpose.General)continue;
            int j=first;
            while(j<end && parts[j].Purpose==WorkshopPurpose.General)j++;
            if(j==end)yield return (i,item with{Quantity=end-first});
        }
    }

    internal static WorkshopQueueSave Create(Configuration c,WorkshopQueueSave current,string name,int move=-1)
    {
        int slot=Check(c,current);
        var created=new WorkshopQueueSave{Character=current.Character,Name=Validate(c,current.Character,name),
            AutoFramesDisabled=current.AutoFramesDisabled};
        if(move!=-1){
            var chosen=Movable(current).FirstOrDefault(p=>p.Row==move).Entry;
            if(chosen==null)throw new InvalidOperationException("Choose an unfinished manual project.");
            created.Items=[chosen];
            WorkshopPolicy.EditRemaining(current,move,0);
        }
        c.SavedWorkshopQueues.Add(current);
        c.WorkshopQueues[slot]=created;
        return created;
    }

    internal static bool Empty(WorkshopQueueSave q)=>q.Items.Length==0 && q.Completed==0 &&
        q.FrameBases==0 && q.UpgradeBatches.Length==0 && CanSwitch(q);

    internal static WorkshopQueueSave Delete(Configuration c,WorkshopQueueSave current)
    {
        Check(c,current);
        if(!Empty(current))throw new InvalidOperationException("Clear this queue before removing it.");
        var next=c.SavedWorkshopQueues.FirstOrDefault(q=>q.Character==current.Character)
            ??throw new InvalidOperationException("Keep at least one queue for this character.");
        Select(c,current,next);
        c.SavedWorkshopQueues.Remove(current);
        return next;
    }
}
