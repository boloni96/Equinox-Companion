using Dalamud.Bindings.ImGui;
using System.Numerics;

namespace EquinoxCompanion;
public sealed partial class Plugin
{
    private WorkshopArtisanBatch? workshopArtisanBatch;
    private int? workshopBatchThrough;
    private ulong workshopBatchOwner;
    private int workshopBatchStart,workshopBatchReserve=2;
    private string workshopBatchMessage="";
    private bool workshopBatchAutoFrames;

    private WorkshopArtisanBatch ReadWorkshopBatch(int max)
    {
        if(!Player.IsLoaded || retrievalCatalog==null)throw new InvalidOperationException("Wait for your character and the recipe list.");
        if(WorkshopUiBusy || VentureBusy)throw new InvalidOperationException("Finish the active workshop or transfer first.");
        var q=WorkshopSaved();
        var phase=ReadWorkshopPhase();
        var window=WorkshopBatchPolicy.Window(q,WeeklyItem,phase);
        var supplies=window.Remaining.Take(Math.Min(max,window.Length)).Select((part,i)=>{
            if(!retrievalCatalog.Projects.TryGetValue(part.ItemId,out var project))
                throw new InvalidOperationException("Missing workshop recipe · "+part.Name);
            return i==0 && phase!=null?
                phase.Rows.Concat(project.Phases.Skip(phase.Phase+1).SelectMany(x=>x)).ToArray():
                project.Phases.SelectMany(x=>x).ToArray();
        }).ToArray();
        RefreshRetrievalStock();
        var slots=FrameBags();
        if(slots.Length!=140 || slots.Any(s=>s.Container>3))throw new InvalidOperationException("Wait for all four inventory bags.");
        var hq=new Dictionary<uint,int>();
        var bags=RetrievalBagTotals(hq);
        var stock=retrievalStock.Select(s=>new WorkshopBulkStock(s.Item,s.Quantity,s.Hq,false))
            .Concat(WorkshopRecordedChest(0,requireReady:true).Select(s=>new WorkshopBulkStock(s.Item,s.Quantity,s.Hq,true))).ToArray();
        var recipes=RetrievalRecipes();
        var sizes=new Dictionary<uint,int>();
        int Size(uint id)
        {
            if(!sizes.TryGetValue(id,out int size))sizes[id]=size=OrganizerStackLimit(id);
            return size;
        }
        WorkshopAmounts Prepare(int n)=>WorkshopBatchPolicy.Prepare(supplies.Take(n).SelectMany(x=>x),
            workshopWithdrawQuality,bags,hq,stock,recipes,retrievalStockComplete);
        WorkshopSpace Space(WorkshopAmounts a,int n)=>WorkshopBatchPolicy.Space(a,slots,stock,Size,
            config.WorkshopDepositParts && q.FrameBases==0?1:n,workshopBatchReserve);
        return WorkshopBatchPolicy.Fit(window,max,Prepare,Space);
    }

    private void PlanWorkshopBatch()
    {
        workshopArtisanBatch=null;
        workshopBatchMessage="";
        try
        {
            workshopArtisanBatch=ReadWorkshopBatch(int.MaxValue);
            workshopBatchOwner=Player.ContentId;
            workshopBatchStart=WorkshopSaved().Completed;
            workshopBatchAutoFrames=WorkshopSaved().AutoFrames;
        }
        catch(Exception ex){workshopBatchMessage=ex.Message;}
    }

    private void RunWorkshopBatch(string action)
    {
        try
        {
            if(workshopArtisanBatch is not {} selected || Player.ContentId!=workshopBatchOwner ||
                WorkshopSaved().Completed!=workshopBatchStart || WorkshopSaved().AutoFrames!=workshopBatchAutoFrames)
                throw new InvalidOperationException("Character, queue or frame settings changed. Refresh the batch.");
            if(ActiveSynthesis() || ArtisanInstalled() && ReadArtisan().Task!=ArtisanTask.None)
                throw new InvalidOperationException("Wait for Artisan to finish or pause the list before changing materials.");
            var b=ReadWorkshopBatch(selected.Count);
            if(!b.Window.Remaining.SequenceEqual(selected.Window.Remaining) || b.Count!=selected.Count || !b.Space.Fits)
                throw new InvalidOperationException("Projects or bag capacity changed. Refresh the batch.");
            workshopArtisanBatch=b;
            var a=b.Materials;
            switch(action)
            {
                case "withdraw":
                    BeginWorkshopPreparationWithdrawal(true,true,a);
                    workshopBatchMessage=workshopStatus;
                    return;
                case "copy":
                    if(a.Plan.Steps.Length==0)throw new InvalidOperationException("No recipes left to craft for this batch.");
                    bool skip=workshopArtisanSkipsStock;
                    var steps=skip?CraftingPreparation.ArtisanTargets(a.Plan):a.Plan.Steps;
                    string name=$"Workshop {workshopBatchStart+1}–{workshopBatchStart+b.Count} · {b.Window.Label}";
                    ImGui.SetClipboardText(RetainerRetrieval.ExportArtisan(name,steps,skipIfEnough:skip));
                    workshopBatchMessage=$"Copied {steps.Length} recipes for {b.Count} projects. "+
                        (skip?"Use stock skipping up to the list amount. Withdraw allocated items first.":"Use exact counts with stock skipping off.");
                    break;
                case "turn":
                    if(!b.Ready(workshopBatchAutoFrames))
                        throw new InvalidOperationException("Some turn-ins are missing. Refresh after crafting or gathering.");
                    if(a.Plan.Withdraw.Length!=0 && !config.WorkshopWithdrawAndDeliver && !workshopBatchAutoFrames)
                        throw new InvalidOperationException("Withdraw this batch or enable Withdraw + turn in first.");
                    StartWorkshop(true,batchCount:b.Count);
                    workshopBatchMessage=workshopStatus;
                    break;
            }
        }
        catch(Exception ex){workshopBatchMessage=ex.Message;}
    }

