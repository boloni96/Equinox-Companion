using Dalamud.Bindings.ImGui;
namespace EquinoxCompanion;
public sealed partial class Plugin
{
    private void DrawSubmarineRoute(IEnumerable<int> route,string label="Route"){
        var sectors=route.Where(id=>id>0).Select(id=>DataManager.GetExcelSheet<Lumina.Excel.Sheets.SubmarineExploration>().GetRowOrDefault((uint)id))
            .Where(row=>row==null||!row.Value.StartingPoint).ToArray();
        ImGui.TextUnformatted(label+": "+(sectors.Length==0?"Not recorded":string.Join(" → ",sectors.Select(row=>row?.Location.ToString() is {Length:>0} letter?letter:"?"))));
        if(ImGui.IsItemHovered())ImGui.SetTooltip(sectors.Length==0?"No recorded voyage destinations.":string.Join("\n",sectors.Select(row=>row is {} value?value.Destination.ToString():"Unknown sector · refresh game data")));
    }

    private static bool SubmarineBar(string label,int level,bool voyageComplete=false)
    {
        var c=level switch{3=>new System.Numerics.Vector4(.95f,.48f,.12f,1),2=>new System.Numerics.Vector4(.85f,.72f,.12f,1),1 when voyageComplete=>new System.Numerics.Vector4(.18f,.78f,.35f,1),1=>new System.Numerics.Vector4(.16f,.5f,.88f,1),_=>new System.Numerics.Vector4(.35f,.38f,.42f,1)};
        ImGui.PushStyleColor(ImGuiCol.Header,c*new System.Numerics.Vector4(.45f,.45f,.45f,1));
        ImGui.PushStyleColor(ImGuiCol.HeaderHovered,c*new System.Numerics.Vector4(.7f,.7f,.7f,1));ImGui.PushStyleColor(ImGuiCol.HeaderActive,c);
        var open=ImGui.TreeNodeEx(label,ImGuiTreeNodeFlags.Framed|ImGuiTreeNodeFlags.SpanAvailWidth);ImGui.PopStyleColor(3);return open;
    }
    private static string VoyageTimer(long seconds)
    {
        if(seconds<=0)return "No voyage recorded";
        var remaining=DateTimeOffset.FromUnixTimeSeconds(seconds)-DateTimeOffset.UtcNow;
        return remaining<=TimeSpan.Zero?"Voyage Complete":$"Returns in {(int)remaining.TotalHours}h {remaining.Minutes}m";
    }
    private readonly UiProjectionCache<SubmarineDisplayIndex.Totals> allFleetTotals=new(0);
    private readonly UiProjectionCache<SubmarineDisplayIndex.Totals> personFleetTotals=new(0);
    private void DrawFleetTotals(string scope,SubmarineDisplayIndex.Totals totals,SubmarineDisplayIndex index,IEnumerable<SharedCharacter>? members=null)
    {
        ImGui.TextWrapped($"{scope} · {totals.Companies} FCs · {totals.Subs} subs · {totals.Returned} returned · {totals.Away} away · {totals.Idle} idle");
        if(!ImGui.IsItemHovered())return;
        ImGui.BeginTooltip();
        ImGui.TextUnformatted($"{totals.Subs} registered submarines · {totals.OpenSlots} known open slots");
        if(totals.OpenSlots>0){
            var fcIds=members?.Where(c=>c.FcMember!=false).Select(c=>c.FcId).ToHashSet();
            var slots=KnownKits(index).Where(s=>fcIds==null || fcIds.Contains(s.Fc)).ToArray();
            ImGui.TextUnformatted($"{slots.Count(s=>s.Supplied)} supplied · {slots.Count(s=>s.Known && s.Missing.Length>0)} missing parts · {slots.Count(s=>s.Known && s.Missing.Length==0 && s.CreditsMissing>0)} need credits only · {slots.Count(s=>!s.Known)} unverified");
            ImGui.TextDisabled("Check saved kits and queue missing parts in Organizer → FC workshop.");
        }
        ImGui.TextUnformatted($"{totals.Repairs} flagged for repair · {totals.Idle} without an active voyage");
        if(totals.Next is long next)ImGui.TextUnformatted("Next submarine · "+VoyageTimer(next));
        ImGui.TextDisabled("Each recorded FC counts once per summary. Shared FCs can appear under both people.");
        ImGui.EndTooltip();
    }
    private sealed record FleetView(SharedRoster? Roster,SubmarineDisplayIndex Index);
    private BackgroundDisplayProjection<FleetView> submarineDisplayCache=new(keepVisibleDuringRefresh:true);
    private string submarineDisplayPairing="";
    private readonly UiProjectionCache<Dictionary<string,FleetAttention>> submarineAttentionCache=new(0);
    private readonly UiProjectionCache<HashSet<string>> representedFleetCache=new(0);
    private readonly UiProjectionCache<IGrouping<string,SharedCharacter>[]> submarineAccountCache=new();
    private double submarineDrawLastMs,submarineDrawPeakMs,submarineIndexLastMs;
    private long submarineIndexBuilds;
    private int firstOfferRevision;
    private Func<FleetView> SnapshotSubmarineDisplay()
    {
        var roster=config.SharedRoster;var history=config.Discoveries.ToArray();submarineIndexBuilds++;
        var prefix=LoginPairingScope()+":";
        var offers=config.FirstSubmarineOffers.Where(p=>p.Key.StartsWith(prefix,StringComparison.Ordinal))
            .ToDictionary(p=>p.Key[prefix.Length..],p=>p.Value);
        return ()=>new FleetView(roster,SubmarineDisplayIndex.Build(roster,history,offers));
    }
    private FleetView? GetFleetView()
    {
        if(submarineDisplayPairing!=config.PairingKey){
            submarineDisplayPairing=config.PairingKey;
            submarineDisplayCache=new(keepVisibleDuringRefresh:true);
        }
        return submarineDisplayCache.Get(config.SharedRoster,
            $"{config.Discoveries.Count}:{config.Discoveries.LastOrDefault()?.Id}:{firstOfferRevision}",SnapshotSubmarineDisplay);
    }
    private static string RegistrationCredits(int slotIndex) =>
        slotIndex == 0 ? "1 Dive Credit" : $"{2 * slotIndex + 1} Dive Credits";

