using P=EquinoxCompanion.SubmarineProgression;
using Use=EquinoxCompanion.WorkshopPurpose;

namespace EquinoxCompanion;

// Reorder existing projects only. A receipt describes the intended refits,
// not the whereabouts of parts that were already owned when it was written.
internal static class WorkshopGroupedPlan
{
    internal sealed record Group(string Label,int Start,int End,string Fc,int Kits);
    internal sealed record Plan(RetrievalEntry[] Items,Group[] Groups,string[] Warnings);

    private static string Clean(string value)=>
        string.Join(" ",new string(value.Select(c=>c=='#' || char.IsControl(c)?' ':c).ToArray())
            .Split((char[]?)null,StringSplitOptions.RemoveEmptyEntries));

    private static RetrievalEntry[] Copies(RetrievalEntry[] rows)
    {
        if(rows.Any(e=>e.Quantity is <1 or >999 || e.ItemId==0) || rows.Sum(e=>(long)e.Quantity)>999)
            throw new InvalidOperationException("Check the project quantities before grouping.");
        return rows.SelectMany(e=>Enumerable.Repeat(e with{Quantity=1,WorkshopGroup=""},e.Quantity)).ToArray();
    }

    private static bool SameCopies(IEnumerable<RetrievalEntry> a,IEnumerable<RetrievalEntry> b)
    {
        var counts=a.GroupBy(e=>e).ToDictionary(g=>g.Key,g=>g.Count());
        foreach(var entry in b)
            if(!counts.ContainsKey(entry) || --counts[entry]<0)return false;
        return counts.Values.All(n=>n==0);
    }

