using Dalamud.Bindings.ImGui;

namespace EquinoxCompanion;

public sealed partial class Plugin
{
    private PreparationPlan? gcPlan;
    private string gcMaterialsKey="",gcPlanError="";
    private long gcMaterialsRefresh;
    private int gcMaterialsView;
    private bool gcCountChest,gcQuickSynthesis,gcFinalOnly,gcWithdrawing;

    private PreparationPlan RefreshGcPlan(Dictionary<uint,int> targets,out WorkshopBulkStock[] stock)
    {
        if(retrievalCatalog==null){LoadRetrievalCatalog();throw new InvalidOperationException("Loading recipes…");}
        if(!Player.IsLoaded || !VentureInventorySettled() || VentureSpace()<0)
            throw new InvalidOperationException("Waiting for inventory.");
        RefreshRetrievalStock();
        stock=gcCountChest?ReadWorkshopMaterialStock().Stock:
            retrievalStock.Select(s=>new WorkshopBulkStock(s.Item,s.Quantity,s.Hq,false)).ToArray();
        var stored=stock.GroupBy(s=>s.Item).ToDictionary(g=>g.Key,g=>g.Sum(s=>s.Quantity));
        var outputs=targets.Select(k=>new RetrievalEntry(k.Key,SearchItemName(k.Key),k.Value)).ToArray();
        IReadOnlyDictionary<uint,RetrievalRecipe[]> recipes=gcFinalOnly?new Dictionary<uint,RetrievalRecipe[]>():RetrievalRecipes();
        return CraftingPreparation.Build(outputs,recipes,RetrievalBagTotals(),stored,retrievalStockComplete);
    }

    private void RunGcMaterialAction(string action,Dictionary<uint,int> targets)
    {
        if(!Player.IsLoaded || Player.ContentId!=gcRequestsOwner || gcNextReset!=GcPanelDay() ||
            gcNextReset!=GcRequestPolicy.NextReset(DateTimeOffset.UtcNow.ToUnixTimeSeconds()))
            throw new InvalidOperationException("Character or GC day changed. Review your lists.");
        var plan=RefreshGcPlan(targets,out var stock);
        gcPlan=plan;
        var title="GC requests · "+DateTimeOffset.FromUnixTimeSeconds(gcNextReset).ToString("dd MMM");
        if(action=="withdraw")
        {
            if(WorkshopUiBusy || FrameConflict() || ArtisanWorkActive || GcRequestTurnInBusy || !config.EnableRetriever ||
                artisanPause!=null || ActiveSynthesis() || ArtisanInstalled() && ReadArtisan().Task!=ArtisanTask.None ||
                VisibleFollowAddon("GrandCompanySupplyList"))
                throw new InvalidOperationException("Finish active work and close the officer window before withdrawing.");
            if(Player.CurrentWorld.RowId!=Player.HomeWorld.RowId)
                throw new InvalidOperationException("Return to your home world to withdraw materials.");
            if(plan.Withdraw.Length==0)throw new InvalidOperationException("No recorded items to withdraw.");
            StartMaterialWithdrawal([],[],false,plan.Withdraw,stock,true);
            gcWithdrawing=true;
            gcRequestsMessage="";
        }
        else if(action=="copy")
        {
            if(plan.Steps.Length==0)throw new InvalidOperationException("No remaining crafts.");
            ImGui.SetClipboardText(RetainerRetrieval.ExportArtisan(title,plan.Steps,skipIfEnough:false,quick:gcQuickSynthesis));
            gcRequestsMessage=$"Copied {plan.Steps.Length} recipes for Artisan, including subcrafts.";
        }
        else if(action=="craft")
        {
            if(plan.Withdraw.Length!=0 || plan.Missing.Length!=0 || WorkshopUiBusy || FrameConflict() || GcRequestTurnInBusy ||
                artisanPause!=null || ArtisanWorkActive || VisibleFollowAddon("GrandCompanySupplyList") || ActiveSynthesis())
                throw new InvalidOperationException("Bring all ingredients into your bags and finish active work first.");
            int id=StartWorkshopArtisanList(title,plan.Steps,gcQuickSynthesis,out _);
            gcRequestsMessage=$"Started Artisan list {id} · {plan.Steps.Length} recipes.";
        }
        else if(action=="gather")
        {
            bool loaded=GatherBuddyLoaded();
            var retainers=WorkshopGatherRetainers(loaded,out var verified);
            var list=WorkshopGatherList.Build(plan.Missing,true,WorkshopGatherCheck(loaded),
                id=>new(WorkshopGatherBagCount(id),retainers?.Invoke(id)??0));
            ImGui.SetClipboardText(list.ClipboardText(title,"Equinox Companion · GC supply and provisioning"));
            gcRequestsMessage=$"Copied {list.Materials.Length} materials for GatherBuddy · {list.Skipped.Length} skipped."+
                (verified?"":" Check GBR's retainer stock setting.");
        }
        else
        {
            var missing=plan.Missing;
            if(action=="buy-other")
            {
                var canGather=WorkshopGatherCheck(GatherBuddyLoaded());
                missing=missing.Where(m=>!canGather(m.ItemId)).ToArray();
                title+=" · Non-gatherable";
            }
            if(missing.Length==0)throw new InvalidOperationException("No missing items in this selection.");
            OpenMarketShoppingRequirements(missing.Select(m=>new MarketShoppingRequest(m.Name,m.Quantity)).ToArray(),title);
            gcRequestsMessage=$"Sent {missing.Length} shortages to Where Is Cheap.";
        }
    }

