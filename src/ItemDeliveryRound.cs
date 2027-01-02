using System.Text.Json;
using Dalamud.Bindings.ImGui;

namespace EquinoxCompanion;

public sealed partial class Plugin
{
    private string roundRecipientsAccount = "", roundFingerprint = "", roundAction = "", roundBoard = "";
    private string roundObservedFingerprint = "";
    private int roundServiceSlot = -1;
    private DeliveryLoginProof? roundLoginProof;
    private bool roundTopUp=true,roundCheckEstate=true;
    private string roundOwner="",roundGroup="",roundSearch="";
    private string otherSupplies = "";
    private int activeRoundLeg = -1;
    private bool deliveryReading;
    private bool DeliveryWriting => deliveryRevisionRefresh.Length>0 || deliveryRequest != null && !deliveryReading;
    private string regularSupplies = "150x Ceruleum Tank\n50x Magitek Repair Materials";
    private string floaterSupplies = "150x Ceruleum Tank\n50x Magitek Repair Materials";
    private readonly HashSet<string> roundRecipients = [];
    private string RoundAccount(string id) => DeliveryCharacters()
        .Where(x => x.Character.Id == id && x.Character.AccountId.Length > 0)
        .Select(x => x.Person.Id + "/" + x.Character.AccountId).FirstOrDefault() ?? "";

    private readonly Dictionary<string,ManualDeliveryList> deliveryManifestCache=[];
    private bool DeliveryCatalogReady()
    {
        BuildMarketItemIndex();
        if(!marketIndexReady)ImGui.TextDisabled("Preparing delivery item names…");
        return marketIndexReady;
    }

    private IEnumerable<(uint Id,bool Untradable)> DeliveryCatalogMatches(string name)
    {
        if(!marketItemNames.TryGetValue(name,out var id))yield break;
        var sheet=DataManager.GetExcelSheet<Lumina.Excel.Sheets.Item>(Dalamud.Game.ClientLanguage.English);
        if(duplicateItemNames.TryGetValue(name,out var ids)){
            foreach(var candidate in ids)
                if(sheet.GetRowOrDefault(candidate) is {} match)yield return (candidate,match.IsUntradable);
        }else if(sheet.GetRowOrDefault(id) is {} row)yield return (id,row.IsUntradable);
    }

    private ManualDeliveryList ParseDeliveryItems(string text)
    {
        if(deliveryManifestCache.TryGetValue(text,out var cached))return cached;
        if(deliveryManifestCache.Count>=12)deliveryManifestCache.Clear();
        return deliveryManifestCache[text]=ManualDeliveryList.Parse(text,DeliveryCatalogMatches);
    }

    private string deliveryItemQuery="";
    private int deliveryPickQuantity=1;
    private DeliveryItem[] deliveryPickBags=[];
    private readonly Dictionary<string,(string Text,List<DeliveryDraftRow> Rows)> deliveryDraftRows=[];
    private List<DeliveryDraftRow> LoadDeliveryRows(string group,string text)
    {
        if(deliveryDraftRows.TryGetValue(group,out var draft) && draft.Text==text)return draft.Rows;
        List<DeliveryDraftRow> rows=[];
        if(!string.IsNullOrWhiteSpace(text)){
            try{
                rows.AddRange(ParseDeliveryItems(text).Rows);
            }catch(InvalidOperationException){
                // Retain incomplete lines from older editable plans until the user replaces them.
                foreach(var line in text.Split('\n',StringSplitOptions.TrimEntries|StringSplitOptions.RemoveEmptyEntries)){
                    try{
                        rows.Add(ParseDeliveryItems(line).Rows.Single());
                    }catch(InvalidOperationException){rows.Add(new(line,null));}
                }
            }
        }
        deliveryDraftRows[group]=(text,rows);
        return rows;
    }
    private void DrawRoundItemPicker(string group, ref string list)
    {
        ImGui.PushID(group);
        ImGui.TextUnformatted(group);
        if(DrawDeliveryOrganizer(group)){ImGui.PopID();return;}
        var rows=LoadDeliveryRows(group,list);
        bool changed=false;
        if(ImGui.SmallButton("Add item")){
            deliveryPickBags=ReadItemTradeBags().Where(x=>x.Tradable).GroupBy(x=>(x.Item,x.Hq))
                .Select(g=>new DeliveryItem(g.Key.Item,g.Key.Hq,g.Sum(x=>x.Quantity))).ToArray();
            deliveryItemQuery="";deliveryPickQuantity=1;ImGui.OpenPopup("Items");
        }
        if(ImGui.BeginPopup("Items")){
            ImGui.InputTextWithHint("##deliveryItem","Search item name or ID",ref deliveryItemQuery,120);
            ImGui.InputInt("Quantity",ref deliveryPickQuantity);
            deliveryPickQuantity=Math.Clamp(deliveryPickQuantity,1,MarketShopping.MaxQuantity);
            DeliveryItem? pick=null;
            bool Matches(string name,uint id)=>name.Contains(deliveryItemQuery,StringComparison.OrdinalIgnoreCase)||id.ToString()==deliveryItemQuery;
            ImGui.BeginChild("Item choices",new System.Numerics.Vector2(360,260));
            ImGui.TextDisabled("Carrier bags");
            foreach(var item in deliveryPickBags){
                var name=SearchItemName(item.ItemId);
                if(!Matches(name,item.ItemId))continue;
                var label=name+(item.Hq?" [HQ]":"");
                DrawItemRowIcon(item.ItemId,item.Hq,compact:true);
                if(ImGui.Selectable($"{label} · {item.Quantity:N0} in bags##{item.ItemId}-{item.Hq}"))pick=item with { Quantity=deliveryPickQuantity };
            }
            if(deliveryItemQuery.Trim().Length>0){
                BuildMarketItemIndex();
                ImGui.TextDisabled("Item catalog");
                if(!marketIndexReady)ImGui.TextDisabled("Loading items…");
                var sheet=DataManager.GetExcelSheet<Lumina.Excel.Sheets.Item>(Dalamud.Game.ClientLanguage.English);
                foreach(var entry in marketItemNames.Where(e=>e.Value>1 && Matches(e.Key,e.Value) && sheet.GetRowOrDefault(e.Value) is { IsUntradable:false }).Take(25)){
                    DrawItemRowIcon(entry.Value,compact:true);
                    if(ImGui.Selectable(entry.Key+"##catalog"+entry.Value))pick=new(entry.Value,false,deliveryPickQuantity);
                }
            }
            ImGui.EndChild();
            if(pick!=null){
                var index=rows.FindIndex(r=>r.Item?.ItemId==pick.ItemId && r.Item.Hq==pick.Hq);
                if(index<0 && rows.Count>=MarketShopping.MaxItems)
                    deliveryNotice=$"A delivery supports up to {MarketShopping.MaxItems} items.";
                else if(index>=0 && (long)rows[index].Item!.Quantity+pick.Quantity>MarketShopping.MaxQuantity)
                    deliveryNotice=$"Combined quantity exceeds {MarketShopping.MaxQuantity:N0}.";
                else{
                    var name=SearchItemName(pick.ItemId)+(pick.Hq?" [HQ]":"");
                    if(index<0)rows.Add(new(name,pick));
                    else rows[index]=new(name,pick with { Quantity=rows[index].Item!.Quantity+pick.Quantity });
                    changed=true;
                }
                ImGui.CloseCurrentPopup();
            }
            ImGui.EndPopup();
        }
        if(rows.Count==0)ImGui.TextDisabled("No items selected.");
        else if(ImGui.BeginTable("Delivery items", 3, ImGuiTableFlags.SizingFixedFit)){
            ImGui.TableSetupColumn("Item");
            ImGui.TableSetupColumn("Quantity");
            ImGui.TableSetupColumn("##actions");
            ImGui.TableHeadersRow();
            int remove=-1;
            for(int i=0;i<rows.Count;i++){
                var row=rows[i];
                ImGui.PushID(i);
                ImGui.TableNextRow();ImGui.TableNextColumn();
                if(row.Item is {} item){
                    DrawOrganizerItemName(item.ItemId,row.Label,item.Hq);
                    ImGui.TableNextColumn();
                    int quantity=item.Quantity;
                    if(row.Untradable)ImGui.TextDisabled($"{quantity:N0} · Skipped · untradable");
                    else{
                        ImGui.SetNextItemWidth(ImGui.GetFontSize()*5);
                        if(ImGui.InputInt("##quantity",ref quantity,0,0)){
                            rows[i]=row with { Item=item with { Quantity=Math.Clamp(quantity,1,MarketShopping.MaxQuantity) } };
                            changed=true;
                        }
                    }
                }else{
                    ImGui.TextWrapped(row.Label);
                    ImGui.TableNextColumn();ImGui.TextDisabled("Reselect item");
                }
                ImGui.TableNextColumn();
                if(ImGui.SmallButton("Remove"))remove=i;
                ImGui.PopID();
            }
            ImGui.EndTable();
            if(remove>=0){rows.RemoveAt(remove);changed=true;}
        }
        if(changed){
            list=string.Join("\n",rows.Select(r=>r.Item is {} item ? $"{item.Quantity}x {r.Label}" : r.Label));
            deliveryDraftRows[group]=(list,rows);
        }
        ImGui.PopID();
    }

