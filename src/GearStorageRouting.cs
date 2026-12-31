using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Game.ClientState.Conditions;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.Game.UI;
using FFXIVClientStructs.FFXIV.Client.Game.Control;
using FFXIVClientStructs.FFXIV.Client.UI.Agent;
using FFXIVClientStructs.FFXIV.Client.UI;
using FFXIVClientStructs.FFXIV.Component.GUI;
namespace EquinoxCompanion;

public sealed partial class Plugin
{
    private const ulong GlamourStorageDestination=ulong.MaxValue-2;
    private string gearReceiptStatus="";
    private bool gearRouting,gearFromRetainers,gearLookupOwned,gearSkipDyed=true;
    private string gearWalkRun="";
    private bool GearWalking=>gearWalkRun.Length>0 && gearWalkRun==independentNavigationRun;
    private bool gearContextSent,gearConfirmationSent,gearPausePrepared,gearDresserTransitionObserved;
    private bool gearDresserCheckSent;
    private uint gearDresserDialogId;
    private int gearPhase,gearStored,gearSkipped,gearFull,gearRechecks,gearOpenRetries,gearReserve=2;
    private ulong gearCharacter;
    private uint gearWorld,gearTerritory;
    private DateTimeOffset gearNext,gearDeadline,gearInteractAt,gearDresserSelectionAt;
    private readonly Queue<uint> gearRemaining=[];
    private readonly Queue<uint> gearDeliveries=[];
    private uint[] gearBatch=[];
    private uint gearItem;
    private readonly HashSet<int> gearDresserCategoriesChecked=[];
    private int gearDresserPreviousCategory=-1;
    private DateTimeOffset gearDresserCategoryChangedAt;
    private string gearCopyRejection="";
    private RetrievalQuality gearQuality;
    private int gearTradeFilter;
    private ChestStack? gearCopy;
    private GearStorageDestination gearDestination;
    private DresserOutfitResult gearOutfitResult;
    private int gearIndividualFallbacks;
    private string gearStatus="";
    private readonly HashSet<uint> gearSelection=[];
    private readonly HashSet<uint> gearCategories=[];
    private readonly Dictionary<uint,int> gearKeep=[];
    private readonly HashSet<uint> gearKnownDresser=[];
    private SellerAutoRetainerPause? gearPause;

