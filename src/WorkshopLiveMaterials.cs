using Dalamud.Bindings.ImGui;
using Dalamud.Game.ClientState.Conditions;

namespace EquinoxCompanion;

public sealed partial class Plugin
{
    // The live view belongs to a single cycle. Never publish its allocations
    // to the withdrawal, delivery or Artisan controllers.
    private sealed class WorkshopLiveView(int listNumber)
    {
        internal readonly int ListNumber=listNumber;
        internal DateTimeOffset ReadAt,StockAt,ChestSignal;
        internal int Revision,Count,Filter=-1;
        internal RetrieverStock[]? Retainers;
        internal WorkshopBatchPolicy.StockTotals Stock=new([]);
        internal WorkshopSourceLabels? Sources;
        internal PreparationPlan? Plan;
        internal PreparationRow[] Rows=[];
        internal string Summary="",Notes="",Error="";
    }

    private bool workshopLiveQueue;
    private int workshopLiveFilter;

    // Keep the exact stock snapshot used for the calculation. Only format
    // the hovered material, and reuse its label until this snapshot changes.
    private sealed class WorkshopSourceLabels(RetrieverStock[] retainers,
        (uint Page,int Quantity,bool Hq,uint Item)[] chest)
    {
        private readonly Dictionary<uint,string> labels=[];
        internal string For(uint item)
        {
            if(labels.TryGetValue(item,out var text))return text;
            var locations=retainers.Where(s=>s.Item==item)
                .Select(s=>$"Retainer {s.Holder}: {s.Quantity} {(s.Hq?"HQ":"NQ")}")
                .Concat(chest.Where(s=>s.Item==item)
                    .Select(s=>$"FC chest {(s.Page==22001?"crystals":"tab "+(s.Page-19999))}: {s.Quantity} {(s.Hq?"HQ":"NQ")}"));
            return labels[item]=string.Join("\n",locations.DefaultIfEmpty("No recorded storage location"));
        }
    }

    private (WorkshopBulkStock[] Stock,WorkshopSourceLabels? Sources) ReadWorkshopMaterialStock(bool includeSources=true)
    {
        using var timing=TimeStage("Workshop: material stock");
        var chest=WorkshopRecordedChest(0,requireReady:true);
        var stock=new WorkshopBulkStock[retrievalStock.Length+chest.Length];
        int index=0;
        foreach(var s in retrievalStock)stock[index++]=new(s.Item,s.Quantity,s.Hq,false);
        foreach(var s in chest)stock[index++]=new(s.Item,s.Quantity,s.Hq,true);
        return (stock,includeSources?new WorkshopSourceLabels(retrievalStock,chest):null);
    }

    private void UpdateLiveWorkshopMaterials(WorkshopCycle cycle,WorkshopLiveView view,int count)
    {
        var now=DateTimeOffset.UtcNow;
        int revision=Volatile.Read(ref workshopInventoryRevision);
        bool storageChanged=view.Retainers!=retrievalStock || view.ChestSignal!=workshopChestRefreshDue;
        if(view.Count==count && !WorkshopLivePolicy.Refresh(now,view.ReadAt,
            storageChanged || view.Revision!=revision || view.Error.Length>0))return;
        view.ReadAt=now;
        view.Revision=revision;
        view.Count=count;
        try
        {
            using var timing=TimeStage("Organizer: live workshop materials");
            if(!FleetBagsLoaded() || retrievalCatalog==null)
                throw new InvalidOperationException("Waiting for bags and recipes to load.");
            if(storageChanged || now-view.StockAt>=TimeSpan.FromSeconds(30))
            {
                var (stock,sources)=ReadWorkshopMaterialStock();
                view.Stock=new(stock);
                view.Sources=sources;
                view.Retainers=retrievalStock;
                view.ChestSignal=workshopChestRefreshDue;
                view.StockAt=now;
            }
            var supplies=WorkshopLivePolicy.Supplies(cycle.Remaining,count,retrievalCatalog.Projects,ReadWorkshopPhase());
            var hq=new Dictionary<uint,int>();
            var bags=RetrievalBagTotals(hq);
            var amounts=WorkshopBatchPolicy.PrepareIndexed(supplies.SelectMany(s=>s),cycle.Quality,bags,hq,
                view.Stock,RetrievalRecipes(),retrievalStockComplete);
            var plan=amounts.Plan;
            view.Plan=plan;
            view.Filter=-1;
            long crafts=plan.Steps.Sum(s=>(long)s.Crafts);
            view.Summary=$"{crafts:N0} craft{(crafts==1?"":"s")} left · {plan.Steps.Length} recipe{(plan.Steps.Length==1?"":"s")} · "+
                $"{plan.Missing.Length} missing material{(plan.Missing.Length==1?"":"s")}";
            if(cycle.Automatic && plan.Missing.Any(e=>WorkshopFrames.IsFrame(e.ItemId)))
                view.Summary+=" · includes frames";
            view.Notes=string.Join('\n',amounts.Notes);
            view.Error="";
        }
        catch(Exception ex)
        {
            view.Plan=null;
            view.Error=ex.Message;
        }
    }