    private const string RegistrationParts = "1 Shark-class pressure hull, 1 stern, 1 bow and 1 bridge";

    private void DrawSubmarinesTab() => DrawSubmarines(standalone: false);

    private void DrawSubmarines(bool standalone)
    {
        var started=System.Diagnostics.Stopwatch.GetTimestamp();
        try{DrawSubmarinesContents(standalone);}
        finally{submarineDrawLastMs=System.Diagnostics.Stopwatch.GetElapsedTime(started).TotalMilliseconds;submarineDrawPeakMs=Math.Max(submarineDrawPeakMs,submarineDrawLastMs);}
    }

    private void DrawSubmarineHeaderControls()
    {
        DrawSubmarineHeaderButtons();
        DrawFleetDetails(personWide: true);
    }

    private void DrawSubmarineHeaderButtons()
    {
        var synced=VoyagesPaired && voyageSharingStatus==VoyageSyncSuccess;
        ImGui.TextDisabled(config.SyncAutoRetainer ? (synced?"Paired submarines synced":"Paired fleets") : "Background sync off");
        if(ImGui.IsItemHovered())
        {
            var inventory = !config.SyncEnabled || config.PairingKey.Length!=64 ? "Shared inventory sync off" :
                sharedInventoryTask!=null ? "Checking shared inventory…" :
                sharedInventoryError.Length>0 ? sharedInventoryError :
                config.SharedRoster is {ItemStoragePaging:>=1} ? "Waiting for shared inventory" : "Waiting for paired profiles";
            var last = config.SharedRoster is {ItemStoragePaging:>=1} ? lastInventoryApplied : rosterReceivedAt;
            if(config.SyncEnabled && config.PairingKey.Length==64 && last is {} at)
            {
                if(sharedInventoryTask==null && sharedInventoryError.Length==0)
                    inventory=config.SharedRoster?.ItemLocationsTruncated==true ? "Partial shared inventory" : "Shared inventory";
                inventory+=" · last checked "+DisplayTime.Local(at);
            }
            ImGui.SetTooltip((synced?VoyageSyncSuccess+"\n":"")+autoRetainerStatus+"\n"+inventory+"\nOpen the FC workshop voyage panel to refresh observed timers. Offline records keep their observation time.");
        }
        SameLineIfFits(ButtonWidth("Options"));
        if(ImGui.SmallButton("Options"))ImGui.OpenPopup("submarine-options");
        if(ImGui.BeginPopup("submarine-options")){
            var chat = config.NotifySubmarines;
            if (ImGui.Checkbox("Submarine chat messages", ref chat))
            {
                config.NotifySubmarines = chat;
                SaveConfiguration();
            }
            var restock = config.RestockSubmarinesFromChest;
            if (ImGui.Checkbox("FC chest restock · supplies, spares and registration kits", ref restock))
            {
                config.RestockSubmarinesFromChest = restock;
                kitRefresh=default;
                SaveConfiguration();
            }
            if (ImGui.IsItemHovered()) ImGui.SetTooltip("Top up tanks and repairs. For an unlocked registration, check bags and accessible FC tabs, then withdraw only the missing Shark parts and Dive Credits for that slot. With 2+2 part sharing on, borrow missing normal spares and return them to the same tab.");
            var refit=config.AutoFitSubmarineUpgrades;
            if(ImGui.Checkbox("Fit completed upgrades before departure",ref refit)){
                config.AutoFitSubmarineUpgrades=refit;SaveConfiguration();
            }
            if(ImGui.IsItemHovered())ImGui.SetTooltip("Custom plans compare owned parts for selected loot and range. Active FC strategies and workshop targets take priority.\nWith restocking on, saved FC tabs skip unnecessary trips. Missing or outdated records get a live check. Every withdrawal is verified.");
            var share=config.EntrustReplacedSubmarineParts;
            if(ImGui.Checkbox("Entrust replaced parts with voyage loot",ref share)){
                config.EntrustReplacedSubmarineParts=share;SaveConfiguration();
            }
            if(ImGui.IsItemHovered())ImGui.SetTooltip("During the final loot deposit at a paired FC, share verified parts removed by this run's upgrades.\nKeeps committed parts in bags. Requires FC chest restock. No extra trip.");
            if(share){
                ImGui.TextDisabled("FC tabs for replaced parts · "+string.Join(" → ",SubmarinePartReturns.TabOrder(config.WorkshopChestTab)));
                if(ImGui.IsItemHovered())ImGui.SetTooltip("Set First FC tab in Organizer → FC workshop → Workshop options.\nSkip full or inaccessible tabs. If none can take the part, it stays in your bags.\nBorrowed swap parts still return to their original tab.");
            }
            var deposit=config.DepositVoyageRewardsWhenFull;
            if(ImGui.Checkbox("Entrust voyage loot to paired FC chests",ref deposit)){
                config.DepositVoyageRewardsWhenFull=deposit; SaveConfiguration();
            }
            if(ImGui.IsItemHovered()) ImGui.SetTooltip("Deposit eligible loot at restock, when space runs low and at the end. Paired FC floaters always deposit. Supplies stay in bags.");
            var register = config.AutoRegisterSubmarines;
            if (ImGui.Checkbox("Register new submarines automatically", ref register))
            {
                config.AutoRegisterSubmarines = register;
                SaveConfiguration();
            }
            if (ImGui.IsItemHovered()) ImGui.SetTooltip("New submarines always register with four Shark parts and use Level up + unlock. With FC chest restocking on, collect missing parts and Dive Credits from permitted tabs. Recheck the live kit, slot and cost before registration.");
            var upgrade=config.AutoUpgradeSharkBridge;
            if(ImGui.Checkbox("Reuse a Shark bridge when registering",ref upgrade)){
                config.AutoUpgradeSharkBridge=upgrade;SaveConfiguration();
            }
            if(ImGui.IsItemHovered())ImGui.SetTooltip("With auto-registration on and no spare Shark bridge, install a carried Unkiu bridge on a returned, compatible rank 15+ all-Shark sub. Use the recovered bridge on the new vessel.");
            ImGui.TextUnformatted("Reserve reminders");
            SameLineIfFits(32);
            WorkshopInfoHint("Repair estimates use the last 8 usable voyages on this client for each submarine, build and route.\nThe forecast allows one repair per unmeasured part per voyage. Actual repairs wait for a broken part.\nHover over Est. voyages to see the planned routes.");
            DrawCommittedInteger("Ceruleum reserve",config.SubmarineFuelReserve,1,100000,v=>config.SubmarineFuelReserve=v);
            DrawCommittedInteger("Repair-kit reserve",config.SubmarineRepairReserve,1,100000,v=>config.SubmarineRepairReserve=v);
            DrawCommittedInteger("Free inventory slots reserve",config.SubmarineSpaceReserve,1,140,v=>config.SubmarineSpaceReserve=v);
            ImGui.TextDisabled("Fleet colors");
            SameLineIfFits(32);
            WorkshopInfoHint("Blue · voyage underway\nGreen · voyage complete\nYellow · dispatch or registration\nOrange · repairs or low supplies\nGrey · no fleet evidence");
            ImGui.EndPopup();
        }
        if(!config.RestockSubmarinesFromChest)
        {
            if(ImGui.SmallButton("Enable FC chest restocking"))
            {
                config.RestockSubmarinesFromChest=true;
                SaveConfiguration();
            }
            if(ImGui.IsItemHovered())ImGui.SetTooltip("Restocking is off on this client. Enable it to withdraw tanks, repair kits, registration parts and Dive Credits from accessible FC chest tabs.");
        }
        DrawFleetStartButtons(personWide: true);
    }

