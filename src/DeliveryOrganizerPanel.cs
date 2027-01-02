using Dalamud.Bindings.ImGui;

namespace EquinoxCompanion;

public sealed partial class Plugin
{
    private const string HandoffItems="Items",RegularItems="Per regular",FloaterItems="Per floater",OtherItems="Other characters";
    private static string DeliveryItemGroup(SharedCharacter c)=>SharedCharacterGrouping.Group(c) switch{
        "Regulars"=>RegularItems,"Floaters"=>FloaterItems,_=>OtherItems};

    private readonly Dictionary<string,DeliveryOrganizerChoice> deliveryOrganizer=[];
    private readonly HashSet<string> deliveryLinkedKeys=[];
    private sealed record OrganizerPreview(string Owner,DeliveryOrganizerChoice Choice,RetrievalPreset[] Plans,
        DateTimeOffset Stock,DeliveryOrganizerLoad Load);
    private readonly Dictionary<string,OrganizerPreview> deliveryOrganizerViews=[];

    private Dictionary<string,DeliveryOrganizerChoice> SavedDeliveryChoices(bool round)=>
        deliveryOrganizer.Where(p=>(p.Key!=HandoffItems)==round).ToDictionary(p=>p.Key,p=>p.Value);

    private void RestoreDeliveryChoices(bool round,Dictionary<string,DeliveryOrganizerChoice>? saved)
    {
        foreach(var key in new[]{HandoffItems,RegularItems,FloaterItems,OtherItems})
        {
            if((key!=HandoffItems)!=round)continue;
            deliveryOrganizer.Remove(key);
            if(saved?.GetValueOrDefault(key) is {} choice)deliveryOrganizer[key]=choice;
        }
        UpdateDeliveryLinks();
    }

    private void UpdateDeliveryLinks()
    {
        deliveryOrganizerViews.Clear();
        deliveryLinkedKeys.Clear();
        foreach(var choice in deliveryOrganizer.Values)
            foreach(var link in choice.Links)
                if(link.Scope.Length!=0 && link.Scope==ShoppingScope)deliveryLinkedKeys.Add(link.Id);
    }

    private string DeliveryPlanLabel(DeliveryPlanLink link)
    {
        if(link.Scope.Length==0)
        {
            var plan=config.RetrievalPresets.FirstOrDefault(p=>p.PlanId==link.Id);
            if(plan!=null)return linkedPlans.LocalLabel(plan.Name);
        }
        else if(link.Scope==libraryScope && linkedPlans.Find(link.Id) is {} row)return row.Label;
        return link.Label+" · unavailable";
    }

