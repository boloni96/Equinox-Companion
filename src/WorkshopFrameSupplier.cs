using System.Numerics;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Game.ClientState.Objects.Enums;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.Game.UI;
using FFXIVClientStructs.FFXIV.Client.UI;
using FFXIVClientStructs.FFXIV.Client.UI.Agent;
using FFXIVClientStructs.FFXIV.Component.GUI;
using Lumina.Excel.Sheets;
using Lumina.Data.Files;
using Lumina.Data.Parsing.Layer;

namespace EquinoxCompanion;

public sealed partial class Plugin
{
    private bool FrameSupplierNpc(uint id)=>string.Equals(DataManager.GetExcelSheet<ENpcResident>(Dalamud.Game.ClientLanguage.English)
        .GetRowOrDefault(id)?.Singular.ToString(),"Material Supplier",StringComparison.OrdinalIgnoreCase);

    private Vector3[] FrameSupplierLocations(uint territory,uint supplier)
    {
        // These residential NPCs are placed in the event layout even in
        // districts with no corresponding Level rows. Read on the worker,
        // using the ENpc base ID rather than the layout instance ID.
        var bg=DataManager.GetExcelSheet<Lumina.Excel.Sheets.TerritoryType>().GetRow(territory).Bg.ToString();
        var root="bg/"+bg[..(bg.LastIndexOf('/')+1)];
        var points=new HashSet<Vector3>();
        foreach(var file in new[]{"planevent.lgb","planlive.lgb","planmap.lgb"}){
            var layout=DataManager.GetFile<LgbFile>(root+file);
            if(layout==null)continue;
            foreach(var layer in layout.Layers)foreach(var obj in layer.InstanceObjects){
                if(obj.Object is not LayerCommon.ENPCInstanceObject npc ||
                    npc.ParentData.ParentData.BaseId!=supplier)continue;
                var p=obj.Transform.Translation;
                points.Add(new(p.X,p.Y,p.Z));
            }
            if(points.Count>=2)break;
        }
        if(points.Count>=2)return points.ToArray();
        // Depending on the Lumina sheet version, Level.Object can be a
        // polymorphic row reference or the underlying numeric row.
        static uint Row(object value)=>Convert.ToUInt32(value.GetType().GetProperty("RowId")?.GetValue(value)??value);
        foreach(var x in DataManager.GetExcelSheet<Lumina.Excel.Sheets.Level>())
            if(x.Territory.RowId==territory && x.Type==8 && Row(x.Object)==supplier)
                points.Add(new(x.X,x.Y,x.Z));
        return points.ToArray();
    }
    private unsafe void TickFrameSupplier(FrameJob j,DateTimeOffset now)
    {
        if(now<j.ActionAt || Objects.LocalPlayer is not {} self)return;
        if(j.Step is FrameStep.Yard or FrameStep.Return){
            var back=j.Step==FrameStep.Return;
            if(!j.Travelling){
                if(QuestConversationVisible() || Conditions[ConditionFlag.OccupiedInEvent] || Conditions[ConditionFlag.Casting] ||
                    Conditions[ConditionFlag.OccupiedSummoningBell] || VisibleFollowAddon("FreeCompanyChest"))return;
                if(VisibleFollowAddon("SelectYesno"))throw new InvalidOperationException("Unrelated confirmation before frame travel.");
                StartEstateTravelCommand(EstateTravelCommand.Parse(back?"ws":"fc")!.Value,refreshYard:true);
                if(estateTrip==null)throw new InvalidOperationException(estateTravelStatus);
                j.Travelling=true;return;
            }
            if(estateTrip!=null || estateHomeReturn!=null){workshopStatus="Frames · "+estateTravelStatus;return;}
            j.Travelling=false;
            if(back && (!OwnFleetWorkshop() || WorkshopHouse()!=j.House))
                throw new InvalidOperationException("Return to your original workshop · "+estateTravelStatus);
            FrameStage(j,back?FrameStep.Restore:FrameStep.Supplier,now);return;
        }
        if(j.UsingShard){
            if(nativeHousingTrip!=null){workshopStatus="Frames · "+nativeHousingStatus;return;}
            j.UsingShard=false;
        }
        var address=AddressOf(EstateDestinationHouse(0));
        var housing=HousingManager.Instance();
        if(housing==null || address==null || address.WorldId!=j.World || address.TerritoryTypeId!=Client.TerritoryType ||
            housing->GetCurrentHousingTerritoryType()!=HousingTerritoryType.Outdoor || housing->GetCurrentWard()!=address.Ward-1)
            throw new InvalidOperationException("Verify the FC residential ward before continuing · "+estateTravelStatus);
        var territory=(uint)Client.TerritoryType;
        var supplier=HousingFrameSupplier.ForPlot(territory,address.Plot)
            ??throw new InvalidOperationException("Verify your FC district and plot before exchanging frames.");
        if(j.Step==FrameStep.Supplier){
            if(VisibleFollowAddon("Request") || VisibleFollowAddon("SelectYesno") || PurchaseShop().Length>0 || QuestConversationVisible())
                throw new InvalidOperationException("Close the unrelated shop or conversation before exchanging.");
            var npc=Objects.Where(o=>o.ObjectKind==ObjectKind.EventNpc && o.IsTargetable &&
                    o.BaseId==supplier.BaseId && FrameSupplierNpc(o.BaseId))
                .OrderBy(o=>Vector3.DistanceSquared(self.Position,o.Position)).FirstOrDefault();
            var point=npc?.Position;
            if(point==null){
                if(j.SupplierWaitSince!=default){
                    if(now-j.SupplierWaitSince>TimeSpan.FromSeconds(8))
                        throw new InvalidOperationException("Material Supplier did not appear at the market. Check the district and resume the batch.");
                    workshopStatus="Frames · waiting for the Material Supplier to appear";
                    return;
                }
                if(j.SupplierApproach==null){
                    j.Locations??=Task.Run(()=>FrameSupplierLocations(territory,supplier.BaseId));
                    if(!j.Locations.IsCompleted)return;
                    var choices=j.Locations.IsCompletedSuccessfully?j.Locations.Result:Array.Empty<Vector3>();
                    j.SupplierApproach=supplier.Approach(choices);
                    RecordTravelPrompt("Frame supplier approach",new{territory,address.Ward,address.Plot,
                        supplier.BaseId,locations=choices.Length,position=FollowTravelPosition.From(j.SupplierApproach.Value),
                        fallback=!choices.Contains(j.SupplierApproach.Value),error=j.Locations.Exception?.GetBaseException().Message});
                }
                point=j.SupplierApproach.Value;
            }
            else j.SupplierWaitSince=default;
            var district=NativeHousingPolicy.District(DistrictName(address.TerritoryTypeId)??"");
            if(!j.ShardTried && !j.Walking && district!=null && Vector3.Distance(self.Position,point.Value)>100){
                var task=LoadHousingGeometry(district);
                if(!task.IsCompleted)return;
                j.ShardTried=true;
                if(task.IsCompletedSuccessfully){
                    var shard=task.Result.Shards.MinBy(s=>Vector3.DistanceSquared(point.Value,s.Position));
                    if(shard!=null && Vector3.Distance(shard.Position,point.Value)+45<Vector3.Distance(self.Position,point.Value)){
                        StartNativeHousing(j.World,district.Name,address.Ward,address.Plot,shardOnly:shard.Id);
                        if(nativeHousingTrip!=null){j.UsingShard=true;return;}
                    }
                }
            }
            if(npc==null || !TargetWithinInteractionRange(npc)){
                j.Walking=true;
                bool reached=IndependentWalk(point.Value,npc==null?4f:InteractionLimit(npc),now,allowFlight:false,
                    interactionTarget:npc,useInteractionRegion:npc!=null);
                workshopStatus="Frames · Material Supplier · "+independentWalkStatus;
                if(reached && npc==null)j.SupplierWaitSince=now;
                return;
            }
            if(j.Walking){StopIndependentWalk("Reached the Material Supplier");j.Walking=false;}
            if(!HousingInteract(npc))return;
            j.Supplier=npc.GameObjectId;FrameStage(j,FrameStep.Exchange,now);j.ActionAt=now.AddSeconds(1);return;
        }
        var shop=PurchaseShop();
        if(j.Step==FrameStep.Leave){
            if(shop.Length>0){
                if(shop!=j.Shop || Targets.Target?.GameObjectId!=j.Supplier)throw new InvalidOperationException("Close the unrelated shop.");
                if(!j.Closing){var addon=KeyboundAddon(shop);if(addon!=null)j.Closing=addon->Close(true);}
                return;
            }
            if(Conditions[ConditionFlag.OccupiedInEvent] || QuestConversationVisible()){
                if(Targets.Target?.GameObjectId==j.Supplier){
                    foreach(var name in new[]{"SelectString","SelectIconString"}){
                        var menu=KeyboundAddon(name);if(menu==null)continue;
                        var quit=HelperChoices(menu,name).Select((s,index)=>(s,index)).Where(x=>KeyboundBuyingPolicy.MenuName(x.s) is "nothing" or "quit" or "cancel").ToArray();
                        if(quit.Length==1){SelectTravelChoice(menu,quit[0].index);j.ActionAt=now.AddSeconds(1);}
                    }
                }
                return;
            }
            j.Supplier=0;j.Shop="";FrameStage(j,FrameStep.Return,now);return;
        }
        if(Targets.Target is not {} target || target.GameObjectId!=j.Supplier ||
            target.BaseId!=supplier.BaseId || !FrameSupplierNpc(target.BaseId))
            throw new InvalidOperationException("The selected Material Supplier changed.");
        if(shop.Length==0 && !j.Sent){
            if(VisibleFollowAddon("Talk")){ClickVisibleTalk();j.ActionAt=now.AddSeconds(1);return;}
            foreach(var name in new[]{"SelectString","SelectIconString"}){
                var menu=KeyboundAddon(name);if(menu==null)continue;
                var choices=HelperChoices(menu,name).Select((s,index)=>(s,index)).Where(x=>
                    KeyboundBuyingPolicy.MenuName(x.s) is "submersible frames" or "exchange for submersible frames" or "exchange submersible parts for frames"
                        or "purchase submersible frames" or "exchange submersible parts" or "exchange submersible components"
                        or "trade submersible parts" or "trade submersible components").ToArray();
                if(choices.Length==1){SelectTravelChoice(menu,choices[0].index);j.ActionAt=now.AddSeconds(1);return;}
                workshopStatus="Frames · choose Submersible Frames at the Material Supplier";
            }
            return;
        }
        TickFramePrice(j,shop,now);
    }

