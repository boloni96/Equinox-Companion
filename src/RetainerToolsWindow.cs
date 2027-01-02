using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Windowing;
using Dalamud.Game.ClientState.Conditions;
using FFXIVClientStructs.FFXIV.Client.Game;
namespace EquinoxCompanion;
public sealed partial class Plugin
{
    private RetainerToolsWindow retainerToolsWindow=null!;
    private Vector2 retainerToolbarPosition,retainerToolbarSize;
    private int retainerToolbarFrame=-1;
    private bool retainerToolsWasOpen;private string? retrievalEditingPreset;
    private sealed class RetainerToolsWindow(Plugin p):Window("Retainer tools · Equinox###EquinoxRetainerTools",ImGuiWindowFlags.AlwaysAutoResize|ImGuiWindowFlags.NoDecoration|ImGuiWindowFlags.NoSavedSettings|ImGuiWindowFlags.NoFocusOnAppearing)
    {
        // The list anchor disappears when Ventures owns the sale editor.
        // Leave the user's toolbar setting alone and restore it automatically.
        public override bool DrawConditions()=>!p.VenturePostingActive;
        public override void Draw()=>p.MeasureWindow(WindowName,DrawMeasuredContent,resizable:false);
        private void DrawMeasuredContent()
        {
            p.DrawRetainerTools();
            p.DrawRetainerGilTotal();
            p.retainerToolbarPosition=ImGui.GetWindowPos();
            p.retainerToolbarSize=ImGui.GetWindowSize();
            p.retainerToolbarFrame=ImGui.GetFrameCount();
        }
        public override void OnClose()=>p.MeasureWindow(WindowName,OnCloseMeasured,"OnClose");
        private void OnCloseMeasured(){p.retrievalPickItems=false;}
        public override unsafe void PreDraw()=>p.MeasureWindow(WindowName,PreDrawMeasured,"PreDraw");
        private unsafe void PreDrawMeasured()
        {
            var a=SellerAddon("RetainerList");
            if(a!=null){
                var viewport=ImGui.GetMainViewport();
                var position=new Vector2(Math.Max(0,(int)a->X),Math.Max(0,a->Y+a->GetScaledHeight(true)+4));
                if(p.DockBellSeller && p.sellerWindow.IsOpen && p.retainerToolbarSize.X>0){
                    // Keep both tools together below the list, even near the right screen edge.
                    var pairWidth=p.retainerToolbarSize.X+BellSellerGap+BellSellerWidth;
                    if(pairWidth<=viewport.Size.X)position.X=Math.Min(position.X,viewport.Size.X-pairWidth);
                }
                Position=ForceMainWindow?position:viewport.Pos+position;
                PositionCondition=ImGuiCond.Always;
            }else Position=null;
            RespectCloseHotkey=false;AllowPinning=false;PushRetainerToolbarStyle();
        }
        public override void PostDraw()=>p.MeasureWindow(WindowName,PostDrawMeasured,"PostDraw");
        private void PostDrawMeasured(){ImGui.PopStyleVar(2);ImGui.PopStyleColor(7);}
    }
    private static unsafe bool RetainerToolsContext(){var rm=RetainerManager.Instance();return SellerAddon("RetainerList")!=null||(rm!=null&&RetrieverActive(rm->LastSelectedRetainerId));}
    private void SaveRetrievalPreset()
    {
        RequireEditablePlan();
        if(string.IsNullOrWhiteSpace(retrievalName))throw new ArgumentException("Name this plan first.");
        var at=config.RetrievalPresets.FindIndex(x=>x.Name==(retrievalEditingPreset??retrievalName));
        var p=new RetrievalPreset(retrievalName,RetainerRetrieval.Combine(retrievalItems),retrievalMultiplier,retrievalIncludesSubcrafts,ArtisanPreset:at>=0&&config.RetrievalPresets[at].ArtisanPreset,Mode:retrievalMode,RecipeChoices:new(retrievalRecipeOverrides),Quality:retrievalQuality,DestinationRetainer:retrievalSendTo,SendCategories:retrievalSendCategories.ToArray(),CategoryWithdrawQuantity:retrievalCategoryWithdraw,CategoryKeepQuantity:retrievalCategoryKeep,FilterPlanCategories:retrievalFilterCategories,Entrust:retrievalEntrust,PlanId:at>=0?config.RetrievalPresets[at].PlanId:Guid.NewGuid().ToString("N"));
        if(config.RetrievalPresets.Any(x=>x.Name==p.Name)&&at!=config.RetrievalPresets.FindIndex(x=>x.Name==p.Name))throw new ArgumentException("Another plan already has this name.");
        if(at>=0)config.RetrievalPresets[at]=p;else if(config.RetrievalPresets.Count<25)config.RetrievalPresets.Add(p);else throw new ArgumentException("Maximum 25 presets.");
        retrievalEditingPreset=p.Name;SaveConfiguration();InvalidateOrganizePreview();
    }
    private void DrawRetrievalPlanSelector(bool compact=false)
    {
        ShowLinkedPlanLists();
        var title = linkedPending != null ? "Loading · " + (LinkedTarget?.Label ?? "shared plan")
            : linkedSelected?.Label ?? (NoOrganizerPlan ? "No plan · all retainer items" : retrievalEditingPreset != null ? linkedPlans.LocalLabel(retrievalEditingPreset) : retrievalName);
        ImGui.SetNextItemWidth(compact?200:220);
        if(ImGui.BeginCombo(compact?"##ToolbarPlan":"Plan",title)){
            DrawSavedPlanSearch();
            if(string.IsNullOrWhiteSpace(planNameSearch)&&ImGui.Selectable("No plan · all retainer items",NoOrganizerPlan)&&!NoOrganizerPlan)RetrievalTry(()=>{if(retrievalEditingPreset!=null)SaveRetrievalPreset();ClearRetrievalList();InvalidateOrganizePreview();});
            var plans=MatchingSavedPlans();
            foreach(var plan in plans){DrawPlanIcons(plan);if(ImGui.Selectable(linkedPlans.LocalLabel(plan.Name),retrievalEditingPreset==plan.Name))OpenSavedPlan(plan,false);DrawRetrievalPresetContents(plan);}
            var shared = DrawLinkedRows(planNameSearch, false);
            if (libraryScope != "" && libraryError.Length > 0)
            {
                ImGui.TextWrapped(libraryError);
                if (ImGui.SmallButton("Retry sync")) libraryRetry = libraryPoll = default;
            }
            else if (libraryScope != "" && libraryReceived == default) ImGui.TextDisabled("Checking Journal plans…");
            else if (plans.Length == 0 && shared == 0) ImGui.TextDisabled("No matching saved plans.");
            ImGui.EndCombo();
        }
        if (ImGui.IsItemHovered() && (linkedSelected != null || linkedPending != null))
            ImGui.SetTooltip(title + "\nEdits saved on the original client sync automatically. Your transfer settings stay local.");
        else if(ImGui.IsItemHovered())ImGui.SetTooltip("Choose No plan to organize all retainer items using movement filters, or select a saved plan to restrict eligible items. Choose Edit to add or remove items with Shift or Alt while hovering an inventory. HQ/NQ and crafting modes remain part of the plan.");
    }
    private unsafe void TickRetainerTools(DateTimeOffset now)
    {
        // The game also uses this occupied flag for FC chest interaction.
        var open=(config.EnableRetriever||VoyagesPaired&&SellerAddon("RetainerList")!=null)&&Player.IsLoaded&&Conditions[ConditionFlag.OccupiedSummoningBell]&&SellerAddon("FreeCompanyChest")==null;
        if(open&&config.EnableRetriever&&retrievalPreviewOwner!=Player.ContentId){retrievalPreviewOwner=Player.ContentId;retrievalStock=[];retrievalStockComplete=false;retrievalPreview=[];retrievalPlan=[];retrievalPreviewDirty=true;retrievalRefreshPending=true;}
        if(open&&!retainerToolsWasOpen){retainerToolsWindow.IsOpen=true;if(config.EnableRetriever){retrievalRefreshPending=true;LoadRetrievalCatalog();}}
        if(!open){retainerToolsWindow.IsOpen=false;if(!retrieverWindow.IsOpen)retrievalPickItems=false;}
        retainerToolsWasOpen=open;
        if(retrievalCatalogTask?.IsCompleted==true){try{retrievalCatalog=retrievalCatalogTask.GetAwaiter().GetResult();}catch(Exception e){retrievalError=e.Message;}retrievalCatalogTask=null;retrievalPreviewDirty=true;}
        if(open&&config.EnableRetriever&&(retrievalRefreshPending||retrievalDisplayPass!=null)&&(!retrieverWindow.IsOpen||!organizerResizeGate.Active)&&!organizeRunning&&!retrievalRun.Running&&!retainerGilRunning)
            RetrievalTry(StepRetrievalDisplay);
    }
    private bool retainerToolsMaterials=true;
    private int retainerMaterialRowsDrawn;
    private unsafe void DrawRetainerTools()
    {
        retainerMaterialRowsDrawn=0;
        var busy=craftingWithdrawalPending||organizeRunning||retrievalRun.Running||chestRunning||retainerGilRunning;
        if(!config.EnableRetriever){DrawVentureBellButton(busy);return;}
        ImGui.BeginDisabled(busy);DrawRetrievalPlanSelector(true);ImGui.SameLine();
        ImGui.BeginDisabled(linkedPending != null);
        if(ImGui.SmallButton(linkedSelected == null ? "Edit" : "View")){OpenRetriever();OpenPlanEditor();}
        ImGui.EndDisabled();
        MarketHelp("Search and edit the current plan in Equinox Organizer.");
        ImGui.EndDisabled();ImGui.SameLine();
        if(ImGui.SmallButton("...##RetainerOptions"))ImGui.OpenPopup("Retainer plan options");
        MarketHelp("Crafting mode, HQ/NQ, entrust destination and inventory item picking.");ImGui.SameLine();
        if(ImGui.SmallButton("×##HideRetainerTools")){retainerToolsWindow.IsOpen=false;retrievalPickItems=false;}
        MarketHelp("Hide this toolbar until the next summoning bell visit.");
        if(SellerAddon("RetainerList")!=null){ImGui.SameLine();DrawVentureBellButton(busy);}
        DrawLinkedStatus();
        ImGui.BeginDisabled(VentureBusy);
        ImGui.BeginDisabled(busy||retrievalCatalog==null||LinkedWaiting);
        if(ImGui.SmallButton("Withdraw")){if(retrievalEntrust!=null){retrievalEntrustWithdrawal=true;retrievalPreviewDirty=true;OpenRetriever();FinishPlanEditor();retrievalShowList=true;}else StartRetrieval(false);}MarketHelp("Withdraw the calculated materials below, respecting the plan's quality and bag subtraction settings.");ImGui.SameLine();
        if(ImGui.SmallButton("Entrust"))SendRetrievalList(false);MarketHelp("Entrust the calculated quantities from your bags to the plan's destination. Entrust categories, if selected, are additional.");ImGui.SameLine();
        if(ImGui.SmallButton("Gil"))StartRetainerGil();MarketHelp("Withdraw available gil from the open retainer, or all retainers from the retainer list. Checks your gil cap.");
        ImGui.EndDisabled();ImGui.SameLine();
        if(ImGui.SmallButton(retainerToolsMaterials?"Hide materials":"Materials"))retainerToolsMaterials=!retainerToolsMaterials;
        if(busy){ImGui.SameLine();if(ImGui.SmallButton("Stop")){CancelCraftingWithdrawal("Stopped by you.");StopRetainerGil("Stopped by you.");if(organizeRunning)StopOrganize("Stopped by you.");if(retrievalRun.Running)retrievalRun.Stop("Stopped by you.");}}
        if(ImGui.BeginPopup("Retainer plan options")){
            ImGui.BeginDisabled(busy);
            var changed=false;
            var modes=new[]{RetrievalMode.DirectIngredients,RetrievalMode.AllMaterials,RetrievalMode.CompletedItems,RetrievalMode.FinalItems};
            var mode=Array.IndexOf(modes,retrievalMode);ImGui.SetNextItemWidth(300);
            if(ImGui.Combo("Mode",ref mode,"Recipe ingredients / workshop turn-ins\0All raw ingredients (expand subcrafts)\0Listed items themselves\0Workshop turn-ins / other items as listed\0")){retrievalMode=modes[mode];changed=true;}
            MarketHelp("Workshop turn-ins are the finished ingots, rivets and lumber for all phases. Raw ingredients also expand their recipes. Listed items themselves keeps the submarine parts.");
            var quality=(int)retrievalQuality;ImGui.SetNextItemWidth(160);
            if(ImGui.Combo("Quality",ref quality,"Any quality\0NQ only\0HQ only\0")){retrievalQuality=(RetrievalQuality)quality;changed=true;}
            ImGui.SetNextItemWidth(90);if(ImGui.InputInt("Multiplier",ref retrievalMultiplier)){retrievalMultiplier=Math.Clamp(retrievalMultiplier,1,RetainerRetrieval.MaxQuantity);changed=true;}
            if(ImGui.Checkbox("Subtract matching items in bags",ref retrievalSubtract))changed=true;
            ImGui.SetNextItemWidth(200);changed|=DrawEntrustDestination("Entrust to");ImGui.SameLine();DrawAssignmentEditor();
            if(changed){retrievalPreviewDirty=true;if(retrievalEditingPreset!=null)RetrievalTry(SaveRetrievalPreset);}
            DrawRetrievalPicker();ImGui.EndDisabled();
            DrawStorageChatOption();
            if(ImGui.Button("Refresh quantities")){retrievalRefreshPending=true;retrievalPreviewDirty=true;}
            if(ImGui.Button("Open Organizer")){OpenRetriever();retrievalShowList=true;ImGui.CloseCurrentPopup();}
            ImGui.EndPopup();
        }
        // Picking must keep working when the options popup is closed.
        if(retrievalPickItems){TickRetrievalPicker();ImGui.TextDisabled("Picking · Shift add / Alt remove");}
        // A hidden preview can stay dirty. Withdraw and Entrust resolve live quantities independently.
        if(retainerToolsMaterials && retrievalEntrust==null && !busy && !retrieverWindow.IsOpen &&
            retrievalCatalog!=null && (retrievalPreviewDirty||retrievalPreviewSelected)){
            retrievalPreviewDirty=false;RetrievalTry(()=>PreviewRetrieval(false,false));
        }
        ImGui.EndDisabled();
        var status=retainerGilRunning?retainerGilStatus:organizeRunning?organizeStatus:retrievalRun.Running?retrievalRun.Status:retrievalError.Length>0?retrievalError:retainerGilStatus;
        if(status.Length>0){
            ImGui.SameLine();
            if(organizeRunning&&organizePending is {} move)DrawItemRowIcon(move.Source.Item,move.Source.Hq,compact:true);
            else if(retrievalRun.ActiveSlot is {} slot)DrawItemRowIcon(slot.ItemId,slot.Hq,compact:true);
            ImGui.TextDisabled(busy?"…":"i");MarketHelp(status);}
        if(!retainerToolsMaterials)return;
        if(retrievalEntrust!=null){ImGui.TextDisabled($"Entrust selection · {retrievalItems.Length} items · bags only");MarketHelp("All matching quantities, minus keep amounts and imported protected items. Edit in Organizer to review the list.");return;}
        if(retrieverWindow.IsOpen){ImGui.TextDisabled("Preview and edit in Organizer");return;}
        if(retrievalCatalog==null){ImGui.TextDisabled("Loading item catalogue…");return;}
        if(retrievalError.Length>0){ImGui.TextWrapped(retrievalError);if(retrievalRecipeChoice!=0&&ImGui.SmallButton("Choose recipe")){OpenRetriever();retrievalShowList=true;}return;}
        ImGui.Separator();
        var label=retrievalMode switch{RetrievalMode.CompletedItems=>"Listed items",RetrievalMode.AllMaterials=>"Raw ingredients",RetrievalMode.FinalItems=>"Turn-ins / listed items",_=>"Ingredients / turn-ins"};
        ImGui.TextDisabled($"{label} · {retrievalPreview.Length} · {(retrievalQuality==RetrievalQuality.Any?"NQ + HQ":retrievalQuality==RetrievalQuality.HqOnly?"HQ only":"NQ only")}");
        MarketHelp("Total = required by this plan. Bags = counted towards withdrawal. Withdraw = still needed. Hover an item for recorded retainer stock and missing quantities. Entrust uses Total, limited to what you hold.");
        if(retrievalPreview.Length==0){ImGui.TextDisabled("Choose a plan or add items in Edit.");return;}
        DrawRetainerMaterials();
    }

