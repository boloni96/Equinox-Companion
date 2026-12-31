using Use=EquinoxCompanion.WorkshopPurpose;

namespace EquinoxCompanion;

// A project is a physical copy. An identical part can have several destinations
// in one queue, so first classify copies, then subtract the completed prefix.
internal sealed class WorkshopPartPlan
{
    private readonly Dictionary<(uint Item,Use Purpose),int> pending=[];
    private readonly Dictionary<(uint Item,Use Purpose),int> completed=[];

    internal int Count(uint item,Use purpose)=>pending.GetValueOrDefault((item,purpose));
    internal int Finished(uint item,Use purpose)=>completed.GetValueOrDefault((item,purpose));

    // A scheduled normal upgrade will supply its own copy. Only the balance
    // is owed from stock. Never release an already completed upgrade.
    internal int UpgradeStockToProtect(uint item,int planned)=>
        Math.Max(Finished(item,Use.Upgrade),planned-Count(item,Use.Upgrade));

    // Completed registration parts remain reserved while their receipts are
    // in the queue. Unfinished kits must never lock up today's frame stock.
    internal int OutsideKits(uint item,int stock)=>Math.Max(0,stock-Finished(item,Use.Registration));

    internal int Loose(uint item,int stock,Use purpose)
    {
        int free=OutsideKits(item,stock)-Finished(item,Use.FrameOriginal);
        if(purpose!=Use.WeeklySpare)free-=Finished(item,Use.WeeklySpare);
        if(purpose!=Use.Upgrade)free-=Finished(item,Use.Upgrade);
        return Math.Max(0,free);
    }

    internal IEnumerable<(uint Item,int Count)> Projects(Use purpose)=>pending
        .Where(p=>p.Key.Purpose==Use.General || p.Key.Purpose==purpose)
        .GroupBy(p=>p.Key.Item).Select(g=>(g.Key,g.Sum(p=>p.Value)));

    internal Dictionary<uint,int> MissingKits(IEnumerable<SubmarineKits.Slot> slots)=>
        SubmarineKits.ToQueue(slots,Projects(Use.Registration),0);

    // .922 merged same-item originals, spares and upgrades into one row.
    // Only recover a receipt when its actual batch is still in the queue.
    // A cleared, edited or previously processed batch must not create copies.
    private static void RecoverBatches(WorkshopQueueSave queue,(uint Item,Use Purpose)[] parts)
    {
        int end=parts.Length;
        foreach(var batch in queue.UpgradeBatches.Reverse()){
            var entries=batch.Originals.Select(e=>(Entry:e,Purpose:Use.FrameOriginal))
                .Concat(batch.Spares.Select(e=>(Entry:e,Purpose:Use.WeeklySpare)))
                .Concat(batch.Upgrades.Select(e=>(Entry:e,Purpose:Use.Upgrade))).ToArray();
            if(entries.Length==0 || entries.Any(p=>p.Entry.Purpose!=Use.General) ||
                entries.Sum(p=>p.Entry.Quantity)>end)continue;
            var expected=entries.GroupBy(p=>p.Entry.ItemId).SelectMany(g=>g)
                .SelectMany(p=>Enumerable.Repeat((Item:p.Entry.ItemId,p.Purpose),p.Entry.Quantity)).ToArray();
            if(expected.Length==0)continue;
            for(int start=end-expected.Length;start>=0;start--){
                int i=0;
                while(i<expected.Length && parts[start+i]==(expected[i].Item,Use.General))i++;
                if(i!=expected.Length)continue;
                expected.CopyTo(parts,start);
                end=start;
                break;
            }
        }
    }

    internal static (uint Item,Use Purpose)[] Assignments(WorkshopQueueSave queue)
    {
        var parts=queue.Items.SelectMany(e=>Enumerable.Repeat((Item:e.ItemId,e.Purpose),e.Quantity)).ToArray();
        if(queue.UpgradeBatches.Length>0)RecoverBatches(queue,parts);
        return parts;
    }

    // Count copies, not compressed rows. Never jump over an intervening
    // group, even if a later block happens to have the same label.
    internal static int GroupLength(WorkshopQueueSave queue)=>GroupLength(queue.Items,queue.Completed);
    internal static int GroupLength(RetrievalEntry[] entries,int completed)
    {
        completed=Math.Max(0,completed);
        int left=0;
        string? group=null;
        foreach(var entry in entries)
        {
            if(completed>=entry.Quantity){completed-=entry.Quantity;continue;}
            string label=entry.WorkshopGroup??"";
            group??=label;
            if(label!=group)break;
            left+=entry.Quantity-completed;
            completed=0;
        }
        return left;
    }