    private SharedRoster? deliveryCompanyRoster;
    private readonly Dictionary<(string World,string Id),(string Company,string Master,string Person,string OwnerId)> deliveryCompanyLabels=[];

    private (string Company,string Master,string Person,string OwnerId) DeliveryCompany(SharedCharacter character)
    {
        if(character.FcMember==false)return ("No FC","—","","?");
        if(config.SharedRoster is not {} roster || string.IsNullOrWhiteSpace(character.FcId) || character.FcId=="0")
            return ("Unverified","Unverified","","?");
        if(!ReferenceEquals(roster,deliveryCompanyRoster)){deliveryCompanyLabels.Clear();deliveryCompanyRoster=roster;}
        var key=(character.World,character.FcId);
        if(deliveryCompanyLabels.TryGetValue(key,out var saved))return saved;
        var homes=roster.People.SelectMany(p=>p.Characters).SelectMany(c=>c.Houses).Concat(roster.GardenHouses??[])
            .Where(h=>h.Type=="Free Company house" && h.World==character.World && h.FcId==character.FcId).ToArray();
        var company=homes.Select(h=>h.FcName).Concat((roster.Voyages??[]).Where(v=>v.FcId==character.FcId).Select(v=>v.FcName))
            .Concat((roster.CachedVoyages??[]).Where(v=>v.Data.FcId==character.FcId).Select(v=>v.FcName))
            .FirstOrDefault(n=>!string.IsNullOrWhiteSpace(n) && n!="Free Company")??"FC "+character.FcId;
        var pairedId=PairedMasterId(character.FcId,character.World);
        var paired=DeliveryCharacters().FirstOrDefault(x=>x.Character.Id==pairedId);
        var masters=homes.Select(h=>h.OwnerName).Where(n=>!string.IsNullOrWhiteSpace(n)).Distinct(StringComparer.OrdinalIgnoreCase).Take(2).ToArray();
        return deliveryCompanyLabels[key]=(company,paired.Character?.Name??(masters.Length==1?masters[0]:"Unverified"),paired.Person?.Name??"",paired.Person?.Id??"?");
    }

    private static bool DrawReceivingAccount((string Key,string Label)[] options,ref string account)
    {
        var previous=account;
        var label=options.FirstOrDefault(o=>o.Key==previous).Label??"Choose account";
        if(ImGui.BeginCombo("Receiving account",label)){
            foreach(var option in options)
                if(ImGui.Selectable(option.Label+"##round"+option.Key,option.Key==account))account=option.Key;
            ImGui.EndCombo();
        }
        return previous!=account;
    }

    // Both planners use the same Journal character grouping and FC owner lookup.
    // The caller owns the controls' state so kit filters cannot edit saved supply plans.
    private DeliveryRecipientFilter DrawRecipientFilters(IEnumerable<SharedCharacter> recipients,
        ref string group,ref string owner,ref string search)
    {
        if(ImGui.BeginCombo("Character group",group.Length==0?"All characters":group)){
            if(ImGui.Selectable("All characters",group==""))group="";
            foreach(var g in recipients.Select(SharedCharacterGrouping.Group).Distinct())
                if(ImGui.Selectable(g,group==g))group=g;
            ImGui.EndCombo();
        }
        var people=config.SharedRoster?.People??[];
        var selectedOwner=owner;
        if(ImGui.BeginCombo("FC owner",owner==""?"All FC owners":people.FirstOrDefault(p=>p.Id==selectedOwner)?.Name??"Unverified owner")){
            if(ImGui.Selectable("All FC owners",owner==""))owner="";
            foreach(var person in people)if(ImGui.Selectable(person.Name+"##"+person.Id,owner==person.Id))owner=person.Id;
            if(ImGui.Selectable("Unverified owner",owner=="?"))owner="?";
            ImGui.EndCombo();
        }
        ImGui.InputTextWithHint("##roundSearch","Character, world, FC, master or FC ID",ref search,100);
        return new(group,owner,search);
    }

    private static (bool Select,bool Clear) DeliverySelectionButtons(string? group=null)
    {
        bool select=ImGui.SmallButton(group==null?"Select all shown":"Select all "+group);
        ImGui.SameLine();
        return (select,ImGui.SmallButton(group==null?"Clear selection":"Clear"));
    }