    internal static Plan Build(WorkshopQueueSave q,Func<ushort,uint> item,int kits=10)
    {
        if(kits<1)throw new InvalidOperationException("Choose at least one registration per group.");
        if(q.Completed!=0 || q.FrameBases!=0 || q.BatchCheckpoint!=null || !WorkshopQueueBook.CanSwitch(q))
            throw new InvalidOperationException("Grouping requires an unstarted queue without pending transfers or a saved batch.");
        var source=Copies(q.Items);
        if(source.Length==0 || source.Any(e=>e.Purpose==Use.General))
            throw new InvalidOperationException("Group only saved registration and upgrade projects. Keep manual projects separate.");
        var receipts=q.UpgradeBatches;
        var planned=receipts.SelectMany(b=>b.Originals.Concat(b.Spares).Concat(b.Upgrades)).ToArray();
        if(!SameCopies(source.Where(e=>e.Purpose!=Use.Registration),Copies(planned)))
            throw new InvalidOperationException("The upgrade projects differ from their saved receipts. Review the queue before grouping.");

        var output=new List<RetrievalEntry>();
        var groups=new List<Group>();
        var warnings=new List<string>();
        void Emit(string label,string fc,int count,IEnumerable<RetrievalEntry> projects)
        {
            int start=output.Count;
            output.AddRange(projects.Select(e=>e with{WorkshopGroup=label}));
            if(output.Count>start)groups.Add(new(label,start,output.Count,fc,count));
        }

        // Original registration records contain part totals only. Keep bridge
        // order and never represent a partial set as a complete registration.
        var registration=source.Where(e=>e.Purpose==Use.Registration).ToArray();
        if(registration.Length!=0){
            var slots=new[]{item(3),item(4),item(1),item(2),item(6)};
            if(slots.Contains(0u) || slots.Distinct().Count()!=5 || registration.Any(e=>!slots.Contains(e.ItemId)))
                throw new InvalidOperationException("Check the Shark and Unkiu registration components.");
            var pools=Enumerable.Range(0,4).Select(i=>new Queue<RetrievalEntry>(
                registration.Where(e=>e.ItemId==slots[i] || i==3 && e.ItemId==slots[4]))).ToArray();
            int total=pools.Min(p=>p.Count);
            for(int done=0;done<total;){
                int count=Math.Min(kits,total-done);
                var complete=Enumerable.Range(0,count).SelectMany(_=>pools.Select(p=>p.Dequeue()));
                Emit($"Kits {done+1}–{done+count}","",count,complete);
                done+=count;
            }
            int extra=registration.Length-total*4;
            if(extra>0){
                warnings.Add($"{extra} registration parts do not form complete kits. Verify the remaining slots and existing stock.");
                Emit("Registration · partial sets","",0,pools.SelectMany(p=>p));
            }
        }

        var seen=new HashSet<string>();
        int missing=0,frames=0,number=0;
        foreach(var batch in receipts){
            if(batch.Fits.Length==0 || batch.Fits.Any(f=>!P.HasCompany(f.Fc) || f.Slot is <0 or >3 ||
                f.Registration==0 || !SubmarineExchange.Valid(f.Fitted) || !SubmarineExchange.Valid(f.Target)) ||
                batch.Fits.DistinctBy(f=>(f.Fc,f.Slot)).Count()!=batch.Fits.Length ||
                batch.Originals.Any(e=>e.Purpose!=Use.FrameOriginal) ||
                batch.Spares.Any(e=>e.Purpose!=Use.WeeklySpare) || batch.Upgrades.Any(e=>e.Purpose!=Use.Upgrade))
                throw new InvalidOperationException("Check the registered builds and project purposes on this upgrade receipt.");
            var fits=batch.Fits.ToLookup(f=>f.Fc);
            var order=batch.Companies.Select(c=>c.Fc).ToArray();
            if(order.Distinct().Count()!=order.Length || order.Any(fc=>!fits.Contains(fc)))
                throw new InvalidOperationException("The saved companies do not match the upgrade builds.");
            var pending=Copies(batch.Originals.Concat(batch.Spares).Concat(batch.Upgrades).ToArray()).ToList();
            bool Take(uint id,Use purpose,List<RetrievalEntry> destination)
            {
                if(id==0)throw new InvalidOperationException("Refresh the workshop component catalog before grouping.");
                int index=pending.FindIndex(e=>e.ItemId==id && e.Purpose==purpose);
                if(index<0)return false;
                destination.Add(pending[index]);
                pending.RemoveAt(index);
                return true;
            }
            foreach(var fc in order.Union(fits.Select(g=>g.Key))){
                if(!seen.Add(fc))throw new InvalidOperationException("Review repeated FC upgrade receipts before grouping.");
                var company=batch.Companies.FirstOrDefault(c=>c.Fc==fc);
                string name=Clean(company?.Company??"");
                string label=$"FC {++number} · "+(name.Length==0?Clean(fc):name);
                var normal=new List<RetrievalEntry>();
                var modified=new List<RetrievalEntry>();
                int shortage=0;
                if(company is {Included:true})
                    foreach(var id in company.Need.Distinct())Take(id,Use.WeeklySpare,normal);
                foreach(var id in WeeklySparePlan.DeliveryChanges(fits[fc].ToArray(),true)){
                    if(!Take(item(id),Use.Upgrade,id>20?modified:normal)){shortage++;continue;}
                    if(id>20 && !Take(item((ushort)(id-20)),Use.FrameOriginal,normal))frames++;
                }
                if(shortage>0){
                    missing+=shortage;
                    warnings.Add($"{label} · {shortage} upgrade "+(shortage==1?"part requires":"parts require")+
                        " existing stock or a transfer.");
                }
                Emit(label,fc,0,normal.Concat(modified));
            }
            if(pending.Count!=0)
                throw new InvalidOperationException("Some queued upgrades, spare parts or frame originals have no matching FC demand.");
        }
        if(missing>0)warnings.Insert(0,$"{missing} upgrade "+(missing==1?"part":"parts")+
            " outside this queue. Verify stock and FC allocations before fitting.");
        if(frames>0)warnings.Add($"{frames} modified "+(frames==1?"project needs":"projects need")+
            " existing frames or originals. Check frame stock before running.");
        if(!SameCopies(source,output.Select(e=>e with{WorkshopGroup=""})))
            throw new InvalidOperationException("The grouped projects do not match the original queue.");
        return new(output.ToArray(),groups.ToArray(),warnings.ToArray());
    }
}