    // Only the unfinished suffix is movable. Keep recipe metadata and
    // materialize old batch receipts before separating any merged copies.
    internal static bool Schedule(WorkshopQueueSave queue,Func<ushort,uint> item)
    {
        if(queue.PendingDeposit!=0 || queue.PendingCollection!=0 || queue.ReadyToCollect!=0 ||
            queue.FrameBases!=0 || queue.Completed<0 || queue.Items.Length==0)return false;
        var parts=Assignments(queue);
        if(!parts.Skip(queue.Completed).Any(p=>p.Purpose==Use.Registration)&&
            !queue.Items.Any(e=>!string.IsNullOrEmpty(e.WorkshopGroup)))return false;
        var modified=Enumerable.Range(21,20).Select(i=>item((ushort)i)).Where(i=>i!=0).ToHashSet();
        var copies=queue.Items.SelectMany(e=>Enumerable.Repeat(e,e.Quantity))
            .Select((e,i)=>e with{Quantity=1,Purpose=parts[i].Purpose}).ToArray();
        int Stage(RetrievalEntry e)=>e.Purpose==Use.Registration?0:
            queue.AutoFrames && modified.Contains(e.ItemId)?2:1;
        // Keep the selected outer order. Within each block, originals still
        // precede the modified projects that consume their frames.
        var ordered=copies.ToArray();
        for(int start=queue.Completed;start<copies.Length;){
            int end=start+1;
            while(end<copies.Length&&copies[end].WorkshopGroup==copies[start].WorkshopGroup)end++;
            var block=copies[start..end];
            if(!string.IsNullOrEmpty(block[0].WorkshopGroup)||block.Any(e=>e.Purpose==Use.Registration))
                block.OrderBy(Stage).ToArray().CopyTo(ordered,start);
            start=end;
        }
        if(ordered.SequenceEqual(copies))return false;
        var rows=new List<RetrievalEntry>();
        foreach(var entry in ordered){
            if(rows.Count>0 && (rows[^1] with{Quantity=1})==entry)
                rows[^1]=rows[^1] with{Quantity=rows[^1].Quantity+1};
            else rows.Add(entry);
        }
        queue.Items=rows.ToArray();
        return true;
    }

    internal static uint[] StorageTabs(int preference,Func<uint,int> access)=>
        Enumerable.Range(20000,5).Select(i=>(uint)i).Where(p=>access(p)==3)
            .OrderByDescending(p=>p==19999+Math.Clamp(preference,1,5)).ToArray();

    // Recorded locations are hints for the pickup, never extra bag stock.
    // A bound component can satisfy a local reservation on its own tab.
    internal sealed class PickupRecords
    {
        private readonly Dictionary<uint,List<string>> locations=[];
        private readonly Dictionary<uint,int> possible=[];

        private void Add(uint id,string label,int count)
        {
            if(!locations.TryGetValue(id,out var notes))locations[id]=notes=[];
            notes.Add(label);
            possible[id]=possible.GetValueOrDefault(id)+count;
        }

        internal void Chest(WeeklySparePlan.Pages pages,string fc,int? mask,int preference,
            Dictionary<uint,int> protect,DateTimeOffset now)
        {
            var kept=new Dictionary<uint,int>(protect);
            foreach(uint tab in StorageTabs(preference,_=>3)){
                var page=pages.Latest($"fc:{fc}:{tab}");
                if(page.Stacks==null)continue;
                int index=(int)tab-20000;
                string issue=!WeeklySparePlan.Fresh(page.At,now)?"old record":
                    mask==null?"check access":(mask.Value&(1<<index))==0?"no withdrawal access":"";
                foreach(var group in page.Stacks.Where(s=>!s.Hq).GroupBy(s=>s.ItemId)){
                    uint id=group.Key;
                    int total=group.Sum(s=>s.Quantity);
                    string label=$"FC tab {index+1} · {total} recorded";
                    if(issue.Length!=0){Add(id,label+" · "+issue,0);continue;}
                    int blocked=group.SelectMany(LocalStoragePolicy.Copies)
                        .Where(s=>s.Bound==true || s.Tradable==false).Sum(s=>s.Quantity);
                    int hold=Math.Min(total,kept.GetValueOrDefault(id));
                    if(hold>0){
                        kept[id]-=hold;
                        label+=$" · {hold} kept here";
                    }
                    if(blocked>0)label+=$" · {blocked} cannot be traded";
                    Add(id,label,Math.Max(0,total-Math.Max(hold,blocked)));
                }
            }
        }

