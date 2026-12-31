using Dalamud.Bindings.ImGui;

namespace EquinoxCompanion;

public sealed partial class Plugin
{
    // One entry per FC prevents repeated reviews, both shifts or multiple
    // selected submarines from multiplying a delivery. Keep unrelated FCs.
    private void ProtectWeeklySpares(SpareReview review)
    {
        var orders=config.OutboundVoyageSpares.GetValueOrDefault(review.Owner)??[];
        foreach(var row in review.Rows!){
            var input=row.Input;
            if(input.Hold.Length!=0 || row.Current.Blocked || row.Next.Blocked)continue;
            string fc=input.Fleet.Id;
            bool selected=review.Checked.GetValueOrDefault(fc)==input.Stamp;
            if(row.Need.Length!=0 && !selected)continue;
            uint[] requested=selected?row.Need:[];
            var held=BagSpares(row).Union(ChestSpares(row)).Where(id=>id<=20).Select(WeeklyItem)
                .Union(requested).Where(id=>id!=0).ToArray();
            if(!row.Verified)held=held.Union(config.LocalVoyageSpares.GetValueOrDefault(fc)??[]).ToArray();
            config.LocalVoyageSpares[fc]=held;
            if(requested.Length!=0 && input.Member?.Character.ContentId!=review.Owner.ToString())orders[fc]=requested;
            else if(row.Verified)orders.Remove(fc);
        }
        if(orders.Count>0)config.OutboundVoyageSpares[review.Owner]=orders;
        else config.OutboundVoyageSpares.Remove(review.Owner);
        SaveConfiguration();
    }

    private FrameReserve FrameSpareReserve(string fc,ulong owner,bool automaticBatch=false,bool dispatch=false)
    {
        var shipments=config.OutboundVoyageSpares.GetValueOrDefault(owner);
        var outbound=(shipments?.Values.SelectMany(v=>v)??Enumerable.Empty<uint>())
            .GroupBy(id=>id).ToDictionary(g=>g.Key,g=>g.Count());
        HashSet<uint> local=[];
        if(Handoff(fc) is {Weekly:true,ShareParts:true}){
            local.UnionWith(config.LocalVoyageSpares.GetValueOrDefault(fc)??[]);
            local.UnionWith((config.MissingVoyageSpares.GetValueOrDefault(fc)??[]).Select(WeeklyItem));
            // An unshipped copy for another operator in this same FC only
            // needs one reservation in the carrier's bags.
            if(shipments?.GetValueOrDefault(fc) is {} same)local.ExceptWith(same);
        }
        foreach(var (part,count) in WorkshopPartPlan.InactiveReservations(config.SavedWorkshopQueues,owner,WeeklyItem))
            outbound[part]=outbound.GetValueOrDefault(part)+count;
        var reserve=new FrameReserve(local,outbound);
        if(!dispatch && owner==Player.ContentId && fc==FrameCompany().ToString())
            foreach(var (item,n) in WorkshopHomeReserve(fc))
                reserve.Home[item]=n;
        var queue=config.WorkshopQueues.FirstOrDefault(q=>q.Character==owner);
        if(queue==null)return reserve;
        var plan=WorkshopPartPlan.Read(queue,WeeklyItem);
        if(queue.Completed>0){
            foreach(var id in SubmarineKits.Items){
                int kits=plan.Finished(id,WorkshopPurpose.Registration);
                if(kits>0)outbound[id]=outbound.GetValueOrDefault(id)+kits;
            }
        }
        if(!dispatch && queue.UpgradeBatches.Length>0 && WorkshopPolicy.Next(queue)!=null){
            // The automatic run will also craft pending, explicitly assigned
            // upgrades. A standalone exchange does not make that commitment.
            var changes=WeeklySparePlan.Changes(WeeklySparePlan.Latest(queue.UpgradeBatches));
            foreach(var group in changes.Where(id=>id<=20).GroupBy(WeeklyItem)){
                int count=automaticBatch?plan.UpgradeStockToProtect(group.Key,group.Count()):group.Count();
                if(count>0)outbound[group.Key]=outbound.GetValueOrDefault(group.Key)+count;
            }
        }
        return reserve;
    }

    private void DrawFrameProtection(WorkshopQueueSave q)
    {
        if(!Player.IsLoaded || q.Character!=Player.ContentId)return;
        string fc=FrameCompany().ToString();
        var orders=config.OutboundVoyageSpares.GetValueOrDefault(q.Character);
        var local=config.LocalVoyageSpares.GetValueOrDefault(fc);
        if(orders?.Count is not >0 && local?.Length is not >0)return;
        if(!ImGui.TreeNode($"Protected swap parts · {local?.Length??0} local · {orders?.Values.Sum(v=>v.Length)??0} for delivery"))return;
        ImGui.TextWrapped("Both frame tools keep these parts. Refresh protection after delivery or release completed orders here. One bound copy of each original stays protected.");
        string Names(uint[] ids)=>string.Join(", ",ids.Select(id=>SearchItemName(id)));
        if(local is {Length:>0}){
            ImGui.TextWrapped("This FC · "+Names(local));
            if(ImGui.SmallButton("Release local reservation")){
                config.LocalVoyageSpares.Remove(fc);SaveConfiguration();
            }
        }
        var index=GetFleetView()?.Index;
        if(orders!=null)foreach(var (company,ids) in orders.ToArray()){
            string title=index?.Direct.GetValueOrDefault(company)?.FcName??
                index?.CompanyCaches.GetValueOrDefault(company)?.FcName??company;
            ImGui.TextWrapped(title+" · "+Names(ids));
            if(ImGui.SmallButton("Release after delivery##"+company)){
                orders.Remove(company);SaveConfiguration();
            }
        }
        ImGui.TreePop();
    }
}