    private unsafe bool FindFramePrice(FrameRecipe recipe,string shop,out uint index)
    {
        index=0;if(shop is not ("ShopExchangeItem" or "ShopExchangeCurrency"))return false;
        var addon=KeyboundAddon(shop);var agent=AgentShop.Instance();
        if(addon==null || !addon->IsReady || !ShopUInt(addon,shop=="ShopExchangeCurrency"?4:3,out var count) || count is 0 or >122 ||
            agent==null || !agent->IsAgentActive() || agent->ItemReceive==null || agent->ItemReceiveCount is <1 or >122)return false;
        int matches=0;
        for(int row=0;row<count;row++){
            if(!ShopUInt(addon,1066+row,out var item) || item!=recipe.Frame || !ShopUInt(addon,1310+row,out var selected) ||
                selected>=agent->ItemReceiveCount)continue;
            var received=agent->ItemReceive[selected];
            if(received.ItemId!=recipe.Frame || received.ItemCount!=1)continue;
            if(shop=="ShopExchangeItem"){
                var quote=ReadPurchaseRow(shop,row,1,out var idx);
                if(idx!=selected || quote?.Costs is not [{ItemId:var currency,Amount:var amount}] ||
                    !WorkshopFrames.Price(recipe,item,1,currency,amount,1))continue;
            }else{
                if(agent->ItemCost==null || agent->ItemCostCount<selected*3+3 || agent->ItemCostCount>366 ||
                    !ShopUInt(addon,456+row,out var displayed) || displayed!=1)continue;
                var costs=agent->ItemCost+selected*3;
                if(costs[0].ItemId!=recipe.Normal || costs[0].ItemCount!=1 || costs[1].ItemId!=0 || costs[1].ItemCount!=0 ||
                    costs[2].ItemId!=0 || costs[2].ItemCount!=0)continue;
            }
            matches++;index=selected;
        }
        return matches==1;
    }
    private unsafe void TickFramePrice(FrameJob j,string shop,DateTimeOffset now)
    {
        var offer=j.Costs.Peek();var r=offer.Recipe;
        int before=RetrievalHeld(r.Normal),bound=RetrievalHeld(r.Normal,RetrievalQuality.Any,3),frames=RetrievalHeld(r.Frame);
        if(j.Sent && WorkshopFrames.Confirmed(offer,j.Originals,j.Bound,j.Frames,before,bound,frames)){
            j.Costs.Dequeue();j.Received[r.Modified]=j.Received.GetValueOrDefault(r.Modified)+1;
            RecordTravelPrompt("Confirmed submersible frame",new{r.Normal,r.Frame,offer.Bound,frames});
            j.Sent=j.Confirmed=false;j.RequestId=0;j.HandInStep=0;
            j.Deadline=now.AddSeconds(45);j.ActionAt=now.AddMilliseconds(750);
            if(j.Costs.Count==0)FrameStage(j,FrameStep.Leave,now);
            return;
        }
        if(j.Sent && (before!=j.Originals || bound!=j.Bound || frames!=j.Frames))return;
        if(!WorkshopFrames.Isolated(offer,before,bound) || j.BoundOnly && !offer.Bound)
            throw new InvalidOperationException("Mixed or incorrect binding at the supplier. No further exchanges.");
        if(!FindFramePrice(r,shop,out var index)){
            workshopStatus="Frames · waiting for one "+ExchangeItemName(r.Normal)+" for one "+ExchangeItemName(r.Frame);return;
        }
        if(j.Sent){
            if(shop!=j.Shop || index!=j.ShopIndex)throw new InvalidOperationException("The supplier selection changed.");
            if(VisibleFollowAddon("Request")){
                FrameHandIn(j,offer,now);return;
            }
            if(!j.Confirmed && j.HandInStep==0 && FindKeyboundConfirmation(new(r.Frame,"",ExchangeItemName(r.Frame),1),shop,index,
                out var dialog,out var button,ExchangeItemName(r.Normal)) && NativeEventButton(dialog,button))j.Confirmed=true;
            return;
        }
        if(VisibleFollowAddon("Request") || VisibleFollowAddon("SelectYesno") || VisibleFollowAddon("ShopExchangeItemDialog") ||
            VisibleFollowAddon("ShopExchangeCurrencyDialog"))return;
        var addon=KeyboundAddon(shop);if(addon==null || !EventExchangeHasSpace(1))throw new InvalidOperationException("Free one bag slot for the frame.");
        j.Originals=before;j.Bound=bound;j.Frames=frames;j.Shop=shop;j.ShopIndex=index;j.Sent=true;j.Deadline=now.AddSeconds(30);
        workshopStatus="Frames · exchanging "+(offer.Bound?"bound ":"tradeable ")+ExchangeItemName(r.Normal)+" · "+j.Costs.Count+" left";
        var args=stackalloc AtkValue[4];for(int i=0;i<4;i++)args[i]=new(){Type=AtkValueType.Int,Int=0};
        args[1].Int=(int)index;args[2].Int=1;
        helperReplaying=true;try{addon->FireCallback(shop=="ShopExchangeCurrency"?4u:3u,args,true);}finally{helperReplaying=false;}
    }

