using Dalamud.Bindings.ImGui;
using System.Numerics;

namespace EquinoxCompanion;

public sealed partial class Plugin
{
    private sealed record SplitShoppingSnapshot(WorkshopQueueSave Queue,RetrievalEntry[] Source,
        int Done,int Quality,DateTimeOffset At,WorkshopSplitPurchases Plan);
    private SplitShoppingSnapshot? splitShopping;

    private object? SplitShoppingReport()
    {
        if(splitShopping is not {} last || !Player.IsLoaded || last.Queue.Character!=Player.ContentId ||
            !ReferenceEquals(last.Queue.Items,last.Source) || last.Done!=last.Queue.Completed ||
            last.Queue.MaterialBufferPercent!=last.Plan.Buffer ||
            !config.WorkshopQueues.Any(q=>ReferenceEquals(q,last.Queue)))return null;
        return new{queue=last.Queue.Name,observed=last.At,completed=last.Done,quality=last.Quality,
            scope="All remaining split projects, recorded stock. Required excludes optional reserve.",
            last.Plan.Projects,last.Plan.Buffer,last.Plan.CompleteStock,last.Plan.BlockingTypes,
            last.Plan.RequiredUnits,last.Plan.Lines};
    }

    // Used on explicit review and before new work, never on every UI frame.
    private WorkshopSplitPurchases ReadSplitPurchases(WorkshopQueueSave q,int quality)
    {
        if(!Player.IsLoaded || Player.ContentId!=q.Character || retrievalCatalog==null ||
            !ReferenceEquals(q,WorkshopSaved()) || !FleetBagsLoaded() || StorageOperationsPending())
            throw new InvalidOperationException("Wait for the original crafter, inventory and workshop recipes.");
        var phase=ReadWorkshopPhase();
        var window=WorkshopBatchPolicy.Window(q,WeeklyItem,phase);
        var supplies=WorkshopLivePolicy.Supplies(window.Remaining,window.Remaining.Length,retrievalCatalog.Projects,phase);
        RefreshRetrievalStock();
        var stock=ReadWorkshopMaterialStock(false).Stock;
        var high=new Dictionary<uint,int>();
        var bags=RetrievalBagTotals(high);
        var amounts=WorkshopBatchPolicy.Prepare(supplies.SelectMany(s=>s),quality,bags,high,
            stock,RetrievalRecipes(),retrievalStockComplete);
        return ProjectSplitPurchases(q,window.Remaining.Length,quality,amounts);
    }

    private WorkshopSplitPurchases ProjectSplitPurchases(WorkshopQueueSave q,int count,int quality,WorkshopAmounts amounts)
    {
        var plan=WorkshopSplitPurchases.Build(count,amounts,q.MaterialBufferPercent,
            retrievalStockComplete,WorkshopGatherCheck(GatherBuddyLoaded()));
        var now=DateTimeOffset.UtcNow;
        if(workshopHelp is {} help && help.Owner==q.Character && help.Quality==quality &&
            help.Issue.Length==0 && help.Fresh(now) && CanShareWorkshopHelp() &&
            help.Signature==WorkshopHelpPlan.Key(q))
            plan=plan.WithHelpers(help);
        splitShopping=new(q,q.Items,q.Completed,quality,now,plan);
        return plan;
    }

    private void OpenSplitShopping(WorkshopQueueSave q,WorkshopSplitPurchases plan)
    {
        if(plan.Lines.Length==0)
        {
            workshopStatus="All remaining groups · non-gatherable materials covered.";
            return;
        }
        var shopping=plan.Shopping;
        if(shopping.Length==0)
        {
            workshopStatus="Collect helper materials and verify pending GC purchases, then recheck Big Split.";
            return;
        }
        string title="Big Split · "+new string(q.Name.Where(c=>!char.IsControl(c)).Take(54).ToArray()).Replace("##"," ").Trim();
        OpenGcShopping(GcMaterialSplit.ShoppingPages(shopping),title);
        workshopStatus=SplitPurchaseStatus(plan)+" · Where Is Cheap · recheck after shopping";
    }

    private static string SplitPurchaseStatus(WorkshopSplitPurchases plan)=>
        (plan.BlockingTypes==0?"Required purchases covered":$"Buy or collect · {plan.BlockingTypes} types · {plan.RequiredUnits:N0} needed")+
        (plan.Lines.Any(x=>x.Incoming>0)?" · check helpers":"")+
        (!plan.CompleteStock?" · partial retainer records":"")+
        (plan.Lines.Any(x=>x.Hq>0)?" · check HQ quantities":"");

    private bool SplitStockReady(WorkshopQueueSave q,WorkshopSplitPurchases plan,bool open)
    {
        if(plan.BlockingTypes==0)return true;
        workshopStatus=SplitPurchaseStatus(plan)+" · check Big Split shopping";
        if(open)OpenSplitShopping(q,plan);
        RecordTravelPrompt("Big Split waiting for purchases",new{q.Name,q.Completed,plan.Projects,
            plan.BlockingTypes,plan.RequiredUnits,plan.CompleteStock});
        return false;
    }

    private void DrawSplitPurchases(WorkshopQueueSave q,WorkshopSplitPurchases plan,float width,bool busy)
    {
        ImGui.TextWrapped($"{SplitPurchaseStatus(plan)} · {plan.Projects} projects");
        WorkshopInfoHover("All remaining groups share one stock count. Includes bags, recorded retainers and FC chest. "+
            "Bring purchases and helper stock to this crafter, then refresh or run again. Only required shortages block work.");
        if(plan.Lines.Length==0)return;
        if(ImGui.TreeNode($"Shopping details · {plan.Buffer}% buffer"))
        {
            foreach(var row in plan.Lines)
            {
                var note=row.WithBuffer>row.Required?$" · +{row.WithBuffer-row.Required:N0} buffer":"";
                if(row.Incoming>0)note+=$" · {row.Incoming:N0} helpers / pending · buy {row.Buy:N0}";
                if(row.Hq>0)note+=$" · {row.Hq:N0} must be HQ";
                DrawItemLine(row.Item,$"{row.Required:N0} × {row.Name}{note}");
                int price=VentureMaterialPolicy.UnitSeals(row.Item);
                if(ImGui.IsItemHovered() && price>0)
                    ImGui.SetTooltip($"GC exchange · {price:N0} seals each for NQ · check rank and stock");
            }
            ImGui.TreePop();
        }
        if(!plan.CompleteStock)ImGui.TextWrapped("Refresh missing retainer records before buying extras.");
        ImGui.BeginDisabled(busy || !ReferenceEquals(q.Items,splitPreviewSource));
        if(ImGui.Button("Where Is Cheap · all groups",new Vector2(width,0)))
        {
            try
            {
                var fresh=ReadSplitPurchases(q,q.BatchCheckpoint?.Quality??workshopWithdrawQuality);
                OpenSplitShopping(q,fresh);
                ImGui.CloseCurrentPopup();
            }
            catch(Exception ex){splitNotice=ex.Message;}
        }
        ImGui.EndDisabled();
        WorkshopInfoHover("Recheck stock and open the remaining shopping list with your buffer. Verify HQ needs before buying. No gil is spent automatically.");
    }
}
