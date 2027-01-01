using Dalamud.Bindings.ImGui;

namespace EquinoxCompanion;

public sealed partial class Plugin
{
    private PreparationPlan? gcPlan;
    private GcOutput[] gcOutputs=[];
    private (ulong Character,long Reset,bool Chest,bool FinalOnly,string Key) gcMaterialsKey;
    private string gcPlanError="";
    private long gcMaterialsRefresh;
    private int gcMaterialsView;
    private PreparationRow[]? gcTableSource;
    private PreparationRow[] gcTableRows=[];
    private int gcTableFilter;
    private bool gcCountChest,gcQuickSynthesis,gcFinalOnly,gcWithdrawing;
    private WorkshopGatherList? gcGatherPreview;
    private uint gcRecipeNeeded;
    private readonly Dictionary<uint,uint> gcRecipeChoices=[];

    private PreparationPlan RefreshGcPlan(GcMaterialSelection targets,out WorkshopBulkStock[] stock,out GcOutput[] allocation)
    {
        if(retrievalCatalog==null){LoadRetrievalCatalog();throw new InvalidOperationException("Loading recipes…");}
        if(!Player.IsLoaded || !VentureInventorySettled() || VentureSpace()<0)
            throw new InvalidOperationException("Waiting for inventory.");
        RefreshRetrievalStock();
        stock=gcCountChest?ReadWorkshopMaterialStock(includeSources:false).Stock:
            retrievalStock.Select(s=>new WorkshopBulkStock(s.Item,s.Quantity,s.Hq,false)).ToArray();
        var stored=stock.GroupBy(s=>s.Item).ToDictionary(g=>g.Key,g=>g.Sum(s=>s.Quantity));
        var storedHq=stock.Where(s=>s.Hq).GroupBy(s=>s.Item).ToDictionary(g=>g.Key,g=>g.Sum(s=>s.Quantity));
        var high=new Dictionary<uint,int>();
        var bags=RetrievalBagTotals(high);
        allocation=targets.Allocate(bags,high,stored,storedHq);
        var outputs=allocation.Select(k=>new RetrievalEntry(k.Item,SearchItemName(k.Item),k.Required)).ToArray();
        var reserved=allocation.ToDictionary(k=>k.Item,k=>new PreparationStockAllocation(k.Bags,k.WithdrawNq+k.WithdrawHq));
        IReadOnlyDictionary<uint,RetrievalRecipe[]> recipes=gcFinalOnly?new Dictionary<uint,RetrievalRecipe[]>():RetrievalRecipes();
        if(!gcFinalOnly && gcRecipeChoices.Count>0)
        {
            var chosen=new Dictionary<uint,RetrievalRecipe[]>(recipes);
            foreach(var (item,id) in gcRecipeChoices)
                if(retrievalCatalog.Recipes.TryGetValue(item,out var options) && options.FirstOrDefault(x=>x.Id==id) is {} selected)
                    chosen[item]=[selected];
            recipes=chosen;
        }
        return CraftingPreparation.Build(outputs,recipes,bags,stored,retrievalStockComplete,reserved);
    }

    // A single ambiguous ingredient should not block the whole scan or
    // require editing the unrelated transfer plan in Organizer.
    private void DrawGcRecipeChoice()
    {
        if(gcRecipeNeeded==0 || retrievalCatalog==null || !retrievalCatalog.Recipes.TryGetValue(gcRecipeNeeded,out var options))return;
        if(!ImGui.BeginCombo("##gc-recipe","Choose recipe…"))return;
        foreach(var option in options)
        {
            if(ImGui.Selectable($"{option.Job} · {option.Id} · yield {option.Yield}"))
            {
                gcRecipeChoices[gcRecipeNeeded]=option.Id;
                gcMaterialsRefresh=0;
            }
            if(ImGui.IsItemHovered())ImGui.SetTooltip(string.Join("\n",option.Ingredients.Select(x=>$"{x.Name} × {x.Quantity}")));
        }
        ImGui.EndCombo();
    }

    private void OpenGcShopping(MarketShoppingRequest[][] pages,string title)
    {
        if(pages.Length==0)return;
        UpdateShoppingInventory(DateTimeOffset.UtcNow,force:true);
        // Like Where Is Cheap, keep the first list active and the next one
        // immediately behind it. Reopening an unchanged plan reuses its lists.
        for(int i=pages.Length-1;i>=0;i--)
        {
            var name=pages.Length==1?title:$"{title} · {i+1}/{pages.Length}";
            var prior=shoppingBook.Lists.FirstOrDefault(x=>GcMaterialSplit.SamePage(x,name,pages[i]));
            if(prior==null)shoppingBook.Add(name,pages[i]);
            else shoppingBook.Select(prior);
        }
        shoppingState.CountInventory=true;
        CancelMarketSearch();
        LoadSelectedShoppingList(captureStock:true);
        marketShoppingMode=true;
        marketPendingLookup=false;
        SaveShoppingBook();
        OpenMarketSearch("");
    }