    private unsafe void FrameHandIn(FrameJob j,FrameCost offer,DateTimeOffset now)
    {
        if(j.HandInStep==3)return;
        var request=(AddonRequest*)KeyboundAddon("Request");var agent=AgentNpcTrade.Instance();var ui=UIState.Instance();
        if(request==null || !request->IsReady || agent==null || !agent->IsAgentActive() || agent->GetAddonId()!=request->Id || ui==null)return;
        var shop=AgentShop.Instance();var trade=&ui->NpcTrade;
        if(j.Shop!="ShopExchangeItem" || shop==null || !shop->IsAgentActive() || shop->SelectedItemIndex!=j.ShopIndex ||
            shop->SelectedItemStackSize!=1 || trade->Requests.Count!=1 || request->EntryCount!=1 ||
            j.RequestId!=0 && j.RequestId!=request->Id)throw new InvalidOperationException("The supplier hand-in changed.");
        var wanted=trade->Requests.Items[0];
        if(wanted.ItemId!=offer.Recipe.Normal || wanted.RequiredQuantity!=1 || wanted.WantHQ || wanted.WantCollectible ||
            wanted.MinCollectibility!=0 || wanted.WantMateriaFilledSlots!=0)throw new InvalidOperationException("Unexpected frame hand-in requirements.");
        if(j.HandInStep==0){
            if(agent->SelectedTurnInSlot>=0 || VisibleFollowAddon("ContextIconMenu"))throw new InvalidOperationException("Another item selection is active.");
            j.RequestId=request->Id;j.HandInStep=1;j.Confirmed=true;
            helperReplaying=true;try{agent->SelectTurnInSlot(0);}finally{helperReplaying=false;}
            return;
        }
        if(j.HandInStep==1){
            if(agent->SelectedTurnInSlot!=0 || agent->SelectedTurnInSlotItemOptions is <1 or >140)return;
            for(int i=0;i<agent->SelectedTurnInSlotItemOptions;i++){
                var item=agent->SelectedTurnInSlotItemOptionValues[i].Value;
                if(item==null || item->IsSymbolic || item->ItemId!=offer.Recipe.Normal || item->Quantity!=1 ||
                    item->Container is not (InventoryType.Inventory1 or InventoryType.Inventory2 or InventoryType.Inventory3 or InventoryType.Inventory4) ||
                    !RetrievalAllowsTradeFilter(*item,offer.Bound?3:1))continue;
                var args=stackalloc AtkValue[4];
                for(int n=0;n<4;n++)args[n]=new(){Type=AtkValueType.Int,Int=0};
                args[1].Int=i;var result=new AtkValue();j.HandInStep=2;
                helperReplaying=true;try{agent->ReceiveEvent(&result,args,4,1);}finally{helperReplaying=false;}
                return;
            }
            throw new InvalidOperationException("No matching original with the selected binding in the supplier's list.");
        }
        if(agent->SelectedTurnInSlot>=0 || request->HandOverButton==null || !request->HandOverButton->IsEnabled)return;
        j.HandInStep=3;j.Deadline=now.AddSeconds(15);
        if(!NativeEventButton((AtkUnitBase*)request,request->HandOverButton))throw new InvalidOperationException("Could not verify the supplier hand-in button.");
    }
}
