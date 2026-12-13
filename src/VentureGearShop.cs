using System.Numerics;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Game.ClientState.Objects.Enums;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.Game.Control;
using FFXIVClientStructs.FFXIV.Client.UI;
using FFXIVClientStructs.FFXIV.Component.GUI;

namespace EquinoxCompanion;
public sealed partial class Plugin
{
    private unsafe void TickGearShop(VRun run,DateTimeOffset now)
    {
        var b=run.Gear;
        var cid=run.Target.Id;
        var inv=InventoryManager.Instance();
        if(inv==null)return;
        if(b.Phase==VentureGearPhase.Leave)
        {
            CheckGearOrders(run);
            CheckGearStock(b);
            if(inv->GetGil()!=b.Wallet || b.Wallet<(long)b.Price+b.Reserved || VS.Review.Contains(cid))
                throw new InvalidOperationException("Gear balance changed before travel.");
            if(VisibleFollowAddon("RetainerList"))
            {
                if(!b.Asked){ReleaseVentureWork(run);CloseSellerAddon("RetainerList");b.Asked=true;}
                return;
            }
            if(Conditions[ConditionFlag.OccupiedSummoningBell] || WorkflowWait(now,true)!=null)return;
            b.To(VentureGearPhase.Travel,now);return;
        }
        if(b.Phase==VentureGearPhase.Exit)
        {
            if(VisibleFollowAddon("Shop"))
            {
                if(!b.Asked){CloseSellerAddon("Shop");b.Asked=true;}
                return;
            }
            if(VisibleFollowAddon("SelectString")){CloseSellerAddon("SelectString");return;}
            if(WorkflowWait(now)!=null)return;
            b.To(b.Buy.Count==0?VentureGearPhase.Return:VentureGearPhase.Travel,now);return;
        }
        if(b.Phase==VentureGearPhase.Return)
        {
            run.Location=2;run.Bell=0;run.PublicBell=false;run.Reopened=true;
            run.Go(VStage.Locate,now,180);return;
        }
        var offer=b.Buy.Peek();
        var city=GearCity(offer.Npc);
        if(b.Phase==VentureGearPhase.Travel)
        {
            if(b.Shard)
            {
                if(nativeAethernetTrip!=null){ventureStatus=nativeAethernetStatus;return;}
                b.Shard=false;
                if(!nativeAethernetSucceeded)throw new InvalidOperationException("Gear vendor travel failed · "+nativeAethernetStatus);
            }
            if(WorkflowTravelActive() || WorkflowWait(now)!=null || Objects.LocalPlayer is not {} self)return;
            if(Client.TerritoryType!=city.Zone)
            {
                if(b.Travelling)return;
                CheckGearOrders(run);
                if(!GearFares().TryGetValue(city.City,out var fee) ||
                    VentureGearPolicy.Shortfall(b.Rules with{Keep=b.Reserved},b.Price-b.Cost,fee,inv->GetGil(),GearSpent(cid))!=0)
                    throw new InvalidOperationException("Travel unavailable or insufficient gil for gear and travel.");
                if(city.Shard!=0)
                {
                    if(!BeginNativeAethernet(city.Shard,out string reason))throw new InvalidOperationException(reason);
                    b.Shard=true;
                }
                else if(!RequestNativePublicTeleport(city.City))throw new InvalidOperationException("Gear vendor teleport unavailable.");
                b.Travelling=true;run.Next=now.AddSeconds(2);return;
            }
            b.Travelling=false;
            var npc=Objects.FirstOrDefault(o=>o.Address!=0 && o.IsTargetable && o.ObjectKind==ObjectKind.EventNpc && o.BaseId==offer.Npc);
            if(npc==null || !TargetWithinInteractionRange(npc))
            {
                if(npc==null && (city.Point==Vector3.Zero || Vector3.Distance(self.Position,city.Point)<7))
                {if(now-b.Changed>TimeSpan.FromSeconds(15))throw new InvalidOperationException("Gear vendor unavailable. Check the shopping list.");return;}
                run.Walking=true;
                if(npc==null)IndependentWalk(city.Point,4,now,allowFlight:false,geometryOnly:true);
                else IndependentWalk(npc.Position,InteractionLimit(npc),now,allowFlight:false,interactionTarget:npc,useInteractionRegion:true);
                return;
            }
            if(run.Walking){StopIndependentWalk("At gear vendor");run.Walking=false;}
            if(VisibleFollowAddon("Shop") || VisibleFollowAddon("SelectString"))return;
            if(Targets.Target?.GameObjectId!=npc.GameObjectId){Targets.Target=npc;return;}
            b.Npc=npc.GameObjectId;
            b.LastChoice="";b.MenuDepth=0;
            b.To(VentureGearPhase.Menu,now);
            TargetSystem.Instance()->InteractWithObject((FFXIVClientStructs.FFXIV.Client.Game.Object.GameObject*)npc.Address,false);
            return;
        }
        if(Targets.Target is not {} target || target.GameObjectId!=b.Npc || target.BaseId!=offer.Npc ||
            Client.TerritoryType!=city.Zone || !TargetWithinInteractionRange(target))
            throw new InvalidOperationException("Gear vendor changed.");
        var shop=SellerAddon("Shop");
        if(b.Phase==VentureGearPhase.Menu)
        {
            if(shop!=null){b.To(VentureGearPhase.Purchase,now);return;}
            var menu=SellerAddon("SelectString");
            if(menu==null || !menu->IsReady)return;
            var options=TransportChoices(menu);
            string topic=offer.Topic==0?"":DataManager.GetExcelSheet<Lumina.Excel.Sheets.TopicSelect>().GetRow(offer.Topic).Name.ExtractText();
            string label=DataManager.GetExcelSheet<Lumina.Excel.Sheets.GilShop>().GetRow(offer.Shop).Name.ExtractText();
            foreach(string text in new[]{topic,label})
            {
                if(string.IsNullOrWhiteSpace(text) || b.LastChoice==text)continue;
                int index=options.FindIndex(x=>RetainerMenuPolicy.Matches(x,text));
                if(index<0 || options.Count(x=>RetainerMenuPolicy.Matches(x,text))!=1 || FleetChoiceEnabled(menu,index)==false)continue;
                if(++b.MenuDepth>2)throw new InvalidOperationException("Unexpected vendor menu.");
                b.LastChoice=text;SelectTravelChoice(menu,index);run.Next=now.AddSeconds(1);return;
            }
            return;
        }
        var stock=GearStock();
        if(stock==null)return;
        int held=stock.GetValueOrDefault(offer.Item)?.Count??0;
        uint gil=inv->GetGil();
        if(b.Phase==VentureGearPhase.Receipt)
        {
            if(VentureGearPolicy.Receipt(b.Wallet,gil,offer.Price,b.Count,held))
            {
                b.Cost+=offer.Price;
                b.Expected[offer.Item]=held;
                VS.GearBills[cid]=new(SupplyNow/86400,checked(GearSpent(cid)+offer.Price));
                b.Buy.Dequeue();
                SupplyPending(cid,false);
                GearSummary(run,$"Bought {SearchItemName(offer.Item)} · {offer.Price:N0} gil · {b.Buy.Count} left");
                b.To(b.Buy.TryPeek(out var next) && next.Npc==offer.Npc && next.Shop==offer.Shop?
                    VentureGearPhase.Purchase:VentureGearPhase.Exit,now);
                return;
            }
            var yes=(AddonSelectYesno*)SellerAddon("SelectYesno");
            if(yes==null || b.Asked || gil!=b.Wallet || held!=b.Count || yes->PromptText==null)return;
            CheckGearOrders(run);
            CheckGearStock(b);
            string question=TravelMenuText(yes->PromptText->NodeText.StringPtr)??"";
            if(!VentureGearPolicy.Prompt(question,ExchangeItemName(offer.Item),offer.Price))
                throw new InvalidOperationException("Vendor item or price differs. Check the prompt.");
            if(VentureClick(&yes->AtkUnitBase,yes->YesButton))b.Asked=true;
            return;
        }
        if(shop==null || !shop->IsReady || !shop->IsVisible || !ShopUInt(shop,2,out var count) || count is 0 or >122)return;
        CheckGearOrders(run);
        CheckGearStock(b);
        long shortage=VentureGearPolicy.Shortfall(b.Rules with{Keep=b.Reserved},b.Price-b.Cost,0,gil,GearSpent(cid));
        if(shortage>0)throw new InvalidOperationException($"Gear purchase needs {shortage:N0} more gil.");
        if(shortage<0 || VS.Review.Contains(cid) || VentureSpace()<b.Buy.Count+2 ||
            SupplyGearSets() is not {} sets || sets.Contains(offer.Item) || SupplyReserved(offer.Item))
            throw new InvalidOperationException("Gear budget, protection or bag space changed.");
        int match=-1;
        for(int i=0;i<count;i++)
        {
            if(!ShopUInt(shop,441+i,out var item) || item!=offer.Item)continue;
            if(match>=0 || !ShopUInt(shop,75+i,out var price) || price!=offer.Price)
                throw new InvalidOperationException("Vendor price or item changed. Nothing confirmed.");
            match=i;
        }
        if(match<0)throw new InvalidOperationException("No matching basic gil offer. Check the gear list.");
        b.Wallet=gil;b.Count=held;
        SupplyPending(cid,true);
        b.To(VentureGearPhase.Receipt,now);
        var args=stackalloc AtkValue[3];
        args[0]=new(){Type=AtkValueType.Int,Int=0};args[1]=new(){Type=AtkValueType.Int,Int=match};args[2]=new(){Type=AtkValueType.Int,Int=1};
        shop->FireCallback(3,args,true);
    }
}