    private string roundSecondCarrier="",backGroup="",backOwner="",backSearch="";
    private readonly HashSet<string> roundReturnRecipients=[];
    private void DrawSupplyRecipients(SharedCharacter[] recipients,HashSet<string> chosen,
        ref string characterGroup,ref string owner,ref string search)
    {
        var filter=DrawRecipientFilters(recipients,ref characterGroup,ref owner,ref search);
        var shown=recipients.Where(c=>filter.Matches(c,DeliveryCompany(c))).ToArray();
        var all=DeliverySelectionButtons();
        if(all.Select)chosen.UnionWith(DeliveryTeleport.Eligible(shown).Select(c=>c.Id));
        if(all.Clear)chosen.Clear();
        var locked=shown.Count(DeliveryTeleport.Blocked);
        if(locked>0)ImGui.TextDisabled($"Teleport locked · {locked} floaters excluded from selection. Log in after unlocking Teleport to refresh.");
        foreach (var group in shown.GroupBy(SharedCharacterGrouping.Group))
        {
            ImGui.PushID(group.Key);
            var actions=DeliverySelectionButtons(group.Key);
            if(actions.Select)chosen.UnionWith(DeliveryTeleport.Eligible(group).Select(c=>c.Id));
            if(actions.Clear)chosen.ExceptWith(group.Select(c=>c.Id));
            if (ImGui.TreeNode("Choose characters"))
            {
                if(ImGui.BeginTable("Recipient companies", 3, ImGuiTableFlags.SizingFixedFit | ImGuiTableFlags.RowBg)){
                    ImGui.TableSetupColumn("Character / World");
                    ImGui.TableSetupColumn("Free Company");
                    ImGui.TableSetupColumn("FC master");
                    ImGui.TableHeadersRow();
                    foreach(var character in group){
                        var fc=DeliveryCompany(character);
                        ImGui.TableNextRow();ImGui.TableNextColumn();
                        var use=chosen.Contains(character.Id);
                        var note=DeliveryTeleport.Note(character);
                        // A stale saved selection can still be unchecked.
                        ImGui.BeginDisabled(!use && DeliveryTeleport.Blocked(character));
                        if(ImGui.Checkbox($"{character.Name} @ {character.World}{(note.Length>0?" · "+note:"")}##{character.Id}",ref use)){
                            if(use)chosen.Add(character.Id);else chosen.Remove(character.Id);
                        }
                        ImGui.EndDisabled();
                        ImGui.TableNextColumn();ImGui.TextWrapped(fc.Company);
                        ImGui.TableNextColumn();ImGui.TextWrapped(fc.Person.Length>0?fc.Master+" · "+fc.Person:fc.Master);
                    }
                    ImGui.EndTable();
                }
                ImGui.TreePop();
            }
            ImGui.PopID();
        }
    }