    private void DrawLiveWorkshopMaterials(WorkshopQueueSave q,WorkshopCycle cycle)
    {
        if(!Player.IsLoaded || cycle.Character!=Player.ContentId || !ReferenceEquals(cycle.Queue,q) ||
            cycle.Start!=q.Completed || cycle.World!=Player.CurrentWorld.RowId || cycle.World!=Player.HomeWorld.RowId ||
            cycle.Company!=0 && cycle.Company!=FrameCompany() || retrievalPreviewOwner!=cycle.Character ||
            Conditions[ConditionFlag.BetweenAreas] || Conditions[ConditionFlag.BetweenAreas51] || Conditions[ConditionFlag.LoggingOut])
        {
            cycle.LiveView=null;
            ImGui.TextWrapped("Live materials will resume on the original crafting character and home world.");
            return;
        }
        if(ImGui.RadioButton($"Current batch · {cycle.Start+1}–{cycle.End}",!workshopLiveQueue))workshopLiveQueue=false;
        SameLineIfFits(ButtonWidth("Remaining queue · 999   "));
        if(ImGui.RadioButton($"Remaining queue · {cycle.Remaining.Length}",workshopLiveQueue))workshopLiveQueue=true;
        if(cycle.LiveView==null || cycle.LiveView.ListNumber!=cycle.Lists)cycle.LiveView=new(cycle.Lists);
        var view=cycle.LiveView;
        UpdateLiveWorkshopMaterials(cycle,view,workshopLiveQueue?cycle.Remaining.Length:cycle.Count);
        if(view.Plan is not {} plan)
        {
            ImGui.TextWrapped(view.Error);
            return;
        }

        ImGui.TextUnformatted(view.Summary);
        if(ImGui.IsItemHovered())ImGui.SetTooltip("Estimated from current bags and recorded retainer and FC chest stock. Craft counts include subcrafts. Missing counts distinct materials left to source. Automatic frame exchanges happen at turn-in.");
        if(!retrievalStockComplete)ImGui.TextWrapped("Incomplete retainer records · some shortages may be covered.");
        if(view.Notes.Length>0 && ImGui.CollapsingHeader("Quality notes"))ImGui.TextWrapped(view.Notes);
        ImGui.SetNextItemWidth(-1);
        ImGui.Combo("##LiveWorkshopFilter",ref workshopLiveFilter,
            "To craft or missing\0Missing only\0To craft only\0All materials\0Turn-ins only\0Ingredients only\0");
        if(view.Filter!=workshopLiveFilter)
        {
            view.Filter=workshopLiveFilter;
            view.Rows=plan.Rows.Where(r=>WorkshopLivePolicy.Show(r,view.Filter)).ToArray();
        }
        if(view.Rows.Length==0)
        {
            ImGui.TextWrapped(view.Filter switch{
                0=>"All materials covered by bags or recorded storage.",
                1=>"No material shortages in this selection.",
                2=>"No crafts left in this selection.",
                _=>"No materials match this filter."
            });
            return;
        }
        DrawWorkshopMaterialRows(view.Rows,view.Sources,live:true);
    }
}
