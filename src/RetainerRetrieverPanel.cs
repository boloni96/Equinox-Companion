using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Game.Command;
using Dalamud.Interface.Windowing;
namespace EquinoxCompanion;
public sealed partial class Plugin
{
    private bool organizerTabWasVisible;
    private bool organizerSelectInventory;
    private RetrievalEntry[]? retrievalNoRecipeSource;
    private RetrievalCatalog? retrievalNoRecipeCatalog;
    private RetrievalEntry[] retrievalNoRecipeEntries=[];
    private int retrievalInventoryView,retrievalPlansView;
    private RetrieverWindow retrieverWindow=null!;private bool retrieverCommand,organizerCommand;
    private string retrievalName="New list",retrievalPaste="",retrievalSearch="",retrievalJob="All crafting logs",retrievalError="";
    private RetrievalEntry[] retrievalItems=[],retrievalPlan=[];private RetrievalPreview[] retrievalPreview=[];
    private readonly HashSet<uint> retrievalSelected=[];private int retrievalMultiplier=1,retrievalQuantity=1,retrievalSource;
    private readonly HashSet<uint> retrievalSendCategories=[];private ulong retrievalSendTo;
    private EntrustSelection? retrievalEntrust;private bool retrievalEntrustWithdrawal;
    private RetrievalQuality retrievalQuality;private bool retrievalIncludesSubcrafts;private bool retrievalPreviewSelected;private bool retrievalShowList, retrievalPreviewDirty=true;private bool retrievalSubtract=true;private RetrievalMode retrievalMode=RetrievalMode.DirectIngredients;private RetrievalPreset? retrievalCleared;
    private readonly HashSet<uint> retrievalSourceCategories=[];private bool retrievalSourceAllCategories=true;
    private int retrievalSearchPage;private RetrievalPreset[] retrievalSearchWorkshop=[];
    private string retrievalLastFilter="";private RetrievalRecipe[] retrievalSearchRecipes=[];private KeyValuePair<uint,string>[] retrievalSearchItems=[];
    private void DrawNonCraftableTransferNotice()
    {
        if(!ReferenceEquals(retrievalNoRecipeSource,retrievalItems)||!ReferenceEquals(retrievalNoRecipeCatalog,retrievalCatalog)){
            retrievalNoRecipeSource=retrievalItems;retrievalNoRecipeCatalog=retrievalCatalog;
            retrievalNoRecipeEntries=retrievalItems.Where(e=>!e.ReadyMaterial&&!retrievalCatalog!.Recipes.ContainsKey(e.ItemId)&&
                !retrievalCatalog.WorkshopByItem.ContainsKey(e.ItemId)&&!retrievalCatalog.Outfits.ContainsKey(e.ItemId)).ToArray();
        }
        if(retrievalNoRecipeEntries.Length==0)return;
        var open=ImGui.TreeNode($"{retrievalNoRecipeEntries.Length:N0} items without recipes · transferred as listed###TransferNoRecipes");
        WorkshopInfoHover("These items have no recipe, workshop turn-in or outfit expansion. They stay in the transfer list. To transfer every item directly, choose Listed items themselves.");
        if(open){
            ImGui.BeginChild("TransferNoRecipeNames",new Vector2(0,ImGui.GetTextLineHeightWithSpacing()*6),true);
            var clip=ImGui.ImGuiListClipper();clip.Begin(retrievalNoRecipeEntries.Length,ImGui.GetTextLineHeightWithSpacing());
            while(clip.Step())for(var i=clip.DisplayStart;i<clip.DisplayEnd;i++){
                var entry=retrievalNoRecipeEntries[i];
                DrawItemRowIcon(entry.ItemId,retrievalQuality==RetrievalQuality.HqOnly,compact:true);
                ImGui.TextUnformatted(entry.Name);
                if(ImGui.IsItemHovered())ImGui.SetTooltip(entry.Name);
            }
            clip.End();clip.Destroy();ImGui.EndChild();ImGui.TreePop();
        }
    }
    private sealed class RetrieverWindow(Plugin p):Window("Equinox Organizer###EquinoxRetriever")
    {
        public override void OnOpen()=>p.MeasureWindow(WindowName,OnOpenMeasured,"OnOpen");
        private void OnOpenMeasured(){Size??=new(720,500);SizeCondition=ImGuiCond.FirstUseEver;SizeConstraints=new(){MinimumSize=new(420,340),MaximumSize=new(float.MaxValue)};RespectCloseHotkey=false;AllowPinning=true;}
        public override void OnClose()=>p.MeasureWindow(WindowName,OnCloseMeasured,"OnClose");
        private void OnCloseMeasured(){p.FinishPlanEditor();p.retrievalPickItems=false;p.retrievalPickLast=0;p.organizerTabWasVisible=false;}
        public override void Draw()=>p.MeasureWindow(WindowName,DrawMeasuredContent);
        private void DrawMeasuredContent()=>p.DrawOrganizerWindow();
        public override void PostDraw()=>p.MeasureWindow(WindowName,PostDrawMeasured,"PostDraw");
        private void PostDrawMeasured()=>HandleNativeCollapse(this,()=>p.MinimizeLauncher("Equinox Organizer"));
    }
    private void InitializeRetriever(){gearSkipDyed=config.StorageGearSkipDyed;gearReserve=Math.Clamp(config.StorageGearReserve,1,10);chestKeep=Math.Clamp(config.StorageKeepInBags,0,RetainerRetrieval.MaxQuantity);Addons.RegisterListener(Dalamud.Game.Addon.Lifecycle.AddonEvent.PreReceiveEvent,"Bank",ObserveRetainerBankInput);retrievalPort=new(this);retrievalRun=new(retrievalPort);retrieverWindow=new(this);windows.AddWindow(retrieverWindow);chestToolsWindow=new(this);windows.AddWindow(chestToolsWindow);retainerToolsWindow=new(this);windows.AddWindow(retainerToolsWindow);organizerCommand=Commands.AddHandler("/eqorganizer",new CommandInfo((_,args)=>{if(args.Trim().Equals("stop",StringComparison.OrdinalIgnoreCase)){StopGearStorage("Stopped by command.");StopArmoireOrganizer("Stopped by command.");CancelCraftingWithdrawal("Stopped by command.");StopOrganize("Stopped by command.");StopRetainerGil("Stopped by command.");retrievalRun.Stop("Stopped by command.");StopChest("Stopped by command.");}else OpenRetriever();}){HelpMessage="Equinox Organizer · withdraw, entrust and organize retainer/FC chest storage."});retrieverCommand=Commands.AddHandler("/eqretrieve",new CommandInfo((_,args)=>{if(args.Trim().Equals("stop",StringComparison.OrdinalIgnoreCase)){CancelCraftingWithdrawal("Stopped by command.");retrievalRun.Stop("Stopped by command.");}else OpenRetriever();}){HelpMessage="Withdraw finished items or crafting materials from your retainers. /eqretrieve stop cancels."});}
    private void DisposeRetriever(){StopWorkshop("Companion unloaded.");StopGearStorage("Companion unloaded.");StopArmoireOrganizer("Companion unloaded.");CancelCraftingWithdrawal("");Addons.UnregisterListener(ObserveRetainerBankInput);StopRetainerGil("Companion unloaded.");StopChest("Companion unloaded.");StopOrganize("Companion unloaded.");retrievalRun.Stop("Companion unloaded.");if(organizerCommand)Commands.RemoveHandler("/eqorganizer");if(retrieverCommand)Commands.RemoveHandler("/eqretrieve");}
    private void OpenRetriever(){if(!RequireOptionalTool("Equinox Organizer"))return;retrieverWindow.IsOpen=true;minimizedLaunchers.Remove("Equinox Organizer");retrievalRefreshPending=true;LoadRetrievalCatalog();retrievalArtisanRequested=retrievalArtisanTask!=null;}
    private void RetrievalTry(Action work){try{retrievalError="";work();}catch(RetrievalRecipeChoiceException e){retrievalRecipeChoice=e.ItemId;retrievalError=e.Message;}catch(Exception e){retrievalError=e.Message;}}
    private void AddRetrieval(RetrievalEntry[] items){RequireEditablePlan();CancelCraftingWithdrawal("");retrievalItems=RetainerRetrieval.Combine(retrievalItems.Concat(items));foreach(var e in items)retrievalSelected.Add(e.ItemId);retrievalPreview=[];retrievalPreviewDirty=true;InvalidateOrganizePreview();if(retrievalEditingPreset!=null)RetrievalTry(SaveRetrievalPreset);}
    private void PreviewRetrieval(bool selected=false,bool refreshStock=true,bool includeCategories=true)
    {
        using var timing=TimeStage("Organizer: build transfer preview");
        if(retrievalCatalog==null)throw new InvalidOperationException("Item catalogue is not ready.");
        retrievalPreviewSelected=selected;
        retrievalRecipeChoice=0;retrievalPlan=[];retrievalPreview=[];retrievalCraftSteps=[];
        if(retrievalEntrust!=null&&!retrievalEntrustWithdrawal){retrievalPlan=[];retrievalPreviewDirty=false;return;}
        var entries=FilteredPlanItems().Where(x=>!selected||retrievalSelected.Contains(x.ItemId));
        var built=retrievalTransferAll?EntrustWithdrawal.Build(entries.Select(e=>e with{Quantity=1})):retrievalEntrust!=null?EntrustWithdrawal.Build(entries):RetainerRetrieval.BuildPlan(entries,retrievalMultiplier,retrievalIncludesSubcrafts,retrievalMode,RetrievalRecipes(),retrievalCatalog.WorkshopByItem,retrievalCatalog.Outfits);
        retrievalPlan=built.Materials;retrievalCraftSteps=built.Steps;
        try{if(refreshStock)RefreshRetrievalStock();}catch(Exception e){retrievalStockComplete=false;retrievalStockNotice="Inventory unavailable: "+e.Message;}
        retrievalPreviewDirty=false;
        var bags=retrievalSubtract&&!retrievalTransferAll?RetrievalBagTotals(quality:retrievalQuality):null;
        retrievalPreview=RetainerRetrieval.Preview(retrievalPlan,bags,
            retrievalStock.Select(x=>(x.Item,x.Quantity,x.Hq)),retrievalQuality,retrievalStockComplete);
    }
    private void StartRetrieval(bool selected)=>StartCheckedRetrieval(selected,null);
    private unsafe void StartCheckedRetrieval(bool selected,CraftingWithdrawal.BellPlan? expected){RetrievalTry(()=>{
        if(retrievalEntrust!=null)retrievalEntrustWithdrawal=true;
        if(gearRouting||armoireRunning||organizeRunning||chestRunning||retainerGilRunning)throw new InvalidOperationException("Finish the chest operation first.");PreviewRetrieval(selected);if(retrievalPlan.Length==0)throw new InvalidOperationException("Choose at least one item.");
        var requested=retrievalPlan;
        if(expected!=null && !expected.Matches(requested,retrievalQuality,retrievalSubtract,retrievalTransferAll,RetrievalTradeFilter))
            throw new InvalidOperationException("The requested items, quantities, quality or transfer settings changed while opening the bell.");
        if(RetrievalTradeFilter==1){retrievalPlan=retrievalPlan.Where(e=>RetrievalTradableItem(e.ItemId)).ToArray();if(retrievalPlan.Length==0)throw new InvalidOperationException("No tradable items in this selection.");}
        if(!Player.IsLoaded)throw new InvalidOperationException("Log in before withdrawing.");
        if(!AtActiveRetainerBell()){
            QueueCraftingWithdrawal(selected,plan:new(requested,retrievalQuality,retrievalSubtract,retrievalTransferAll,RetrievalTradeFilter));
            return;
        }
        if(sellerRun.Running||TraderRunning)throw new InvalidOperationException("Finish Seller or Gil Trader before retrieval.");
        retrievalPort.TradeFilter=RetrievalTradeFilter;retrievalPort.Quality=retrievalQuality;retrievalPort.Character=Player.ContentId;retrievalPort.World=Player.CurrentWorld.RowId;
        var owned=ReadSellerRetainers().Select(x=>x.Id).ToArray();
        if(owned.Length==0)throw new InvalidOperationException("Retainer list is still loading. Try Withdraw again once it appears.");
        var held=RetrievalBagTotals(quality:retrievalQuality,tradeFilter:RetrievalTradeFilter);
        var order=WithdrawalRetainerOrder.Build(owned,retrievalStock.Select(s=>new WithdrawalStock(s.Retainer,s.Item,s.Quantity,s.Hq)),retrievalPlan,id=>held.GetValueOrDefault(id),retrievalSubtract&&!retrievalTransferAll,retrievalQuality,retrievalStockComplete);
        if(order.Retainers.Length==0){
            retrievalPort.Release();
            if(retrievalPlan.All(e=>retrievalSubtract&&!retrievalTransferAll&&held.GetValueOrDefault(e.ItemId)>=e.Quantity))
                PrintEquinox("You already have the required items in your bags.");
            else {
                const string missing="No recorded retainer holds the requested items / quality. Refresh inventories if stock has changed.";
                if(workshopWithdrawalPending)retrievalError=missing;
                PrintEquinox(missing);
            }
            return;
        }
        retrievalRun.Start(order.Retainers,retrievalPlan,retrievalSubtract,DateTimeOffset.UtcNow,order.KnownHolders,allAvailable:retrievalTransferAll,slotLimit:workshopWithdrawOnly&&workshopCombinedStage==2?RemainingWorkshopRetainerStock:null);
    });}
    private void DrawRetriever()
    {
        windowFooter=DrawOrganizerFooter;
        using(TimeStage("Organizer: options and protection")){
            PollInventoryReviewExport();
            if(!armoireRunning&&(gearRouting||organizerLastStorageRoute=="gear"&&organizerLastStorageCharacter==Player.ContentId)){
                if(gearRouting&&gearItem>0)DrawItemRowIcon(gearItem,gearCopy?.Hq==true,compact:true);
                ImGui.TextWrapped(gearStatus);if(gearRouting&&ImGui.SmallButton("Stop gear storage"))StopGearStorage("Stopped by you");}
            MaintainGearSetProtectionSelection();
            if(ImGui.SmallButton("Options…##OrganizerSettings"))ImGui.OpenPopup("OrganizerSettings");
            MarketHelp($"Gear-set protection: {(config.ProtectOrganizerGearSets?"on":"off")} · Sort after transfers: {(config.SortItemsAfterOrganizing?"on":"off")}");
            ImGui.SameLine();DrawGearStorageOptions();DrawGearStorageOptionsPopup();
            DrawGatherStorage();
            if(ImGui.BeginPopup("OrganizerSettings")){
                DrawGearSetProtectionOption();
                var colors=config.CraftingColors;if(ImGui.Checkbox("Material availability colors",ref colors)){config.CraftingColors=colors;SaveConfiguration();}
                var sortTransfers=config.SortItemsAfterOrganizing;
                if(ImGui.Checkbox("Sort items after transfers",ref sortTransfers)){config.SortItemsAfterOrganizing=sortTransfers;SaveConfiguration();}
                MarketHelp("Sort each retainer after its final confirmed Entrust, Withdraw or Organize transfer, before closing it.");
                ImGui.EndPopup();
            }
        }
        if(!retrievalRun.Running&&retrievalPreviewOwner!=Player.ContentId){retrievalPreviewOwner=Player.ContentId;retrievalRefreshPending=true;retrievalStock=[];retrievalStockComplete=false;retrievalPreview=[];retrievalPlan=[];retrievalPreviewDirty=true;}

        if(retrievalCatalogTask?.IsCompleted==true){try{retrievalCatalog=retrievalCatalogTask.GetAwaiter().GetResult();}catch(Exception e){retrievalError="Item catalogue: "+e.Message;}retrievalCatalogTask=null;}
        if(retrievalArtisanTask?.IsCompleted==true){try{var read=retrievalArtisanTask.GetAwaiter().GetResult();retrievalArtisan=read.Lists;retrievalArtisanNotice=read.Lists.Length+" saved lists"+(read.Warnings.Length>0?" · "+string.Join("; ",read.Warnings):read.Lists.Length==0?" · Save a list in Artisan, then Refresh.":"");}catch(Exception e){retrievalArtisanNotice=e.Message;}retrievalArtisanTask=null;}
        windowStatus=gearRouting||armoireRunning?OrganizerStorageStatus():organizeRunning?organizeStatus:chestRunning?chestStatus:retrievalRun.Running?retrievalRun.Status:retrievalError.Length>0?retrievalError:OrganizerStorageStatus().Length>0?OrganizerStorageStatus():retrievalRun.Status;
        if(organizeRunning){
            if(organizePending is {} move)DrawItemRowIcon(move.Source.Item,move.Source.Hq,compact:true);
            ImGui.TextWrapped(organizeStatus);if(ImGui.SmallButton("Stop##OrganiserGlobal"))StopOrganize("Stopped by you; an already-sent move may still complete.");}
        if(retrievalRun.Running){
            if(retrievalRun.ActiveSlot is {} slot)DrawItemLine(slot.ItemId,retrievalRun.Status+" · "+SearchItemName(slot.ItemId),slot.Hq);
            else ImGui.TextUnformatted(retrievalRun.Status);
            if(ImGui.Button("Stop retrieval"))retrievalRun.Stop("Stopped by you.");ImGui.Separator();}
        if(retrievalCatalog==null){ImGui.TextWrapped(retrievalCatalogTask!=null?"Loading item and crafting catalogues…":"Item catalogue unavailable.");if(retrievalCatalogTask==null&&ImGui.Button("Retry"))LoadRetrievalCatalog();return;}
        if((retrievalRefreshPending||retrievalDisplayPass!=null)&&!retrievalRun.Running){
            if(!organizerResizeGate.Active)RetrievalTry(StepRetrievalDisplay);
            // On first load keep stock-dependent actions behind the original
            // owner check. Later passes publish their rows together at the end.
            if((retrievalRefreshPending||retrievalDisplayPass!=null)&&!WorkshopUiBusy&&!retainerGilRunning&&
                (retrievalStockAt==0||retrievalStockOwner!=Player.ContentId)){
                ImGui.TextDisabled("Loading recorded retainer stock…");
                return;
            }
        }
        using(TimeStage("Organizer: plan controls")){
            DrawCraftingWithdrawalRestore();
            ImGui.BeginDisabled(gearRouting||armoireRunning||craftingWithdrawalPending||retrievalRun.Running||organizeRunning||chestRunning);
            DrawRetrievalPlanSelector(true);ImGui.SameLine();
            ImGui.BeginDisabled(linkedPending != null);
            if(ImGui.SmallButton(linkedSelected != null ? $"View plan · {retrievalItems.Length:N0}" : $"Edit plan · {retrievalItems.Length:N0}"))OpenPlanEditor();
            ImGui.EndDisabled();
            if(linkedSelected != null) MarketHelp("Search this shared plan. Edit it on the original client, or use … to make an independent copy.");
            else MarketHelp("Search the whole plan. Shift-hover an inventory item to add it or Alt-hover to remove it. Saved plans update automatically.");
            EnsureMyInventoryCharacter();
            ImGui.SameLine();if(ImGui.SmallButton($"Temporary · {myInventorySelected.Count}")){FinishPlanEditor();organizerSelectInventory=true;retrievalInventoryView=0;}
            MarketHelp("Finish editing and open your temporary bag selection. Use the Inventory tab to keep editing the plan.");
            ImGui.SameLine();if(ImGui.SmallButton("...##OrganizerOptions"))ImGui.OpenPopup("Organizer options");
            MarketHelp("Rename, save or clear the current list; inventory picking and chat messages.");
            if(ImGui.BeginPopup("Organizer options")){
                if(ImGui.Button("Paste garden supply list")){PasteGardenSupplies();ImGui.CloseCurrentPopup();}
                if (linkedSelected != null)
                {
                    ImGui.BeginDisabled(LinkedWaiting || LinkedBusy);
                    if (ImGui.Button("Edit independent copy")) RetrievalTry(() => { CopyLinkedPlan(); ImGui.CloseCurrentPopup(); });
                    MarketHelp("Creates a local plan with its own gear protection. Future edits to the original stay on the linked plan.");
                    ImGui.EndDisabled();
                }
                else
                {
                    ImGui.SetNextItemWidth(220);ImGui.InputText("Name",ref retrievalName,100);
                    if(ImGui.Button("Save preset"))RetrievalTry(SaveRetrievalPreset);
                }
            if(ImGui.SmallButton("Clear list"))ClearRetrievalList();
            if(retrievalCleared!=null){ImGui.SameLine();if(ImGui.SmallButton("Undo clear")){RetrievalTry(()=>UndoRetrievalClear());}}
                DrawRetrievalPicker();DrawStorageChatOption();ImGui.Separator();DrawInventoryReviewExport();ImGui.EndPopup();
            }
            ImGui.EndDisabled();
            DrawPlanHoverStatus();
            DrawLinkedStatus();
        }
        using(TimeStage("Organizer: item picking"))TickRetrievalPicker();
        var errorBeforeTabs=retrievalError;
        if(errorBeforeTabs.Length>0)ImGui.TextWrapped(errorBeforeTabs);
        else if(organizerHasRun&&!organizeRunning)ImGui.TextWrapped(organizeStatus);
        if(ImGui.BeginTabBar("RetrieverTabs",ImGuiTabBarFlags.FittingPolicyScroll)){
            if(ImGui.BeginTabItem("Inventory",organizerSelectInventory?ImGuiTabItemFlags.SetSelected:ImGuiTabItemFlags.None)){using var timing=TimeStage(retrievalInventoryView switch{
                    0=>"Organizer: inventory",1=>"Organizer: retainers",2=>"Organizer: all storage",
                    3=>"Organizer: saddlebags",4=>"Organizer: housing",5=>"Organizer: Armoury",
                    6=>"Organizer: equipped",7=>"Organizer: dresser",_=>"Organizer: FC storage"});
                organizerSelectInventory=false;
                ImGui.SetNextItemWidth(220);ImGui.Combo("##InventoryView",ref retrievalInventoryView,"My inventory\0Retainers\0All recorded storage\0Saddlebags\0Housing storage\0Armoury Chest\0Equipped\0Armoire / dresser\0FC storage\0");
                if(retrievalInventoryView==0)DrawMyInventory();
                else if(retrievalInventoryView>=2)DrawAllStorage();
                else {ImGui.BeginDisabled(gearRouting||armoireRunning||craftingWithdrawalPending||retrievalRun.Running||organizeRunning||chestRunning);DrawRetrievalBrowse();ImGui.EndDisabled();}
                ImGui.EndTabItem();
            }
            if(ImGui.BeginTabItem("Plans")){using var timing=TimeStage("Organizer: plans");
                ImGui.SetNextItemWidth(220);ImGui.Combo("##PlansView",ref retrievalPlansView,"Add items to plan\0Saved lists / import / export\0");
                SameLineIfFits(ButtonWidth("Sharing…"));DrawPlanLibraryButton("plan");
                ImGui.BeginDisabled(gearRouting||armoireRunning||craftingWithdrawalPending||retrievalRun.Running||organizeRunning||chestRunning);
                if (retrievalPlansView == 0 && (linkedSelected != null || linkedPending != null))
                {
                    ImGui.TextWrapped("Choose a local plan to add items, or make an independent copy from … above.");
                    if (ImGui.SmallButton("Show saved lists")) retrievalPlansView = 1;
                }
                else if(retrievalPlansView==0)DrawRetrievalSources();else DrawRetrievalPresets();
                ImGui.EndDisabled();ImGui.EndTabItem();
            }
            if(ImGui.BeginTabItem("Transfer",retrievalShowList?ImGuiTabItemFlags.SetSelected:ImGuiTabItemFlags.None)){using var timing=TimeStage("Organizer: transfer");retrievalShowList=false;ImGui.BeginDisabled(LinkedWaiting||gearRouting||armoireRunning||craftingWithdrawalPending||retrievalRun.Running||organizeRunning||chestRunning);if(!DrawPlanEditor()){
                    if(ImGui.CollapsingHeader("Gear storage filters")){DrawGearCategoryPicker("Equipment slots",gearCategories,false);DrawGearSourcePicker();}
                    DrawRetrievalList();
                }
                ImGui.EndDisabled();ImGui.EndTabItem();
            }
            if(ImGui.BeginTabItem("Crafting")){using var timing=TimeStage("Organizer: crafting");ImGui.BeginDisabled(LinkedWaiting);DrawCraftingPreparation();ImGui.EndDisabled();ImGui.EndTabItem();}
            if(ImGui.BeginTabItem("GC requests",gcOpenRequests?ImGuiTabItemFlags.SetSelected:ImGuiTabItemFlags.None))
            {
                gcOpenRequests=false;
                using var timing=TimeStage("Organizer: GC requests");
                try{DrawGcRequests();}finally{ImGui.EndTabItem();}
            }
            if(ImGui.BeginTabItem("FC workshop",focusPartWorkshop?ImGuiTabItemFlags.SetSelected:ImGuiTabItemFlags.None)){using var timing=TimeStage("Organizer: fc workshop");focusPartWorkshop=false;DrawWorkshop();ImGui.EndTabItem();}
            if(ImGui.BeginTabItem("Organize###Organize retainers")){using var timing=TimeStage("Organizer: organize");if(!organizerTabWasVisible)RefreshOrganizePreview();organizerTabWasVisible=true;ImGui.BeginDisabled(LinkedWaiting&&!organizeRunning);DrawRetainerOrganizer();ImGui.EndDisabled();ImGui.EndTabItem();}else organizerTabWasVisible=false;
            if(ImGui.BeginTabItem("Armoire",organizerOpenArmoire?ImGuiTabItemFlags.SetSelected:ImGuiTabItemFlags.None)){using var timing=TimeStage("Organizer: armoire");organizerOpenArmoire=false;DrawArmoireOrganizer();ImGui.EndTabItem();}
            if(ImGui.BeginTabItem("FC chest",organizerOpenChest?ImGuiTabItemFlags.SetSelected:ImGuiTabItemFlags.None)){using var timing=TimeStage("Organizer: fc chest");organizerOpenChest=false;DrawRetrievalChest();ImGui.EndTabItem();}
            ImGui.EndTabBar();}
        
        // A transient row above the tabs would shift every hit target twice per
        // stock pass. Use the fixed footer and leave errors and operations visible.
        if(retrievalError.Length>0){
            if(retrievalError!=errorBeforeTabs)ImGui.TextWrapped(retrievalError);
        }
        else if(retrievalDisplayPass!=null&&!WorkshopUiBusy&&!retainerGilRunning)
            windowStatus="Refreshing recorded stock…"+(windowStatus.Length>0?" · "+windowStatus:"");
    }
    private void ShopMissingTransferItems()
    {
        PreviewRetrieval(retrievalPreviewSelected);
        var missing = retrievalPreview.Where(row => row.Missing is > 0 && !WorkshopFrames.IsFrame(row.ItemId))
            .Select(row => new MarketShoppingRequest(row.Name, row.Missing.GetValueOrDefault())).ToArray();
        var unknown = retrievalPreview.Count(row => row.Missing is null && !WorkshopFrames.IsFrame(row.ItemId));
        if(missing.Length == 0)
            throw new InvalidOperationException(unknown > 0
                ? "No confirmed shortages. Refresh retainer inventories to resolve the unknown quantities."
                : retrievalPreview.Any(row => row.Missing is > 0 && WorkshopFrames.IsFrame(row.ItemId))
                    ? "Only submarine frames are missing. These stay in FC Workshop."
                    : "No missing items in the current Transfer preview.");
        OpenMarketShoppingRequirements(missing, string.IsNullOrWhiteSpace(retrievalName) ? "Transfer" : "Transfer · "+retrievalName);
        if(unknown > 0) PrintEquinox($"Where Is Cheap: {unknown} items with unknown retainer stock skipped.");
        ImGui.CloseCurrentPopup();
    }
    private void DrawRetrievalList()
    {
        DrawPlanCategoryRules();DrawTransferAmount();
        if(retrievalEntrust!=null&&!retrievalEntrustWithdrawal){DrawImportedEntrust();return;}
        if(retrievalEntrust!=null){if(ImGui.SmallButton("Entrust settings")){retrievalEntrustWithdrawal=false;retrievalPreviewDirty=true;return;}ImGui.SameLine();ImGui.TextDisabled("Withdraw plan items");MarketHelp("Uses the requested quantities below. Keep and protected-item settings apply only to Entrust. Category filters only restrict the saved item list.");}
        if(retrievalEntrust==null){
        ImGui.BeginDisabled(retrievalTransferAll);var modes=new[]{RetrievalMode.DirectIngredients,RetrievalMode.AllMaterials,RetrievalMode.CompletedItems,RetrievalMode.FinalItems};var mode=Array.IndexOf(modes,retrievalMode);if(mode<0)mode=2;
        ImGui.SetNextItemWidth(Math.Max(170,ImGui.GetContentRegionAvail().X-130));if(ImGui.Combo("##RetrievalMode",ref mode,"Recipe ingredients / workshop turn-ins\0All raw ingredients (expand subcrafts)\0Listed items themselves\0Workshop turn-ins / other items as listed\0")){retrievalMode=modes[mode];retrievalPreview=[];retrievalPreviewDirty=true;}
        if(ImGui.IsItemHovered())ImGui.SetTooltip("Recipe ingredients: gear → its direct recipe materials; workshop parts → all phase turn-ins. All raw ingredients: expand subcrafts as well. Listed items themselves: withdraw exactly what you entered, e.g. 600 finished ingots. Non-craftable items remain listed; no ingredients are invented.");
        ImGui.SameLine();ImGui.SetNextItemWidth(90);if(ImGui.InputInt("×",ref retrievalMultiplier)){retrievalMultiplier=Math.Clamp(retrievalMultiplier,1,RetainerRetrieval.MaxQuantity);retrievalPreview=[];retrievalPreviewDirty=true;}
        ImGui.EndDisabled();}else{ImGui.SetNextItemWidth(90);ImGui.InputInt("Quantity each",ref retrievalQuantity);retrievalQuantity=Math.Clamp(retrievalQuantity,1,RetainerRetrieval.MaxQuantity);ImGui.SameLine();if(linkedSelected == null && ImGui.SmallButton("Apply to all")){var allowed=FilteredPlanItems().Select(e=>e.ItemId).ToHashSet();retrievalItems=retrievalItems.Select(x=>allowed.Contains(x.ItemId)?x with{Quantity=retrievalQuantity}:x).ToArray();retrievalPreviewDirty=true;}MarketHelp("Set withdrawal quantities for the listed items. Keep amounts are unchanged. Individual quantities can be edited below.");}
        var quality=(int)retrievalQuality;ImGui.SetNextItemWidth(145);if(ImGui.Combo("##TransferQuality",ref quality,"Any quality (NQ + HQ)\0NQ only\0HQ only\0")){retrievalQuality=(RetrievalQuality)quality;retrievalPreviewDirty=true;}
        if(ImGui.IsItemHovered())ImGui.SetTooltip("Filters bag counts, recorded retainer stock and actual withdrawals. HQ only never substitutes NQ, including items such as crystals that have no HQ version.");
        if(ImGui.GetContentRegionAvail().X>370)ImGui.SameLine();DrawWithdrawTradableOption();
        if(ImGui.SmallButton("Preview"))RetrievalTry(()=>PreviewRetrieval());ImGui.SameLine();
        if(ImGui.SmallButton("Withdraw"))StartRetrieval(false);ImGui.SameLine();
        if(ImGui.SmallButton("Entrust…"))ImGui.OpenPopup("TransferEntrust");
        if(ImGui.BeginPopup("TransferEntrust")){DrawRetrievalSendControls(true);ImGui.EndPopup();}
        ImGui.SameLine();if(ImGui.SmallButton("Options…"))ImGui.OpenPopup("TransferOptions");
        if(ImGui.BeginPopup("TransferOptions")){
            if(retrievalEntrust==null&&ImGui.Checkbox("List includes outputs and subcrafts",ref retrievalIncludesSubcrafts)){retrievalPreviewDirty=true;retrievalPreview=[];}
            if(ImGui.Checkbox("Subtract matching items in bags",ref retrievalSubtract)){retrievalPreview=[];retrievalPreviewDirty=true;}
            if(ImGui.SmallButton("Preview selected"))RetrievalTry(()=>PreviewRetrieval(true));
            if(ImGui.SmallButton("Withdraw selected"))StartRetrieval(true);
            if(ImGui.SmallButton("Store listed gear · armoire first"))RetrievalTry(()=>StartGearStorage(FilteredPlanItems().Select(e=>e.ItemId),true,retrievalQuality,RetrievalTradeFilter,true));
            if(ImGui.SmallButton("Store selected gear · armoire first"))RetrievalTry(()=>StartGearStorage(FilteredPlanItems().Where(e=>retrievalSelected.Contains(e.ItemId)).Select(e=>e.ItemId),true,retrievalQuality,RetrievalTradeFilter,true));
            ImGui.BeginDisabled(retrievalTransferAll);
            if(ImGui.SmallButton("Where Is Cheap"))RetrievalTry(ShopMissingTransferItems);
            ImGui.EndDisabled();
            if(ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
                ImGui.SetTooltip(retrievalTransferAll ? "Choose Plan quantities to calculate missing items." : "Create a new shopping list with the missing quantities in this preview.");
            if(ImGui.SmallButton("Prepare Artisan list…"))RetrievalTry(PrepareRetrievalArtisanExport);
            if(ImGui.SmallButton("Send list to Item Trader…")){OpenGilTrader();if(gilTraderWindow.IsOpen&&!TraderRunning){gilItemsMode=true;gilReceive=false;try{LoadOrganizerTradeItems();}catch(Exception e){gilTradeNotice=e.Message;}}ImGui.CloseCurrentPopup();}
            MarketHelp("Review the listed items available in your bags, choose a player, then Send items in Trader.");ImGui.EndPopup();
        }
        DrawRetrievalArtisanExport();
        DrawRetrievalRecipeChoice();
        if(retrievalPreviewDirty && !organizerResizeGate.Active){retrievalPreviewDirty=false;RetrievalTry(()=>PreviewRetrieval(retrievalPreviewSelected,false));}
        if(!ImGui.BeginChild("RetrievalContents",new Vector2(0,Math.Max(80,ImGui.GetContentRegionAvail().Y-8)),false)){ImGui.EndChild();return;}
        if(retrievalError.Length>0)ImGui.TextWrapped(retrievalError);
        if(retrievalEntrust==null&&retrievalMode!=RetrievalMode.CompletedItems)DrawNonCraftableTransferNotice();
        ImGui.TextDisabled(retrievalPlan.Length+" items"+(retrievalPreviewSelected?" · selected only":""));
        if(retrievalPreview.Length>0&&ImGui.BeginTable("RetrievalPreview", 6, ImGuiTableFlags.SizingFixedFit | ImGuiTableFlags.RowBg | ImGuiTableFlags.BordersInnerH)){
            ImGui.TableSetupColumn("Item");foreach(var t in new[]{"Required","Bags used","To fetch","Retainers*","Missing*"})ImGui.TableSetupColumn(t);ImGui.TableHeadersRow();
            var previewRowHeight=ImGui.GetTextLineHeight()+4+ImGui.GetStyle().CellPadding.Y*2;var previewClip=ImGui.ImGuiListClipper();previewClip.Begin(retrievalPreview.Length,previewRowHeight);
            while(previewClip.Step())for(var previewIndex=previewClip.DisplayStart;previewIndex<previewClip.DisplayEnd;previewIndex++){var r=retrievalPreview[previewIndex];ImGui.TableNextRow(ImGuiTableRowFlags.None,previewRowHeight);ImGui.TableNextColumn();DrawOrganizerItemName(r.ItemId,r.Name,retrievalQuality==RetrievalQuality.HqOnly);
                if(ImGui.IsItemHovered())ImGui.SetTooltip(r.Name+"\n"+organizerPlanRows.HolderDetails(retrievalStock,retrievalQuality,r.ItemId));
                foreach(var t in new[]{retrievalTransferAll?"All":r.Required.ToString(),r.Held.ToString(),retrievalTransferAll?"All available":r.Need.ToString(),r.Available?.ToString()??(r.RecordedAvailable>0?r.RecordedAvailable+"+":"Unknown"),retrievalTransferAll?"—":r.Missing?.ToString()??"Unknown"}){ImGui.TableNextColumn();ImGui.TextUnformatted(t);}}
            previewClip.End();previewClip.Destroy();ImGui.EndTable();ImGui.TextDisabled("* Recorded stock");
            SameLineIfFits(32);
            WorkshopInfoHint("Hover an item to see its retainers. Use Preview to refresh counts.");}
        bool showSteps=retrievalCraftSteps.Length>0&&ImGui.CollapsingHeader("Subcrafts and outputs · craft order");
        if(retrievalCraftSteps.Length>0)
            WorkshopInfoHover("The ingredients above produce these items. No extra withdrawals are needed.");
        if(showSteps){
            var steps=ImGui.ImGuiListClipper();
            steps.Begin(retrievalCraftSteps.Length,ImGui.GetTextLineHeightWithSpacing()+4);
            while(steps.Step())for(var i=steps.DisplayStart;i<steps.DisplayEnd;i++){
                var step=retrievalCraftSteps[i];
                DrawRetrievalIcon(step.ItemId);
                ImGui.TextUnformatted($"{step.Name} · {step.Crafts} crafts → {step.Crafts*step.Yield} items");
                if(retrievalCatalog!.Recipes.TryGetValue(step.ItemId,out var alternatives)&&alternatives.Length>1){
                    ImGui.SameLine();
                    if(ImGui.SmallButton("Recipe##"+i))retrievalRecipeChoice=step.ItemId;
                }
            }
            steps.End();steps.Destroy();
        }
        if(retrievalItems.Length==0)ImGui.TextWrapped("Choose Plans → Saved lists / import / export, or Plans → Add items to build your own.");
        if(ImGui.CollapsingHeader("Edit requested items / selection"))
        if(ImGui.BeginTable("RetrievalItems", 4, ImGuiTableFlags.SizingFixedFit | ImGuiTableFlags.RowBg | ImGuiTableFlags.BordersInnerH)){
            foreach(var title in new[]{"Item","Quantity","Recipe",""})ImGui.TableSetupColumn(title);ImGui.TableHeadersRow();
            var editRows=VisibleTransferRows();
            var editHeight=Math.Max(ImGui.GetFrameHeight(),ImGui.GetTextLineHeight()+4)+ImGui.GetStyle().CellPadding.Y*2;
            var editClip=ImGui.ImGuiListClipper();editClip.Begin(editRows.Length,editHeight);
            while(editClip.Step())for(var i=editClip.DisplayStart;i<editClip.DisplayEnd;++i){
                var e=editRows[i];ImGui.PushID((int)e.ItemId);ImGui.TableNextRow(ImGuiTableRowFlags.None,editHeight);ImGui.TableNextColumn();var selected=retrievalSelected.Contains(e.ItemId);if(ImGui.Checkbox("##Selected",ref selected)){if(selected)retrievalSelected.Add(e.ItemId);else retrievalSelected.Remove(e.ItemId);if(retrievalPreviewSelected)retrievalPreviewDirty=true;}ImGui.SameLine();DrawOrganizerItemName(e.ItemId,e.Name,retrievalQuality==RetrievalQuality.HqOnly);ImGui.TableNextColumn();ImGui.BeginDisabled(linkedSelected != null);var q=e.Quantity;ImGui.SetNextItemWidth(ImGui.GetFontSize()*7);if(ImGui.InputInt("##Qty",ref q)){retrievalItems=retrievalItems.Select(x=>x.ItemId==e.ItemId?x with{Quantity=Math.Clamp(q,1,RetainerRetrieval.MaxQuantity)}:x).ToArray();retrievalPreview=[];retrievalPreviewDirty=true;}
                ImGui.TableNextColumn();if(retrievalCatalog!.Recipes.TryGetValue(e.ItemId,out var choices)&&ImGui.BeginCombo("##Recipe",e.RecipeId>0?e.RecipeId.ToString():"Auto")){foreach(var choice in choices)if(ImGui.Selectable(choice.Job+" · "+choice.Id+" · yield "+choice.Yield,e.RecipeId==choice.Id)){retrievalRecipeOverrides[e.ItemId]=choice.Id;retrievalItems=retrievalItems.Select(x=>x.ItemId==e.ItemId?x with{RecipeId=choice.Id}:x).ToArray();retrievalPreviewDirty=true;}ImGui.EndCombo();}else if(!retrievalCatalog.Recipes.ContainsKey(e.ItemId)){ImGui.TextDisabled("—");MarketHelp("No crafting recipe; transferred as listed.");}ImGui.TableNextColumn();if(ImGui.SmallButton("Remove"))RemovePlanItem(e.ItemId);ImGui.EndDisabled();ImGui.PopID();}
            editClip.End();editClip.Destroy();ImGui.EndTable();}
        ImGui.EndChild();
    }
    private void DrawRetrievalIcon(uint item)=>DrawItemRowIcon(item);
    private void DrawPlanIcons(RetrievalPreset plan)
    {
        for(int i=0;i<Math.Min(3,plan.Items.Length);i++)
            DrawItemRowIcon(plan.Items[i].ItemId,plan.Quality==RetrievalQuality.HqOnly,compact:true);
    }
    private void SelectRetrievalPreset(RetrievalPreset p) => SelectRetrievalPreset(p, null);

    private void SelectRetrievalPreset(RetrievalPreset p, LinkedPlanSelection? link)
    {
        ResetPlanEditor();
        linkedPending = null;
        linkedSelected = link;
        retrievalExportSteps = [];
        retrievalTransferAll=false;retrievalFilterCategories=p.FilterPlanCategories??(p.SendCategories?.Length>0);InvalidateOrganizePreview();
        retrievalCategoryWithdraw=Math.Clamp(p.CategoryWithdrawQuantity,1,RetainerRetrieval.MaxQuantity);retrievalCategoryKeep=Math.Clamp(p.CategoryKeepQuantity,0,RetainerRetrieval.MaxQuantity);
        CancelCraftingWithdrawal("");
        retrievalEditingPreset=link == null && config.RetrievalPresets.Any(x=>x.Name==p.Name)?p.Name:null;
        retrievalEntrustWithdrawal=false;retrievalEntrust=p.Entrust is {} entrust?new(new(entrust.Keep),new(entrust.CategoryKeep),[..entrust.Protected]):null;retrievalItems=p.Items.ToArray();retrievalSelected.Clear();foreach(var e in retrievalItems)retrievalSelected.Add(e.ItemId);
        retrievalRecipeOverrides.Clear();foreach(var pair in p.RecipeChoices??[])retrievalRecipeOverrides[pair.Key]=pair.Value;retrievalRecipeChoice=0;retrievalMode=p.Mode;retrievalQuality=p.Quality;retrievalPreviewSelected=false;retrievalPlan=[];retrievalCraftSteps=[];retrievalPickItems=false;retrievalPickLast=0;retrievalName=p.Name;retrievalSendTo=p.DestinationRetainer;retrievalSendCategories.Clear();foreach(var category in p.SendCategories??[])retrievalSendCategories.Add(category);retrievalMultiplier=p.Multiplier;retrievalIncludesSubcrafts=p.IncludesSubcrafts;retrievalPreview=[];retrievalPreviewDirty=true;retrievalShowList=true;
    }
    private void DrawRetrievalPresetContents(RetrievalPreset p)
    {
        if(!ImGui.IsItemHovered())return;
        ImGui.BeginTooltip();ImGui.TextUnformatted(p.Name+" · ×"+p.Multiplier);
        foreach(var e in p.Items.Take(30)){DrawItemRowIcon(e.ItemId,p.Quality==RetrievalQuality.HqOnly,preview:false);ImGui.TextUnformatted($"{(long)e.Quantity*p.Multiplier:N0} × {e.Name}");}
        if(p.Items.Length>30)ImGui.TextDisabled("Open to see all "+p.Items.Length+" items");ImGui.EndTooltip();
    }

    private bool retrievalFilteredClearSaved;
    private void ClearFilteredRetrievalSources()
    {
        RequireEditablePlan();
        var ids=(retrievalSource switch {
            2=>retrievalSearchWorkshop.SelectMany(p=>p.Items).Select(e=>e.ItemId),
            1=>retrievalSearchRecipes.Select(e=>e.ItemId),
            _=>retrievalSearchItems.Select(e=>e.Key)
        }).ToHashSet();
        if(!retrievalItems.Any(e=>ids.Contains(e.ItemId)))return;
        retrievalCleared=new(retrievalName,retrievalItems.ToArray(),retrievalMultiplier,retrievalIncludesSubcrafts,Mode:retrievalMode,RecipeChoices:new(retrievalRecipeOverrides),Quality:retrievalQuality,DestinationRetainer:retrievalSendTo,SendCategories:retrievalSendCategories.ToArray(),CategoryWithdrawQuantity:retrievalCategoryWithdraw,CategoryKeepQuantity:retrievalCategoryKeep,FilterPlanCategories:retrievalFilterCategories,Entrust:retrievalEntrust);
        linkedCleared=null;
        retrievalFilteredClearSaved=retrievalEditingPreset!=null;
        retrievalItems=retrievalItems.Where(e=>!ids.Contains(e.ItemId)).ToArray();retrievalSelected.ExceptWith(ids);
        foreach(var id in ids)retrievalRecipeOverrides.Remove(id);
        retrievalPreview=[];retrievalPlan=[];retrievalCraftSteps=[];retrievalExportSteps=[];retrievalRecipeChoice=0;retrievalPreviewDirty=true;
        InvalidateOrganizePreview();if(retrievalFilteredClearSaved)SaveRetrievalPreset();
    }
    private void UndoRetrievalClear(bool sources=false)
    {
        if(retrievalCleared==null)return;var save=retrievalFilteredClearSaved;
        SelectRetrievalPreset(retrievalCleared,linkedCleared);linkedCleared=null;if(save)SaveRetrievalPreset();
        retrievalCleared=null;retrievalFilteredClearSaved=false;if(sources)retrievalShowList=false;
    }
    private void ClearRetrievalList()
    {
        ResetPlanEditor();
        linkedCleared = linkedSelected;
        linkedSelected = null;
        linkedPending = null;
        retrievalFilteredClearSaved=false;
        retrievalTransferAll=false;retrievalCleared=new(retrievalName,retrievalItems.ToArray(),retrievalMultiplier,retrievalIncludesSubcrafts,Mode:retrievalMode,RecipeChoices:new(retrievalRecipeOverrides),Quality:retrievalQuality,DestinationRetainer:retrievalSendTo,SendCategories:retrievalSendCategories.ToArray(),CategoryWithdrawQuantity:retrievalCategoryWithdraw,CategoryKeepQuantity:retrievalCategoryKeep,FilterPlanCategories:retrievalFilterCategories,Entrust:retrievalEntrust);retrievalPickItems=false;retrievalPickLast=0;retrievalItems=[];retrievalPreviewSelected=false;retrievalSelected.Clear();retrievalPlan=[];retrievalPreview=[];retrievalCraftSteps=[];retrievalExportSteps=[];retrievalRecipeChoice=0;retrievalRecipeOverrides.Clear();retrievalError="";retrievalPreviewDirty=true;retrievalName="New list";retrievalEditingPreset=null;retrievalMultiplier=1;retrievalIncludesSubcrafts=false;retrievalMode=RetrievalMode.DirectIngredients;retrievalQuality=RetrievalQuality.Any;retrievalSendTo=0;retrievalSendCategories.Clear();retrievalFilterCategories=false;retrievalCategoryWithdraw=1;retrievalCategoryKeep=0;retrievalEntrust=null;retrievalEntrustWithdrawal=false;
        InvalidateOrganizePreview();
    }
    private void AddAllRetrievalSources()
    {
        IEnumerable<RetrievalEntry> matches=retrievalSource switch{
            2=>retrievalSearchWorkshop.SelectMany(p=>p.Items).Select(e=>e with{Quantity=checked(e.Quantity*retrievalQuantity)}),
            1=>retrievalSearchRecipes.DistinctBy(r=>r.ItemId).Select(r=>new RetrievalEntry(r.ItemId,retrievalCatalog!.Names[r.ItemId],retrievalQuantity,r.Id)),
            _=>retrievalSearchItems.Select(e=>new RetrievalEntry(e.Key,e.Value,retrievalQuantity))
        };
        var additions=RetainerRetrieval.Additions(retrievalItems,matches);
        if(additions.Length>0)AddRetrieval(additions);
    }

    private void DrawRetrievalSources()
    {
        if(ImGui.BeginTable("SourceFilters", 2, ImGuiTableFlags.SizingFixedFit)){
            ImGui.TableSetupColumn("Search");ImGui.TableSetupColumn("Filters");
            ImGui.TableNextRow();ImGui.TableNextColumn();ImGui.SetNextItemWidth(ImGui.GetFontSize()*10);ImGui.InputTextWithHint("##SourceSearch","Search items…",ref retrievalSearch,100);
            ImGui.TableNextColumn();ImGui.SetNextItemWidth(ImGui.GetFontSize()*10);ImGui.Combo("##Source",ref retrievalSource,"All items\0Crafting logs\0FC workshop turn-ins\0");MarketHelp("Item source");
            ImGui.TableNextRow();ImGui.TableNextColumn();ImGui.SetNextItemWidth(ImGui.GetFontSize()*10);
            if(DrawStorageCategoryPicker("##SourceCategories",retrievalSourceCategories,retrievalSourceAllCategories?"All categories":"None selected")){retrievalSourceAllCategories=false;retrievalLastFilter="";}
            ImGui.TableNextColumn();ImGui.SetNextItemWidth(ImGui.GetFontSize()*7);ImGui.InputInt("##Quantity",ref retrievalQuantity);retrievalQuantity=Math.Clamp(retrievalQuantity,1,RetainerRetrieval.MaxQuantity);MarketHelp("Quantity to add per item");
            if(retrievalSource==1){ImGui.TableNextRow();ImGui.TableNextColumn();ImGui.SetNextItemWidth(ImGui.GetFontSize()*10);if(ImGui.BeginCombo("##Craft",retrievalJob)){foreach(var job in new[]{"All crafting logs"}.Concat(retrievalCatalog!.Recipes.Values.SelectMany(x=>x).Select(x=>x.Job).Distinct().Order()))if(ImGui.Selectable(job,retrievalJob==job))retrievalJob=job;ImGui.EndCombo();}}
            ImGui.EndTable();
        }
        bool MatchesCategory(uint id)=>retrievalSourceAllCategories||retrievalSourceCategories.Contains(OrganizeCategory(id));
        var key=retrievalSource+"|"+retrievalSearch+"|"+retrievalJob+"|"+retrievalSourceAllCategories+"|"+string.Join(",",retrievalSourceCategories.Order());
        if(key!=retrievalLastFilter){retrievalLastFilter=key;retrievalSearchPage=0;retrievalSearchWorkshop=retrievalCatalog!.Workshop.Where(x=>(retrievalSourceAllCategories||x.Items.Any(e=>MatchesCategory(e.ItemId)))&&x.Name.Contains(retrievalSearch,StringComparison.OrdinalIgnoreCase)).ToArray();retrievalSearchItems=retrievalCatalog!.Names.Where(x=>x.Value.Contains(retrievalSearch,StringComparison.OrdinalIgnoreCase)&&MatchesCategory(x.Key)).OrderBy(x=>x.Value).ThenBy(x=>x.Key).ToArray();retrievalSearchRecipes=retrievalCatalog.Recipes.Values.SelectMany(x=>x).Where(x=>MatchesCategory(x.ItemId)&&(retrievalJob=="All crafting logs"||x.Job==retrievalJob)&&retrievalCatalog.Names[x.ItemId].Contains(retrievalSearch,StringComparison.OrdinalIgnoreCase)).OrderBy(x=>retrievalCatalog.Names[x.ItemId]).ThenBy(x=>x.Id).ToArray();}
        var total=retrievalSource==2?retrievalSearchWorkshop.Length:retrievalSource==1?retrievalSearchRecipes.Length:retrievalSearchItems.Length;
        ImGui.BeginDisabled(total==0);if(ImGui.SmallButton("Add all"))RetrievalTry(AddAllRetrievalSources);ImGui.EndDisabled();
        MarketHelp("Add matching results across every page using the quantity above. Existing plan items keep their quantities; duplicate recipe outputs are added once. Workshop projects contribute their turn-in items. Nothing moves until you run a transfer.");
        ImGui.SameLine();ImGui.BeginDisabled(retrievalItems.Length==0);if(ImGui.SmallButton("Clear all"))RetrievalTry(ClearFilteredRetrievalSources);ImGui.EndDisabled();
        MarketHelp("Remove only items matching these search / category / source filters across all result pages. Hidden plan items and plan settings stay unchanged. Undo clear restores removed items.");
        if(retrievalCleared!=null){ImGui.SameLine();if(ImGui.SmallButton("Undo clear##Sources")){RetrievalTry(()=>UndoRetrievalClear(sources:true));}}
        ImGui.SameLine();if(ImGui.SmallButton("Save plan…"))ImGui.OpenPopup("SaveSourcePlan");
        if(ImGui.BeginPopup("SaveSourcePlan")){ImGui.SetNextItemWidth(220);ImGui.InputText("Name",ref retrievalName,100);if(ImGui.Button("Save"))RetrievalTry(()=>{SaveRetrievalPreset();ImGui.CloseCurrentPopup();});ImGui.EndPopup();}
        var pages=Math.Max(1,(total+79)/80);retrievalSearchPage=Math.Clamp(retrievalSearchPage,0,pages-1);
        ImGui.BeginDisabled(retrievalSearchPage==0);if(ImGui.SmallButton("Previous"))retrievalSearchPage--;ImGui.EndDisabled();ImGui.SameLine();
        ImGui.TextUnformatted($"Page {retrievalSearchPage+1}/{pages} · {total:N0} results");ImGui.SameLine();
        ImGui.BeginDisabled(retrievalSearchPage+1>=pages);if(ImGui.SmallButton("Next"))retrievalSearchPage++;ImGui.EndDisabled();
        ImGui.SameLine();if(ImGui.SmallButton("Reset filters")){retrievalSearch="";retrievalSourceCategories.Clear();retrievalSourceAllCategories=true;retrievalJob="All crafting logs";retrievalLastFilter="";}
        MarketHelp("Click or Shift-hover to add; Alt-hover to remove. Recipe information is shown on hover.");
        ImGui.BeginChild("SourceResults",new Vector2(0,Math.Max(80,ImGui.GetContentRegionAvail().Y-8)),false);
        if(total==0 && !retrievalSourceAllCategories && retrievalSourceCategories.Count==0){
            ImGui.TextDisabled("No categories selected.");
            ImGui.SameLine();
            if(ImGui.SmallButton("Show all categories")){retrievalSourceAllCategories=true;retrievalLastFilter="";}
        }
        else if(total==0){ImGui.TextDisabled("No matches in this source.");if(retrievalSource==1&&retrievalSearchWorkshop.Length>0){ImGui.TextWrapped("These are FC workshop projects, rather than ordinary crafting recipes.");if(ImGui.SmallButton("Show workshop turn-ins"))retrievalSource=2;}}
        if(retrievalSource==2){foreach(var p in retrievalSearchWorkshop.Skip(retrievalSearchPage*80).Take(80)){
            if(retrievalCatalog!.WorkshopOutputs.TryGetValue(p,out var output))DrawItemRowIcon(output);else DrawPlanIcons(p);
            if(ImGui.Selectable(p.Name))RetrievalTry(()=>AddRetrieval(p.Items.Select(x=>x with{Quantity=checked(x.Quantity*retrievalQuantity)}).ToArray()));DrawRetrievalPresetContents(p);}}
        else if(retrievalSource==1){foreach(var r in retrievalSearchRecipes.Skip(retrievalSearchPage*80).Take(80)){DrawRetrievalIcon(r.ItemId);if(ImGui.Selectable(retrievalCatalog!.Names[r.ItemId]+" · "+r.Job+" · yield "+r.Yield+"##"+r.Id))RetrievalTry(()=>AddRetrieval([new(r.ItemId,retrievalCatalog.Names[r.ItemId],retrievalQuantity,r.Id)]));PickOrganizerRow(r.ItemId,retrievalCatalog.Names[r.ItemId],r.Id);}}
        else foreach(var e in retrievalSearchItems.Skip(retrievalSearchPage*80).Take(80)){DrawRetrievalIcon(e.Key);if(ImGui.Selectable(e.Value+"##"+e.Key))RetrievalTry(()=>AddRetrieval([new(e.Key,e.Value,retrievalQuantity)]));PickOrganizerRow(e.Key,e.Value);MarketHelp(retrievalCatalog!.Recipes.ContainsKey(e.Key)?"Craftable":retrievalCatalog.WorkshopByItem.ContainsKey(e.Key)?"Workshop turn-ins":retrievalCatalog.Outfits.ContainsKey(e.Key)?"Outfit pieces":"No crafting recipe");}
        ImGui.EndChild();
    }
    private string retrievalListSearch="";
    private void DrawRetrievalPresets()
    {
        ImGui.SetNextItemWidth(-1);ImGui.InputTextWithHint("##ListSearch","Find a saved or Artisan list…",ref retrievalListSearch,100);
        if(!ImGui.BeginTabBar("ListSources"))return;
        if(ImGui.BeginTabItem("Saved")){
            ImGui.BeginChild("SavedPlanRows",new(0,Math.Max(80,ImGui.GetContentRegionAvail().Y-8)),false);
            foreach(var p in config.RetrievalPresets.Where(p=>p.Name.Contains(retrievalListSearch,StringComparison.OrdinalIgnoreCase)).ToArray()){
                ImGui.PushID(p.Name);if(ImGui.SmallButton("Edit"))OpenSavedPlan(p,true);ImGui.SameLine();
                if(ImGui.SmallButton("+"))RetrievalTry(()=>AddRetrieval(p.Items.Select(e=>e with{Quantity=checked(e.Quantity*p.Multiplier)}).ToArray()));MarketHelp("Add this list to the current plan");ImGui.SameLine();
                if(ImGui.SmallButton("…"))ImGui.OpenPopup("SavedPlanOptions");if(ImGui.BeginPopup("SavedPlanOptions")){
                    if(ImGui.MenuItem("Delete saved plan")){
                        if(retrievalEditingPreset==p.Name){ResetPlanEditor();retrievalEditingPreset=null;}
                        config.RetrievalPresets.Remove(p);SaveConfiguration();
                    }
                    ImGui.EndPopup();
                }ImGui.SameLine();
                DrawPlanIcons(p);ImGui.TextUnformatted(linkedPlans.LocalLabel(p.Name));DrawRetrievalPresetContents(p);ImGui.PopID();
            }
            var linked = DrawLinkedRows(retrievalListSearch, true);
            if (libraryError.Length != 0) ImGui.TextWrapped(libraryError);
            else if (config.RetrievalPresets.Count == 0 && linked == 0)
                ImGui.TextDisabled(libraryScope != "" && libraryReceived == default ? "Checking Journal plans…" : "No matching saved plans.");
            ImGui.EndChild();ImGui.EndTabItem();
        }
        if(ImGui.BeginTabItem("Artisan")){
            if(!retrievalArtisanRequested)LoadRetrievalArtisan();
            if(ImGui.SmallButton("Refresh"))LoadRetrievalArtisan();ImGui.SameLine();ImGui.TextDisabled($"{retrievalArtisan.Length} lists");MarketHelp(retrievalArtisanConnection+"\n"+retrievalArtisanNotice+"\nSave edits in Artisan before refreshing.");
            ImGui.BeginChild("ArtisanPlanRows",new(0,Math.Max(80,ImGui.GetContentRegionAvail().Y-8)),false);
            foreach(var p in retrievalArtisan.Where(p=>p.Name.Contains(retrievalListSearch,StringComparison.OrdinalIgnoreCase))){
                ImGui.PushID(p.Name+"|"+p.ArtisanPreset);if(ImGui.SmallButton("Load"))SelectRetrievalPreset(p);ImGui.SameLine();if(ImGui.SmallButton("+"))RetrievalTry(()=>AddRetrieval(p.Items));ImGui.SameLine();DrawPlanIcons(p);ImGui.TextUnformatted(p.Name);DrawRetrievalPresetContents(p);ImGui.PopID();
            }
            foreach(var name in retrievalArtisanLive.Where(n=>!retrievalArtisan.Any(p=>p.Name==n)&&n.Contains(retrievalListSearch,StringComparison.OrdinalIgnoreCase))){ImGui.TextDisabled(name+" · unavailable");MarketHelp("Save this list in Artisan, then Refresh. No partial contents are used.");}
            ImGui.EndChild();ImGui.EndTabItem();
        }
        if(ImGui.BeginTabItem("Import / export")){
            ImGui.BeginChild("ImportControls",new(0,Math.Max(80,ImGui.GetContentRegionAvail().Y-8)),false);
        // Keep a large clipboard import intact without feeding megabytes to ImGui every frame.
        if(retrievalPaste.Length>100_000){
            ImGui.TextWrapped($"Large list ready to import · {retrievalPaste.Length:N0} characters");
            if(ImGui.SmallButton("Clear pasted list"))retrievalPaste="";
        }else ImGui.InputTextMultiline("##PasteList",ref retrievalPaste,2_000_001,new Vector2(-1,130));
        if(ImGui.Button("Paste clipboard"))retrievalPaste=ImGui.GetClipboardText();ImGui.SameLine();if(ImGui.Button("Import as new plan"))RetrievalTry(ImportRetrievalAsNewPlan);ImGui.SameLine();if(ImGui.Button("Add to current list"))RetrievalTry(()=>{var list=RetainerRetrieval.Import(retrievalPaste,ResolveRetrievalItem,ReadAutoRetainerProtection);if(retrievalItems.Length==0)SelectRetrievalPreset(list);else{if(list.Entrust!=null||retrievalEntrust!=null)throw new ArgumentException("Clear the current list before importing an Entrust plan; Undo clear keeps your previous list.");if(list.IncludesSubcrafts!=retrievalIncludesSubcrafts)throw new ArgumentException("Start a new list before importing a preset with a different subcraft interpretation.");AddRetrieval(list.Items.Select(e=>e with{Quantity=checked(e.Quantity*list.Multiplier)}).ToArray());}});
        if(ImGui.Button("Export preset to clipboard"))RetrievalTry(()=>ImGui.SetClipboardText(RetainerRetrieval.Export(new(retrievalName,retrievalItems,retrievalMultiplier,retrievalIncludesSubcrafts,Mode:retrievalMode,RecipeChoices:new(retrievalRecipeOverrides),Quality:retrievalQuality,DestinationRetainer:retrievalSendTo,SendCategories:retrievalSendCategories.ToArray(),CategoryWithdrawQuantity:retrievalCategoryWithdraw,CategoryKeepQuantity:retrievalCategoryKeep,FilterPlanCategories:retrievalFilterCategories,Entrust:retrievalEntrust))));ImGui.SameLine();if(ImGui.Button("Copy plain list"))ImGui.SetClipboardText(string.Join("\n",FilteredPlanItems().Select(e=>$"{e.Quantity}x {e.Name}")));
        ImGui.TextWrapped("Import as new plan saves your current work separately.");
        SameLineIfFits(32);
        WorkshopInfoHint("Paste an AutoRetainer plan, an Equinox preset or a list of items and quantities.");
            ImGui.EndChild();ImGui.EndTabItem();
        }
        ImGui.EndTabBar();
    }
}