    private void DrawDeliveryRound()
    {
        var account = CurrentDeliveryAccount();
        var offline=!Player.IsLoaded;
        var open=deliverySessions.Where(s=>s.Plan.Round && !s.Stopped && s.Status!="complete" &&
            s.Index<s.Plan.Legs.Length && (offline || s.Plan.AccountKeys.Contains(account))).ToArray();
        if(offline && open.Length==0)
            ImGui.TextWrapped(deliveryRequest!=null?"Checking for open deliveries…":"No open delivery found. Start the carrier on the first client.");
        foreach(var session in open){
            var next=session.Plan.Legs[session.Index];
            if((deliveryRun.Length==0 || deliveryRun==session.Id) && (menuDelivery==null || menuDelivery.Session==session.Id) &&
                ImGui.Selectable($"Open delivery · {DeliveryCharacter(next.From)?.Name} → {RoundAccountName(next.ToAccount)} · {session.Index}/{session.Plan.Legs.Length} done##{session.Id}",roundBoard==session.Id))
                roundBoard=session.Id;
        }
        if(deliveryRun.Length==0 && menuDelivery==null && ImGui.TreeNode("Past deliveries"))
        {
            foreach(var past in deliverySessions.Where(s=>s.Plan.Round && s.Plan.AccountKeys.Contains(account) && (s.Stopped || s.Status=="complete")))
                if(ImGui.Selectable($"{DeliveryCharacter(past.Plan.Source)?.Name} · {past.Index}/{past.Plan.Legs.Length} · {past.Status}##{past.Id}"))roundBoard=past.Id;
            ImGui.TreePop();
        }
        var board = deliverySessions.FirstOrDefault(s => s.Id == (menuDelivery?.Session ?? roundBoard) && s.Plan.Round);
        if (board != null) DrawRoundBoard(board);
        if (deliveryRun.Length > 0 || menuDelivery!=null || !ImGui.CollapsingHeader("Plan a delivery") || !DeliveryCatalogReady()) return;
        ImGui.BeginDisabled(DeliveryWriting);
        DrawSavedDeliveryPlans(true);
        var current = CurrentSharedCharacter();
        ImGui.TextWrapped("Carrier: " + (current?.Name ?? "Log in on the carrier to create a round."));
        var currentAccount = CurrentDeliveryAccount();
        var accounts = DeliveryCharacters().Where(x => x.Character.AccountId.Length > 0)
            .GroupBy(x => x.Person.Id + "/" + x.Character.AccountId).Where(x => x.Key != currentAccount).ToArray();
        string Label(IGrouping<string,(SharedPerson Person, SharedCharacter Character)> group) =>
            group.First().Person.Name + " / " + group.First().Character.Account;
        if(DrawReceivingAccount(accounts.Select(g=>(g.Key,Label(g))).ToArray(),ref roundRecipientsAccount))
        {
            roundRecipients.Clear();roundReturnRecipients.Clear();roundSecondCarrier="";
        }
        var selected = accounts.FirstOrDefault(x => x.Key == roundRecipientsAccount);
        var recipients = selected?.Select(x => x.Character)
            .DistinctBy(c => c.Id).OrderBy(c => c.Name).ToArray() ?? [];
        DrawSupplyRecipients(recipients,roundRecipients,ref roundGroup,ref roundOwner,ref roundSearch);
        SharedCharacter[] returning=[];
        if(selected!=null && current!=null){
            var choices=SubmarineDelivery.Contacts(config.SharedRoster!).Where(c=>c.Account==roundRecipientsAccount &&
                c.Synced && c.Character.GameAccountKey!=current.GameAccountKey).ToArray();
            if(DrawSecondCarrier(choices,ref roundSecondCarrier))roundReturnRecipients.Clear();
            if(roundSecondCarrier.Length!=0){
                if(!choices.Any(c=>c.Id==roundSecondCarrier && !DeliveryTeleport.Blocked(c.Character))){
                    ImGui.TextWrapped("The second carrier is unavailable. Choose a synced character on this receiving account.");ImGui.EndDisabled();return;
                }
                returning=DeliveryCharacters().Where(x=>x.Person.Id+"/"+x.Character.AccountId==currentAccount &&
                    x.Character.Id!=current.Id && x.Character.ContentId.Length>0 && x.Character.GameAccountKey.Length>0)
                    .Select(x=>x.Character).DistinctBy(c=>c.Id).OrderBy(c=>c.Name).ToArray();
                ImGui.PushID("returnRecipients");
                if(ImGui.TreeNode($"Return to {RoundAccountName(currentAccount)} · {roundReturnRecipients.Count} selected###roundBack")){
                    DrawSupplyRecipients(returning,roundReturnRecipients,ref backGroup,ref backOwner,ref backSearch);
                    ImGui.TreePop();
                }
                ImGui.PopID();
            }
        }
        DrawRoundItemPicker("Per regular",ref regularSupplies);
        DrawRoundItemPicker("Per floater",ref floaterSupplies);
        if (recipients.Concat(returning).Any(c => SharedCharacterGrouping.Group(c) is not ("Regulars" or "Floaters")))
            DrawRoundItemPicker("Other characters",ref otherSupplies);
        ImGui.Checkbox("Top up to these bag quantities",ref roundTopUp);
        WorkshopInfoHover("With top-up enabled, stocked recipients are skipped. Otherwise the carrier sends up to each amount. Both modes skip unavailable items and empty stops.");
        ImGui.Checkbox("Skip floaters without FC estate teleport",ref roundCheckEstate);
        ImGui.TextWrapped(roundTopUp?"Top up in route order with available stock.":"Send up to each amount in route order.");
        var selectedTargets=recipients.Where(c=>roundRecipients.Contains(c.Id)).ToArray();
        var targets=DeliveryTeleport.Eligible(selectedTargets).ToArray();
        if(selectedTargets.Length<roundRecipients.Count)ImGui.TextWrapped($"{roundRecipients.Count-selectedTargets.Length} selected recipients are unavailable on the receiving account.");
        if(selectedTargets.Length>targets.Length)ImGui.TextWrapped($"Skipping {selectedTargets.Length-targets.Length} selected recipients with Teleport locked.");
        try{
            if(roundSecondCarrier.Length>0){
                var selectedReturn=returning.Where(c=>roundReturnRecipients.Contains(c.Id)).ToArray();
                var reverse=DeliveryTeleport.Eligible(selectedReturn).ToArray();
                if(selectedReturn.Length>reverse.Length)ImGui.TextWrapped($"Skipping {selectedReturn.Length-reverse.Length} return recipients with Teleport locked.");
                if(reverse.Length==0 || selectedReturn.Length!=roundReturnRecipients.Count || selectedTargets.Length!=roundRecipients.Count ||
                    current==null || selected==null)ImGui.TextWrapped("Choose the remaining recipients on the original account and review unavailable characters.");
                else{
                    RefreshRoundStock();
                    var loads=RoundOrganizerLoads(targets.Concat(reverse),current.Id);
                    DeliveryRoundStop Stop(SharedCharacter c)=>new(c.Id,RoundItems(c,loads),roundCheckEstate && SharedCharacterGrouping.Group(c)=="Floaters");
                    DrawManualRelay(current,targets.Select(Stop).ToArray(),reverse.Select(Stop).ToArray(),loads);
                }
            }else if(targets.Length>0){
                RefreshRoundStock();
                var loads=RoundOrganizerLoads(targets,current?.Id??"");
                var reserve=DeliveryOrganizerPolicy.Reserves(loads.Values);
                var requested=targets.Select(c=>new DeliveryRoundStop(c.Id,RoundItems(c,loads),
                    roundCheckEstate && SharedCharacterGrouping.Group(c)=="Floaters")).ToArray();
                var stock=ManualStock(current?.Id??"");
                var selectedStops=stock.Allocate(requested,roundTopUp,protectedStock:reserve);
                DrawDeliverySkips(stock);
                if(selectedStops.Length<targets.Length)
                    ImGui.TextWrapped($"{targets.Length-selectedStops.Length} recipients skipped · nothing available for them.");
                var stops=DeliveryRoundStop.Visits(selectedStops,roundTopUp,RoundOnHand);
                var stocked=selectedStops.Length-stops.Length;
                if(stocked>0)ImGui.TextWrapped(stops.Length==0
                    ?$"All {stocked} stocked in saved bags · no login or travel needed."
                    :$"{stops.Length} to visit · {stocked} already stocked and skipped");
                DrawDeliveryTotals(stops.Select(s=>(s.Recipient,s.Items,roundTopUp)),true,reserve);
                if((roundTopUp || stock.Skipped.Count>0) && ImGui.TreeNode("What each recipient needs")){
                    try{
                        var visits=stops.ToDictionary(s=>s.Recipient);
                        var included=selectedStops.Select(s=>s.Recipient).ToHashSet();
                        foreach(var target in targets){
                            var heading=$"{target.Name} @ {target.World}";
                            if(visits.TryGetValue(target.Id,out var visit))DrawDeliveryLine(DeliverySummary(heading,visit.Items,roundTopUp?target.Id:null));
                            else ImGui.TextWrapped(heading+(included.Contains(target.Id)?" · Skip · stocked in saved bags":" · Skip · nothing available"));
                        }
                    }finally{ImGui.TreePop();}
                }
                ImGui.BeginDisabled(stops.Length==0);
                var start=ImGui.Button($"Start carrier · {stops.Length} {(stops.Length==1?"recipient":"recipients")}");
                ImGui.EndDisabled();
                if(start && stops.Length>0){
                    if(current==null)throw new InvalidOperationException("Log in on the carrier first.");
                    // Recheck the sender even for fixed quantities before agreeing on both sides' load.
                    RefreshRoundStock(force:true);
                    if(roundLiveRecipient!=current.Id)throw new InvalidOperationException("Waiting for the carrier's bags.");
                    VerifyDeliveryLoads(current.Id,loads);
                    var fresh=ManualStock(current.Id).Allocate(requested,roundTopUp,protectedStock:reserve);
                    stops=DeliveryRoundStop.Visits(fresh,roundTopUp,RoundOnHand);
                    if(stops.Length>0){
                        StartSupplyRound(current,stops,roundTopUp,organizer:loads);
                    }else deliveryNotice="No delivery started. Items are stocked or unavailable.";
                }
            }else{
                ImGui.BeginDisabled(true);
                ImGui.Button("Start carrier · 0 recipients");
                ImGui.EndDisabled();
            }
        }catch(Exception e){ImGui.TextWrapped(e.Message);}
        ImGui.EndDisabled();
    }

    private void StartSupplyRound(SharedCharacter current,DeliveryRoundStop[] stops,bool topUp,bool kits=false,
        Dictionary<string,DeliveryOrganizerLoad>? organizer=null)
    {
        if(DeliveryWriting || deliveryRun.Length!=0 || menuDelivery!=null || roundAction.Length!=0)
            throw new InvalidOperationException("Finish the active delivery first.");
        CheckRoundClient();
        roundAction=kits?"createKits":"create";
        DeliveryPost(new {type="createSupplyRound", liveStock=true, supplyProtocol=1, plan=new {source=current.Id, stops, topUp}, clientId=deliveryClientId,
            accountKey=CurrentDeliveryAccount(), fingerprint=roundFingerprint, characterId=current.Id, contentId=current.ContentId});
        if(organizer is {Count:>0})TrackDeliveryPlans(current.Id,organizer.Values);
    }

    private DeliveryItem[] RoundItems(SharedCharacter c,Dictionary<string,DeliveryOrganizerLoad> loads)
    {
        if(loads.TryGetValue(DeliveryItemGroup(c),out var load))return load.Items;
        var text=SharedCharacterGrouping.Group(c) switch{
            "Floaters"=>floaterSupplies,"Regulars"=>regularSupplies,_=>otherSupplies};
        return string.IsNullOrWhiteSpace(text)?[]:ParseDeliveryItems(text).Items;
    }