    private void DrawSubmarinesContents(bool standalone)
    {
        var iconSize = ImGui.GetFrameHeightWithSpacing() * 2f;
        if (!standalone && ImGui.BeginTable("##submarine-header", 2, ImGuiTableFlags.SizingStretchProp | ImGuiTableFlags.NoPadOuterX))
        {
            ImGui.TableSetupColumn("Controls", ImGuiTableColumnFlags.WidthStretch);
            ImGui.TableSetupColumn("Shortcut", ImGuiTableColumnFlags.WidthFixed, iconSize);
            ImGui.TableNextColumn();
            DrawSubmarineHeaderButtons();
            ImGui.TableNextColumn();
            var at = ImGui.GetCursorScreenPos();
            var size = new System.Numerics.Vector2(iconSize);
            if (ImGui.InvisibleButton("Open standalone Submarines", size)) OpenSubmarines();
            if (ImGui.IsItemHovered()) ImGui.SetTooltip("Open /submarines for All Submarines and FC strategies.");
            GardenImage("assets/category-icons/submarines.png", at, size);
            ImGui.EndTable();
            DrawFleetDetails(personWide: true);
        }
        else if (!standalone)
        {
            DrawSubmarineHeaderControls();
        }
        var view = GetFleetView();
        if(view is null){ImGui.TextWrapped(submarineDisplayCache.Error.Length>0?submarineDisplayCache.Error:"Preparing fleet history…");return;}
        if(submarineDisplayCache.Error.Length>0)ImGui.TextWrapped(submarineDisplayCache.Error);
        var index=view.Index;
        var people=view.Roster?.People??[];
        submarineIndexLastMs=submarineDisplayCache.BuildMs;
        var (direct,caches,supplies)=index;
        var now=DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        FleetAttention Attention(SharedCharacter c){
            var rights=FleetOperator(c);
            var chest = FleetChestStock(c, index, DisplayFleetAccess(c));
            var cache=index.FleetCache(c);
            direct.TryGetValue(c.FcId,out var fleet);if(c.FcMember==false)fleet=null;
            supplies.TryGetValue(c.Id,out var supplied);
            var status=SubmarineAttention.Evaluate(
                fleet?.Submarines.Select(x=>x.ReturnTime).ToArray()??cache?.Data.Submarines.Select(x=>x.ReturnTime).ToArray()??[],
                fleet?.Submarines.Select(x=>x.NeedsRepair).ToArray()??[],
                SubmarineSupplyStatus.Select(c.FcId,supplied,caches.GetValueOrDefault(c.Id)),
                fleet?.Slots??cache?.Data.Slots,now,config.SubmarineFuelReserve,config.SubmarineRepairReserve,config.SubmarineSpaceReserve,chest);
            return status.ForOperator(rights) with { Chest = chest };
        }
        var represented=representedFleetCache.Get(view,"",Environment.TickCount64,()=>
            people.SelectMany(p=>p.Characters).Where(c=>c.FcMember!=false && direct.ContainsKey(c.FcId))
                .Select(c=>c.FcId).ToHashSet());
        int PersonRank(SharedPerson p){var i=config.TabOrder.IndexOf("person:"+p.Id);return i<0?int.MaxValue:i;}
        if(standalone && !people.Any() && direct.Count==0)
        {
            ImGui.TextWrapped("No fleets recorded yet. Open the voyage panel in your FC workshop to record a fleet.");
            return;
        }
        DrawFleetTotals("All",allFleetTotals.Get(index,now.ToString(),Environment.TickCount64,
            ()=>index.Summary(direct.Keys.Concat(index.CompanyCaches.Keys),now)),index);
        if(!ImGui.BeginTabBar("submarine-persons"))return;
        foreach(var person in people.OrderBy(PersonRank))
        {
            if(!ImGui.BeginTabItem(person.Name.Replace("##","")+"###submarine-person-"+person.Id))continue;
            var accounts=submarineAccountCache.Get(index,$"{person.Id}:{Player.ContentId}:{config.HouseCharactersFirst}:{fcAccessRevision}",Environment.TickCount64,
                ()=>OrderedSharedCharacters(person).Where(c=>SharedCharacterGrouping.Group(c)!="Floaters" || FleetOperator(c).Voyages).Where(c=>c.FcMember!=false&&(direct.ContainsKey(c.FcId)||index.CompanyCaches.ContainsKey(c.FcId))||caches.ContainsKey(c.Id)||supplies.ContainsKey(c.Id)).GroupBy(SharedCharacterGrouping.AccountKey).ToArray());
            // Do not scan operator permissions, FC stock and repairs for
            // hidden people while viewing the fleet-wide strategy or timer tabs.
            var attention=submarineAttentionCache.Get(index,$"{person.Id}:{Player.ContentId}:{now}:{fcAccessRevision}:{config.SubmarineFuelReserve}:{config.SubmarineRepairReserve}:{config.SubmarineSpaceReserve}",Environment.TickCount64,()=>{
                using var timing=TimeStage("Submarines: account readiness");
                return accounts.SelectMany(a=>a).GroupBy(c=>c.Id).ToDictionary(g=>g.Key,g=>Attention(g.First()));
            });
            var hasData=accounts.Length>0;
            DrawFleetTotals($"{accounts.Sum(a=>a.Count())} characters",personFleetTotals.Get(accounts,now.ToString(),Environment.TickCount64,
                ()=>index.Summary(accounts.SelectMany(a=>a).Where(c=>c.FcMember!=false).Select(c=>c.FcId),now)),index,accounts.SelectMany(a=>a));
            ImGui.PushID(person.Id);
            if(!ImGui.BeginChild("submarine-person-scroll",System.Numerics.Vector2.Zero)){ImGui.EndChild();ImGui.PopID();ImGui.EndTabItem();continue;}
            DrawFleetScope(person, null, index);
            if(!hasData)ImGui.TextWrapped("No submarine or supply records for this person yet.");
            foreach(var account in accounts)
            {
                var rows=account.Where(c=>c.FcMember!=false&&(direct.ContainsKey(c.FcId)||index.CompanyCaches.ContainsKey(c.FcId))||caches.ContainsKey(c.Id)||supplies.ContainsKey(c.Id)).OrderBy(c=>Array.IndexOf(new[]{"Regulars","Floaters","Empty","Pending sync"},SharedCharacterGrouping.Group(c))).ToArray();
                if(rows.Length==0)continue;
                ImGui.SetNextItemOpen(false,ImGuiCond.Once);
                if(!SubmarineBar($"{account.First().Account} · {rows.Length} characters###account-{account.Key}",SubmarineAttention.Combine(rows.Select(c=>attention[c.Id].Level)),rows.Any(c=>attention[c.Id].VoyageComplete)))continue;
                ImGui.PushID(account.Key);
                DrawFleetScope(person, account.Key, index);
                ImGui.PopID();
                foreach (var group in rows.GroupBy(SharedCharacterGrouping.Group))
                {
                    ImGui.SetNextItemOpen(true, ImGuiCond.Once);
                    if (!SubmarineBar($"{group.Key} · {group.Count()}###fleet-role-{group.Key}",
                        SubmarineAttention.Combine(group.Select(c => attention[c.Id].Level)), group.Any(c => attention[c.Id].VoyageComplete))) continue;
                    foreach(var c in group)
                    {
                        ImGui.PushID(c.Id);
                        ImGui.SetNextItemOpen(false,ImGuiCond.Once);
                        var cache=index.FleetCache(c);direct.TryGetValue(c.FcId,out var observed);if(c.FcMember==false)observed=null;
                        supplies.TryGetValue(c.Id,out var supplyRecord);var supply=SubmarineSupplyStatus.Select(c.FcId,supplyRecord,caches.GetValueOrDefault(c.Id));
                        var returnTimes=(observed?.Submarines.Select(s=>s.ReturnTime)??cache?.Data.Submarines.Select(s=>s.ReturnTime)??[]).Where(t=>t>0).ToArray();
                        var timer=returnTimes.Length>0?" · "+VoyageTimer(returnTimes.Min()):"";
                        var status=attention[c.Id];
                        var names=(observed?.Submarines.Select(s=>s.Name)??cache?.Data.Submarines.Select(s=>s.Name)??[]).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
                        var fcName=observed?.FcName??cache?.FcName??"Free Company";
                        var ownerLabel=c.FcMember==false ? "FC membership unverified" :
                            index.OwnerLabels.GetValueOrDefault((c.FcId,c.World),"FC master unverified");
                        var expanded=VoyageModeBar($"{c.Name} · {c.World}{timer}","character",status.Level,status.VoyageComplete,c.FcId,names,out var characterIconHovered);
                        if(!characterIconHovered && ImGui.IsItemHovered())ImGui.SetTooltip(ownerLabel+"\n"+fcName+" · "+SharedCharacterGrouping.Group(c)+"\n"+status.Text+"\n"+SubmarineSupplyStatus.Summary(supply)+"\n"+status.Chest.Hover+(supply is null?"":"\n"+SubmarineSupplyStatus.Freshness(supply,DateTimeOffset.UtcNow))+FleetKitNote(index,c));
                        if(expanded)
                        {
                            DrawCharacterTravel(c);
                            if(status.Level>=2)ImGui.TextWrapped(status.Text);
                            ImGui.TextDisabled(SubmarineSupplyStatus.Summary(supply));
                            if(ImGui.IsItemHovered())ImGui.SetTooltip("C.T = Ceruleum Tanks · R.K = Magitek Repair Materials · i = free inventory slots\n"+(supply is null?"Open the workshop to record supplies.":SubmarineSupplyStatus.Freshness(supply,DateTimeOffset.UtcNow)));
                            if (c.FcMember != false) DrawCharacterVoyageBudget(c, index, supply, observed, cache);
                            ImGui.TextWrapped(ownerLabel);
                            var fcIconSize=ImGui.GetFontSize()*1.2f;
                            GardenImage("assets/category-icons/free-company.png",ImGui.GetCursorScreenPos(),new System.Numerics.Vector2(fcIconSize));
                            ImGui.Dummy(new System.Numerics.Vector2(fcIconSize));ImGui.SameLine();
                            ImGui.TextWrapped(fcName+" · FC fleet");
                            if(ImGui.IsItemHovered())ImGui.SetTooltip(observed is not null?"Workshop observed "+DisplayTime.Local(observed.At):cache is not null?"Cache imported "+DisplayTime.Local(cache.ImportedAt)+"; game observation time unknown.":"No workshop observation.");
                            if(standalone && c.FcMember!=false && SubmarineProgression.HasCompany(c.FcId) && (observed!=null || cache?.Data.FcId==c.FcId)){
                                ImGui.TextUnformatted("FC strategy");
                                SameLineIfFits(ImGui.GetFontSize()*9+ButtonWidth("Details"));
                                DrawFcStrategyControls(view,c.FcId,fcName,c.World,now);
                            }
                            var knownSlots=observed?.Slots??cache?.Data.Slots;
                            var registered=observed?.Submarines.Length??cache?.Data.Submarines.Length??0;
                            ImGui.TextDisabled($"{registered}/{knownSlots?.ToString()??"?"} registered");
                            if(ImGui.IsItemHovered() && registered < 4){
                                ImGui.BeginTooltip();
                                for(var slot=registered;slot<4;slot++)ImGui.TextUnformatted($"Slot {slot+1}: "+(knownSlots is null?"unlock status not recorded":slot<knownSlots?"unlocked · ready to register":"locked · explore "+new[]{"workshop","J · Unidentified Derelict","O · The Wreckage of Discovery I","T · Purgatory"}[slot]) + " · " + RegistrationCredits(slot));
                                ImGui.TextUnformatted("Parts per submarine · " + RegistrationParts);
                                ImGui.EndTooltip();
                            }
                            if (registered < 4 && knownSlots > registered)
                                foreach(var slot in KnownKits(index).Where(x=>x.Fc==c.FcId))
                                    ImGui.TextWrapped($"Slot {slot.Number} · "+KitNote(slot));

                            var vesselTimers=index.RecordedTimers(c.FcId,_=>true,now);
                            foreach(var name in names)
                            {
                                var live=observed?.Submarines.FirstOrDefault(s=>s.Name.Equals(name,StringComparison.OrdinalIgnoreCase));
                                var returns=vesselTimers.GetValueOrDefault(name,live?.ReturnTime??-1L);
                                var (saved,useCache,rank)=index.VesselForReturn(c.FcId,name,returns,live);
                                var subStatus=SubmarineAttention.Evaluate([returns],[live?.NeedsRepair],supply,null,now,config.SubmarineFuelReserve,config.SubmarineRepairReserve,config.SubmarineSpaceReserve,status.Chest);
                                var subOpen=VoyageModeBar($"{name} · R{rank} · {VoyageTimer(returns)}",$"sub-{name}",subStatus.Level,subStatus.VoyageComplete,c.FcId,[name],out var subIconHovered);
                                if(!subIconHovered && ImGui.IsItemHovered())DrawVesselBuildHover(live,saved,useCache,subStatus.Text+"\n"+SubmarineSupplyStatus.Summary(supply)+"\n"+status.Chest.Hover+"\nVoyage settings and details are in the expanded row.");
                                if(!subOpen)continue;
                                DrawVoyageOrder(c.FcId,name);
                                var equipped=RecordedParts(live?.ReturnTime==returns?live:null,saved,useCache);
                                if (ImGui.SmallButton("Open voyage planner"))
                                    OpenVoyagePlanner(c.FcId,name,rank,equipped,saved,useCache?null:live?.Route);
                                var savedMode=Order(c.FcId,name);
                                var next=RecordedOrder(c.FcId,name,savedMode);
                                if(next==SubmarineProgression.Best)ImGui.TextWrapped("BEST · verify sectors or build. Will recheck before dispatch.");
                                else if(Handoff(c.FcId) is {} strategy && savedMode!="Off"){
                                    var rotation=RosterSubs(view).FirstOrDefault(s=>s.Row.Fc==c.FcId && s.Row.Name==name)?.Rotation;
                                    string source=rotation?.Active==true?(strategy.Weekly?"2+2":"3+1"):"Saved fallback";
                                    ImGui.TextWrapped(source+" · Next dispatch · "+next.Replace("Preset · Fight Club · ",""));
                                }
                                DrawFleetBuildEstimate(next,rank,equipped,saved?.PartItems);
                                ImGui.TextWrapped(live?.NeedsRepair is {} repair?(repair?"Observed repair needed":"No broken parts at last workshop observation"):"Part condition not recorded — open workshop to refresh");
                                if(live is not null)
                                {
                                    if(ImGui.IsItemHovered())ImGui.SetTooltip("Workshop part IDs: "+string.Join(", ",live.Parts));
                                    if (live.Route.Any(id => id != 0))
                                    {
                                        var estimate = config.FleetWear.Forecast(c.FcId, live.Slot, live.RegisterTime,
                                            live.Parts, live.Route.Select(id => (uint)id).ToArray(), live.ReturnTime);
                                        ImGui.TextWrapped("Last recorded route · " + RepairEstimate(estimate));
                                        if (ImGui.IsItemHovered()) ImGui.SetTooltip(RepairDetail(estimate));
                                    }
                                    DrawSubmarineRoute(live.Route.Select(id=>(int)id));
                                }
                                if(saved is not null)
                                {
                                    if(live is not null && live.ReturnTime!=saved.ReturnTime)ImGui.TextUnformatted("Cached timer: "+VoyageTimer(saved.ReturnTime));
                                    ImGui.TextUnformatted($"Cached EXP: {saved.CurrentExp:N0} / {saved.NextLevelExp:N0}");
                                    if(live is null || !live.Route.Where(id=>id>0).Select(id=>(int)id).SequenceEqual(saved.Route.Where(id=>id>0)))
                                        DrawSubmarineRoute(saved.Route,"Cached route");
                                }
                                ImGui.TreePop();
                            }
                            ImGui.TreePop();
                        }
                        ImGui.PopID();
                    }
                    ImGui.TreePop();
                }
                ImGui.TreePop();
            }
            ImGui.EndChild();ImGui.PopID();ImGui.EndTabItem();
        }
        if(ImGui.BeginTabItem("All Fleets###submarine-all-fleets")){
            using(TimeStage("Submarines: fleet timers"))DrawAllFleetTimers(view,now);
            ImGui.EndTabItem();
        }
        if(standalone && ImGui.BeginTabItem("All Submarines###submarine-all-vessels")){
            using(TimeStage("Submarines: roster table"))DrawSubmarineRoster(view,now);
            ImGui.EndTabItem();
        }
        if(standalone && ImGui.BeginTabItem("FC strategies###submarine-fc-strategies")){
            using(TimeStage("Submarines: FC strategies"))DrawFcStrategies(view,now);
            ImGui.EndTabItem();
        }
        if(direct.Values.Any(v=>!represented.Contains(v.FcId))&&ImGui.BeginTabItem("Other fleets###submarine-unassigned")){
        if(ImGui.BeginChild("UnassignedFleetsBody",System.Numerics.Vector2.Zero,false))
        foreach(var v in direct.Values.Where(v=>!represented.Contains(v.FcId)))
        {
            var fleetStatus=SubmarineAttention.Evaluate(v.Submarines.Select(x=>x.ReturnTime).ToArray(),v.Submarines.Select(x=>x.NeedsRepair).ToArray(),null,v.Slots,now);
            if(!VoyageModeBar($"{v.FcName} · character assignment pending",$"unassigned-{v.FcId}",fleetStatus.Level,fleetStatus.VoyageComplete,v.FcId,v.Submarines.Select(s=>s.Name).ToArray(),out _))continue;
            ImGui.TextDisabled($"Workshop observed {DisplayTime.Local(v.At)}");
            foreach(var sub in v.Submarines){
                var status=SubmarineAttention.Evaluate([sub.ReturnTime],[sub.NeedsRepair],null,null,now);
                var expanded=VoyageModeBar($"{sub.Name} · {VoyageTimer(sub.ReturnTime)}",$"unassigned-sub-{sub.Slot}",status.Level,status.VoyageComplete,v.FcId,[sub.Name],out var iconHovered);
                if(!iconHovered)DrawVesselBuildHover(sub,null,false);
                if(!expanded)continue;
                ImGui.TextUnformatted($"Rank {sub.Rank}");
                if(ImGui.IsItemHovered())ImGui.SetTooltip("Workshop part IDs: "+string.Join(", ",sub.Parts));
                DrawSubmarineRoute(sub.Route.Select(id=>(int)id));
                ImGui.TreePop();
            }
            ImGui.TreePop();
        }
        ImGui.EndChild();ImGui.EndTabItem();}
        ImGui.EndTabBar();
    }
}
