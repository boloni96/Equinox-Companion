using Dalamud.Bindings.ImGui;
using System.Numerics;

namespace EquinoxCompanion;

public sealed partial class Plugin
{
    private sealed record SplitShoppingSnapshot(WorkshopQueueSave Queue,RetrievalEntry[] Source,
        int Done,int Quality,DateTimeOffset At,WorkshopSplitPurchases Plan,int InventoryRevision);
    private SplitShoppingSnapshot? splitShopping;

    private object? SplitShoppingReport()
    {
        if(splitShopping is not {} last || !Player.IsLoaded || last.Queue.Character!=Player.ContentId ||
            !ReferenceEquals(last.Queue.Items,last.Source) || last.Done!=last.Queue.Completed ||
            last.Queue.MaterialBufferPercent!=last.Plan.Buffer ||
            !config.WorkshopQueues.Any(q=>ReferenceEquals(q,last.Queue)))return null;
        bool inventoryChanged=last.InventoryRevision!=Volatile.Read(ref workshopInventoryRevision);
        return new{queue=last.Queue.Name,observed=last.At,inventoryChanged,completed=last.Done,quality=last.Quality,
            last.Plan.Scope,last.Plan.Groups,last.Plan.AllGroups,last.Plan.ShoppingOnly,last.Plan.IncludeGatherables,
            note=inventoryChanged?"Inventory changed after this preview. Recheck shopping before buying. GC orders use live bags.":
                 "Recorded stock. Required excludes optional reserve.",
            last.Plan.Projects,last.Plan.Buffer,last.Plan.CompleteStock,last.Plan.BlockingTypes,
            last.Plan.RequiredUnits,last.Plan.Lines};
    }

    // Used on explicit review and before new work, never on every UI frame.
    private WorkshopSplitPurchases ReadSplitPurchases(WorkshopQueueSave q,int quality,IReadOnlySet<string>? selected=null,
        bool currentOnly=false,bool includeGatherables=false,bool shoppingOnly=false)
    {
        if(!Player.IsLoaded || Player.ContentId!=q.Character || retrievalCatalog==null ||
            !ReferenceEquals(q,WorkshopSaved()) || !FleetBagsLoaded() || StorageOperationsPending())
            throw new InvalidOperationException("Wait for the original crafter, inventory and workshop recipes.");
        var phase=ReadWorkshopPhase();
        var window=WorkshopBatchPolicy.Window(q,WeeklyItem,phase);
        var scope=selected==null?WorkshopSplitScope.Run(window.Remaining,currentOnly?window.Remaining[0].WorkshopGroup:q.SplitThroughGroup):
            WorkshopSplitScope.Pick(window.Remaining,selected);
        var supplies=scope.Supplies(retrievalCatalog.Projects,phase,window.Remaining[0].WorkshopGroup);
        RefreshRetrievalStock();
        var stock=ReadWorkshopMaterialStock(false).Stock;
        var high=new Dictionary<uint,int>();
        var bags=RetrievalBagTotals(high);
        var amounts=WorkshopBatchPolicy.Prepare(supplies.SelectMany(s=>s),quality,bags,high,
            stock,RetrievalRecipes(),retrievalStockComplete);
        return ProjectSplitPurchases(q,scope,quality,amounts,includeGatherables,shoppingOnly);
    }

    private WorkshopSplitPurchases ProjectSplitPurchases(WorkshopQueueSave q,WorkshopSplitScope scope,int quality,WorkshopAmounts amounts,
        bool includeGatherables=false,bool shoppingOnly=false)
    {
        // Buy all is local to the picker. The production gate, gathering
        // fallback and seal orders keep their ordinary purchase projection.
        var plan=WorkshopSplitPurchases.Build(scope.Parts.Length,amounts,q.MaterialBufferPercent,
            retrievalStockComplete,WorkshopGatherCheck(GatherBuddyLoaded()),includeGatherables) with{
                Groups=scope.Labels,Scope=scope.Summary,AllGroups=scope.All,ShoppingOnly=shoppingOnly || !scope.Prefix};
        var now=DateTimeOffset.UtcNow;
        if(workshopHelp is {} help && help.Owner==q.Character && help.Quality==quality &&
            help.Issue.Length==0 && help.Fresh(now) && CanShareWorkshopHelp() &&
            help.Signature==WorkshopHelpPlan.Key(q))
            plan=plan.WithHelpers(help);
        splitShopping=new(q,q.Items,q.Completed,quality,now,plan,Volatile.Read(ref workshopInventoryRevision));
        return plan;
    }

    private bool OpenSplitShopping(WorkshopQueueSave q,WorkshopSplitPurchases plan)
    {
        if(plan.Lines.Length==0)
        {
            workshopStatus=plan.Scope+(plan.IncludeGatherables?" · all materials covered.":" · non-gatherable materials covered.")+
                (plan.CompleteStock?"":" Check incomplete retainer records.");
            return false;
        }
        var shopping=plan.Shopping;
        if(shopping.Length==0)
        {
            workshopStatus="Collect helper materials and verify pending GC purchases, then recheck Big Split.";
            return false;
        }
        bool loads=plan.IncludeGatherables && plan.MultipleCrystalLoads(RetrievalBagTotals());
        OpenGcShopping(GcMaterialSplit.ShoppingPages(shopping),plan.ShoppingTitle(q.Name));
        workshopStatus=SplitPurchaseStatus(plan)+" · Where Is Cheap · recheck after shopping";
        if(loads)
        {
            const string warning="Some crystals or shards exceed current bag space. Buy in loads up to the 9,999 limit.";
            workshopStatus+=" · "+warning;
            PrintEquinox(warning);
        }
        return true;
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
        if(open)ChooseSplitGroups(q);
        RecordTravelPrompt("Big Split waiting for purchases",new{q.Name,q.Completed,plan.Projects,plan.Groups,
            plan.BlockingTypes,plan.RequiredUnits,plan.CompleteStock});
        return false;
    }

    private void DrawSplitPurchases(WorkshopQueueSave q,WorkshopSplitPurchases plan,float width,bool busy)
    {
        ImGui.TextWrapped($"{plan.Scope} · {plan.Projects} projects · {SplitPurchaseStatus(plan)}");
        WorkshopInfoHover("Selected groups share one stock count. Includes bags, recorded retainers and FC chest. "+
            "Bring purchases and helper stock to this crafter, then refresh or run again. Only required shortages block work.");
        ImGui.BeginDisabled(busy || !ReferenceEquals(q.Items,splitPreviewSource));
        if(ImGui.Button("Where Is Cheap · choose batches…",new Vector2(width,0)))
        {
            try{ChooseSplitGroups(q);ImGui.CloseCurrentPopup();}
            catch(Exception ex){splitNotice=ex.Message;}
        }
        ImGui.EndDisabled();
        WorkshopInfoHover("Pick the next groups for shopping and automation, or shop ahead for individual FCs.");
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
    }
}