    private void ExportGcShortages(string action,PreparationPlan plan,string title)
    {
        if(plan.Missing.Length==0)throw new InvalidOperationException("No shortages for the selected lists.");
        bool loaded=GatherBuddyLoaded(),fallback=false;
        var split=action=="buy"?new GcMaterialSplit([],plan.Missing):
            GcMaterialSplit.Split(plan,WorkshopGatherCheck(loaded,()=>fallback=true));
        bool gather=action is "split" or "gather";
        bool shop=action is "split" or "buy" or "buy-other";
        var pages=GcMaterialSplit.ShoppingPages(shop?split.Buy:[]);
        gcGatherPreview=null;
        var notes=new List<string>();
        string? clipboard=null;
        if(gather && split.Gather.Length>0)
        {
            var retainers=WorkshopGatherRetainers(loaded,out var verified);
            var list=WorkshopGatherList.Build(split.Gather,true,_=>true,
                id=>new(WorkshopGatherBagCount(id),retainers?.Invoke(id)??0)) with {Skipped=split.Buy};
            clipboard=list.ClipboardText(title,"Equinox Companion · GC supply and provisioning");
            gcGatherPreview=list;
            notes.Add($"Copied {list.Materials.Length} items. In GBR → Auto-Gather, import from clipboard and enable the list.");
            if(!verified)notes.Add("Only bag counts verified. Check GBR’s retainer setting.");
            if(list.Materials.Any(m=>m.MultipleLoads))notes.Add("Gather crystals in batches above 9,999.");
        }
        else if(gather)notes.Add("No gatherable shortages. Clipboard unchanged.");
        if(pages.Length>0)
        {
            OpenGcShopping(pages,title);
            notes.Add($"Where Is Cheap · {pages.Sum(p=>p.Length)} items"+(pages.Length>1?$" on {pages.Length} lists.":"."));
        }
        else if(shop)notes.Add("No other items to buy.");
        if(clipboard!=null)ImGui.SetClipboardText(clipboard);
        if(fallback && action!="buy")notes.Add("Used game data for unavailable GBR checks.");
        gcRequestsMessage=string.Join(" ",notes);
    }

    private void RunGcMaterialAction(string action,GcMaterialSelection targets,PreparationPlan shown)
    {
        if(!Player.IsLoaded || Player.ContentId!=gcRequestsOwner || gcNextReset!=GcPanelDay() ||
            gcNextReset!=GcRequestPolicy.NextReset(DateTimeOffset.UtcNow.ToUnixTimeSeconds()))
            throw new InvalidOperationException("Character or GC day changed. Review your lists.");
        var plan=RefreshGcPlan(targets,out var stock,out var allocation);
        gcPlan=plan;
        bool changed=!gcOutputs.SequenceEqual(allocation);
        gcOutputs=allocation;
        if(changed || !GcMaterialSplit.SameNeeds(shown,plan))
        {
            gcGatherPreview=null;
            gcRequestsMessage="Stock changed. Review the updated quantities before continuing.";
            return;
        }
        var title="GC requests · "+DateTimeOffset.FromUnixTimeSeconds(gcNextReset).ToString("dd MMM yyyy")+" · "+CurrentSharedCharacter()?.Name;
        if(action=="withdraw")
        {
            if(WorkshopUiBusy || FrameConflict() || ArtisanWorkActive || GcRequestTurnInBusy || !config.EnableRetriever ||
                artisanPause!=null || ActiveSynthesis() || ArtisanInstalled() && ReadArtisan().Task!=ArtisanTask.None ||
                VisibleFollowAddon("GrandCompanySupplyList"))
                throw new InvalidOperationException("Finish active work and close the officer window before withdrawing.");
            if(Player.CurrentWorld.RowId!=Player.HomeWorld.RowId)
                throw new InvalidOperationException("Return to your home world to withdraw materials.");
            if(plan.Withdraw.Length==0)throw new InvalidOperationException("No recorded items to withdraw.");
            var nq=allocation.Where(x=>x.WithdrawNq>0).Select(x=>new RetrievalEntry(x.Item,SearchItemName(x.Item),x.WithdrawNq)).ToArray();
            var hq=allocation.Where(x=>x.WithdrawHq>0).Select(x=>new RetrievalEntry(x.Item,SearchItemName(x.Item),x.WithdrawHq)).ToArray();
            var extras=CraftingPreparation.IngredientWithdrawals(plan,nq.Concat(hq));
            StartMaterialWithdrawal(nq,hq,true,extras,stock,true);
            gcWithdrawing=true;
            gcRequestsMessage="";
        }
        else if(action=="start-gather")
        {
            gcGatherPreview=null;
            gcRequestsMessage="";
            gcGatherPreview=StartMissingGatherList(plan,title,out gcRequestsMessage,
                capture:run=>gcGatherRun=new(Player.ContentId,gcNextReset,run));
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
            int id=StartWorkshopArtisanList(title,plan.Steps,gcQuickSynthesis,out var list);
            gcCraftRun=new(Player.ContentId,gcNextReset,targets,title,id,list,gcQuickSynthesis,plan.Steps);
            gcRequestsMessage=$"Started Artisan list {id} · {plan.Steps.Length} recipes.";
        }
        else ExportGcShortages(action,plan,title);
    }