    private void DrawGearStorageOptions()
    {
        if(!ImGui.SmallButton("Gear storage options…"))return;
        ImGui.OpenPopup("GearStorageOptions");
    }
    private void DrawGearStorageOptionsPopup()
    {
        ImGui.SetNextWindowSizeConstraints(new(280,0),new(450,600));
        if(!ImGui.BeginPopup("GearStorageOptions"))return;
        ImGui.BeginDisabled(gearRouting||armoireRunning);
        DrawDresserUsage(Player.ContentId);
        if(ImGui.Checkbox("Skip dyed gear",ref gearSkipDyed)){config.StorageGearSkipDyed=gearSkipDyed;SaveConfiguration();}
        SameLineIfFits(32);
        WorkshopInfoHint("Turning this off allows dyed pieces in the dresser individually. They remain excluded from the armoire and outfit conversion.");
        ImGui.TextWrapped("Armoire first, otherwise glamour dresser. Dyed gear can only enter the dresser individually.");
        ImGui.SetNextItemWidth(110);if(ImGui.SliderInt("Leave bag slots free",ref gearReserve,1,10)){config.StorageGearReserve=gearReserve;SaveConfiguration();}
        ImGui.TextWrapped("Store one missing copy per selected item using your quality and trade filters.");
        SameLineIfFits(32);
        WorkshopInfoHint("Filters are beside the item list. Storage options apply to each selected copy. Existing storage copies, equipped gear, materia, damaged gear and Keep exclusions stay protected.");
        ImGui.TextWrapped("Navigator walks to the dresser. Retainer deliveries need a bell in the same room.");
        ImGui.TextWrapped("Dresser storage confirms Store as Glamour. Removing the item binds it to you.");
        ImGui.TextWrapped("If an outfit fails, a single piece may use a slot and prism.");
        ImGui.EndDisabled();ImGui.EndPopup();
    }
    private unsafe void StartGearStorage(IEnumerable<uint> selected,bool fromRetainers,RetrievalQuality quality,int tradeFilter=0,bool respectPlan=false)
    {
        if(gearPause?.RestorePending==true||gearRouting||armoireRunning||organizeRunning||retrievalRun.Running||chestRunning||retainerGilRunning||sellerRun.Running||TraderRunning||craftingWithdrawalPending)throw new InvalidOperationException("Finish the current storage operation first.");
        if(!config.EnableRetriever||!Player.IsLoaded)throw new InvalidOperationException("Enable Organizer and log in first.");
        if(followSession.Armed)throw new InvalidOperationException("Stop following before starting a gear storage route.");
        if(fromRetainers&&Player.CurrentWorld.RowId!=Player.HomeWorld.RowId)throw new InvalidOperationException("Use your retainers on your home world.");
        RefreshGearSetProtection();
        LoadArmoireCatalogue();gearKeep.Clear();
        var protectedItems=respectPlan?retrievalEntrust?.Protected??[]:Array.Empty<uint>();
        var ids=selected.Distinct().Where(id=>id>0&&!OrganizerGearProtected(id)&&GearStorageItemAllowed(id)&&!ArmoireExclusions().Contains(id)&&!protectedItems.Contains(id)&&(!fromRetainers||GearCategoryMatches(id,gearCategories))&&GearSourceAllowed(id)).ToArray();
        if(respectPlan&&retrievalEntrust is {} plan)foreach(var id in ids)gearKeep[id]=Math.Max(plan.Keep.GetValueOrDefault(id),plan.CategoryKeep.GetValueOrDefault(OrganizeCategory(id)));
        if(ids.Length==0)throw new InvalidOperationException("Select gear using the existing inventory, retainer or plan selection first.");
        if(GearObject(false)==null)throw new InvalidOperationException("Enter a room with a glamour dresser nearby.");
        if(fromRetainers&&GearObject(true)==null)throw new InvalidOperationException("Retainer storage needs a summoning bell and dresser in the same room.");
        gearCharacter=Player.ContentId;gearWorld=Player.CurrentWorld.RowId;gearTerritory=Client.TerritoryType;
        gearFromRetainers=fromRetainers;gearQuality=quality;gearTradeFilter=tradeFilter;gearStored=gearSkipped=gearFull=0;gearCopy=null;gearItem=0;gearDestination=GearStorageDestination.Skip;
        gearContextSent=gearConfirmationSent=gearDresserCheckSent=false;gearDresserDialogId=0;
        gearOutfitResult=DresserOutfitResult.Individual;gearIndividualFallbacks=0;
        gearSelection.Clear();gearSelection.UnionWith(ids);gearRemaining.Clear();foreach(var id in ids)gearRemaining.Enqueue(id);gearDeliveries.Clear();gearBatch=[];
        gearPause=new(new SellerAutoRetainerPort());gearPausePrepared=false;gearRouting=true;gearNext=default;gearWalkRun="";gearLookupOwned=false;GearPhase(0,"Opening dresser / checking destinations");
    }
    private void GearPhase(int phase,string status){gearReceiptStatus="";gearDresserTransitionObserved=false;gearDresserCategoriesChecked.Clear();gearDresserPreviousCategory=-1;gearDresserCategoryChangedAt=default;gearPhase=phase;gearRechecks=gearOpenRetries=0;gearDeadline=DateTimeOffset.UtcNow.AddSeconds(30);gearInteractAt=default;gearStatus=status+(gearCopy is {} copy?" · "+SearchItemName(copy.Item):"");StorageTrace("gear","step",gearCopy?.Item??0,gearStatus);}
    private void GearSkip(uint item,string reason){gearSkipped++;gearStatus="Skipped "+SearchItemName(item)+" · "+reason;StorageTrace("gear","skipped",item,reason);}
    private void GearKeepFull(uint item)
    {
        gearFull++;
        GearSkip(item,"Glamour Dresser full · kept in place");
    }
    private unsafe void StopGearStorage(string reason)
    {
        if(!gearRouting)return;
        StorageTrace("gear","stopped",gearCopy?.Item??0,reason+" · phase "+gearPhase);
        gearRouting=false;
        if(ventureStorageSelection!=null){ventureStorageSelection=null;previewRefresh=0;}
        if(retrievalRun.Running)retrievalRun.Stop("Gear storage route stopped.");
        retrievalPort.GearFilter=false;gearPause?.Release(DateTimeOffset.UtcNow);
        ReleaseGearWalk("Gear storage ended");
        if(gearLookupOwned){var a=AgentCabinetWithdraw.Instance();if(a!=null&&a->IsAgentActive())a->Hide();gearLookupOwned=false;}
        if(gearCopy is {} copy){var a=AgentInventoryContext.Instance();if(a!=null&&(uint)a->TargetInventoryId==copy.Container&&a->TargetInventorySlotId==copy.Slot)CloseSellerAddon("ContextMenu");}
        var full=gearFull>0?$" · {gearFull} kept because the Glamour Dresser is full":"";
        var singles=gearIndividualFallbacks>0?$" ({gearIndividualFallbacks} individually after outfit refusal)":"";
        gearStatus=$"{reason} · {gearStored} stored{singles} · {gearSkipped} skipped{full}. Undelivered gear stays in place.";
        gearRemaining.Clear();gearDeliveries.Clear();gearCopy=null;retrievalRefreshPending=true;myInventoryRefresh=default;
    }
    private Dalamud.Game.ClientState.Objects.Types.IGameObject? GearObject(bool bell)
    {
        if(Objects.LocalPlayer is not {} player)return null;
        var name=bell?"summoning bell":"glamour dresser";
        return Objects.Where(o=>o.IsTargetable&&o.ObjectKind==Dalamud.Game.ClientState.Objects.Enums.ObjectKind.EventObj&&Vector3.Distance(o.Position,player.Position)<60&&string.Equals(DataManager.GetExcelSheet<Lumina.Excel.Sheets.EObjName>(Dalamud.Game.ClientLanguage.English).GetRowOrDefault(o.BaseId)?.Singular.ToString(),name,StringComparison.OrdinalIgnoreCase)).OrderBy(o=>Vector3.DistanceSquared(o.Position,player.Position)).FirstOrDefault();
    }
    private void ReleaseGearWalk(string reason)
    {
        if(GearWalking)StopIndependentWalk(reason);
        gearWalkRun="";
    }
    private unsafe bool GearOpen(bool bell,DateTimeOffset now)
    {
        if(gearWalkRun.Length>0 && !GearWalking)throw new InvalidOperationException("Another Navigator route started.");
        if(bell?RetainerToolsContext()&&SellerAddon("RetainerList")!=null:ArmoireDresserReady()){
            ReleaseGearWalk("Storage opened");
            return true;
        }
        if(gearInteractAt!=default){
            gearStatus="Waiting for "+(bell?"retainer bell":"glamour dresser")+" to open · attempt "+(gearOpenRetries+1)+"/3";
            if(now-gearInteractAt<TimeSpan.FromSeconds(8))return false;
            // Retry only opening a nearby object, never an item move or a confirmation.
            if(SellerAddon("SelectYesno")!=null||SellerAddon("Talk")!=null||SellerAddon("SelectString")!=null)return false;
            if(gearOpenRetries>=2)throw new InvalidOperationException("Storage window did not open after three attempts.");
            gearOpenRetries++;gearInteractAt=default;
        }
        if(Conditions[ConditionFlag.OccupiedSummoningBell]){var id=CurrentRetainerIdentity();if(RetrieverActive(id)){retrievalPort.Close(id);return false;}CloseSellerAddon("RetainerList");return false;}
        if(bell&&ArmoireDresserReady()){CloseSellerAddon("MiragePrismPrismBoxCrystallize");CloseSellerAddon("MiragePrismPrismBox");return false;}
        var obj=GearObject(bell)??throw new InvalidOperationException("Storage object is no longer nearby.");
        var self=Objects.LocalPlayer??throw new InvalidOperationException("Character unavailable.");
        if(!GearWalking && (independentMoving || independentSearch!=null || independentPath!=null ||
            independentEntranceForward!=null || independentRetryAt!=default || FlightActive))
            throw new InvalidOperationException("Finish the current Navigator route first.");
        if(Vector3.Distance(self.Position,obj.Position)>3.7f){
            var previous=independentNavigationRun;
            try{IndependentWalk(obj.Position,3,now,allowFlight:false,geometryOnly:true);}
            finally{if(previous!=independentNavigationRun)gearWalkRun=independentNavigationRun;}
            gearStatus="Navigator · walking to the "+(bell?"summoning bell":"glamour dresser");
            return false;
        }
        if(GearWalking){ReleaseGearWalk("Within reach of storage");return false;}
        TargetSystem.Instance()->InteractWithObject((FFXIVClientStructs.FFXIV.Client.Game.Object.GameObject*)obj.Address,false);gearInteractAt=now;return false;
    }
    private unsafe bool GearLoadCabinet()
    {
        var state=UIState.Instance();if(state==null)return false;
        if(state->Cabinet.IsCabinetLoaded()){
            if(gearLookupOwned){AgentCabinetWithdraw.Instance()->Hide();gearLookupOwned=false;}return true;
        }
        if(!gearLookupOwned){var a=AgentCabinetWithdraw.Instance();if(a==null)return false;if(a->IsAgentActive())throw new InvalidOperationException("Close the existing armoire window first.");a->Show();gearLookupOwned=true;}
        return false;
    }
    private unsafe ChestStack[] ReadGearArmoury()
    {
        var manager=InventoryManager.Instance();if(manager==null)return [];
        var result=new List<ChestStack>();
        foreach(var type in ArmoireContainers.Where(t=>(uint)t>3&&t!=InventoryType.EquippedItems)){
            var c=manager->GetInventoryContainer(type);if(c==null||!c->IsLoaded||c->Items==null)continue;
            for(var i=0;i<c->Size;i++){var s=c->Items[i];if(!s.IsSymbolic&&s.ItemId>0&&s.Quantity>0)result.Add(new((uint)type,i,s.ItemId%1000000,s.Quantity,(s.Flags&InventoryItem.ItemFlags.HighQuality)!=0,1));}
        }
        return result.ToArray();
    }
    private unsafe void ReadDresserItems(HashSet<uint> items)
    {
        var m=MirageManager.Instance();if(m==null||!m->PrismBoxLoaded)throw new InvalidOperationException("Dresser data unavailable.");
        items.Clear();
        for(var i=0;i<m->PrismBoxItemIds.Length;i++){
            var id=m->PrismBoxItemIds[i]%1000000;if(id==0)continue;
            if(armoireSets!.TryGetValue(id,out var set)){for(var j=0;j<set.Length;j++)if(set[j]>0&&m->IsSetSlotUnlocked((uint)i,j))items.Add(set[j]);}
            else items.Add(id);
        }
    }
    private void RefreshGearDresser()=>ReadDresserItems(gearKnownDresser);
    private unsafe bool GearInDresser(uint item)
    {
        var m=MirageManager.Instance();if(m==null||!m->PrismBoxLoaded)throw new InvalidOperationException("Dresser contents are unavailable.");
        for(var i=0;i<m->PrismBoxItemIds.Length;i++){
            var id=m->PrismBoxItemIds[i]%1000000;if(id==item)return true;
            if(armoireSets!.TryGetValue(id,out var pieces))for(var j=0;j<pieces.Length;j++)if(pieces[j]==item&&m->IsSetSlotUnlocked((uint)i,j))return true;
        }
        return false;
    }
    private unsafe GearStorageDestination GearDestination(uint item,bool dyed)
    {
        var state=UIState.Instance();if(state==null||!state->Cabinet.IsCabinetLoaded())throw new InvalidOperationException("Armoire contents are unavailable.");
        var eligible=armoireRows!.TryGetValue(item,out var row);
        return GearStoragePolicy.Destination(eligible,eligible&&state->Cabinet.IsItemInCabinet(row),gearKnownDresser.Contains(item),dyed,gearSkipDyed,ArmoireExclusions().Contains(item));
    }
    private unsafe bool GearSlotAllowed(InventoryItem item,InventoryType container)=>GearSlotRejection(item,container).Length==0;
    private unsafe string GearSlotRejection(InventoryItem item,InventoryType container)
    {
        if(OrganizerGearProtected(item.ItemId))return "Protected by a gear set";
        if(!gearSelection.Contains(item.ItemId%1000000))return "Not selected";
        if(ventureStorageSelection!=null && (!ventureStorageSelection.TryGetValue(item.ItemId,out var selected) ||
            selected.Bag!=(int)container || selected.Slot!=item.Slot || !VentureStorageMatch(selected)))
            return "Venture reward changed or is protected";
        if(item.IsSymbolic)return "Symbolic inventory entry";
        if(gearFromRetainers&&!GearCategoryMatches(item.ItemId%1000000,gearCategories))return "Excluded by category filter";
        if(((uint)container>=10000||!gearFromRetainers)&&gearKeep.GetValueOrDefault(item.ItemId%1000000) is >0 and var keep){
            var manager=InventoryManager.Instance();if(manager==null)return "Inventory data unavailable";var count=0;
            var types=(uint)container>=10000?Enumerable.Range(10000,7).Select(i=>(InventoryType)i):ArmoireContainers.Where(t=>t!=InventoryType.EquippedItems);
            foreach(var type in types){var c=manager->GetInventoryContainer(type);if(c==null||!c->IsLoaded||c->Items==null)return "Inventory data unavailable for Keep check";for(var i=0;i<c->Size;i++){var slot=c->Items[i];if(!slot.IsSymbolic&&slot.ItemId%1000000==item.ItemId%1000000&&RetainerRetrieval.AllowsQuality((slot.Flags&InventoryItem.ItemFlags.HighQuality)!=0,gearQuality))count+=slot.Quantity;}}
            if(count<=keep)return "Reserved by Keep amount";
        }
        var materia=false;for(var j=0;j<5;j++)materia|=item.Materia[j]!=0;
        var safety=GearStoragePolicy.CopyRejection(item.Quantity,container==InventoryType.EquippedItems,item.Stains[0],item.Stains[1],gearSkipDyed,materia,item.Condition);
        if(safety.Length>0)return safety;
        if(!RetainerRetrieval.AllowsQuality((item.Flags&InventoryItem.ItemFlags.HighQuality)!=0,gearQuality))return "Excluded by quality filter";
        if(gearTradeFilter!=0&&!RetrievalAllowsTradeFilter(item,gearTradeFilter))return "Excluded by tradability filter";
        return GearDestination(item.ItemId%1000000,item.Stains[0]!=0||item.Stains[1]!=0)==GearStorageDestination.Skip?"Already stored or excluded by storage options":"";
    }
    private unsafe ChestStack? GearFindCopy(uint item)
    {
        gearCopyRejection="Inventory data unavailable";
        var manager=InventoryManager.Instance();if(manager==null)return null;
        // Native armoire storage chooses by item ID. Never let it consume an
        // unselected duplicate, including an equipped or differently dyed copy.
        var held=ArmoireInventory(item).Held;
        if(held!=1){gearCopyRejection=held==0?"No copy found in bags / Armoury Chest":"Multiple copies found ("+held+"); duplicate protection";return null;}
        gearCopyRejection="Copy not found in loaded source containers";
        foreach(var type in ArmoireContainers){
            var c=manager->GetInventoryContainer(type);if(c==null||!c->IsLoaded||c->Items==null)continue;
            for(var i=0;i<c->Size;i++){var s=c->Items[i];if(s.ItemId%1000000!=item)continue;gearCopyRejection=GearSlotRejection(s,type);if(gearCopyRejection.Length==0)return new((uint)type,i,item,1,(s.Flags&InventoryItem.ItemFlags.HighQuality)!=0,1);}
        }
        return null;
    }
    private unsafe InventoryItem* GearLiveCopy(ChestStack copy)
    {
        var m=InventoryManager.Instance();if(m==null)return null;var c=m->GetInventoryContainer((InventoryType)copy.Container);
        if(c==null||!c->IsLoaded||c->Items==null||copy.Slot<0||copy.Slot>=c->Size)return null;
        var p=&c->Items[copy.Slot];
        return p->ItemId%1000000==copy.Item && ((p->Flags&InventoryItem.ItemFlags.HighQuality)!=0)==copy.Hq &&
            GearSlotAllowed(*p,(InventoryType)copy.Container)?p:null;
    }
    private unsafe void TickGearStorage(DateTimeOffset now)
    {
        if(gearOrigin.Length>0||armoireOrigin.Length>0)PumpMarketSources();
        if(!gearRouting&&gearPause?.RestorePending==true)gearPause.Release(now);
        if(!gearRouting||now<gearNext)return;gearNext=now.AddMilliseconds(250);
        try{
            RefreshGearSetProtection();
            if(!config.EnableRetriever||!Player.IsLoaded||Player.ContentId!=gearCharacter||Player.CurrentWorld.RowId!=gearWorld||Client.TerritoryType!=gearTerritory||Conditions[ConditionFlag.InCombat]||Conditions[ConditionFlag.BetweenAreas]||Conditions[ConditionFlag.BetweenAreas51]||HelperInCutscene()||followSession.Armed||sellerRun.Running||TraderRunning||organizeRunning||chestRunning||retainerGilRunning||armoireRunning||craftingWithdrawalPending)throw new InvalidOperationException("Character, location or active operation changed.");
            if(now>gearDeadline){
                if(!OrganizerStoragePolicy.ExtendWait(gearRechecks))throw new InvalidOperationException("Timed out at "+gearStatus+"; sent item actions were not repeated.");
                gearRechecks++;gearDeadline=now.AddSeconds(30);
                StorageTrace("gear","recheck",gearCopy?.Item??0,gearStatus);
            }
            if(gearPhase==0 && gearInteractAt==default && !gearLookupOwned && !GearWalking &&
                ventureStorageSelection!=null && ventureRun?.Wardrobe is {OwnsStorage:true} visit &&
                questMovementPause.Observe(now,!FollowStopTextEntryActive() && FollowMovementKeysHeld()))
            {
                // No item or interaction has been submitted. Let the route find
                // the dresser again from the player's chosen position.
                StopGearStorage("Rechecking the dresser after manual movement");
                visit.OwnsStorage=false;
                visit.Missing=default;
                return;
            }
            if(gearPhase is 0 or 2 or 4 && gearInteractAt==default && !gearLookupOwned &&
                questMovementPause.Observe(now,!FollowStopTextEntryActive() && FollowMovementKeysHeld()))
            {
                gearDeadline=now.AddSeconds(30);
                gearStatus="Gear storage paused · release movement to continue";
                return;
            }
            if(FollowMovementKeysHeld())throw new InvalidOperationException("Stopped by your movement input.");
            var inventory=InventoryManager.Instance();if(inventory==null)return;
            if(gearPhase!=3)foreach(var operation in inventory->PendingOperations)if(!operation.IsEmpty){gearStatus="Waiting for inventory operation · "+(gearCopy is {} waiting?SearchItemName(waiting.Item):"storage")+" · recheck "+gearRechecks+"/2";return;}
            var pause=gearPausePrepared?gearPause!.Check(now):gearPause!.Acquire(now);gearPausePrepared=true;if(pause.Error.Length>0)throw new InvalidOperationException(pause.Error);if(!pause.Ready){gearStatus="Waiting for AutoRetainer to pause";return;}
            if(gearPhase==0){if(!GearOpen(false,now)||!GearLoadCabinet())return;RefreshGearDresser();GearPhase(1,"Planning selected gear destinations");return;}
            if(gearPhase==1){
                if(gearRemaining.Count==0){
                    armoireCaptureNext=default;CaptureOrganizerDresser(now);
                    StopGearStorage("Finished");return;
                }
                var capacity=gearFromRetainers?GearStoragePolicy.BatchCapacity(ArmoireInventory(0).Free,gearReserve):20;
                if(capacity==0)throw new InvalidOperationException("No staging space beyond your reserved bag slots.");
                var batch=new List<uint>();
                var (used,total)=OrganizerStoragePolicy.DresserUsage(MirageManager.Instance()->PrismBoxItemIds);
                int dresserSlots=total-used;
                var prisms=InventoryManager.Instance()->GetInventoryItemCount(21800);
                while(gearRemaining.Count>0&&batch.Count<capacity){
                    var id=gearRemaining.Dequeue();var destination=GearDestination(id,false);
                    if(destination==GearStorageDestination.Skip||gearFromRetainers&&ArmoireInventory(id).Held>0){GearSkip(id,"Already stored or another copy is held");continue;}
                    // Reserve before withdrawing from retainers. For copies already
                    // held, check the actual dye and outfit after each receipt.
                    if(gearFromRetainers && (destination==GearStorageDestination.Dresser||!gearSkipDyed)){
                        var newSlot=!gearSkipDyed || GearNeedsDresserSlot(id);
                        if(prisms<1){GearSkip(id,"No glamour prism");continue;}
                        if(newSlot && dresserSlots<1){
                            // A pending piece may create a matching outfit. Check
                            // again once this batch actually reaches the dresser.
                            if(dresserSlots<total-used){gearRemaining.Enqueue(id);break;}
                            GearKeepFull(id);continue;
                        }
                        prisms--;if(newSlot) dresserSlots--;
                    }
                    batch.Add(id);
                }
                if(batch.Count==0)return;
                gearBatch=batch.ToArray();
                if(gearFromRetainers)GearPhase(2,"Going to retainer bell for this batch");
                else{foreach(var id in gearBatch)gearDeliveries.Enqueue(id);GearPhase(4,"Storing selected inventory gear");}return;
            }
            if(gearPhase==2){
                if(!GearOpen(true,now))return;
                retrievalPort.Character=gearCharacter;retrievalPort.World=gearWorld;retrievalPort.Quality=gearQuality;retrievalPort.TradeFilter=gearTradeFilter;retrievalPort.GearFilter=true;
                var retainers=ReadSellerRetainers().Select(r=>r.Id).ToArray();if(retainers.Length==0)return;
                retrievalRun.Start(retainers,gearBatch.Select(id=>new RetrievalEntry(id,SearchItemName(id),1)).ToArray(),false,now);
                GearPhase(3,"Withdrawing selected batch · dye and item filters checked live");return;
            }
            if(gearPhase==3){
                if(retrievalRun.Running){gearStatus=retrievalRun.Status;gearDeadline=now.AddSeconds(120);return;}
                retrievalPort.GearFilter=false;
                if(retrievalRun.Status.StartsWith("Stopped",StringComparison.Ordinal))throw new InvalidOperationException(retrievalRun.Status);
                foreach(var id in gearBatch){if(GearFindCopy(id)!=null)gearDeliveries.Enqueue(id);else GearSkip(id,gearCopyRejection);}
                GearPhase(4,"Delivering batch to glamour storage");return;
            }
            if(gearPhase==4){
                if(!GearOpen(false,now)||!GearLoadCabinet())return;
                if(gearDeliveries.Count==0){GearPhase(1,"Reusing free inventory space for the next batch");return;}
                gearContextSent=gearConfirmationSent=gearDresserCheckSent=false;
                gearOutfitResult=DresserOutfitResult.Individual;
                gearDresserDialogId=0;
                RefreshGearDresser();gearItem=gearDeliveries.Dequeue();gearCopy=GearFindCopy(gearItem);
                if(gearCopy==null){GearSkip(gearItem,gearCopyRejection);return;}
                var live=GearLiveCopy(gearCopy);if(live==null){GearSkip(gearItem,"Selected copy changed or became protected");gearCopy=null;return;}
                gearDestination=GearDestination(gearItem,live->Stains[0]!=0||live->Stains[1]!=0);
                if(gearDestination==GearStorageDestination.Armoire){
                    if(!UIState.Instance()->Cabinet.StoreCabinetItem(armoireRows![gearItem]))throw new InvalidOperationException("Game declined armoire storage; current item kept.");
                    GearPhase(6,"Waiting for armoire receipt");return;
                }
                if(gearDestination==GearStorageDestination.Skip){GearSkip(gearItem,"Destination already contains the item or protection applies");gearCopy=null;return;}
                var (used,total)=OrganizerStoragePolicy.DresserUsage(MirageManager.Instance()->PrismBoxItemIds);
                if(!GearStoragePolicy.DresserFits(total-used,live->Stains[0]!=0||live->Stains[1]!=0,
                    used==total && !GearNeedsDresserSlot(gearItem))){
                    GearKeepFull(gearItem);gearCopy=null;return;
                }
                if(InventoryManager.Instance()->GetInventoryItemCount(21800)<1){
                    GearSkip(gearItem,"No glamour prism · kept in place");gearCopy=null;return;
                }
                if(SellerAddon("ContextMenu")!=null||SellerAddon("SelectYesno")!=null)throw new InvalidOperationException("Close the existing item menu or confirmation.");
                gearOutfitResult=TryStoreGearOutfit(*live,gearCopy);
                if(gearOutfitResult==DresserOutfitResult.Submitted){GearPhase(6,"Waiting for dresser receipt");return;}
                if(gearOutfitResult==DresserOutfitResult.Declined){
                    // Let the inventory and dresser settle, then re-read both.
                    // Phase 5 cannot submit another outfit action.
                    GearPhase(5,"Outfit declined · checking individual storage");
                    gearNext=now.AddSeconds(1);
                    return;
                }
                // Individual gear is selected from the dresser's crystallize list,
                // not the generic inventory context menu.
                GearPhase(5,"Storing individual glamour");return;
            }
            if(gearPhase==5){
                // Selecting a crystallize row can change the main dresser state.
                // The owned confirmation below is authoritative after that selection.
                if(!ArmoireDresserReady()){
                    TraceGearDresserTransition();
                    if(!gearContextSent){gearStatus="Waiting for dresser item list to become ready";return;}
                }
                GearStoreIndividual();return;
            }
            if(gearPhase==6){
                // Receipt verification is read-only; closing or refreshing the main
                // addon does not invalidate an already submitted storage action.
                if(!ArmoireDresserReady())TraceGearDresserTransition();
                var mirage=MirageManager.Instance();var state=UIState.Instance();
                if(gearDestination==GearStorageDestination.Armoire?(state==null||!state->Cabinet.IsCabinetLoaded()):(mirage==null||!mirage->PrismBoxLoaded)){
                    gearStatus="Waiting for storage data to confirm the submitted item";return;
                }
                var present=gearDestination==GearStorageDestination.Armoire?UIState.Instance()->Cabinet.IsItemInCabinet(armoireRows![gearItem]):GearInDresser(gearItem);
                var held=ArmoireInventory(gearItem).Held;
                var receipt=$"item={gearItem}; held={held}; destinationPresent={present}; confirmationSent={gearConfirmationSent}";
                if(gearReceiptStatus!=receipt){gearReceiptStatus=receipt;StorageTrace("gear","receipt observation",gearItem,receipt);}
                if(!GearStoragePolicy.DeliveryConfirmed(held==0,present)){gearStatus="Waiting for "+gearDestination+" receipt · "+SearchItemName(gearItem)+" · recheck "+gearRechecks+"/2";return;}
                if(ventureStorageSelection?.GetValueOrDefault(gearItem) is {} stored &&
                    CurrentSharedCharacter() is {} owner && owner.ContentId==gearCharacter.ToString() &&
                    VS.Loot.TryGetValue(owner.Id,out var receipts) && VentureReceiptPolicy.Retire(receipts,stored))
                {ventureDirty=true;previewRefresh=0;}
                if(gearOutfitResult==DresserOutfitResult.Declined && gearConfirmationSent)gearIndividualFallbacks++;
                StorageTrace("gear","confirmed",gearItem,gearDestination.ToString());gearKnownDresser.Add(gearItem);gearStored++;gearCopy=null;GearPhase(4,$"{gearStored} stored · delivering batch");
            }
        }catch(Exception e){StopGearStorage("Stopped: "+e.Message);Log.Warning(e,"Gear storage route stopped");}
    }
    private unsafe void TraceGearDresserTransition()
    {
        if(gearDresserTransitionObserved)return;gearDresserTransitionObserved=true;
        var agent=AgentMiragePrismPrismBox.Instance();var mirage=MirageManager.Instance();
        var confirm=GearDresserConfirmation();var list=SellerAddon("MiragePrismPrismBoxCrystallize");
        StorageTrace("gear","dresser transition",gearItem,
            $"phase={gearPhase}; rowSelected={gearContextSent}; confirmationSent={gearConfirmationSent}; active={agent!=null&&agent->IsAgentActive()}; dataLoaded={agent!=null&&agent->IsDataLoaded}; boxLoaded={mirage!=null&&mirage->PrismBoxLoaded}; list={list!=null}; confirmation={confirm!=null}; ownedConfirmation={agent!=null&&confirm!=null&&agent->ContextAddonId==confirm->Id}");
    }
    private unsafe bool GearNeedsDresserSlot(uint item)
    {
        var m=MirageManager.Instance();if(m==null||!m->PrismBoxLoaded)return true;
        var sets=armoireSets!.Where(kv=>kv.Value.Contains(item)).Select(kv=>kv.Key).ToHashSet();
        foreach(var id in m->PrismBoxItemIds)if(sets.Contains(id%1000000))return false;
        return true;
    }
    private unsafe DresserOutfitResult TryStoreGearOutfit(InventoryItem item,ChestStack copy)
    {
        if(item.Stains[0]!=0||item.Stains[1]!=0)return DresserOutfitResult.Individual;
        var sets=armoireSets!.Where(kv=>kv.Value.Contains(copy.Item)).OrderBy(kv=>kv.Key).ToArray();
        if(sets.Length==0)return DresserOutfitResult.Individual;
        var m=MirageManager.Instance();var set=sets[0].Key;int existing=-1;
        for(var i=0;i<m->PrismBoxItemIds.Length;i++)if(sets.Any(s=>s.Key==m->PrismBoxItemIds[i]%1000000)){existing=i;set=m->PrismBoxItemIds[i]%1000000;break;}
        if(existing<0&&!m->PrismBoxItemIds.Contains(0u))return DresserOutfitResult.Individual;
        InventoryType* containers=stackalloc InventoryType[11];ushort* slots=stackalloc ushort[11];for(var i=0;i<11;i++){containers[i]=InventoryType.Invalid;slots[i]=0;}
        containers[0]=(InventoryType)copy.Container;slots[0]=(ushort)copy.Slot;
        var sent=existing>=0?m->StoreExistingOutfit((uint)existing,containers,slots):m->StoreNewOutfit(set,containers,slots);
        if(sent)return DresserOutfitResult.Submitted;
        StorageTrace("gear","outfit declined",copy.Item,
            $"set={set} · existing slot={existing} · HQ={copy.Hq} · container={copy.Container} · slot={copy.Slot}");
        return DresserOutfitResult.Declined;
    }
    private unsafe bool GearIndividualReady(ChestStack copy)
    {
        if(SellerAddon("ContextMenu")!=null || SellerAddon("SelectYesno")!=null)
            throw new InvalidOperationException("Close the existing item menu or confirmation.");
        RefreshGearDresser();
        var held=ArmoireInventory(copy.Item).Held;
        var live=GearLiveCopy(copy);
        var same=live!=null && GearDestination(copy.Item,live->Stains[0]!=0||live->Stains[1]!=0)==GearStorageDestination.Dresser &&
            (gearOutfitResult!=DresserOutfitResult.Declined || live->Stains[0]==0 && live->Stains[1]==0);
        var (used,total)=OrganizerStoragePolicy.DresserUsage(MirageManager.Instance()->PrismBoxItemIds);
        var prisms=InventoryManager.Instance()->GetInventoryItemCount(21800);
        var step=GearDresserSelection.Individual(gearOutfitResult,gearKnownDresser.Contains(copy.Item),held,same,total-used,prisms);
        switch(step){
            case DresserNextStep.Select:return true;
            case DresserNextStep.Receipt:GearPhase(6,"Checking dresser receipt");return false;
            case DresserNextStep.Full:GearKeepFull(copy.Item);break;
            case DresserNextStep.NoPrism:GearSkip(copy.Item,"No glamour prism for individual storage");break;
            default:GearSkip(copy.Item,"Copy changed, protected, duplicated or already stored");break;
        }
        gearCopy=null;
        GearPhase(4,"Continuing with the next selected piece");
        return false;
    }
    private unsafe void GearStoreIndividual()
    {
        if(gearCopy is not {} copy)throw new InvalidOperationException("Missing selected gear copy.");
        if(!gearContextSent){
            if(!GearIndividualReady(copy))return;
            var owner=AgentMiragePrismPrismBox.Instance();
            var list=SellerAddon("MiragePrismPrismBoxCrystallize");
            if(owner==null||owner->Data==null||list==null||owner->CrystalizeAddonId!=list->Id)
                throw new InvalidOperationException("Open the dresser's item-storage list, then retry Store selected gear.");
            var data=owner->Data;
            if(data->IsPopulatingList||!data->IsPopulatingComplete)return;
            var controls=(AddonMiragePrismPrismBoxCrystallize*)list;
            if(controls->CategoryDropDown==null)throw new InvalidOperationException("Dresser category controls unavailable; item kept.");
            var category=controls->CategoryDropDown->GetSelectedItemIndex();
            if(category<0||category>=controls->CategoryLabels.Length)return;
            if(gearDresserPreviousCategory>=0){
                var elapsed=DateTimeOffset.UtcNow-gearDresserCategoryChangedAt;
                if(category==gearDresserPreviousCategory){
                    if(elapsed>TimeSpan.FromSeconds(5))throw new InvalidOperationException("Dresser category did not change; item kept.");
                    return;
                }
                // Let the native category change rebuild the list before reading rows.
                if(elapsed<TimeSpan.FromMilliseconds(750))return;
                gearDresserPreviousCategory=-1;
            }
            var count=Math.Min((int)data->CrystallizeItemCount,data->CrystallizeItems.Length);
            var found=-1;
            for(var i=0;i<count;i++){
                var row=data->CrystallizeItems[i];
                if(GearDresserSelection.Matches(copy.Container,copy.Slot,copy.Item,(uint)row.Inventory,row.Slot,row.ItemId)){found=i;break;}
            }
            if(found<0){
                var newCategory=gearDresserCategoriesChecked.Add(category);
                if(newCategory&&gearDresserCategoriesChecked.Count<controls->CategoryLabels.Length){
                    var button=controls->CategoryNextButton;
                    if(button==null||!button->IsEnabled||!GearDresserCategoryClick(button))
                        throw new InvalidOperationException("Cannot change dresser category; item kept.");
                    gearDresserPreviousCategory=category;gearDresserCategoryChangedAt=DateTimeOffset.UtcNow;
                    gearStatus="Checking dresser categories · "+SearchItemName(copy.Item);
                    StorageTrace("gear","dresser category",copy.Item,$"from={category}; checked={gearDresserCategoriesChecked.Count}; rows={count}; container={copy.Container}; slot={copy.Slot}");
                    return;
                }
                GearSkip(copy.Item,"Not offered after checking all dresser source categories; check the game's list filters");
                gearCopy=null;GearPhase(4,"Continuing after dresser category search");return;
            }
            // The agent's normal-item selection event is UInt(14, candidate, 0).
            // Callback 0 on the list closes the dresser; it is not row selection.
            // Reference: SpringCleaning NativeUi.OpenDresserStorage (95f5b9bd).
            var values=stackalloc AtkValue[3];
            values[0]=new AtkValue{Type=AtkValueType.UInt,UInt=14};
            values[1]=new AtkValue{Type=AtkValueType.UInt,UInt=(uint)found};
            values[2]=new AtkValue{Type=AtkValueType.UInt,UInt=0};
            AtkValue result=default;
            owner->ReceiveEvent(&result,values,3,0);
            gearContextSent=true;gearDresserSelectionAt=DateTimeOffset.UtcNow;
            gearStatus="Waiting for dresser item confirmation · "+SearchItemName(copy.Item);
            StorageTrace("gear","dresser selection",copy.Item,$"candidate={found}; container={copy.Container}; slot={copy.Slot}; agent event=14");return;
        }
        var present=GearInDresser(gearItem);
        var held=ArmoireInventory(gearItem).Held;
        if(present&&held==0){GearPhase(6,"Checking dresser receipt");return;}
        var confirm=GearDresserConfirmation();
        if(gearConfirmationSent)return;
        if(gearDresserDialogId!=0 && (confirm==null || confirm->Id!=gearDresserDialogId))
            throw new InvalidOperationException("Dresser confirmation closed or changed before Companion sent Yes.");
        if(DateTimeOffset.UtcNow-gearDresserSelectionAt>TimeSpan.FromSeconds(8))
            throw new InvalidOperationException(confirm==null?"The dresser did not open its item confirmation.":
                "Dresser confirmation did not become ready for "+SearchItemName(copy.Item)+". No Yes was sent.");
        if(confirm==null)return;
        if(confirm->NameString!="SelectYesno")throw new InvalidOperationException("Unsupported dresser confirmation: "+confirm->NameString+".");
        var dresser=AgentMiragePrismPrismBox.Instance();
        if(dresser==null||dresser->Data==null||dresser->ContextAddonId!=confirm->Id)
            throw new InvalidOperationException("The confirmation is not owned by the selected dresser operation.");
        var selected=dresser->Data->CrystallizeSelectedItem;
        var name=SearchItemName(copy.Item);
        // The item displayed by this SelectYesno is described by its source
        // container, name and slot. Re-read both the agent and the live copy
        // on every tick, including the tick after acknowledging the warning.
        if(!GearDresserSelection.Matches(copy.Container,copy.Slot,copy.Item,(uint)selected.Inventory,selected.Slot,selected.ItemId) ||
            !GearDresserSelection.PromptCopy(copy.Container,copy.Slot,name,DresserNumber(confirm,14),DresserNumber(confirm,18),TravelValueText(confirm,15),copy.Hq) ||
            present || held!=1 || GearLiveCopy(copy)==null)
            throw new InvalidOperationException("Dresser confirmation does not match one eligible selected copy.");
        if(!MirageManager.Instance()->PrismBoxItemIds.Contains(0u) || InventoryManager.Instance()->GetInventoryItemCount(21800)<1)
            throw new InvalidOperationException("Dresser space or prism count changed. No confirmation sent.");
        gearDresserDialogId=confirm->Id;
        var dialog=(AddonSelectYesno*)confirm;
        var check=(AtkComponentButton*)dialog->ConfirmCheckBox;
        var label=TravelValueText(confirm,8).Trim();
        var state=!DresserControlVisible(check)?DresserCheck.Hidden:check->IsChecked?DresserCheck.Checked:
            check->IsEnabled?DresserCheck.Unchecked:DresserCheck.Disabled;
        var prompt=dialog->PromptText==null?"":TravelMenuText(dialog->PromptText->NodeText.StringPtr)??"";
        bool enabled=DresserControlVisible(dialog->YesButton) && dialog->YesButton->IsEnabled;
        var action=GearDresserSelection.Next(label,prompt,state,gearDresserCheckSent,enabled);
        if(action==DresserPromptAction.Reject)
            throw new InvalidOperationException("Unrecognized dresser warning. No confirmation sent.");
        if(action==DresserPromptAction.Check){
            var click=KeyboundButtonEvent(check);
            if(click==null){gearStatus="Waiting for Store as Glamour control · "+name;return;}
            gearDresserCheckSent=true;
            check->SetChecked(true);
            SendKeyboundButtonEvent(confirm,click);
            gearStatus="Waiting for Store as Glamour acknowledgement · "+name;
            StorageTrace("gear","dresser checkbox",copy.Item,$"Store as Glamour · container={copy.Container}, slot={copy.Slot}");
            return;
        }
        if(action!=DresserPromptAction.Confirm || !NativeEventButton(confirm,dialog->YesButton)){
            gearStatus="Waiting for dresser confirmation · "+name;return;
        }
        gearConfirmationSent=true;
        StorageTrace("gear","dresser confirmation",copy.Item,"SelectYesno: dispatched registered Yes button event; selected copy verified");
        GearPhase(6,"Waiting for individual dresser receipt");
    }
    private static unsafe long DresserNumber(AtkUnitBase* dialog,int index)
    {
        if(dialog->AtkValues==null || index<0 || index>=dialog->AtkValuesCount)return -1;
        var value=dialog->AtkValues[index];
        return value.Type switch {AtkValueType.Int=>value.Int,AtkValueType.UInt=>value.UInt,_=>-1};
    }
    private static unsafe bool DresserControlVisible(AtkComponentButton* button)
    {
        if(button==null || button->OwnerNode==null)return false;
        int depth=0;
        for(var node=(AtkResNode*)button->OwnerNode;node!=null;node=node->ParentNode)
            if(++depth>64 || !node->IsVisible() || node->Alpha_2==0)return false;
        return true;
    }
    private static unsafe bool GearDresserCategoryClick(AtkComponentButton* button)
    {
        // Dispatch the native next-category button's registered event, avoiding guessed callback IDs.
        var owner=button->AtkComponentBase.OwnerNode;
        var ownerNode=owner==null?null:&owner->AtkResNode;
        var componentNode=button->AtkComponentBase.AtkResNode;
        var node=ownerNode!=null&&ownerNode->IsEventRegistered(AtkEventType.ButtonClick)?ownerNode:
            componentNode!=null&&componentNode->IsEventRegistered(AtkEventType.ButtonClick)?componentNode:null;
        if(node==null)return false;
        AtkEventDispatcher.Event click=default;click.State.EventType=AtkEventType.ButtonClick;
        node->DispatchEvent(&click);return true;
    }
    private static unsafe AtkUnitBase* GearDresserConfirmation()
    {
        var agent=AgentMiragePrismPrismBox.Instance();var stage=AtkStage.Instance();
        if(agent==null||stage==null||stage->RaptureAtkUnitManager==null||agent->ContextAddonId is 0 or > ushort.MaxValue)return null;
        var addon=stage->RaptureAtkUnitManager->AtkUnitManager.GetAddonById((ushort)agent->ContextAddonId);
        // The dresser uses its own glamour confirmation, not necessarily SelectYesno.
        return addon!=null&&addon->IsVisible&&addon->IsReady?addon:null;
    }
}

