namespace EquinoxCompanion;

internal sealed record WorkshopCapacitySnapshot(ChestStack[] Bags,ChestStack[] Retainers,ChestStack[] Chest,
    int KnownRetainers,int TotalRetainers,int KnownTabs,int UsableTabs,string[] Warnings);

internal sealed record WorkshopCapacityAdvice(string Label,string Detail);

internal static class WorkshopCapacityPolicy
{
    internal static int Empty(ChestStack[] slots)=>slots.Count(s=>s.Item==0 && !CrystalStorage.IsContainer(s.Container));
    private static Dictionary<(uint,bool),int> Room(ChestStack[] slots)=>
        slots.Where(s=>s.Item!=0 && !CrystalStorage.IsItem(s.Item) && s.CanDeposit)
            .GroupBy(s=>(s.Item,s.Hq)).ToDictionary(g=>g.Key,g=>g.Sum(s=>Math.Max(0,s.Limit-s.Quantity)));

    // Peak space is a conservative estimate. A withdrawal may release a
    // stack later. Never use that space to approve an earlier transfer.
    internal static int Extra(ChestStack[] slots,IEnumerable<(uint Id,bool Hq,int Quantity)> items,Func<uint,int> limit)
    {
        var room=Room(slots);
        return items.Where(i=>i.Quantity>0 && !CrystalStorage.IsItem(i.Id))
            .GroupBy(i=>(i.Id,i.Hq)).Sum(g=>WorkshopBulkPolicy.NewSlots(g.Sum(i=>i.Quantity),
                room.GetValueOrDefault(g.Key),Math.Max(1,limit(g.Key.Id))));
    }

    internal static int Staging(ChestStack[] slots,WorkshopAmounts full,Func<uint,int> limit)
    {
        var room=Room(slots);
        int count=0;
        foreach(var row in full.Plan.Rows.Where(r=>r.CraftQuantity>0 && !CrystalStorage.IsItem(r.ItemId))){
            int size=Math.Max(1,limit(row.ItemId)),made=row.CraftQuantity;
            int n=room.GetValueOrDefault((row.ItemId,false)),h=room.GetValueOrDefault((row.ItemId,true));
            int extra=WorkshopBulkPolicy.NewSlots(made,Math.Min(n,h),size);
            if(made>=n+h+2)extra=Math.Max(extra,2+(made-n-h-2)/size);
            count=checked(count+extra);
        }
        return count;
    }

    internal static WorkshopCapacityAdvice Recommend(WorkshopCapacitySnapshot stock,WorkshopAmounts full,
        WorkshopSpace space,RetrievalEntry[] parts,Func<uint,int> limit,bool deposit,bool grouped,bool canSplit,int percent)
    {
        var bags=stock.Bags;
        int ret=Empty(stock.Retainers),chest=Empty(stock.Chest);
        int finished=Extra(stock.Chest,parts.Select(p=>(p.ItemId,false,p.Quantity)),limit);
        var sets=full.Qualities.SelectMany(p=>p.Value.Select(high=>(Id:p.Key.Item,High:high,Count:p.Key.Set)))
            .GroupBy(s=>(s.Id,s.High)).Select(g=>(g.Key.Id,g.Key.High,
                Math.Max(0,g.Sum(s=>s.Count)-bags.Where(b=>b.Item==g.Key.Id&&b.Hq==g.Key.High).Sum(s=>s.Quantity))));
        int turn=Extra(bags,sets,limit);
        var raw=WorkshopGatherList.WithBuffer(full.Plan,percent).Missing;
        int gathered=Extra(stock.Retainers,raw.SelectMany(e=>{
            int high=Math.Min(e.Quantity,full.MissingHq.GetValueOrDefault(e.ItemId));
            return new[]{(e.ItemId,true,high),(e.ItemId,false,e.Quantity-high)};
        }),limit);
        int stage=Staging(stock.Retainers,full,limit);
        bool partialRet=stock.KnownRetainers<stock.TotalRetainers;
        bool partialFc=stock.KnownTabs<stock.UsableTabs;
        bool chestShort=deposit && finished>chest;
        bool bagShort=space.Slots>space.Free || turn+space.FinishedSlots+space.ReserveSlots>space.Free;
        var details=new List<string>{
            $"{parts.Sum(e=>e.Quantity)} projects · {percent}% material buffer · NQ and HQ separated",
            $"Bags · {space.Slots} slots needed / {space.Free} free",
            $"Withdraw {space.WithdrawSlots} · missing {space.MissingSlots} · crafts {space.CraftSlots} · finished {space.FinishedSlots} · reserve {space.ReserveSlots}",
            $"Turn-ins alone · {turn} additional bag slots for complete sets",
            $"Retainers · {stock.KnownRetainers}/{stock.TotalRetainers} checked · {ret} known free slots",
            $"If stored together · raw shortages {gathered} slots · crafted materials up to {stage} slots",
            deposit?$"FC chest · {stock.KnownTabs}/{stock.UsableTabs} tabs checked · {finished} slots for parts / {chest} known free":
                "FC chest storage off · finished parts remain in bags.",
        };
        bool crystal=false;
        foreach(var row in full.Plan.Rows.Where(r=>CrystalStorage.IsItem(r.ItemId))){
            int missing=raw.FirstOrDefault(e=>e.ItemId==row.ItemId)?.Quantity??0;
            int bag=CrystalStorage.Room(row.ItemId,bags),stored=CrystalStorage.Room(row.ItemId,stock.Retainers);
            bool split=row.Required>9999 || missing>bag;
            crystal|=split;
            details.Add($"{row.Name} · need {row.Required:N0} · short {missing:N0} · room {bag:N0} in bags + {stored:N0} on retainers"+
                (split?" · split":""));
        }
        bool needSplit=bagShort || crystal || space.Crystal!="" || chestShort;
        if(grouped)details.Add("Showing the current group. Continue its saved split order.");
        if(crystal || space.Crystal!="")details.Add("Each crystal type is limited to 9,999 in bags. Gather and use smaller loads.");
        if(chestShort)details.Add(partialFc?"Refresh the remaining FC tabs before relying on space.":"Make room or deliver finished parts between groups.");
        if(stage>ret || gathered>ret)details.Add("Avoid storing the entire plan. Smaller groups reduce retainer space needs.");
        if(!canSplit && !grouped && needSplit)details.Add("This queue cannot be regrouped now. Plan smaller regular batches.");
        if(partialRet)details.Add("Retainer records incomplete. Refresh before gathering to avoid duplicate work.");
        if(deposit && partialFc)details.Add("Some unlocked tabs are unverified or inaccessible.");
        details.AddRange(stock.Warnings);
        details.Add("Estimates include partial stacks, intermediates and optional reserves. Transfers recheck actual space.");
        string mode=grouped || canSplit&&needSplit?"Run Big Split Batches":"Run Regular Batches";
        bool unknown=partialRet || deposit&&partialFc || stock.Warnings.Length!=0;
        string caution=chestShort?" · check FC chest":unknown?" · partial records":
            (grouped || canSplit&&needSplit) && stage>ret?" · check retainers":"";
        return new("Recommended · "+mode+caution,string.Join("\n",details));
    }
}