    private void DrawGcMaterials(Dictionary<uint,int> targets)
    {
        if(gcWithdrawing)
        {
            ImGui.TextWrapped(workshopStatus);
            if(workshopWithdrawOnly && workshopBulkRunning)
            {
                if(ImGui.Button("Stop withdrawal"))StopWorkshop("GC withdrawal stopped.");
            }
            else gcWithdrawing=false;
        }
        if(targets.Count==0){ImGui.TextWrapped("No outstanding items for these characters and filters.");return;}
        ImGui.Checkbox("Include FC chest",ref gcCountChest);
        SameLineIfFits(180);
        ImGui.Checkbox("Finished items only",ref gcFinalOnly);
        MarketHelp("Skip all recipes. Buy or withdraw the requested items directly.");
        SameLineIfFits(80);
        if(ImGui.SmallButton("Refresh"))gcMaterialsRefresh=0;
        var key=$"{Player.ContentId}/{gcCountChest}/{gcFinalOnly}/"+string.Join(",",targets.Select(t=>$"{t.Key}x{t.Value}"));
        long now=Environment.TickCount64;
        if(gcMaterialsKey!=key || now>=gcMaterialsRefresh || gcPlan==null && gcPlanError=="")
        {
            gcMaterialsKey=key;gcMaterialsRefresh=now+3000;
            try{gcPlan=RefreshGcPlan(targets,out _);gcPlanError="";}
            catch(Exception e){gcPlan=null;gcPlanError=e.Message;}
        }
        if(gcPlan is not {} plan){ImGui.TextWrapped(gcPlanError);return;}
        ImGui.TextWrapped($"{plan.Steps.Length} recipes · {plan.Withdraw.Length} in storage · {plan.Missing.Length} shortages");
        if(!retrievalStockComplete)ImGui.TextColored(SupplyYellow,"Partial retainer records · check quantities before buying.");
        void Button(string label,string action,bool disabled)
        {
            ImGui.BeginDisabled(disabled);
            if(ImGui.Button(label))RetrievalTry(()=>RunGcMaterialAction(action,targets));
            ImGui.EndDisabled();
        }
        bool busy=WorkshopUiBusy || GcRequestTurnInBusy || VentureBusy;
        Button("Withdraw all","withdraw",busy || plan.Withdraw.Length==0);
        MarketHelp("Withdraw the selected requests' finished items and raw ingredients from recorded stock. Your FC workshop queue stays separate.");
        SameLineIfFits(126);Button("Copy Artisan","copy",plan.Steps.Length==0);
        SameLineIfFits(110);Button("Start Artisan","craft",busy || plan.Steps.Length==0 || plan.Missing.Length+plan.Withdraw.Length>0);
        SameLineIfFits(138);ImGui.Checkbox("Quick synthesis",ref gcQuickSynthesis);
        Button("Copy GatherBuddy","gather",plan.Missing.Length==0);
        SameLineIfFits(136);Button("Buy all missing","buy",plan.Missing.Length==0);
        SameLineIfFits(168);Button("Non-gatherable only","buy-other",plan.Missing.Length==0);
        ImGui.SetNextItemWidth(212);
        ImGui.Combo("##gc-view",ref gcMaterialsView,"All materials\0Requested items\0Ingredients\0Missing only\0");
        if(!ImGui.BeginTable("gc-materials",6,ImGuiTableFlags.RowBg|ImGuiTableFlags.ScrollY|ImGuiTableFlags.ScrollX|ImGuiTableFlags.SizingFixedFit))return;
        ImGui.TableSetupScrollFreeze(1,1);
        foreach(var label in new[]{"Item","Need","Bags","Stored","Craft","Missing"})ImGui.TableSetupColumn(label);
        ImGui.TableHeadersRow();
        foreach(var r in plan.Rows)
        {
            if(gcMaterialsView==3?r.Missing==0:!r.MatchesView(gcMaterialsView))continue;
            ImGui.TableNextRow();ImGui.TableNextColumn();
            DrawItemRowIcon(r.ItemId,compact:true);ImGui.TextUnformatted(r.Name);
            if(ImGui.IsItemHovered())ImGui.SetTooltip(string.Join("\n",r.DemandSources.Select(s=>$"{s.Quantity} × {s.Name}")));
            foreach(int amount in new[]{r.Required,r.Bags,r.Retainers,r.CraftQuantity,r.Missing})
            {
                ImGui.TableNextColumn();
                if(amount>0 && ImGui.TableGetColumnIndex()==5)ImGui.TextColored(SupplyOrange,amount.ToString("N0"));
                else ImGui.TextUnformatted(amount.ToString("N0"));
            }
        }
        ImGui.EndTable();
    }
}