        internal void Retainer(uint item,string holder,int count,bool recent)
        {
            if(count>0)Add(item,$"{holder} · {count} recorded"+(recent?"":" · check date"),recent?count:0);
        }

        internal int ToCheck(uint item,int needed)=>Math.Min(needed,possible.GetValueOrDefault(item));
        internal string Describe(uint item,int needed)
        {
            if(!locations.TryGetValue(item,out var records))return "No recorded storage location";
            int check=ToCheck(item,needed);
            return string.Join(" · ",records)+(check>0?$" · check {check} on pickup":"")+
                (needed>check?$" · {needed-check} without a confirmed source":"");
        }
    }

    // Inactive queues reserve collected parts until the owner clears their
    // receipts. Weekly spares already have character-wide FC reservations.
    internal static Dictionary<uint,int> InactiveReservations(IEnumerable<WorkshopQueueSave> saved,
        ulong owner,Func<ushort,uint> item)
    {
        var reserved=new Dictionary<uint,int>();
        Dictionary<uint,uint>? originals=null;
        HashSet<uint>? parts=null;
        foreach(var queue in saved){
            if(queue.Character!=owner || queue.Completed<=0 || queue.Items.Length==0)continue;
            originals??=Originals(item);
            parts??=originals.Keys.Concat(originals.Values).ToHashSet();
            foreach(var (key,count) in Read(queue,originals).completed){
                if(count<=0 || key.Purpose==Use.WeeklySpare || !parts.Contains(key.Item))continue;
                reserved[key.Item]=reserved.GetValueOrDefault(key.Item)+count;
            }
        }
        return reserved;
    }

    private static Dictionary<uint,uint> Originals(Func<ushort,uint> item)
    {
        var normalFor=new Dictionary<uint,uint>();
        for(ushort id=1;id<=20;id++){
            uint normal=item(id),modified=item((ushort)(id+20));
            if(normal!=0 && modified!=0)normalFor[modified]=normal;
        }
        return normalFor;
    }

    internal static WorkshopPartPlan Read(WorkshopQueueSave queue,Func<ushort,uint> item)=>
        queue.Items.Length==0?new():Read(queue,Originals(item));

    private static WorkshopPartPlan Read(WorkshopQueueSave queue,Dictionary<uint,uint> normalFor)
    {
        var result=new WorkshopPartPlan();
        var parts=Assignments(queue);
        int done=Math.Clamp(queue.Completed,0,parts.Length);
        // Before saved receipts, the upgrade planner put the normal originals
        // BEFORE their modified projects. Walk backwards so later kit additions
        // remain available. Never assume more originals than modified demand.
        var needed=new Dictionary<uint,int>();
        for(int i=parts.Length-1;i>=0;i--){
            var (id,purpose)=parts[i];
            if(i>=done && purpose==Use.General && normalFor.TryGetValue(id,out uint normal))
                needed[normal]=needed.GetValueOrDefault(normal)+1;
            if(purpose==Use.General && (needed.GetValueOrDefault(id)>0 ||
                i>=done && i-done<queue.FrameBases))purpose=Use.FrameOriginal;
            if(purpose==Use.FrameOriginal && needed.GetValueOrDefault(id)>0)needed[id]--;
            var counts=i>=done?result.pending:result.completed;
            counts[(id,purpose)]=counts.GetValueOrDefault((id,purpose))+1;
        }
        // Consumed originals do not reserve unrelated stock after the
        // corresponding modified work has left the queue.
        foreach(var (modified,normal) in normalFor){
            int open=result.Count(modified,Use.General)+result.Count(modified,Use.Upgrade);
            var key=(normal,Use.FrameOriginal);
            if(result.completed.TryGetValue(key,out int n))result.completed[key]=Math.Min(n,open);
        }
        return result;
    }
}