    private void DrawWorkshopBatchButton()
    {
        ImGui.BeginDisabled(WorkshopUiBusy || VentureBusy);
        if(ImGui.Button("Plan next Artisan batch…",new Vector2(-1,0)))
        {
            PlanWorkshopBatch();
            ImGui.OpenPopup("Artisan batches");
        }
        ImGui.EndDisabled();
        ImGui.SetNextWindowSizeConstraints(new(335,0),new(600,620));
        if(!ImGui.BeginPopup("Artisan batches"))return;
        bool busy=WorkshopUiBusy || VentureBusy;
        if(workshopBatchOwner!=Player.ContentId)workshopArtisanBatch=null;
        if(ImGui.SmallButton("Close"))ImGui.CloseCurrentPopup();
        ImGui.SameLine();
        ImGui.BeginDisabled(busy);
        if(ImGui.SmallButton("Refresh batch"))PlanWorkshopBatch();
        ImGui.SameLine();
        ImGui.SetNextItemWidth(100);
        if(ImGui.InputInt("Extra free slots",ref workshopBatchReserve))
        {
            workshopBatchReserve=Math.Clamp(workshopBatchReserve,0,30);
            PlanWorkshopBatch();
        }
        ImGui.EndDisabled();
        if(workshopArtisanBatch is {} b)
        {
            var q=WorkshopSaved();
            var window=b.Window;
            var plan=b.Materials.Plan;
            var space=b.Space;
            int Count(WorkshopChapter c)=>window.Stages.Count(x=>x==c);
            if(window.Stages.Any(x=>x!=WorkshopChapter.Other))
                ImGui.TextWrapped($"Remaining · {Count(WorkshopChapter.Registration)} new sub parts · {Count(WorkshopChapter.Originals)} normal · {Count(WorkshopChapter.Modified)} modified");
            ImGui.Separator();
            ImGui.TextUnformatted(window.Label);
            ImGui.TextWrapped($"Projects {workshopBatchStart+1}–{workshopBatchStart+b.Count} · {b.Count} of {window.Length} in this stage");
            foreach(var row in window.Remaining.Take(b.Count).GroupBy(p=>p.ItemId))
                DrawItemLine(row.Key,$"{row.Count()} × {row.First().Name}");
            ImGui.TextWrapped($"Est. {space.Slots} slots incl. reserve · {space.Free} free · {plan.Steps.Sum(s=>(long)s.Crafts):N0} missing crafts");
            if(!space.Fits)ImGui.TextWrapped(space.Crystal!=""?space.Crystal:
                $"Free {space.Slots-space.Free} more bag slots for one project, or reduce the reserve.");
            if(!retrievalStockComplete)ImGui.TextWrapped("Incomplete retainer records. Refresh stock to avoid extra crafts.");
            if(b.Frames>0)ImGui.TextWrapped($"{b.Frames} frames missing · "+(q.AutoFrames?
                "Automatic frames checks originals before modified parts.":"Enable Automatic frames or provide the frames first."));
            if(plan.Missing.Length>0 && ImGui.TreeNode($"Missing materials ({plan.Missing.Length})"))
            {
                foreach(var item in plan.Missing)DrawItemLine(item.ItemId,$"{item.Quantity:N0} × {item.Name}");
                ImGui.TreePop();
            }
            if(plan.Steps.Length>0 && ImGui.TreeNode($"Artisan recipes ({plan.Steps.Length})"))
            {
                foreach(var s in plan.Steps)DrawItemLine(s.ItemId,$"{s.Crafts:N0} × {s.Name} → {s.Crafts*s.Yield:N0}");
                ImGui.TreePop();
            }
            ImGui.BeginDisabled(busy || !space.Fits || q.Completed!=workshopBatchStart);
            ImGui.Checkbox("Artisan skips owned stock",ref workshopArtisanSkipsStock);
            if(ImGui.Button("Withdraw batch",new Vector2(-1,0)))RunWorkshopBatch("withdraw");
            ImGui.BeginDisabled(plan.Steps.Length==0);
            if(ImGui.Button("Copy Artisan batch",new Vector2(-1,0)))RunWorkshopBatch("copy");
            ImGui.EndDisabled();
            if(ImGui.Button($"Turn in this batch ({b.Count})",new Vector2(-1,0)))RunWorkshopBatch("turn");
            ImGui.EndDisabled();
            ImGui.TextWrapped("Only missing crafts are exported. Refresh after crafting. Batch turn-in stops at the last selected project.");
        }
        if(busy)ImGui.TextWrapped(workshopStatus);
        else if(workshopBatchMessage!="")ImGui.TextWrapped(workshopBatchMessage);
        ImGui.EndPopup();
    }
}