    private readonly DeliveryStockCache deliveryStockCache=new();
    private DateTimeOffset roundStockRefresh;
    private ulong roundStockActor;
    private long? roundInventoryRevision;
    private string roundInventoryPairing="",roundLiveRecipient="";
    private DeliveryBagIndex roundBags=new();
    private Dictionary<TradeItemKey,int>? roundStock,roundLiveBags;
    private Dictionary<string,SharedSubmarineSupplies> roundSupplyReadings=[];
    private readonly Dictionary<uint,int> roundReserved=[];
    private readonly Dictionary<(string Owner,TradeItemKey Key),int?> roundEstimates=[];
    private void RefreshRoundStock(bool force=false)
    {
        var now=DateTimeOffset.UtcNow;
        var roster=config.SharedRoster;
        if(!force && roundStockActor==Player.ContentId && roundInventoryPairing==config.PairingKey &&
           roundInventoryRevision==roster?.Revision && now<roundStockRefresh)return;
        using var refresh=TimeStage("Delivery: stock refresh");
        bool switched=roundStockActor!=Player.ContentId||roundInventoryPairing!=config.PairingKey;
        roundInventoryPairing=config.PairingKey;roundInventoryRevision=roster?.Revision;
        roundStockActor=Player.ContentId;roundStockRefresh=now.AddSeconds(3);
        roundStock=roundLiveBags=null;roundLiveRecipient="";
        roundReserved.Clear();roundEstimates.Clear();manualCopyCounts.Clear();
        if(Player.IsLoaded && CurrentSharedCharacter() is {} current && !NavigationArrivalPending(now)){
            try{
                var bags=ReadItemTradeBags();
                roundStock=ItemTradePlan.BagCounts(bags.Where(b=>b.Tradable));
                roundLiveBags=ItemTradePlan.BagCounts(bags);
                roundLiveRecipient=current.Id;
            }catch(InvalidOperationException){ }
        }
        using(TimeStage("Delivery: recorded bags and supplies")){
            var stock=deliveryStockCache.Read(roster,DiscoveryReads(),force||switched);
            roundSupplyReadings=stock.Supplies;
            roundBags=stock.Bags;
        }
    }

    private DeliveryBagIndex RecordedOperatorBags()=>DeliveryStockCache.BagRecords(config.SharedRoster,DiscoveryReads());

    private int? RoundOnHand(string recipient,TradeItemKey key)
    {
        if(recipient==roundLiveRecipient && roundLiveBags!=null)return roundLiveBags.GetValueOrDefault(key);
        if(roundEstimates.TryGetValue((recipient,key),out var cached))return cached;
        roundSupplyReadings.TryGetValue(recipient,out var reading);
        int? supply=key.Hq || reading==null || !SubmarineSupplyStatus.Valid(reading.Data)?null:key.Item switch{
            10155=>reading.Data.Ceruleum,10373=>reading.Data.RepairKits,_=>null};
        return roundEstimates[(recipient,key)]=roundBags.Count(recipient,key,supply,reading?.ObservedAt??default);
    }

    private string DeliveryItemLabel(DeliveryItem item)=>SearchItemName(item.ItemId)+(item.Hq?" HQ":"");
    private string RoundAmounts(DeliveryItem[] items)=>string.Join(", ",items.Select(i=>$"{i.Quantity:N0} × {DeliveryItemLabel(i)}"));
    private DeliveryDisplayLine DeliverySummary(string heading,DeliveryItem[] items,string? recipient=null,bool forwarding=false)
        =>DeliveryDisplayLine.Create(heading,items,DeliveryItemLabel,
            recipient==null?null:item=>forwarding?RelayOnHand(recipient,new(item.ItemId,item.Hq)):
                RoundOnHand(recipient,new(item.ItemId,item.Hq)),recipient==roundLiveRecipient);

    private void DrawDeliveryLine(DeliveryDisplayLine line,bool inline=false,bool preview=true)
    {
        if(line.Heading.Length>0){
            if(inline)SameLineIfFits(ImGui.CalcTextSize(line.Heading).X);
            ImGui.TextWrapped(line.Heading);
            inline=true;
        }
        foreach(var (item,text) in line.Entries){
            if(inline)SameLineIfFits(ImGui.CalcTextSize(text).X+ImGui.GetTextLineHeight()+ImGui.GetStyle().ItemInnerSpacing.X);
            DrawItemLine(item.ItemId,text,item.Hq,preview);
            inline=true;
        }
    }

    private void DrawDeliveryTotals(IEnumerable<(string Recipient,DeliveryItem[] Items,bool UncheckedTarget)> rows,bool carrier,
        DeliveryItem[]? kitReserve=null,string? secondCarrier=null)
    {
        RefreshRoundStock();
        var totals=new Dictionary<TradeItemKey,DeliverySupplyTotal>();
        foreach(var (recipient,items,uncheckedTarget) in rows){
            foreach(var item in items){
                var key=new TradeItemKey(item.ItemId,item.Hq);
                totals[key]=totals.GetValueOrDefault(key).Add(item.Quantity,uncheckedTarget,
                    uncheckedTarget?(recipient==secondCarrier?RelayOnHand(recipient,key):RoundOnHand(recipient,key)):null);
            }
        }
        if(totals.Count==0)return;
        ImGui.Separator();ImGui.TextUnformatted("Supply totals");
        foreach(var (key,t) in totals){
            string need=t.Unknown>0?$"{t.Needed:N0}–{t.Maximum:N0} needed · {t.Unknown} without bag counts"
                :t.Estimated?$"estimated need {t.Needed:N0}":$"{t.Needed:N0} needed";
            string stock="";
            if(carrier && roundStock!=null){
                if(!roundReserved.TryGetValue(key.Item,out int reserve))roundReserved[key.Item]=reserve=GardenDeliveryReserve(key.Item);
                reserve+=kitReserve?.FirstOrDefault(i=>i.ItemId==key.Item && i.Hq==key.Hq)?.Quantity??0;
                int have=roundStock.GetValueOrDefault(key);
                int available=Math.Max(0,have-reserve);
                string result=available>=t.Maximum?(t.Estimated?"Covers estimate":"Enough for all"):
                    available<t.Needed?$"Short {t.Needed-available:N0}":$"May need {t.Maximum-available:N0} more";
                stock=$" · bags {have:N0}"+(reserve>0?$" ({reserve:N0} reserved)":"")+" · "+result;
            }else if(carrier)stock=" · carrier bags unavailable";
            DrawItemLine(key.Item,$"{SearchItemName(key.Item)}{(key.Hq?" HQ":"")} · {need}{stock}",key.Hq);
        }
        if(totals.Values.Any(t=>t.Estimated))ImGui.TextWrapped("Each remaining recipient checks live bags before trading.");
    }

    private void CheckRoundClient()
    {
        if (!Player.IsLoaded || !config.EnableGilTrader || TraderRunning || retrievalRun.Running || organizeRunning || chestRunning || followSession.Armed)
            throw new InvalidOperationException("Log in, enable Gil & Item Trader and finish active trade or storage first.");
        if (!VerifyRoundAccount()) throw new InvalidOperationException("Waiting for service account verification.");
    }

    private bool VerifyRoundAccount()
    {
        roundFingerprint = RememberLoadedLoginAccount();
        roundServiceSlot = CurrentLoginServiceAccount();
        if (roundFingerprint.Length == 0 || roundServiceSlot is <0 or >15) return false;
        deliveryPairing = config.PairingKey;
        return true;
    }

    private string RoundAccountName(string key) => DeliveryCharacters().Where(x => x.Person.Id + "/" + x.Character.AccountId == key)
        .Select(x => x.Person.Name + " / " + x.Character.Account).FirstOrDefault() ?? key;

