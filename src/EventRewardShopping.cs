using System.Numerics;
using System.Text.Json;
using Dalamud.Bindings.ImGui;
using Dalamud.Game.ClientState.Conditions;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.Game.Control;
using FFXIVClientStructs.FFXIV.Client.Game.UI;
using FFXIVClientStructs.FFXIV.Client.UI.Agent;
using FFXIVClientStructs.FFXIV.Component.GUI;
using Lumina.Excel.Sheets;

namespace EquinoxCompanion;

public sealed partial class Plugin
{
    private const uint MetianCoffer=41559;
    private static readonly uint[] MetianAttire=[41555,41556,41557,41558];
    private sealed record EventOffer(string Event,uint Item,uint Npc,uint Territory,float X,float Y,float Z,uint Currency,int Cost,uint Quest,string Menu);
    private sealed class RewardRun(string key,ulong character,uint world,EventOffer[] offers,bool use)
    {
        public readonly string Key=key;
        public readonly ulong Character=character;
        public readonly uint World=world;
        public readonly Queue<EventOffer> Offers=new(offers);
        public readonly Queue<uint> UseItems=new();
        public readonly Queue<(uint Item,uint Quest)> Grants=new();
        public readonly bool Use=use;
        public uint Gate,Teleport,Index,PendingUse;
        public ulong Vendor;
        public uint ApproachNpc;
        public DateTimeOffset OpenAttempt;
        public bool CounterTried,CheckMetianCoffer;
        public int CofferBefore;
        public Vector3? LastVendorPosition;
        public string Shop="",Menu="";
        public bool Selected,Confirmed,Closing,Walking;
        public int Held,UsedBefore;
        public long Wallet;
        public DateTimeOffset Next,Deadline=DateTimeOffset.UtcNow.AddMinutes(5);
    }
    private RewardRun? rewardRun;
    private string rewardNotice="",rewardFilter="";
    private readonly Lazy<ILookup<string,EventOffer>> eventOffers=new(()=>{
        using var stream=typeof(Plugin).Assembly.GetManifestResourceStream("Equinox.event-vendors.json")
            ??throw new InvalidOperationException("Missing event vendor catalogue.");
        return (JsonSerializer.Deserialize<EventOffer[]>(stream)??[]).ToLookup(o=>o.Event);
    });