    private void DrawDeliveryOrganizerOptions(string group)
    {
        var selected=deliveryOrganizer.GetValueOrDefault(group);
        var links=selected?.Links??[];
        string label=links.Length switch{
            0=>"Manual items",1=>DeliveryPlanLabel(links[0]),_=>$"{links.Length} plans"};
        ShowLinkedPlanLists();
        ImGui.SetNextItemWidth(Math.Min(ImGui.GetContentRegionAvail().X,ImGui.GetFontSize()*18));
        if(!ImGui.BeginCombo("Organizer plans",label))return;
        try
        {
            if(ImGui.Selectable("Manual items",links.Length==0))
            {
                deliveryOrganizer.Remove(group);
                UpdateDeliveryLinks();
                return;
            }
            ImGui.Separator();
            var changed=links.ToList();
            void Toggle(string id,string name,string scope,RetrievalPreset? plan,int localIndex=-1)
            {
                int index=id.Length==0?-1:changed.FindIndex(x=>x.Id==id && x.Scope==scope);
                bool use=index>=0;
                ImGui.PushID(localIndex<0?"shared/"+id:"local/"+localIndex);
                ImGui.BeginDisabled(!use && changed.Count>=25);
                if(ImGui.Checkbox(name+"###pick",ref use))
                {
                    if(use)
                    {
                        // Older local plans may predate sharing and have no ID yet.
                        if(localIndex>=0 && id.Length==0)
                        {
                            id=Guid.NewGuid().ToString("N");
                            config.RetrievalPresets[localIndex]=plan! with{PlanId=id};
                            SaveConfiguration();
                        }
                        if(scope.Length>0 && linkedPlans.Find(id) is {} row)
                        {
                            row.Error="";
                            libraryRetry=libraryPoll=default;
                        }
                        changed.Add(new(id,name,scope));
                    }
                    else changed.RemoveAt(index);
                }
                if(plan!=null)DrawRetrievalPresetContents(plan);
                ImGui.EndDisabled();
                ImGui.PopID();
            }
            for(int i=0;i<config.RetrievalPresets.Count;i++)
            {
                var plan=config.RetrievalPresets[i];
                Toggle(plan.PlanId,linkedPlans.LocalLabel(plan.Name),"",plan,i);
            }
            if(libraryScope.Length!=0 && libraryScope==ShoppingScope)
                foreach(var row in linkedPlans.Rows)Toggle(row.Key,row.Label,libraryScope,row.Plan);
            // Missing selections stay explicit and removable, even when a
            // different publisher has a list with exactly the same name.
            foreach(var link in links)
            {
                if(link.Scope==""?config.RetrievalPresets.Any(p=>p.PlanId==link.Id):
                    link.Scope==libraryScope && linkedPlans.Find(link.Id)!=null)continue;
                bool use=true;
                if(ImGui.Checkbox(link.Label+" · unavailable###missing"+link.Scope+link.Id,ref use))
                    changed.Remove(link);
            }
            if(config.RetrievalPresets.Count==0 && linkedPlans.Rows.Length==0)
                ImGui.TextDisabled("No saved Organizer plans available.");
            if(!changed.SequenceEqual(links))
            {
                if(changed.Count==0)deliveryOrganizer.Remove(group);
                else deliveryOrganizer[group]=new(changed.ToArray(),selected?.AllCopies??false);
                UpdateDeliveryLinks();
            }
        }
        finally{ImGui.EndCombo();}
    }

    // Active plans replace the manual draft without modifying its contents.
    // The same item IDs drive the on-screen preview, launch and relay.
    private bool DrawDeliveryOrganizer(string group)
    {
        DrawDeliveryOrganizerOptions(group);
        if(!deliveryOrganizer.TryGetValue(group,out var choice))return false;
        bool all=choice.AllCopies;
        if(ImGui.Checkbox("All matching copies",ref all))
            deliveryOrganizer[group]=choice=choice with{AllCopies=all};
        WorkshopInfoHover("Use all tradable copies above Keep, as in Collect items to Main. With this off, use plan quantities and multipliers. Entrust always uses Keep. Items come from supplier bags and crystals.");
        if(group!=HandoffItems)
        {
            ImGui.SameLine();
            if(ImGui.SmallButton("Use for all groups"))
            {
                deliveryOrganizer[RegularItems]=deliveryOrganizer[FloaterItems]=deliveryOrganizer[OtherItems]=choice;
                UpdateDeliveryLinks();
            }
            WorkshopInfoHover("Use this selection for regulars, floaters and other characters in both directions. Choose Manual items to restore a group’s previous draft.");
        }
        if(choice.Links.Length>1)ImGui.TextWrapped(string.Join(" · ",choice.Links.Select(DeliveryPlanLabel)));
        try
        {
            RefreshRoundStock();
            string owner=group==HandoffItems?deliverySource:roundLiveRecipient;
            var load=DeliveryPlanLoad(group,owner);
            if(load.Items.Length==0)ImGui.TextWrapped("No matching tradable items in the supplier’s bags above Keep.");
            else
            {
                if(owner!=roundLiveRecipient)ImGui.TextWrapped("Using recorded supplier bags. Unverified copies and equipment are excluded.");
                bool entrust=deliveryOrganizerViews[group].Plans.Any(p=>p.Entrust!=null);
                string mode=all?"All above Keep":entrust?"Plan amounts · Entrust sends all above Keep":"Plan amounts";
                if(ImGui.TreeNode($"{mode} · {load.Items.Length} entries · {load.Items.Sum(i=>(long)i.Quantity):N0} units###preview"))
                {
                    try{foreach(var item in load.Items)
                        DrawItemLine(item.ItemId,$"{item.Quantity:N0} × {DeliveryItemLabel(item)}",item.Hq);}
                    finally{ImGui.TreePop();}
                }
                if(load.Keep.Length>0)ImGui.TextDisabled($"Keep applies to {load.Keep.Length} entries on the supplier.");
            }
        }
        catch(InvalidOperationException e)
        {
            ImGui.TextWrapped(e.Message);
            if(choice.Links.Any(l=>l.Scope.Length>0) && ImGui.SmallButton("Retry shared plans"))
            {
                foreach(var link in choice.Links)
                    if(link.Scope==libraryScope && linkedPlans.Find(link.Id) is {} row)row.Error="";
                libraryPoll=libraryRetry=default;
            }
        }
        return true;
    }