    private (string Session,int Index,bool Checked,int Attempt,DateTimeOffset Refreshed) roundLabelKey;
    private (string Name,DeliveryDisplayLine Items,DeliveryItem[] Target)[] roundLabels=[];

    private DeliveryJoinIntent? menuDelivery;

    private static string MenuTarget(DeliverySession session,DeliveryLeg leg)=>
        DeliveryJoinIntent.MenuTarget(session.Plan.Collection!=null,session.Plan.AccountKeys[1],leg.FromAccount,leg.From,leg.To);

    private bool BeginRoundJoin(DeliverySession session, DeliveryLeg leg, SharedCharacter character, bool fromMenu)
    {
        if (deliveryRun.Length!=0 || menuDelivery!=null || roundAction.Length!=0 || DeliveryWriting) return false;
        var account=RoundAccount(character.Id);
        if (!config.EnableGilTrader || !config.SyncEnabled || config.PairingKey.Length!=64) {
            deliveryNotice="Pair Journal and enable Gil & Item Trader before joining.";return false;
        }
        if (account.Length==0 || !session.Plan.AccountKeys.Contains(account) ||
            !ulong.TryParse(character.ContentId,out var cid) || cid==0 ||
            (session.Plan.Collection==null && account==leg.FromAccount && character.Id!=leg.From)) {
            deliveryNotice="Verify the assigned carrier or receiving account in the paired roster.";return false;
        }
        var now=DateTimeOffset.UtcNow;
        menuDelivery=new(session.Id,session.Index,leg.Id,leg.Attempt,character.Id,character.ContentId,
            account,config.PairingKey,now.AddMinutes(6),fromMenu);
        roundBoard=session.Id;
        deliveryPoll=default;
        deliveryNotice=fromMenu ? $"Logging in as {character.Name} for the delivery." : $"Verifying {character.Name} for the delivery.";
        WorkflowPauses.Update(true,now);
        return true;
    }

    private bool SameJoinStop(DeliveryJoinIntent pending, DeliverySession session) =>
        session.Plan.Round && !session.Stopped && session.Status is not ("complete" or "stopped") &&
        session.Plan.Legs.ElementAtOrDefault(session.Index) is {} leg &&
        pending.MatchesStop(session.Id,session.Index,leg.Id,leg.Attempt,config.PairingKey) &&
        (leg.FromAccount==pending.Account || leg.ToAccount==pending.Account) &&
        (!pending.FromMenu || MenuTarget(session,leg)==pending.Target);

    private void DrawMenuDelivery(DeliverySession session)
    {
        if (menuDelivery is {} pending) {
            var character=DeliveryCharacter(pending.Target);
            if (character!=null) {
                ImGui.TextWrapped($"Joining as {character.Name} @ {character.World}");
                if (pending.FromMenu && !Player.IsLoaded) DrawCharacterTravel(character,false);
            }
            if(ImGui.SmallButton("Cancel delivery join"))ClearMenuDelivery("Delivery join cancelled.");
            return;
        }
        var leg=session.Plan.Legs[session.Index];
        var target=MenuTarget(session,leg);
        var recipient=DeliveryCharacter(target);
        if(recipient==null){ImGui.TextWrapped("Waiting for the paired recipient roster.");return;}
        if(menuDelivery==null){
            ImGui.TextWrapped("Joining client · "+RoundAccountName(RoundAccount(target)));
            if(ImGui.Button($"Log in as {recipient.Name} @ {recipient.World} and join")){
                if(!config.EnableGilTrader){deliveryNotice="Enable Gil & Item Trader before joining.";return;}
                var mode=ReadCharacterLoginMode(true);
                if(mode is not (CharacterLoginMode.Title or CharacterLoginMode.CharacterSelect) ||
                    assignedLogin!=null || titleLoginProbe.Active || DateTimeOffset.UtcNow<characterSwitchUntil){
                    deliveryNotice="Wait for the title or character selection menu to be ready.";return;
                }
                if(!BeginRoundJoin(session,leg,recipient,true))return;
                var from=CurrentCharacterSwitchScope(mode,true);var to=CharacterSwitchScope(recipient.Id);
                if(CharacterLoginPolicy.InitialAction(mode,LoginRelationship(recipient,from,to),from.PersonId.Length>0 && from.AccountId.Length>0)==CharacterLoginAction.Confirm)
                    queuedLoginConfirmation=recipient.Id;
                else SwitchSharedCharacter(recipient);
            }
        }
    }

    private void ClearMenuDelivery(string reason)
    {
        var pending=menuDelivery;menuDelivery=null;deliveryNotice=reason;
        if(roundAction=="menuJoin")roundAction="";
        if(pending==null || !pending.FromMenu)return;
        if(queuedLoginConfirmation==pending.Target)queuedLoginConfirmation="";
        if(titleLoginProbe.Target?.Id==pending.Target)StopTitleLoginCheck(reason);
        if(assignedLogin?.Target.Id==pending.Target)CancelAssignedLogin(reason);
    }

    private void UpdateMenuDelivery(DateTimeOffset now)
    {
        if(menuDelivery is not {} pending)return;
        var session=deliverySessions.FirstOrDefault(s=>s.Id==pending.Session);
        if(!config.EnableGilTrader || !config.SyncEnabled || deliveryRun.Length>0 || session==null || !SameJoinStop(pending,session)){
            ClearMenuDelivery("Delivery join stopped. Check the current handoff and paired account.");return;
        }
        if(now>=pending.Deadline){
            ClearMenuDelivery("Delivery join timed out. "+deliveryNotice);return;
        }
        if(deliveryRequest!=null || now<pending.RetryAt)return;
        if(pending.RetryAt!=default){
            // Fetch after the backoff so a carrier heartbeat during the wait
            // cannot leave this retry using the previous revision.
            menuDelivery=pending with { RetryAt=default };
            deliveryReading=true;deliveryRequest=DeliveryRequest(null,config.PairingKey);
            deliveryPoll=now.AddSeconds(2);
            return;
        }
        if(assignedLogin!=null || titleLoginProbe.Active ||
            !Player.IsLoaded || !Client.IsLoggedIn || Player.ContentId==0 || NavigationArrivalPending(now))return;
        var account=CurrentDeliveryAccount();
        if(CurrentSharedCharacter() is not {} c || account.Length==0){
            deliveryNotice="Waiting for the receiving character to appear in the paired roster.";return;
        }
        if(TraderRunning || retrievalRun.Running || organizeRunning || chestRunning || followSession.Armed){
            deliveryNotice="Logged in as "+c.Name+" · waiting for the active trade, storage or follow routine to finish.";return;
        }
        try{
            if(!VerifyRoundAccount()){
                deliveryNotice="Logged in as "+c.Name+" · waiting for service account verification.";return;
            }
            if(!pending.MatchesCharacter(c.Id,c.ContentId,account) || c.ContentId!=Player.ContentId.ToString()){
                ClearMenuDelivery("The logged-in character or account changed. Check the delivery before joining.");return;
            }
            deliveryNotice="Logged in as "+c.Name+" · joining the delivery.";
            roundAction="menuJoin";
            DeliveryPost(new{type="join",liveStock=true,supplyProtocol=session.Plan.Protocol,id=session.Id,revision=session.Revision,clientId=deliveryClientId,
                accountKey=account,fingerprint=roundFingerprint,characterId=c.Id,contentId=c.ContentId});
        }catch(Exception e){ClearMenuDelivery(e.Message);}
    }