    private unsafe void DrawEventWishlist(string key,string title,IEnumerable<EventQuestReward>? grants=null,bool active=true)
    {
        ImGui.PushID(key);
        if(ImGui.TreeNode("Reward wishlist")){
            if(!Player.IsLoaded)ImGui.TextDisabled("Log in to see this character’s wishlist.");
            else{
                var identity=Player.ContentId+"/"+key;
                var selected=config.EventRewardWishes.GetValueOrDefault(identity)??[];
                var offers=eventOffers.Value[key].ToArray();
                var rewards=(grants??[]).Select(r=>r.ItemId).Concat(offers.Select(o=>o.Item)).Concat(key=="infernal"?new[]{MetianCoffer}:Array.Empty<uint>()).Distinct().ToArray();
                uint[] PairedWishes(){
                    var character=config.SharedRoster?.People.SelectMany(p=>p.Characters).FirstOrDefault(c=>c.ContentId==Player.ContentId.ToString());
                    var known=rewards.ToHashSet();
                    var wishes=adventureBoards.SelectMany(b=>b.Stops).SelectMany(s=>s.Tasks)
                        .Where(t=>!t.Done && t.Rule is {Kind:"reward",ItemId:>0} rule && rule.Cid==character?.Id &&
                            t.Label.StartsWith(title+" · ",StringComparison.OrdinalIgnoreCase) && known.Contains(rule.ItemId))
                        .Select(t=>t.Rule!.ItemId).Distinct().ToArray();
                    return wishes;
                }
                if(rewardRun?.Key==key){
                    if(ImGui.SmallButton("Stop reward run"))EndRewardRun("Stopped.");
                }else{
                    ImGui.BeginDisabled(!active||rewards.Length==0||rewardRun!=null);
                    bool buy=ImGui.SmallButton("Buy missing");
                    ImGui.SameLine();bool use=ImGui.SmallButton("Buy & use");
                    if(buy||use){
                        var wanted=(grants??[]).Select(r=>r.ItemId).ToHashSet();
                        if(key=="infernal")wanted.Add(MetianCoffer);
                        wanted.UnionWith(PairedWishes());
                        wanted.UnionWith(selected);
                        foreach(var id in offers.Select(o=>o.Item).Distinct()){
                            var action=DataManager.GetExcelSheet<Item>().GetRowOrDefault(id)?.ItemAction;
                            if(action is {} reference&&reference.RowId!=0&&IsEventUnlockAction(reference.Value.Action.RowId))wanted.Add(id);
                        }
                        foreach(var entry in (collectionGroups??catalogueBase??[]).SelectMany(g=>g))
                            if(entry.Category is "framerkit" or "ornament"&&rewards.Contains(entry.ItemId))wanted.Add(entry.ItemId);
                        wanted.IntersectWith(rewards);
                        if(wanted.Count>0)StartRewardRun(key,wanted,offers,use);
                        else rewardNotice="No collectible rewards or saved wishes for this event.";
                    }
                    ImGui.EndDisabled();
                }
                if(rewardNotice.Length>0)ImGui.TextWrapped(rewardNotice);
                if(ImGui.TreeNode("Customize wishlist")){
                    if(rewards.Length==0)ImGui.TextDisabled("Reward sources have not been identified for this event.");
                    if(rewards.Length>25)ImGui.InputTextWithHint("##filter","Filter rewards",ref rewardFilter,80);
                    var visible=rewards.Where(i=>rewardFilter.Length==0||rewards.Length<=25||ExchangeItemName(i).Contains(rewardFilter,StringComparison.OrdinalIgnoreCase)).ToArray();
                    if(visible.Length>12)ImGui.BeginChild("reward rows",new Vector2(0,220),false);
                    var clip=ImGui.ImGuiListClipper();
                    clip.Begin(visible.Length);
                    while(clip.Step())for(int i=clip.DisplayStart;i<clip.DisplayEnd;i++){
                        var item=visible[i];
                        var wanted=selected.Contains(item);
                        var label=ExchangeItemName(item)+(RewardState(item).State==1?" · learned":KeyboundBagCount(item)>0?" · in bags":"");
                        if(ImGui.Checkbox(label+"###reward"+item,ref wanted)){
                            if(wanted)selected.Add(item);else selected.Remove(item);
                            config.EventRewardWishes[identity]=selected;SaveConfiguration();
                        }
                        if(ImGui.IsItemHovered()){
                            var offer=offers.FirstOrDefault(o=>o.Item==item);
                            ImGui.SetTooltip(offer==null?"Quest reward":$"{offer.Cost:N0} {ExchangeItemName(offer.Currency)} · {DataManager.GetExcelSheet<ENpcResident>().GetRowOrDefault(offer.Npc)?.Singular}");
                        }
                    }
                    clip.End();clip.Destroy();
                    if(visible.Length>12)ImGui.EndChild();
                    ImGui.BeginDisabled(!active||selected.Count==0||rewardRun!=null);
                    if(ImGui.SmallButton("Buy & use selected only"))StartRewardRun(key,selected,offers,true);
                    ImGui.EndDisabled();
                    ImGui.TreePop();
                }
            }
            ImGui.TreePop();
        }
        ImGui.PopID();
    }
    private static bool IsEventUnlockAction(uint action)=>action is 3357 or 1322 or 853 or 1013 or 2633 or 25183;
    private void StartRewardRun(string key,HashSet<uint> selected,EventOffer[] offers,bool use)
    {
        if(!Player.IsLoaded||rewardRun!=null||QuestToolsOtherOperation()||questChainActive||independentQuestId!=0||nativeEventActive||eventAccountActive||purchasePending!=null||helperExchangePending!=null){
            rewardNotice="Finish the current operation before shopping.";return;
        }
        var items=offers.Where(o=>selected.Contains(o.Item)).OrderBy(o=>o.Territory==Client.TerritoryType?0:1).ThenBy(o=>o.Npc).ThenBy(o=>o.Menu).ToArray();
        var run=new RewardRun(key,Player.ContentId,Player.CurrentWorld.RowId,items,use){CheckMetianCoffer=use&&key=="infernal"&&selected.Contains(MetianCoffer)};
        foreach(var item in selected.Except(items.Select(o=>o.Item))){
            var quest=festivalQuestGroups.SelectMany(g=>g).FirstOrDefault(q=>
                (key=="infernal"?IsInfernalQuest(q.Id):key=="festival-"+q.FestivalId)&&q.Rewards.Any(r=>r.ItemId==item));
            if(quest!=null)run.Grants.Enqueue((item,QuestToolsPolicy.ShortId(quest.Id)));
        }
        if(use)foreach(var item in selected.Order())if(item!=MetianCoffer)run.UseItems.Enqueue(item);
        rewardRun=run;rewardNotice="Checking selected rewards";StopIndependentWalk(resetFailure:true);
    }
    private void EndRewardRun(string reason){
        var run=rewardRun;if(run==null)return;
        rewardRun=null;
        if(run.Gate!=0&&independentQuestId==run.Gate)StopIndependentQuest(reason);
        if(run.Walking)StopIndependentWalk();
        if(run.Key=="keybound")CancelEventAccountMovement();
        rewardNotice=reason;RequestCelebrationCheck("Event reward run ended");
    }
    private unsafe long RewardBalance(uint currency){
        var wallet=CurrencyManager.Instance();
        if(wallet!=null&&wallet->HasItem(currency))return wallet->GetItemCount(currency);
        var inv=InventoryManager.Instance();return inv==null?-1:inv->GetInventoryItemCount(currency);
    }
    private unsafe (uint Action,int State) RewardState(uint id){
        var row=DataManager.GetExcelSheet<Item>().GetRowOrDefault(id);
        if(row is not {} item || item.ItemAction.RowId==0)return (0,0);
        var action=item.ItemAction.Value;
        if(action.Action.RowId==3357){
            var ui=UIState.Instance();var card=action.Data[0];
            return (3357,ui==null||!ui->PlayerState.IsLoaded||card==0?3:ui->IsTripleTriadCardUnlocked((ushort)card)?1:2);
        }
        return (action.Action.RowId,KeyboundUnlockState(id));
    }
    private bool RewardQuestReady(RewardRun run,uint id){
        if(id==0||QuestManager.IsQuestComplete(id))return true;
        var visited=new HashSet<uint>();
        while(visited.Add(id) && DataManager.GetExcelSheet<Quest>().GetRowOrDefault(65536+id) is {} row){
            var previous=row.PreviousQuest.Where(q=>q.RowId!=0).Select(q=>QuestToolsPolicy.ShortId(q.RowId)).Distinct().ToArray();
            if(previous.Length!=1||QuestManager.IsQuestComplete(previous[0]))break;
            id=previous[0];
        }
        if(run.Gate==id){
            if(independentQuestId!=id)throw new InvalidOperationException(questToolsStatus);
            rewardNotice=questToolsStatus;return false;
        }
        if(!StartIndependentQuest(id))throw new InvalidOperationException(questToolsStatus);
        run.Gate=id;rewardNotice="Completing "+QuestTitle(id);return false;
    }
    private unsafe bool ReachRewardVendor(RewardRun run,EventOffer offer,DateTimeOffset now){
        if(run.Vendor==0 && run.Teleport==0 && !WorkflowTravelActive() && PurchaseShop().Length==0 &&
            WorkflowWait(now) is {} vendorWait){rewardNotice=vendorWait;return false;}
        if(Client.TerritoryType!=offer.Territory){
            rewardNotice="Travelling for "+ExchangeItemName(offer.Item);
            if(run.Teleport!=0)return false;
            var telepo=Telepo.Instance();if(telepo==null)return false;
            telepo->UpdateAetheryteList();
            var sheet=DataManager.GetExcelSheet<Aetheryte>();
            foreach(var t in telepo->TeleportList){
                if(sheet.GetRowOrDefault(t.AetheryteId)?.Territory.RowId!=offer.Territory)continue;
                if(!telepo->Teleport(t.AetheryteId,t.SubIndex))throw new InvalidOperationException("Teleport was refused.");
                run.Teleport=t.AetheryteId;return false;
            }
            throw new InvalidOperationException("No unlocked teleport to the reward vendor’s territory.");
        }
        run.Teleport=0;
        var npc=Objects.FirstOrDefault(o=>o.BaseId==offer.Npc&&o.IsTargetable);
        if(run.ApproachNpc!=offer.Npc){
            run.ApproachNpc=offer.Npc;run.LastVendorPosition=null;run.CounterTried=false;run.OpenAttempt=default;
        }
        if(run.Vendor!=0){
            if(Targets.Target?.GameObjectId!=run.Vendor||Targets.Target.BaseId!=offer.Npc)throw new InvalidOperationException("Vendor target changed.");
            if(run.OpenAttempt==default)return true;
            if(PurchaseShop().Length>0||QuestConversationVisible()){run.OpenAttempt=default;return true;}
            if(now-run.OpenAttempt<TimeSpan.FromSeconds(3))return false;
            run.OpenAttempt=default;run.Vendor=0;
            if(!run.CounterTried)throw new InvalidOperationException("The vendor did not open the shop.");
        }
        rewardNotice="Walking to "+(DataManager.GetExcelSheet<ENpcResident>().GetRowOrDefault(offer.Npc)?.Singular.ToString()??"reward vendor");
        run.Walking=true;
        if(npc!=null)run.LastVendorPosition=npc.Position;
        var destination=run.LastVendorPosition??new Vector3(offer.X,offer.Y,offer.Z);
        bool atCounter=!run.CounterTried&&npc!=null&&Objects.LocalPlayer is {} player&&
            CollisionRouteSearch.Horizontal(player.Position,npc.Position)<=6&&MathF.Abs(player.Position.Y-npc.Position.Y)<=2.5f;
        if(!atCounter&&(!IndependentWalk(destination,2.5f,now,interactionTarget:npc,useInteractionRegion:npc!=null)||npc==null))return false;
        if(npc==null)return false;
        if(PurchaseShop().Length>0||QuestConversationVisible())throw new InvalidOperationException("Close the existing vendor interaction first.");
        var system=TargetSystem.Instance();if(system==null)return false;
        StopIndependentWalk("At the reward counter");run.Walking=false;Targets.Target=npc;
        run.CounterTried=atCounter;run.OpenAttempt=now;
        run.Vendor=npc.GameObjectId;run.Menu=offer.Menu;
        system->InteractWithObject((FFXIVClientStructs.FFXIV.Client.Game.Object.GameObject*)npc.Address,true);
        run.Next=now.AddSeconds(1);return false;
    }
    private unsafe bool CloseRewardShop(RewardRun run){
        var shop=PurchaseShop();
        if(shop.Length>0){
            if(run.Vendor==0||Targets.Target?.GameObjectId!=run.Vendor)throw new InvalidOperationException("Close the unrelated shop before continuing.");
            if(!run.Closing){var addon=KeyboundAddon(shop);if(addon!=null)run.Closing=addon->Close(true);}
            return false;
        }
        if(Conditions[ConditionFlag.OccupiedInEvent]||QuestConversationVisible())return false;
        run.Closing=false;run.Vendor=0;run.Shop="";run.CounterTried=false;run.OpenAttempt=default;return true;
    }
    private unsafe void UpdateEventRewards(DateTimeOffset now){
        if(rewardRun is not {} run||now<run.Next)return;
        run.Next=now.AddMilliseconds(400);
        try{
            if(!Player.IsLoaded && Conditions[ConditionFlag.BetweenAreas])return;
            if(!Player.IsLoaded||Player.ContentId!=run.Character||Player.CurrentWorld.RowId!=run.World||(Conditions[ConditionFlag.InCombat]&&run.Gate==0)||QuestToolsOtherOperation()||eventAccountActive||nativeEventActive||questChainActive||purchasePending!=null||helperExchangePending!=null||(independentQuestId!=0&&independentQuestId!=run.Gate))
                throw new InvalidOperationException("Character, world or active operation changed.");
            if(run.Gate!=0&&QuestManager.IsQuestComplete(run.Gate)){run.Gate=0;run.Deadline=now.AddMinutes(5);}
            if(run.Gate!=0&&independentQuestId==run.Gate){rewardNotice=questToolsStatus;return;}
            if(now>run.Deadline)throw new InvalidOperationException("Timed out · "+rewardNotice);
            if(Conditions[ConditionFlag.BetweenAreas]||Conditions[ConditionFlag.BetweenAreas51]||Conditions[ConditionFlag.Casting])return;
            if(run.Key=="keybound"){
                if(!EventAccountSquare(now)){rewardNotice=eventAccountStatus;return;}
                var trader=Objects.FirstOrDefault(KeyboundIsTrader);
                if(trader==null){rewardNotice="Waiting for the MGC trader";return;}
                if(!IndependentWalk(trader.Position,InteractionLimit(trader),now,allowFlight:false,interactionTarget:trader,useInteractionRegion:true)){rewardNotice=independentWalkStatus;return;}
                rewardRun=null;StartKeyboundBuying(true,"event-rewards");rewardNotice=keyboundBuyStatus;return;
            }
            if(run.CheckMetianCoffer&&(run.CofferBefore>0||run.Grants.Count==0||KeyboundBagCount(MetianCoffer)>0)&&OpenMetianCoffer(run,now))return;
            if(run.Grants.TryPeek(out var grant)){
                if(KeyboundBagCount(grant.Item)>0||RewardState(grant.Item).State==1||QuestManager.IsQuestComplete(grant.Quest)){run.Grants.Dequeue();return;}
                var quest=IsInfernalQuest(grant.Quest)?NextInfernalQuest():grant.Quest;
                RewardQuestReady(run,quest);return;
            }
            if(run.Offers.TryPeek(out var offer)){UpdateEventPurchase(run,offer,now);return;}
            if(!CloseRewardShop(run))return;
            if(run.Use && run.UseItems.TryPeek(out var item)){UseEventReward(run,item,now);return;}
            EndRewardRun("Finished checking this character’s selected rewards.");
        }catch(Exception e){EndRewardRun(e.Message);}
    }
    private unsafe void UpdateEventPurchase(RewardRun run,EventOffer offer,DateTimeOffset now){
        // Check stock and currency before setting out and again at the counter.
        if(run.Walking&&!ReachRewardVendor(run,offer,now))return;
        string receipt=run.Character+"/"+offer.Item;
        var held=KeyboundBagCount(offer.Item);
        var balance=RewardBalance(offer.Currency);
        var state=RewardState(offer.Item);
        if(run.Selected){
            if(held>run.Held && balance==run.Wallet-offer.Cost){
                config.EventRewardReceipts.Add(receipt);SaveConfiguration();
                run.Selected=run.Confirmed=false;run.Offers.Dequeue();run.Deadline=now.AddMinutes(5);RequestStorageRefresh();return;
            }
            if(run.Confirmed||held!=run.Held||balance!=run.Wallet)return;
        }else{
            var character=config.SharedRoster?.People.SelectMany(p=>p.Characters).FirstOrDefault(c=>c.ContentId==run.Character.ToString());
            var stored=character!=null && (config.SharedRoster?.ItemLocations??[]).Any(l=>l.OwnerId==character.Id &&
                (l.Key.StartsWith("retainer:")||l.Key is "armoire" or "dresser") && l.Items.Contains(offer.Item));
            if(stored||held>0||ArmoireInventory(offer.Item).Held>0||state.State==1||config.EventRewardReceipts.Contains(receipt)){
                run.Offers.Dequeue();return;
            }

            uint gate=state.Action==3357&&!QuestManager.IsQuestComplete(434)?434u:state.Action==3357&&!QuestManager.IsQuestComplete(437)?437u:offer.Quest;
            if(gate==4798)gate=NextInfernalQuest();
            if((gate!=0&&!QuestManager.IsQuestComplete(gate)||run.Vendor!=0&&(Targets.Target?.BaseId!=offer.Npc||run.Menu!=offer.Menu))&&!CloseRewardShop(run))return;
            if(!RewardQuestReady(run,gate))return;
            if(state.State==3 && IsEventUnlockAction(state.Action)){rewardNotice="Waiting for ownership · "+ExchangeItemName(offer.Item);return;}
            if(balance<offer.Cost)throw new InvalidOperationException($"Need {offer.Cost:N0} {ExchangeItemName(offer.Currency)} for {ExchangeItemName(offer.Item)}.");
            if(!EventExchangeHasSpace(1))throw new InvalidOperationException("Free a bag slot before buying rewards.");
        }
        if(!ReachRewardVendor(run,offer,now))return;
        var shop=PurchaseShop();rewardNotice="Opening shop for "+ExchangeItemName(offer.Item);
        if(shop.Length==0){
            if(VisibleFollowAddon("Talk")){ClickVisibleTalk();run.Next=now.AddSeconds(1);return;}
            foreach(var name in new[]{"SelectString","SelectIconString"}){
                var menu=KeyboundAddon(name);if(menu==null)continue;
                var matches=HelperChoices(menu,name).Select((label,index)=>(label,index)).Where(x=>KeyboundBuyingPolicy.CategoryMatches(x.label,offer.Menu)||
                    offer.Npc==1010478&&KeyboundBuyingPolicy.MenuName(x.label)=="purchase cards").ToArray();
                if(matches.Length==1){SelectTravelChoice(menu,matches[0].index);run.Next=now.AddSeconds(1);}
                else rewardNotice="Select the vendor category for "+ExchangeItemName(offer.Item);
            }
            return;
        }
        var addon=KeyboundAddon(shop);if(addon==null||!ShopUInt(addon,shop=="Shop"?2:shop=="ShopExchangeCurrency"?4:3,out var count)||count>122)return;
        var matchesRow=0;uint index=0;
        for(int row=0;row<count;row++){
            if(!ShopUInt(addon,(shop=="Shop"?441:1066)+row,out var visible)||visible!=offer.Item)continue;
            if(shop=="ShopExchangeCurrency" && ShopUInt(addon,1310+row,out var selected) &&
                ShopUInt(addon,456+row,out var displayedCost) && displayedCost==offer.Cost){
                var agent=AgentShop.Instance();
                if(agent!=null && agent->IsAgentActive() && agent->ItemReceive!=null && agent->ItemCost!=null &&
                    agent->ItemReceiveCount is >0 and <=122 && selected<agent->ItemReceiveCount &&
                    agent->ItemCostCount>=selected*3+3 && agent->ItemCostCount<=366){
                    var receive=agent->ItemReceive[selected];var costs=agent->ItemCost+selected*3;
                    if(receive.ItemId==offer.Item && receive.ItemCount==1 && costs[0].ItemId==offer.Currency &&
                        costs[0].ItemCount==offer.Cost && costs[1].ItemId==0 && costs[1].ItemCount==0 &&
                        costs[2].ItemId==0 && costs[2].ItemCount==0){matchesRow++;index=selected;continue;}
                }
            }
            var quote=ReadPurchaseRow(shop,row,1,out var idx);
            if(quote?.Costs is [{ItemId:var currency,Amount:var cost}]&&currency==offer.Currency&&cost==offer.Cost){matchesRow++;index=idx;}
        }
        if(matchesRow!=1){rewardNotice="Waiting for exact item and price · "+ExchangeItemName(offer.Item);return;}
        if(run.Selected){
            if(run.Shop!=shop||run.Index!=index)throw new InvalidOperationException("Selected shop row changed.");
            if(FindKeyboundConfirmation(new(offer.Item,"",ExchangeItemName(offer.Item),offer.Cost),shop,index,out var dialog,out var button,ExchangeItemName(offer.Currency))&&NativeEventButton(dialog,button))run.Confirmed=true;
            return;
        }
        if(KeyboundPurchaseDialogVisible())return;
        run.Wallet=balance;run.Held=held;run.Index=index;run.Shop=shop;run.Selected=true;run.Deadline=now.AddSeconds(30);
        var args=stackalloc AtkValue[4];for(int i=0;i<4;i++)args[i]=new(){Type=AtkValueType.Int,Int=0};
        args[1].Int=(int)index;args[2].Int=1;
        helperReplaying=true;try{addon->FireCallback(shop=="ShopExchangeCurrency"?4u:3u,args,true);}finally{helperReplaying=false;}
        rewardNotice="Buying "+ExchangeItemName(offer.Item);
    }
    private unsafe bool OpenMetianCoffer(RewardRun run,DateTimeOffset now){
        var held=KeyboundBagCount(MetianCoffer);
        if(run.CofferBefore>0){
            if(held>=run.CofferBefore||!MetianAttire.All(id=>ArmoireInventory(id).Held>0))return true;
            run.CheckMetianCoffer=false;run.Deadline=now.AddMinutes(5);RequestStorageRefresh();return false;
        }
        if(held==0){run.CheckMetianCoffer=false;return false;}
        if(Conditions[ConditionFlag.Mounted]||Conditions[ConditionFlag.Casting]||Conditions[ConditionFlag.BoundByDuty]||QuestConversationVisible()){
            rewardNotice="Waiting to open the Metian Attire Coffer";return true;
        }
        var alreadyHeld=MetianAttire.Where(id=>ArmoireInventory(id).Held>0).ToArray();
        if(alreadyHeld.Length==MetianAttire.Length){run.CheckMetianCoffer=false;return false;}
        if(alreadyHeld.Length>0)throw new InvalidOperationException("Metian Attire Coffer contains a unique piece already held: "+ExchangeItemName(alreadyHeld[0]));
        if(!EventExchangeHasSpace(MetianAttire.Length)){rewardNotice="Free four bag slots for the Metian attire";return true;}
        var inv=InventoryManager.Instance();var agent=AgentInventoryContext.Instance();if(inv==null||agent==null)return true;
        foreach(var type in KeyboundUseBags){
            var bag=inv->GetInventoryContainer(type);if(bag==null||!bag->IsLoaded||bag->Items==null)return true;
            for(int i=0;i<bag->Size;i++)if(bag->Items[i].ItemId==MetianCoffer){
                run.CofferBefore=held;run.Deadline=now.AddSeconds(20);
                rewardNotice="Opening Metian Attire Coffer · waiting for the four gear pieces";
                agent->UseItem(MetianCoffer,type,(uint)i);return true;
            }
        }
        return true;
    }
    private unsafe void UseEventReward(RewardRun run,uint id,DateTimeOffset now){
        var held=KeyboundBagCount(id);var state=RewardState(id);
        if(run.PendingUse!=0){
            if(held>=run.UsedBefore||state.State!=1)return;
            run.PendingUse=0;run.UseItems.Dequeue();run.Deadline=now.AddMinutes(5);RequestStorageRefresh();return;
        }
        if(held==0||state.State==1||!IsEventUnlockAction(state.Action) &&
            !(collectionGroups??catalogueBase??[]).SelectMany(g=>g).Any(e=>e.ItemId==id&&e.Category is "framerkit" or "ornament")){
            run.UseItems.Dequeue();return;
        }
        if(state.Action==3357){
            if(!RewardQuestReady(run,!QuestManager.IsQuestComplete(434)?434u:437u))return;
        }
        if(state.State!=2){rewardNotice="Waiting for collection state · "+ExchangeItemName(id);return;}
        if(Conditions[ConditionFlag.Mounted]||Conditions[ConditionFlag.Casting]||KeyboundPurchaseDialogVisible())return;
        var inv=InventoryManager.Instance();var agent=AgentInventoryContext.Instance();if(inv==null||agent==null)return;
        foreach(var type in KeyboundUseBags){
            var bag=inv->GetInventoryContainer(type);if(bag==null||!bag->IsLoaded||bag->Items==null)return;
            for(int i=0;i<bag->Size;i++)if(bag->Items[i].ItemId==id){
                run.PendingUse=id;run.UsedBefore=held;run.Deadline=now.AddSeconds(60);
                rewardNotice="Using "+ExchangeItemName(id);agent->UseItem(id,type,(uint)i);return;
            }
        }
    }
}