    private DeliveryOrganizerLoad DeliveryPlanLoad(string group,string owner)
    {
        var choice=deliveryOrganizer[group];
        if(owner.Length==0)throw new InvalidOperationException("Choose a supplier with available bags.");
        if(choice.Links.Any(link=>link.Scope.Length>0) && (libraryScope!=ShoppingScope || libraryError.Length>0))
            throw new InvalidOperationException(libraryError.Length>0?libraryError:"Waiting for shared plans.");
        var plans=DeliveryOrganizerPolicy.Resolve(choice,config.RetrievalPresets,linkedPlans,libraryScope);
        if(deliveryOrganizerViews.TryGetValue(group,out var view) && view.Owner==owner &&
            ReferenceEquals(view.Choice,choice) && view.Stock==roundStockRefresh &&
            plans.Length==view.Plans.Length && plans.Zip(view.Plans).All(p=>ReferenceEquals(p.First,p.Second)))
            return view.Load;

        bool live=owner==roundLiveRecipient;
        if(!live && CurrentSharedCharacter()?.Id==owner)throw new InvalidOperationException("Waiting for the supplier’s bags.");
        var stock=live?roundStock:roundBags.RecordedTradeStock(owner);
        if(stock==null)throw new InvalidOperationException("Waiting for supplier inventory. Open delivery on the supplier or refresh their bags.");
        if(live)
        {
            ReadOrganizerGearSets(true);
            if(!protectedGearSetsReady)throw new InvalidOperationException("Waiting for saved gear sets.");
        }
        bool Protected(uint id)=>live?protectedGearSets.ContainsKey(id):
            DataManager.GetExcelSheet<Lumina.Excel.Sheets.Item>().GetRowOrDefault(id)?.EquipSlotCategory.RowId!=0;
        int Garden(uint id)
        {
            if(!live)return 0;
            if(!roundReserved.TryGetValue(id,out var keep))roundReserved[id]=keep=GardenDeliveryReserve(id);
            return keep;
        }
        var load=DeliveryOrganizerPolicy.Build(plans,choice.AllCopies,stock,OrganizeCategory,Protected,Garden);
        if(!live && load.Keep.Length>0)
            throw new InvalidOperationException("Create this delivery on the supplier so Keep can be verified before every trade.");
        deliveryOrganizerViews[group]=new(owner,choice,plans,roundStockRefresh,load);
        return load;
    }

    private Dictionary<string,DeliveryOrganizerLoad> RoundOrganizerLoads(IEnumerable<SharedCharacter> targets,string owner)=>
        targets.Select(DeliveryItemGroup).Distinct().Where(deliveryOrganizer.ContainsKey)
            .ToDictionary(group=>group,group=>DeliveryPlanLoad(group,owner));

    private void VerifyDeliveryLoads(string owner,Dictionary<string,DeliveryOrganizerLoad> loads)
    {
        foreach(var (group,previous) in loads)
            if(!DeliveryPlanLoad(group,owner).Same(previous))
                throw new InvalidOperationException("The supplier’s bags or Organizer selection changed. Review the refreshed delivery.");
    }
}
