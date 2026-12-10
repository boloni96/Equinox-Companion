using System.Text.Json;
using Dalamud.Bindings.ImGui;

namespace EquinoxCompanion;

public sealed partial class Plugin
{
    private sealed record RoundStop(string Recipient, DeliveryItem[] Items,bool CheckEstate);
    private string roundRecipientsAccount = "", roundFingerprint = "", roundAction = "", roundBoard = "";
    private bool roundTopUp=true,roundCheckEstate=true;
    private string roundOwner="",roundGroup="",roundSearch="";
    private string otherSupplies = "";
    private int activeRoundLeg = -1;
    private bool deliveryReading;
    private bool DeliveryWriting => deliveryRequest != null && !deliveryReading;
    private string regularSupplies = "150x Ceruleum Tank\n50x Magitek Repair Materials";
    private string floaterSupplies = "150x Ceruleum Tank\n50x Magitek Repair Materials";
    private readonly HashSet<string> roundRecipients = [];
    private string RoundAccount(string id) => DeliveryCharacters()
        .Where(x => x.Character.Id == id && x.Character.AccountId.Length > 0)
        .Select(x => x.Person.Id + "/" + x.Character.AccountId).FirstOrDefault() ?? "";

    private readonly Dictionary<string,DeliveryItem[]> deliveryManifestCache=[];
    private DeliveryItem[] ParseDeliveryItems(string text)
    {
        if(deliveryManifestCache.TryGetValue(text,out var cached))return cached;
        var parsed = MarketShopping.Parse(text);
        if (parsed.Errors.Length > 0) throw new InvalidOperationException(string.Join("\n", parsed.Errors));
        var requested=parsed.Items.Select(x=>{
            bool hq=x.Name.EndsWith(" [HQ]",StringComparison.OrdinalIgnoreCase);
            return (Name:hq?x.Name[..^5]:x.Name,Hq:hq,x.Quantity);
        }).ToArray();
        var names=requested.Select(x=>x.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var sheet=DataManager.GetExcelSheet<Lumina.Excel.Sheets.Item>(Dalamud.Game.ClientLanguage.English);
        var items=sheet.Where(row=>row.RowId>1 && !row.IsUntradable && names.Contains(row.Name.ToString()))
            .ToLookup(row=>row.Name.ToString(),StringComparer.OrdinalIgnoreCase);
        if(deliveryManifestCache.Count>=12)deliveryManifestCache.Clear();
        return deliveryManifestCache[text]=requested.Select(x=>items[x.Name].ToArray() is [var row]
            ? new DeliveryItem(row.RowId,x.Hq,x.Quantity)
            : throw new InvalidOperationException("Unknown, ambiguous or untradable item: "+x.Name)).ToArray();
    }

    private string deliveryItemQuery="";
    private int deliveryPickQuantity=1;
    private DeliveryItem[] deliveryPickBags=[];
    private sealed record DeliveryDraftRow(string Label,DeliveryItem? Item);
    private readonly Dictionary<string,(string Text,List<DeliveryDraftRow> Rows)> deliveryDraftRows=[];
    private List<DeliveryDraftRow> LoadDeliveryRows(string group,string text)
    {
        if(deliveryDraftRows.TryGetValue(group,out var draft) && draft.Text==text)return draft.Rows;
        List<DeliveryDraftRow> rows=[];
        string Label(DeliveryItem item)=>SearchItemName(item.ItemId)+(item.Hq?" [HQ]":"");
        if(!string.IsNullOrWhiteSpace(text)){
            try{
                foreach(var item in ParseDeliveryItems(text))rows.Add(new(Label(item),item));
            }catch(InvalidOperationException){
                // Retain incomplete lines from older editable plans until the user replaces them.
                foreach(var line in text.Split('\n',StringSplitOptions.TrimEntries|StringSplitOptions.RemoveEmptyEntries)){
                    try{
                        var item=ParseDeliveryItems(line).Single();
                        rows.Add(new(Label(item),item));
                    }catch(InvalidOperationException){rows.Add(new(line,null));}
                }
            }
        }
        deliveryDraftRows[group]=(text,rows);
        return rows;
    }
    private void DrawRoundItemPicker(string group, ref string list)
    {
        var rows=LoadDeliveryRows(group,list);
        bool changed=false;
        ImGui.PushID(group);
        ImGui.TextUnformatted(group);
        ImGui.SameLine();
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
                if(ImGui.Selectable($"{label} · {item.Quantity:N0} in bags##{item.ItemId}-{item.Hq}"))pick=item with { Quantity=deliveryPickQuantity };
            }
            if(deliveryItemQuery.Trim().Length>0){
                BuildMarketItemIndex();
                ImGui.TextDisabled("Item catalog");
                if(!marketIndexReady)ImGui.TextDisabled("Loading items…");
                var sheet=DataManager.GetExcelSheet<Lumina.Excel.Sheets.Item>(Dalamud.Game.ClientLanguage.English);
                foreach(var entry in marketItemNames.Where(e=>e.Value>1 && Matches(e.Key,e.Value) && sheet.GetRowOrDefault(e.Value) is { IsUntradable:false }).Take(25)){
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
        else if(ImGui.BeginTable("Delivery items",3,ImGuiTableFlags.SizingStretchProp)){
            ImGui.TableSetupColumn("Item",ImGuiTableColumnFlags.WidthStretch);
            ImGui.TableSetupColumn("Quantity",ImGuiTableColumnFlags.WidthFixed,100);
            ImGui.TableSetupColumn("##actions",ImGuiTableColumnFlags.WidthFixed,65);
            ImGui.TableHeadersRow();
            int remove=-1;
            for(int i=0;i<rows.Count;i++){
                var row=rows[i];
                ImGui.PushID(i);
                ImGui.TableNextRow();ImGui.TableNextColumn();
                if(row.Item is {} item){
                    var icon=DataManager.GetExcelSheet<Lumina.Excel.Sheets.Item>().GetRowOrDefault(item.ItemId)?.Icon??0;
                    if(icon>0 && Textures.GetFromGameIcon((uint)icon).GetWrapOrDefault() is {} image){
                        ImGui.Image(image.Handle,new System.Numerics.Vector2(ImGui.GetTextLineHeight()));
                        ImGui.SameLine();
                    }
                    DrawOrganizerItemName(item.ItemId,row.Label);
                    ImGui.TableNextColumn();ImGui.SetNextItemWidth(-1);
                    int quantity=item.Quantity;
                    if(ImGui.InputInt("##quantity",ref quantity,0,0)){
                        rows[i]=row with { Item=item with { Quantity=Math.Clamp(quantity,1,MarketShopping.MaxQuantity) } };
                        changed=true;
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
                ImGui.Selectable($"Open delivery · {DeliveryCharacter(session.Plan.Source)?.Name} → {RoundAccountName(next.ToAccount)} · {session.Index}/{session.Plan.Legs.Length} done##{session.Id}",roundBoard==session.Id))
                roundBoard=session.Id;
        }
        if(deliveryRun.Length==0 && ImGui.TreeNode("Past deliveries"))
        {
            foreach(var past in deliverySessions.Where(s=>s.Plan.Round && s.Plan.AccountKeys.Contains(account) && (s.Stopped || s.Status=="complete")))
                if(ImGui.Selectable($"{DeliveryCharacter(past.Plan.Source)?.Name} · {past.Index}/{past.Plan.Legs.Length} · {past.Status}##{past.Id}"))roundBoard=past.Id;
            ImGui.TreePop();
        }
        var board = deliverySessions.FirstOrDefault(s => s.Id == roundBoard && s.Plan.Round);
        if (board != null) DrawRoundBoard(board);
        if (deliveryRun.Length > 0 || !ImGui.CollapsingHeader("Plan a delivery")) return;
        ImGui.BeginDisabled(DeliveryWriting);
        DrawSavedDeliveryPlans(true);
        var current = CurrentSharedCharacter();
        ImGui.TextWrapped("Carrier: " + (current?.Name ?? "Log in on the carrier to create a round."));
        var currentAccount = CurrentDeliveryAccount();
        var accounts = DeliveryCharacters().Where(x => x.Character.AccountId.Length > 0)
            .GroupBy(x => x.Person.Id + "/" + x.Character.AccountId).Where(x => x.Key != currentAccount).ToArray();
        string Label(IGrouping<string,(SharedPerson Person, SharedCharacter Character)> group) =>
            group.First().Person.Name + " / " + group.First().Character.Account;
        var selected = accounts.FirstOrDefault(x => x.Key == roundRecipientsAccount);
        if (ImGui.BeginCombo("Receiving account", selected == null ? "Choose account" : Label(selected)))
        {
            foreach (var group in accounts)
                if (ImGui.Selectable(Label(group) + "##round" + group.Key, group == selected))
                {
                    roundRecipientsAccount = group.Key;
                    roundRecipients.Clear();
                }
            ImGui.EndCombo();
        }
        var recipients = selected?.Select(x => x.Character)
            .DistinctBy(c => c.Id).OrderBy(c => c.Name).ToArray() ?? [];
        if(ImGui.BeginCombo("Character group",roundGroup.Length==0?"All characters":roundGroup)){
            if(ImGui.Selectable("All characters",roundGroup==""))roundGroup="";
            foreach(var g in recipients.Select(SharedCharacterGrouping.Group).Distinct())
                if(ImGui.Selectable(g,roundGroup==g))roundGroup=g;
            ImGui.EndCombo();
        }
        var people=config.SharedRoster?.People??[];
        if(ImGui.BeginCombo("FC owner",roundOwner==""?"All FC owners":people.FirstOrDefault(p=>p.Id==roundOwner)?.Name??"Unverified owner")){
            if(ImGui.Selectable("All FC owners"))roundOwner="";
            foreach(var person in people)if(ImGui.Selectable(person.Name+"##"+person.Id))roundOwner=person.Id;
            if(ImGui.Selectable("Unverified owner"))roundOwner="?";
            ImGui.EndCombo();
        }
        ImGui.InputTextWithHint("##roundSearch","Character, world, FC, master or FC ID",ref roundSearch,100);
        var shown=recipients.Where(c=>{
            var fc=DeliveryCompany(c);
            return (roundGroup=="" || SharedCharacterGrouping.Group(c)==roundGroup)
                && (roundOwner=="" || roundOwner==fc.OwnerId)
                && (roundSearch.Length==0 || new[]{c.Name,c.World,c.FcId,fc.Company,fc.Master,fc.Person}.Any(t=>t.Contains(roundSearch,StringComparison.OrdinalIgnoreCase)));
        }).ToArray();
        if (ImGui.SmallButton("Select all shown")) roundRecipients.UnionWith(shown.Select(c => c.Id));
        ImGui.SameLine();
        if (ImGui.SmallButton("Clear selection")) roundRecipients.Clear();
        foreach (var group in shown.GroupBy(SharedCharacterGrouping.Group))
        {
            ImGui.PushID(group.Key);
            if (ImGui.SmallButton("Select all " + group.Key)) roundRecipients.UnionWith(group.Select(c => c.Id));
            ImGui.SameLine();
            if (ImGui.SmallButton("Clear")) roundRecipients.ExceptWith(group.Select(c => c.Id));
            if (ImGui.TreeNode("Choose characters"))
            {
                if(ImGui.BeginTable("Recipient companies",3,ImGuiTableFlags.Resizable|ImGuiTableFlags.RowBg)){
                    ImGui.TableSetupColumn("Character / World");
                    ImGui.TableSetupColumn("Free Company");
                    ImGui.TableSetupColumn("FC master");
                    ImGui.TableHeadersRow();
                    foreach(var character in group){
                        var fc=DeliveryCompany(character);
                        ImGui.TableNextRow();ImGui.TableNextColumn();
                        var use=roundRecipients.Contains(character.Id);
                        if(ImGui.Checkbox($"{character.Name} @ {character.World}##{character.Id}",ref use)){
                            if(use)roundRecipients.Add(character.Id);else roundRecipients.Remove(character.Id);
                        }
                        ImGui.TableNextColumn();ImGui.TextWrapped(fc.Company);
                        ImGui.TableNextColumn();ImGui.TextWrapped(fc.Person.Length>0?fc.Master+" · "+fc.Person:fc.Master);
                    }
                    ImGui.EndTable();
                }
                ImGui.TreePop();
            }
            ImGui.PopID();
        }
        DrawRoundItemPicker("Per regular",ref regularSupplies);
        DrawRoundItemPicker("Per floater",ref floaterSupplies);
        if (recipients.Any(c => SharedCharacterGrouping.Group(c) is not ("Regulars" or "Floaters")))
            DrawRoundItemPicker("Other characters",ref otherSupplies);
        ImGui.Checkbox("Top up to these bag quantities",ref roundTopUp);
        ImGui.Checkbox("Skip floaters without FC estate teleport",ref roundCheckEstate);
        ImGui.TextDisabled(roundTopUp?"Only missing amounts are traded.":"Each recipient gets the listed amounts.");
        var targets = recipients.Where(c => roundRecipients.Contains(c.Id)).ToArray();
        if(targets.Length<roundRecipients.Count)ImGui.TextWrapped($"{roundRecipients.Count-targets.Length} selected recipients are unavailable on the receiving account.");
        if(targets.Length>0){
            try{
                DrawDeliveryTotals(targets.Select(c=>(c.Id,RoundItems(c),roundTopUp)),true);
            }catch(Exception e){ImGui.TextWrapped(e.Message);}
        }
        if (ImGui.Button($"Start carrier · {targets.Length} recipients"))
        {
            try
            {
                if (current == null || targets.Length == 0) throw new InvalidOperationException("Choose the receiving account and its characters.");
                var stops=targets.Select(c=>new RoundStop(c.Id,RoundItems(c),roundCheckEstate && SharedCharacterGrouping.Group(c)=="Floaters")).ToArray();
                CheckRoundClient();
                roundAction = "create";
                DeliveryPost(new {type="createSupplyRound", supplyProtocol=1, plan=new {source=current.Id, stops, topUp=roundTopUp}, clientId=deliveryClientId,
                    accountKey=account, fingerprint=roundFingerprint, characterId=current.Id, contentId=current.ContentId});
            }
            catch (Exception e) { deliveryNotice = e.Message; }
        }
        ImGui.EndDisabled();
    }

    private DeliveryItem[] RoundItems(SharedCharacter c)=>ParseDeliveryItems(SharedCharacterGrouping.Group(c) switch{
        "Floaters"=>floaterSupplies,"Regulars"=>regularSupplies,_=>otherSupplies});

    private DateTimeOffset roundStockRefresh;
    private ulong roundStockActor;
    private bool roundStockCarrier;
    private Dictionary<TradeItemKey,int>? roundStock;
    private Dictionary<string,SharedSubmarineSupplies> roundSupplyReadings=[];
    private readonly Dictionary<uint,int> roundReserved=[];
    private void DrawDeliveryTotals(IEnumerable<(string Recipient,DeliveryItem[] Items,bool UncheckedTarget)> rows,bool carrier)
    {
        var now=DateTimeOffset.UtcNow;
        if(roundStockCarrier!=carrier || roundStockActor!=Player.ContentId || now>=roundStockRefresh){
            roundStockCarrier=carrier;roundStockActor=Player.ContentId;roundStockRefresh=now.AddSeconds(3);
            roundStock=null;roundReserved.Clear();
            if(Player.IsLoaded && carrier){
                try{roundStock=ItemTradePlan.BagCounts(ReadItemTradeBags().Where(b=>b.Tradable));}
                catch(InvalidOperationException){ }
            }
            roundSupplyReadings=SubmarineSupplyRecords();
        }
        var totals=new Dictionary<TradeItemKey,(long Max,long Estimate,int Unknown,bool Pending)>();
        foreach(var (recipient,items,uncheckedTarget) in rows){
            roundSupplyReadings.TryGetValue(recipient,out var reading);
            foreach(var item in items){
                var key=new TradeItemKey(item.ItemId,item.Hq);
                var t=totals.GetValueOrDefault(key);
                int? seen=reading==null || !SubmarineSupplyStatus.Valid(reading.Data)?null:item.ItemId switch{
                    10155=>reading.Data.Ceruleum,10373=>reading.Data.RepairKits,_=>null};
                t.Max+=item.Quantity;
                t.Estimate+=uncheckedTarget?Math.Max(0,item.Quantity-(seen??0)):item.Quantity;
                if(uncheckedTarget && seen==null)t.Unknown++;
                t.Pending|=uncheckedTarget;totals[key]=t;
            }
        }
        if(totals.Count==0)return;
        ImGui.Separator();ImGui.TextUnformatted("Supply totals");
        foreach(var (key,t) in totals){
            string need=t.Pending?$"up to {t.Max:N0}":$"{t.Max:N0} needed";
            if(t.Pending && t.Unknown==0)need+=$" · last bag counts suggest {t.Estimate:N0}";
            else if(t.Unknown>0)need+=$" · {t.Unknown} without bag counts";
            string stock="";
            if(carrier && roundStock!=null){
                if(!roundReserved.TryGetValue(key.Item,out int reserve))roundReserved[key.Item]=reserve=GardenDeliveryReserve(key.Item);
                int have=roundStock.GetValueOrDefault(key);
                int available=Math.Max(0,have-reserve);
                string result=available>=t.Max?"Enough for all":t.Pending?$"{t.Max-available:N0} below maximum":$"Short {t.Max-available:N0}";
                stock=$" · bags {have:N0}"+(reserve>0?$" ({reserve:N0} reserved)":"")+" · "+result;
            }else if(carrier)stock=" · carrier bags unavailable";
            ImGui.TextWrapped($"{SearchItemName(key.Item)} · {need}{stock}");
        }
    }

    private void CheckRoundClient()
    {
        if (!Player.IsLoaded || !config.EnableGilTrader || TraderRunning || retrievalRun.Running || organizeRunning || chestRunning || followSession.Armed)
            throw new InvalidOperationException("Log in, enable Gil & Item Trader and finish active trade or storage first.");
        roundFingerprint = RememberLoadedLoginAccount();
        if (roundFingerprint.Length == 0) throw new InvalidOperationException("Waiting for service account verification.");
        deliveryPairing = config.PairingKey;
    }

    private string RoundAccountName(string key) => DeliveryCharacters().Where(x => x.Person.Id + "/" + x.Character.AccountId == key)
        .Select(x => x.Person.Name + " / " + x.Character.Account).FirstOrDefault() ?? key;

    private string roundLabelsId="";
    private long? roundRosterRevision;
    private (string Name,string Items)[] roundLabels=[];

    private sealed record MenuDelivery(string Session,string Target,int Leg,string Pairing,DateTimeOffset Deadline);
    private MenuDelivery? menuDelivery;

    private void DrawMenuDelivery(DeliverySession session)
    {
        var leg=session.Plan.Legs[session.Index];
        var recipient=DeliveryCharacter(leg.To);
        if(recipient==null){ImGui.TextWrapped("Waiting for the paired recipient roster.");return;}
        if(menuDelivery==null){
            ImGui.TextWrapped("Receiving client · "+RoundAccountName(leg.ToAccount));
            if(ImGui.Button($"Log in as {recipient.Name} @ {recipient.World} and join")){
                if(!config.EnableGilTrader){deliveryNotice="Enable Gil & Item Trader before joining.";return;}
                var mode=ReadCharacterLoginMode(true);
                if(mode is not (CharacterLoginMode.Title or CharacterLoginMode.CharacterSelect) ||
                    assignedLogin!=null || titleLoginProbe.Active || DateTimeOffset.UtcNow<characterSwitchUntil){
                    deliveryNotice="Wait for the title or character selection menu to be ready.";return;
                }
                menuDelivery=new(session.Id,leg.To,session.Index,config.PairingKey,DateTimeOffset.UtcNow.AddMinutes(6));
                deliveryNotice="Logging in as "+recipient.Name+" for the delivery.";
                var from=CurrentCharacterSwitchScope(mode,true);var to=CharacterSwitchScope(recipient.Id);
                if(CharacterLoginPolicy.InitialAction(mode,LoginRelationship(recipient,from,to),from.PersonId.Length>0 && from.AccountId.Length>0)==CharacterLoginAction.Confirm)
                    queuedLoginConfirmation=recipient.Id;
                else SwitchSharedCharacter(recipient);
            }
        }
        if(menuDelivery?.Session==session.Id){
            ImGui.TextWrapped("Joining as "+recipient.Name+" @ "+recipient.World);
            if(!Player.IsLoaded)DrawCharacterTravel(recipient,false);
            if(ImGui.SmallButton("Cancel delivery join"))ClearMenuDelivery("Delivery join cancelled.");
        }
    }

    private void ClearMenuDelivery(string reason)
    {
        var pending=menuDelivery;menuDelivery=null;deliveryNotice=reason;
        if(pending==null)return;
        if(queuedLoginConfirmation==pending.Target)queuedLoginConfirmation="";
        if(titleLoginProbe.Target?.Id==pending.Target)StopTitleLoginCheck(reason);
        if(assignedLogin?.Target.Id==pending.Target)CancelAssignedLogin(reason);
    }

    private void UpdateMenuDelivery(DateTimeOffset now)
    {
        if(menuDelivery is not {} pending)return;
        var session=deliverySessions.FirstOrDefault(s=>s.Id==pending.Session);
        if(config.PairingKey!=pending.Pairing || session==null || session.Stopped || session.Status=="complete" ||
            session.Index!=pending.Leg || session.Index>=session.Plan.Legs.Length || session.Plan.Legs[session.Index].To!=pending.Target || now>=pending.Deadline){
            ClearMenuDelivery("Delivery join ended. Reopen the current handoff.");return;
        }
        if(!Player.IsLoaded || !Client.IsLoggedIn || Player.ContentId==0 || NavigationArrivalPending(now))return;
        if(deliveryRequest!=null)return;
        if(CurrentSharedCharacter() is not {} c || CurrentDeliveryAccount().Length==0){
            deliveryNotice="Waiting for the receiving character to appear in the paired roster.";return;
        }
        if(c.Id!=pending.Target || CurrentDeliveryAccount()!=session.Plan.Legs[session.Index].ToAccount){
            ClearMenuDelivery("A different character logged in. Reopen the delivery on the receiving client.");return;
        }
        if(RememberLoadedLoginAccount().Length==0){
            deliveryNotice="Logged in as "+c.Name+" · waiting for service account verification.";return;
        }
        if(TraderRunning || retrievalRun.Running || organizeRunning || chestRunning || followSession.Armed){
            deliveryNotice="Logged in as "+c.Name+" · waiting for the active trade, storage or follow routine to finish.";return;
        }
        try{
            CheckRoundClient();
            deliveryNotice="Logged in as "+c.Name+" · joining the delivery.";
            roundAction="menuJoin";
            DeliveryPost(new{type="join",supplyProtocol=1,id=session.Id,revision=session.Revision,clientId=deliveryClientId,
                accountKey=CurrentDeliveryAccount(),fingerprint=roundFingerprint,characterId=c.Id,contentId=c.ContentId});
        }catch(Exception e){ClearMenuDelivery(e.Message);}
    }

    private void DrawRoundBoard(DeliverySession s)
    {
        ImGui.TextWrapped($"{DeliveryCharacter(s.Plan.Source)?.Name} · {RoundAccountName(s.Plan.AccountKeys[0])} → {RoundAccountName(s.Plan.AccountKeys[1])}");
        ImGui.TextUnformatted($"{s.Index}/{s.Plan.Legs.Length} done · " + (s.Members.Count < 2 && !s.Stopped ? "Waiting for second client" : s.Status));
        if(roundLabelsId!=s.Id || roundRosterRevision!=config.SharedRoster?.Revision)
        {
            roundLabelsId=s.Id;roundRosterRevision=config.SharedRoster?.Revision;
            roundLabels=s.Plan.Legs.Select(leg=>(Name:(DeliveryCharacter(leg.To)?.Name??leg.To)+" @ "+leg.Meeting.World,
                Items:string.Join(", ",(leg.Requested??leg.Items).Select(i=>$"{i.Quantity:N0} × {SearchItemName(i.ItemId)}")))).ToArray();
        }
        for (int n = 0; n < s.Plan.Legs.Length; n++)
        {
            var label = roundLabels[n];
            var leg=s.Plan.Legs[n];
            var state = n < s.Index ? (leg.Outcome==""?"Done":leg.Outcome) : n == s.Index && s.Members.Count == 2 && s.Status is "ready" or "trading" ? "Current" : "Waiting";
            var color = state is "Done" or "Already stocked" ? new System.Numerics.Vector4(.4f,.9f,.5f,1) : state == "Current" ? new System.Numerics.Vector4(.45f,.8f,1,1) : new System.Numerics.Vector4(.65f,.67f,.7f,1);
            ImGui.TextColored(color,$"{state} · {label.Name}");
            ImGui.SameLine();ImGui.TextWrapped((leg.TopUp?"Target · ":"")+label.Items);
            if(leg.TopUp && leg.Checked && n==s.Index && leg.Items.Length>0)ImGui.TextDisabled("To trade · "+string.Join(", ",leg.Items.Select(i=>$"{i.Quantity} × {SearchItemName(i.ItemId)}")));
        }
        if(s.Index<s.Plan.Legs.Length)
            DrawDeliveryTotals(s.Plan.Legs.Skip(s.Index).Select(l=>(l.To,l.Items,l.TopUp&&!l.Checked)),CurrentSharedCharacter()?.Id==s.Plan.Source);
        if (s.Reason is {Length:>0} && s.Status is "paused" or "stopped") ImGui.TextWrapped(s.Reason);
        if (s.Status is "complete" or "stopped") return;
        ImGui.BeginDisabled(DeliveryWriting);
        if(deliveryRun.Length==0 && (!Player.IsLoaded || menuDelivery!=null))DrawMenuDelivery(s);
        else if (deliveryRun.Length == 0 && ImGui.Button("Start on this client"))
        {
            try
            {
                CheckRoundClient();
                var c = CurrentSharedCharacter();
                var account = CurrentDeliveryAccount();
                if(c==null || !s.Plan.AccountKeys.Contains(account) || (account==s.Plan.AccountKeys[0] && c.Id!=s.Plan.Source))
                    throw new InvalidOperationException("Log in on the assigned carrier or receiving account.");
                roundAction="join";
                DeliveryPost(new {type="join",supplyProtocol=1,id=s.Id, revision=s.Revision,clientId=deliveryClientId,accountKey=account,
                    fingerprint=roundFingerprint,characterId=c.Id,contentId=c.ContentId});
            }
            catch(Exception e){deliveryNotice=e.Message;}
        }
        if (s.Members.ContainsKey(deliveryClientId))
        {
            if(ImGui.Button("Stop delivery"))DeliveryPost(new{type="stop",id=s.Id,revision=s.Revision,clientId=deliveryClientId});
            if(s.Paused && s.Index<s.Plan.Legs.Length && ImGui.Button("Reconcile bags & resume"))
            {
                var leg=s.Plan.Legs[s.Index];
                if (Player.IsLoaded && CurrentSharedCharacter()?.Id==(CurrentDeliveryAccount()==leg.FromAccount?leg.From:leg.To))
                {
                    deliveryActionDeadline=DateTimeOffset.UtcNow.AddMinutes(15);
                    DeliveryPost(new{type="reconcile",id=s.Id,revision=s.Revision,clientId=deliveryClientId,legId=leg.Id,counts=DeliveryCounts(leg)});
                }
            }
        }
        ImGui.EndDisabled();
    }

    private void RoundReply(DeliveryReply reply)
    {
        if(roundAction.Length==0)return;
        if(roundAction=="menuJoin"){
            if(reply.Session==null && (reply.Error.StartsWith("Delivery connection:",StringComparison.OrdinalIgnoreCase) ||
                reply.Error.Contains("refresh",StringComparison.OrdinalIgnoreCase) ||
                reply.Error.Contains("updated the delivery",StringComparison.OrdinalIgnoreCase))){
                roundAction="";deliveryReading=true;deliveryRequest=DeliveryRequest(null,config.PairingKey);return;
            }
            menuDelivery=null;
        }
        roundAction="";
        if(reply.Session is not {Plan.Round:true} s || !s.Members.TryGetValue(deliveryClientId,out var member))
        {
            if(reply.Error.Contains("Unknown delivery action") || reply.Error.Contains("Delivery not found"))
                deliveryNotice="Deploy Journal 7.11.311 or later to enable shared account rounds.";
            return;
        }
        roundBoard=deliveryRun=deliverySelected=s.Id;
        deliveryAccount=member.AccountKey;
        deliveryTrip=deliveryTrade="";
        deliverySwitchRequested=deliveryMustReconcile=deliveryReturning=false;
        activeRoundLeg=-1;
        deliveryActionDeadline=DateTimeOffset.UtcNow.AddMinutes(15);
        if(gardenTendRoute!=null){deliveryResumeGarden=gardenTendBoard;StopTendAdventure("Paused for item delivery.");}
        deliveryNotice="Waiting for both clients.";
    }
}