    private void DrawRoundBoard(DeliverySession s)
    {
        if(s.Plan.Collection is {} collection)DrawCollectionSummary(s,collection);
        else if(s.Plan.Relay){
            string stage=s.Index<s.Plan.HandoffIndex?"Outbound":s.Index==s.Plan.HandoffIndex?"Carrier handoff":"Return";
            ImGui.TextWrapped($"{DeliveryCharacter(s.Plan.Source)?.Name} → {DeliveryCharacter(s.Plan.SecondCarrier)?.Name} · {stage} · {RoundAccountName(s.Plan.AccountKeys[0])} → {RoundAccountName(s.Plan.AccountKeys[1])} → {RoundAccountName(s.Plan.AccountKeys[0])}");
        }else ImGui.TextWrapped($"{DeliveryCharacter(s.Plan.Source)?.Name} · {RoundAccountName(s.Plan.AccountKeys[0])} → {RoundAccountName(s.Plan.AccountKeys[1])}");
        ImGui.TextUnformatted($"{s.Index}/{s.Plan.Legs.Length} done · " + (s.Members.Count < 2 && !s.Stopped ? "Waiting for second client" : s.Status));
        DrawGcAfterOption(s);
        DrawDeliveryRecovery(s);
        RefreshRoundStock();
        var active=s.Plan.Legs.ElementAtOrDefault(s.Index);
        var labelKey=(s.Id,s.Index,active?.Checked??false,active?.Attempt??0,roundStockRefresh);
        if(roundLabelKey!=labelKey)
        {
            var names=DeliveryCharacters().Select(x=>x.Character).DistinctBy(c=>c.Id).ToDictionary(c=>c.Id,c=>c.Name);
            roundLabels=s.Plan.Legs.Select((leg,n)=>{
                var name=names.GetValueOrDefault(leg.To,leg.To)+" @ "+leg.Meeting.World;
                if(s.Plan.Collection!=null)name=(leg.Overflow?"Unload · ":"")+names.GetValueOrDefault(leg.From,leg.From)+" @ "+leg.Meeting.World+" → "+names.GetValueOrDefault(leg.To,leg.To);
                var target=leg.Requested??leg.Items;
                var amounts=leg.TopUp && !leg.Checked && n>=s.Index ? DeliverySummary("",target,leg.To,s.Plan.Relay && n==s.Plan.HandoffIndex)
                    :DeliverySummary(leg.Items.Length==0?"":n<s.Index?"Delivered":"To trade",leg.Items);
                return (name,amounts,leg.TopUp?target:Array.Empty<DeliveryItem>());
            }).ToArray();
            roundLabelKey=labelKey;
        }
        for (int n = 0; n < s.Plan.Legs.Length; n++)
        {
            if(s.Plan.Relay && (n==0 || n==s.Plan.HandoffIndex || n==s.Plan.HandoffIndex+1)){
                ImGui.Separator();
                ImGui.TextUnformatted(n==s.Plan.HandoffIndex?"Carrier handoff":
                    "Carrier · "+DeliveryCharacter(s.Plan.Carrier(n))?.Name);
            }
            var label = roundLabels[n];
            var leg=s.Plan.Legs[n];
            var state = n < s.Index ? (leg.Outcome==""?"Done":leg.Outcome) : n == s.Index && s.Members.Count == 2 && s.Status is "ready" or "trading" ? "Current" : "Waiting";
            var color = state is "Done" or "Already stocked" ? new System.Numerics.Vector4(.4f,.9f,.5f,1) : state == "Current" ? new System.Numerics.Vector4(.45f,.8f,1,1) : new System.Numerics.Vector4(.65f,.67f,.7f,1);
            ImGui.BeginGroup();
            ImGui.TextColored(color,$"{state} · {label.Name}");
            DrawDeliveryLine(label.Items,inline:true,preview:label.Target.Length==0);
            ImGui.EndGroup();
            if(label.Target.Length>0 && ImGui.IsItemHovered()){
                ImGui.BeginTooltip();
                ImGui.TextUnformatted("Target");
                foreach(var item in label.Target){
                    string extra="";
                    if(!leg.Checked && n>=s.Index){
                        var seen=RoundOnHand(leg.To,new(item.ItemId,item.Hq));
                        extra=" · in bags "+(seen?.ToString("N0")??"Unknown");
                    }
                    DrawItemRowIcon(item.ItemId,item.Hq,compact:true,preview:false);
                    ImGui.TextUnformatted($"{item.Quantity:N0} × {DeliveryItemLabel(item)}"+extra);
                }
                ImGui.EndTooltip();
            }
        }
        if(active!=null && s.Plan.Collection==null)
            DrawDeliveryTotals(s.Plan.Legs.Skip(s.Index).TakeWhile(l=>l.From==active.From)
                .Select(l=>(l.To,l.TopUp&&!l.Checked?l.Requested??l.Items:l.Items,l.TopUp&&!l.Checked)),CurrentSharedCharacter()?.Id==active.From,
                s.Plan.Reserve(s.Index)??(kitShipment?.Session==s.Id?kitShipment.Reserve:null),s.Plan.SecondCarrier);
        if (s.Reason is {Length:>0} && s.Status is "paused" or "stopped") ImGui.TextWrapped(s.Reason);
        if (s.Status is "complete" or "stopped") return;
        ImGui.BeginDisabled(DeliveryWriting);
        if(deliveryRun.Length==0 && (!Player.IsLoaded || menuDelivery!=null))DrawMenuDelivery(s);
        else if (deliveryRun.Length == 0 && ImGui.Button("Start on this client"))
        {
            try
            {
                var c = CurrentSharedCharacter();
                var account = CurrentDeliveryAccount();
                if(c==null || active==null || !s.Plan.AccountKeys.Contains(account) || (s.Plan.Collection==null && account==active.FromAccount && c.Id!=active.From))
                    throw new InvalidOperationException("Log in on the assigned carrier or receiving account.");
                BeginRoundJoin(s,active,c,false);
            }
            catch(Exception e){deliveryNotice=e.Message;}
        }
        if (s.Members.ContainsKey(deliveryClientId))
        {
            if(ImGui.Button("Stop delivery"))DeliveryPost(new{type="stop",id=s.Id,revision=s.Revision,clientId=deliveryClientId});
        }
        ImGui.EndDisabled();
    }