    private void DrawRetainerMaterials()
    {
        using var timing=TimeStage("Organizer: bell materials");
        var rowHeight=ImGui.GetTextLineHeight()+4+ImGui.GetStyle().CellPadding.Y*2;
        var height=Math.Min(8,retrievalPreview.Length)*rowHeight+ImGui.GetFrameHeight()+8;
        if(!ImGui.BeginTable("ToolbarMaterials",4,ImGuiTableFlags.SizingFixedFit | ImGuiTableFlags.ScrollY |
            ImGuiTableFlags.RowBg | ImGuiTableFlags.BordersInnerH | ImGuiTableFlags.ScrollX,new Vector2(430,height)))return;
        var clip=ImGui.ImGuiListClipper();
        try {
            ImGui.TableSetupColumn("Item");
            ImGui.TableSetupColumn("Total");
            ImGui.TableSetupColumn("Bags");
            ImGui.TableSetupColumn("Withdraw");
            ImGui.TableSetupScrollFreeze(0,1);ImGui.TableHeadersRow();
            clip.Begin(retrievalPreview.Length,rowHeight);
            while(clip.Step())for(var i=clip.DisplayStart;i<clip.DisplayEnd;i++) {
                var row=retrievalPreview[i];
                retainerMaterialRowsDrawn++;
                ImGui.TableNextRow(ImGuiTableRowFlags.None,rowHeight);
                ImGui.TableNextColumn();
                DrawItemRowIcon(row.ItemId,retrievalQuality==RetrievalQuality.HqOnly);
                ImGui.TextUnformatted(row.Name);
                if(ImGui.IsItemHovered())
                    ImGui.SetTooltip(row.Name+"\nRecorded retainer stock: "+(row.Available?.ToString()??"Unknown")+
                        "\nMissing after withdrawal: "+(row.Missing?.ToString()??"Unknown")+"\n"+
                        organizerPlanRows.HolderDetails(retrievalStock,retrievalQuality,row.ItemId));
                ImGui.TableNextColumn();ImGui.TextUnformatted(row.Required.ToString());
                ImGui.TableNextColumn();ImGui.TextUnformatted(row.Held.ToString());
                ImGui.TableNextColumn();ImGui.TextUnformatted(row.Need.ToString());
            }
        } finally {
            clip.End();
            clip.Destroy();
            ImGui.EndTable();
        }
    }
}