    private void DrawGcMaterials(GcPageSelection view)
    {
        var targets=view.Materials;
        if(gcWithdrawing)
        {
            ImGui.TextWrapped(workshopStatus);
            if(workshopWithdrawOnly && workshopBulkRunning)
            {
                if(ImGui.Button("Stop withdrawal"))StopWorkshop("GC withdrawal stopped.");
            }
            else gcWithdrawing=false;
        }
        if(targets.Lists.Length==0){ImGui.TextWrapped("No outstanding items for these characters and filters.");return;}
        ImGui.Checkbox("Include FC chest",ref gcCountChest);
        SameLineIfFits(180);
        ImGui.Checkbox("Finished items only",ref gcFinalOnly);
        MarketHelp("Skip all recipes. Buy or withdraw the requested items directly.");
        SameLineIfFits(80);
        if(ImGui.SmallButton("Refresh"))gcMaterialsRefresh=0;
        if(gcRecipeChoices.Count>0 && ImGui.SmallButton("Reset GC recipe choices")){gcRecipeChoices.Clear();gcMaterialsRefresh=0;}
        var key=(Player.ContentId,gcNextReset,gcCountChest,gcFinalOnly,view.MaterialKey);
        long now=Environment.TickCount64;
        if(gcMaterialsKey!=key || now>=gcMaterialsRefresh || gcPlan==null && gcPlanError=="")
        {
            gcMaterialsRefresh=now+3000;
            gcRecipeNeeded=0;
            try
            {
                var fresh=RefreshGcPlan(targets,out _,out gcOutputs);
                if(gcMaterialsKey!=key || gcPlan==null || !GcMaterialSplit.SameNeeds(gcPlan,fresh))gcGatherPreview=null;
                gcPlan=fresh;gcPlanError="";
            }
            catch(RetrievalRecipeChoiceException e){gcPlan=null;gcGatherPreview=null;gcPlanError=e.Message;gcRecipeNeeded=e.ItemId;}
            catch(Exception e){gcPlan=null;gcGatherPreview=null;gcPlanError=e.Message;}
            gcMaterialsKey=key;
        }
        if(gcPlan is not {} plan){ImGui.TextWrapped(gcPlanError);DrawGcRecipeChoice();return;}
        ImGui.TextWrapped($"{plan.Withdraw.Length} to withdraw · {plan.Missing.Length} shortages · {plan.Steps.Length} recipes");
        if(gcOutputs.Length==0){ImGui.TextWrapped("All selected recipients have their requests in bags.");return;}
        if(plan.Withdraw.Length+plan.Missing.Length+plan.Steps.Length==0)
            ImGui.TextWrapped("Bags cover these lists. Review Item Delivery above.");
        if(gcOutputs.Any(x=>x.MissingHq>0))
        {
            ImGui.TextColored(SupplyYellow,"Some hand-ins need HQ to finish a partial stack.");
            if(ImGui.TreeNode("HQ quantities needed"))
            {
                foreach(var x in gcOutputs.Where(x=>x.MissingHq>0))ImGui.TextWrapped($"{SearchItemName(x.Item)} × {x.MissingHq} HQ");
                ImGui.TextWrapped("Check quality when crafting or buying. Item Delivery checks each stack again.");
                ImGui.TreePop();
            }
        }
        if(!retrievalStockComplete)ImGui.TextColored(SupplyYellow,"Partial retainer records · check quantities before buying.");
        void Button(string label,string action,bool disabled)
        {
            ImGui.BeginDisabled(disabled);
            if(ImGui.Button(label))RetrievalTry(()=>RunGcMaterialAction(action,targets,plan));
            ImGui.EndDisabled();
        }
        bool busy=WorkshopUiBusy || GcRequestTurnInBusy || VentureBusy || GcDeliveryActive;
        Button("Withdraw all","withdraw",busy || plan.Withdraw.Length==0);
        MarketHelp("Withdraw the selected requests' finished items and raw ingredients from recorded stock. Your FC workshop queue stays separate.");
        SameLineIfFits(210);Button("Gather + shop missing","split",plan.Missing.Length==0);
        MarketHelp("Copy all gatherable shortages to a native GBR list and send only the rest to Where Is Cheap. Withdraw stored items first. Import the clipboard list in GBR before copying anything else.");
        Button("Start gathering missing","start-gather",busy || plan.Missing.Length==0 && !config.KeepEnabledGatherLists);
        MarketHelp("Create and start a named GBR list for these selected requests. Only gatherable shortages are included.");
        SameLineIfFits(300);DrawGatherListPreference();
        Button("Copy GatherBuddy","gather",plan.Missing.Length==0);
        MarketHelp("Copy only the gatherable shortages. Import and enable this list in GBR → Auto-Gather.");
        SameLineIfFits(162);Button("Buy non-gatherable","buy-other",plan.Missing.Length==0);
        SameLineIfFits(136);Button("Buy all missing","buy",plan.Missing.Length==0);
        MarketHelp("Open all shortages in Where Is Cheap, including items you could gather.");
        Button("Copy Artisan","copy",plan.Steps.Length==0);
        SameLineIfFits(110);Button("Start Artisan","craft",busy || plan.Steps.Length==0 || plan.Missing.Length+plan.Withdraw.Length>0);
        SameLineIfFits(138);ImGui.Checkbox("Quick synthesis",ref gcQuickSynthesis);
        if(gcGatherPreview is {} preview && ImGui.TreeNode($"Gather {preview.Materials.Length} · Outside GBR {preview.Skipped.Length}###gc-gather-preview"))
        {
            foreach(var item in preview.Materials)
                ImGui.TextWrapped($"{item.Source.Name} · gather {item.Source.Quantity:N0} · GBR target {item.Target:N0}");
            foreach(var item in preview.Skipped)ImGui.TextWrapped($"{item.Name} · buy {item.Quantity:N0}");
            ImGui.TreePop();
        }
        ImGui.SetNextItemWidth(212);
        ImGui.Combo("##gc-view",ref gcMaterialsView,"All materials\0Requested items\0Ingredients\0Missing only\0");
        if(!ImGui.BeginTable("gc-materials",6,ImGuiTableFlags.RowBg|ImGuiTableFlags.ScrollY|ImGuiTableFlags.ScrollX|ImGuiTableFlags.SizingFixedFit))return;
        ImGui.TableSetupScrollFreeze(1,1);
        foreach(var label in new[]{"Item","Need","Bags","Stored","Craft","Missing"})ImGui.TableSetupColumn(label);
        ImGui.TableHeadersRow();
        if(gcTableSource!=plan.Rows || gcTableFilter!=gcMaterialsView)
        {
            gcTableSource=plan.Rows;
            gcTableFilter=gcMaterialsView;
            gcTableRows=gcMaterialsView==0?plan.Rows:
                plan.Rows.Where(r=>gcMaterialsView==3?r.Missing!=0:r.MatchesView(gcMaterialsView)).ToArray();
        }
        var height=ImGui.GetTextLineHeight()+4+ImGui.GetStyle().CellPadding.Y*2;
        var clip=ImGui.ImGuiListClipper();
        clip.Begin(gcTableRows.Length,height);
        while(clip.Step())for(int i=clip.DisplayStart;i<clip.DisplayEnd;i++)
        {
            var r=gcTableRows[i];
            ImGui.TableNextRow(ImGuiTableRowFlags.None,height);ImGui.TableNextColumn();
            DrawItemRowIcon(r.ItemId,compact:true);ImGui.TextUnformatted(r.Name);
            if(ImGui.IsItemHovered())ImGui.SetTooltip(string.Join("\n",r.DemandSources.Select(s=>$"{s.Quantity} × {s.Name}")));
            foreach(int amount in new[]{r.Required,r.Bags,r.Retainers,r.CraftQuantity,r.Missing})
            {
                ImGui.TableNextColumn();
                if(amount>0 && ImGui.TableGetColumnIndex()==5)ImGui.TextColored(SupplyOrange,amount.ToString("N0"));
                else ImGui.TextUnformatted(amount.ToString("N0"));
            }
        }
        clip.End();clip.Destroy();ImGui.EndTable();
    }
}