    private int roundLoginRecoveryLeg=-1;
    private void RecoverRoundLogin(DeliverySession s,DateTimeOffset now)
    {
        if(!s.Plan.Round || (!s.Plan.Supply && s.Plan.Collection==null) || s.Stopped || activeRoundLeg!=s.Index ||
           deliveryTrade.Length>0 || deliveryTrip.Length>0 || itemTrade.Running || assignedLogin!=null || titleLoginProbe.Active ||
           s.Plan.Legs.ElementAtOrDefault(s.Index) is not {} leg ||
           !DeliveryLoginProof.BetweenStops(s.Index,s.Reason,leg.Checked,leg.Started,leg.Attempt,
               leg.Armed.Count,leg.Baseline.Count,leg.Receipts.Count))return;
        if(!s.Paused || now<deliveryTick || roundLoginRecoveryLeg==s.Index ||
           s.Resumed?.GetValueOrDefault(deliveryClientId)==true)return;
        deliveryTick=now.AddSeconds(1);
        bool Present(string account,string id)=>DeliveryCharacter(id) is {} character &&
            s.Members.Values.Any(m=>m.AccountKey==account && m.CharacterId==id && m.ContentId==character.ContentId &&
                m.ContentId.Length>0 && now-m.Seen<TimeSpan.FromSeconds(15));
        if(s.Members.Count!=2 || !Present(leg.FromAccount,leg.From) || !Present(leg.ToAccount,leg.To)){
            deliveryNotice="Waiting for both assigned characters to reconnect after login.";return;
        }
        // Each client independently submits fresh bags once. Journal still requires both.
        if(ReconcileRound(s,true))roundLoginRecoveryLeg=s.Index;
    }

    private bool ReconcileRound(DeliverySession s,bool retry)
    {
        var leg=s.Plan.Legs[s.Index];
        var now=DateTimeOffset.UtcNow;
        if(RecoveryTarget(s) is not {} key || !s.Paused || DeliveryWriting || DeliveryDisconnected(now) ||
           !s.Members.TryGetValue(deliveryClientId,out var member) || !Player.IsLoaded ||
           CurrentSharedCharacter() is not {} loaded || loaded.ContentId!=Player.ContentId.ToString() ||
           !key.MatchesLogin(CurrentDeliveryAccount(),CurrentLoginServiceAccount(),loaded.Id,loaded.ContentId) ||
           assignedLogin!=null || TraderRunning || NavigationArrivalPending(now)){
            deliveryNotice="Wait for the assigned character and service account to be verified before reconciling.";return false;
        }
        if(DeliveryLoginProof.PendingIdentity(member.CharacterId,member.ContentId,key.Character,loaded.ContentId)){
            deliveryNotice="Updating the assigned character in Journal before reconciling.";return false;
        }
        if(!RoundServiceVerified(s,leg,loaded,RememberLoadedLoginAccount())){
            deliveryNotice="Could not verify the original delivery service account.";return false;
        }
        try{
            var counts=DeliveryCounts(s,leg);
            deliverySwitchRequested=false;
            deliveryActionDeadline=DateTimeOffset.UtcNow.AddMinutes(15);
            deliveryReconcile=(s.Id,leg.Id,leg.Attempt,s.Reason,retry && !leg.Started);
            DeliveryPost(new{type="reconcile",id=s.Id,revision=s.Revision,clientId=deliveryClientId,legId=leg.Id,counts});
            return true;
        }catch(InvalidOperationException e){deliveryNotice=e.Message;return false;}
    }

    private void RoundReply(DeliveryReply reply)
    {
        if(reply.Sessions!=null)ObserveGcRounds(reply.Sessions);
        if(roundAction.Length==0)return;
        if(roundAction=="createCollection" && collectionAttempt!=null)
        {
            var result=reply.Session!=null ? "Started" :
                reply.Error.Length>0 ? reply.Error : "Journal did not confirm the collection.";
            collectionAttempt=collectionAttempt with { Result=result };
            if(reply.Session==null){nextRosterRead=default;reviewedCollection=null;}
        }
        bool joining=roundAction=="menuJoin";
        var gcLaunch=roundAction is "create" or "createRelay"?gcCreating:null;
        gcCreating=null;
        if(roundAction=="menuJoin"){
            roundAction="";
            if(menuDelivery is not {} intent)return;
            if(intent.Pairing!=config.PairingKey || !config.SyncEnabled || !config.EnableGilTrader){
                ClearMenuDelivery("Pairing or delivery settings changed while joining.");return;
            }
            if(reply.Session is not {} joined){
                if(intent.Retry(reply.Error,DateTimeOffset.UtcNow) is not {} retry){
                    ClearMenuDelivery("Could not join this delivery. "+reply.Error);return;
                }
                // Refresh the revision without sending another character login or any trade.
                menuDelivery=retry;
                var verifying=reply.Error=="Log in on the selected account to verify this client.";
                if(verifying && retry.Failures==1 && config.SyncCharacterDetails && Player.ContentId.ToString()==intent.ContentId)
                    nextCharacterRefresh=characterReadyAt;
                deliveryNotice=verifying
                    ? "Waiting for Journal to verify this character. The delivery will start automatically."
                    : $"Retrying delivery join · {retry.Failures} · {reply.Error}";
                deliveryPoll=retry.RetryAt;
                return;
            }
            if(!SameJoinStop(intent,joined) || !joined.Members.TryGetValue(deliveryClientId,out var accepted) ||
                !intent.MatchesCharacter(accepted.CharacterId,accepted.ContentId,accepted.AccountKey) ||
                accepted.Fingerprint!=roundFingerprint || Player.ContentId.ToString()!=intent.ContentId){
                ClearMenuDelivery("The delivery stop or client identity changed while joining. Review the assignment.");return;
            }
            menuDelivery=null;
        }
        if(roundAction=="createRelay" && reply.Session==null &&
            (reply.Error.Contains("session ID is required") || reply.Error.Contains("Unknown delivery action")))
            deliveryNotice="Update Journal Pages to 7.11.327 or newer for two-way deliveries.";
        bool kits=roundAction=="createKits";
        bool spareRelay=roundAction=="createRelay" && spareDraft!=null;
        roundAction="";
        if(reply.Session is not {Plan.Round:true} s || !s.Members.TryGetValue(deliveryClientId,out var member))
        {
            if(reply.Error.Contains("Unknown delivery action") || reply.Error.Contains("Delivery not found"))
                deliveryNotice="Deploy Journal 7.11.311 or later to enable shared account rounds.";
            return;
        }
        if(kits && (spareDraft?.Pending??kitDraft?.Pending) is {} pending){
            kitShipment=pending with{Session=s.Id};
            kitDraft=null;spareDraft=null;
        }
        if(spareRelay)spareDraft=null;
        roundBoard=deliveryRun=deliverySelected=s.Id;
        deliveryRecovery=null;
        roundObservedFingerprint=roundFingerprint;
        roundCarrierArrival=null;
        roundLoginProof=null;
        roundLoginRecoveryLeg=-1;
        deliveryIdentityCheck=deliveryHeartbeat=default;
        deliveryAccountMismatchSince=default;
        deliveryAccount=member.AccountKey;
        deliveryTrip=deliveryTrade="";
        deliverySwitchRequested=deliveryMustReconcile=deliveryReturning=false;
        activeRoundLeg=-1;
        deliveryActionDeadline=DateTimeOffset.UtcNow.AddMinutes(15);
        if(gardenTendRoute!=null){deliveryResumeGarden=gardenTendBoard;StopTendAdventure("Paused for item delivery.");}
        deliveryNotice="Waiting for both clients.";
        BindGcDelivery(s,member,gcLaunch,joining);
    }
}
