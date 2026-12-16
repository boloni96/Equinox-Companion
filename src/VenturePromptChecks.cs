using FFXIVClientStructs.FFXIV.Client.UI;
using FFXIVClientStructs.FFXIV.Client.UI.Agent;
using FFXIVClientStructs.FFXIV.Component.GUI;

namespace EquinoxCompanion;
public sealed partial class Plugin
{
    private static readonly string[] VentureWindows=[
        "SelectYesno","SelectOk","InputNumeric","Request","JournalAccept","JournalResult","DifficultySelectYesNo",
        "CutSceneSelectString","GrandCompanySupplyReward","ShopExchangeCurrencyDialog","ShopExchangeItemDialog",
        "RetainerTaskAsk","RetainerTaskResult","Talk","SelectIconString","SelectString"];

    private static bool VentureStepHandles(VRun run,string name)
    {
        var stage=run.Stage;
        bool bell=stage is >=VStage.Open and <=VStage.Close;
        bool gear=stage==VStage.Gear;
        bool supplies=stage==VStage.Supplies;
        return name switch
        {
            "SelectYesno"=>gear && run.Gear.Phase==VentureGearPhase.Receipt ||
                supplies && run.Visit?.Phase is SupplyPhase.Confirm or SupplyPhase.StarterReceipt ||
                stage==VStage.Menu && run.Request.Action==SupplyAction.Prepare && run.PrepStage is 2 or 3,
            "JournalAccept" or "JournalResult" or "Request" or "DifficultySelectYesNo" or "CutSceneSelectString" or "ShopExchangeItemDialog"=>false,
            "GrandCompanySupplyReward"=>supplies && run.Visit?.Delivery==true,
            "ShopExchangeCurrencyDialog"=>supplies && run.Visit?.Delivery==false && run.Request.Action!=SupplyAction.Shop,
            "RetainerTaskAsk" or "RetainerTaskResult"=>bell && run.Request.Action==SupplyAction.Normal,
            "InputNumeric"=>stage is VStage.Merge or VStage.Saddle || gear && run.Gear.Phase is VentureGearPhase.Amount or VentureGearPhase.Confirm,
            "SelectOk" or "Talk"=>bell || gear || supplies,
            "SelectString" or "SelectIconString"=>bell || gear || supplies || stage is VStage.Leave or VStage.Prepare or VStage.Locate,
            _=>false
        };
    }

    // Observe the complete set, even when a second prompt covers a menu.
    // A recognized window still needs the owning step's text and identity checks.
    private unsafe bool CheckVentureWindows(VRun run,DateTimeOffset now)
    {
        int mask=0;
        for(int i=0;i<VentureWindows.Length;i++)
            if(VisibleFollowAddon(VentureWindows[i]))mask|=1<<i;
        if(mask==0){run.PromptKey=run.PromptWindow="";return false;}
        var stage=run.Stage;
        string phase=stage==VStage.Gear?"Gear/"+run.Gear.Phase:
            stage==VStage.Supplies?"Supplies/"+run.Visit?.Phase:stage.ToString();
        bool delegated=stage==VStage.Unlock || WorkflowTravelActive() ||
            stage is VStage.Travel or VStage.Pack or VStage.Entrust;
        string blocked="",blockedText="",windows="",key=phase;
        for(int i=0;i<VentureWindows.Length;i++)
        {
            if((mask&(1<<i))==0)continue;
            string name=VentureWindows[i],text="";
            var addon=SellerAddon(name);
            if(addon!=null && addon->AtkValues!=null && addon->AtkValuesCount>0 &&
                (name is "Talk" or "SelectOk" or "SelectYesno") && ((int)addon->AtkValues[0].Type&15) is 8 or 10)
                text=(TravelMenuText(addon->AtkValues[0].String.Value)??"").Trim();
            if(text.Length>220)text=text[..220];
            if(!delegated && blocked.Length==0 && !VentureStepHandles(run,name))
            {blocked=name;blockedText=text;}
            windows+=(windows.Length>0?" + ":"")+name;
            key+="/"+name+(text.Length==0?"":" · "+text);
        }
        if(key!=run.PromptKey)
        {
            run.PromptKey=key;run.PromptWindow=windows;run.PromptAt=now;
            RecordTravelPrompt("Venture window",new{phase,windows,blocked,detail=key,retainer=run.Retainer,
                item=run.Selection?.Receipt.Item,price=run.Selection?.Receipt.Price});
        }
        if(blocked.Length==0)return false;
        ventureStatus=$"{run.Target.Name} · {phase} · waiting for you to resolve {blocked}"+
            (blockedText.Length==0?"":" · "+blockedText);
        if(now>=run.Deadline || now-run.PromptAt>TimeSpan.FromSeconds(45))
            StopVentures("Unverified game window · "+ventureStatus,true);
        return true;
    }

    private sealed class VendorSelection(VenturePurchase receipt,ulong vendor,uint shop,int row)
    {
        public readonly VenturePurchase Receipt=receipt;
        public readonly ulong Vendor=vendor;
        public readonly uint Shop=shop;
        public readonly int Row=row;
        public bool Checked,EquipmentSent,PriceSent,SelectionReported;
        public nint VerifiedDialog;
        public DateTimeOffset Cancelled;
    }

    private static unsafe bool VendorButtonVisible(AtkComponentButton* button)
    {
        if(button==null || button->OwnerNode==null)return false;
        int depth=0;
        for(var node=(AtkResNode*)button->OwnerNode;node!=null;node=node->ParentNode)
            if(++depth>64 || !node->IsVisible() || node->Alpha_2==0)return false;
        return true;
    }

    private unsafe void CheckVendorPrompt(VRun run,AtkUnitBase* shop,uint item,int price,long gil,int count,DateTimeOffset now)
    {
        var cid=run.Target.Id;
        var yes=(AddonSelectYesno*)SellerAddon("SelectYesno");
        if(run.Selection is not {} selected || !VS.VendorReviews.Contains(cid) ||
            !VS.PendingPurchases.TryGetValue(cid,out var p) || selected.Receipt!=p || p.Item!=item || p.Price!=price ||
            p.Owner!=Player.ContentId.ToString() || !VS.Review.Contains(cid) || VS.PendingFits.ContainsKey(cid))
            throw new InvalidOperationException("Vendor reservation changed. Check the pending receipt.");
        if(count!=p.Before || gil!=p.Gil)return; // Wait for both sides of the receipt.
        if(selected.Cancelled!=default)
        {
            if(VisibleFollowAddon("SelectYesno") || now-selected.Cancelled<TimeSpan.FromSeconds(2) || StorageOperationsPending())return;
            SupplyVerified(cid);
            SaveConfiguration();
            StopVentures("Vendor purchase cancelled · unchanged item count and gil verified · no retry",true);
            return;
        }
        if(yes==null || yes->PromptText==null || !yes->AtkUnitBase.IsReady)return;
        if(shop==null || !shop->IsVisible || !shop->IsReady || shop->Id!=selected.Shop ||
            selected.Vendor==0 || Targets.Target is not {} npc || npc.GameObjectId!=selected.Vendor ||
            !TargetWithinInteractionRange(npc) || !ShopUInt(shop,2,out var rows) || rows is <1 or >122 ||
            !ventureSynced || VisibleFollowAddon("Talk") || VisibleFollowAddon("SelectOk") || VisibleFollowAddon("InputNumeric") ||
            VisibleFollowAddon("Request") || VisibleFollowAddon("JournalAccept") || VisibleFollowAddon("JournalResult") ||
            VisibleFollowAddon("SelectString") || VisibleFollowAddon("SelectIconString") ||
            VisibleFollowAddon("ShopExchangeCurrencyDialog") || VisibleFollowAddon("ShopExchangeItemDialog"))return;
        string question=TravelMenuText(yes->PromptText->NodeText.StringPtr)??"";
        if(string.IsNullOrWhiteSpace(question))return;
        var check=(AtkComponentButton*)yes->ConfirmCheckBox;
        string Label(AtkComponentButton* button)=>button==null || button->ButtonTextNode==null?"":
            TravelMenuText(button->ButtonTextNode->NodeText.StringPtr)??"";
        if(!VendorButtonVisible(yes->YesButton) || !VendorButtonVisible(yes->NoButton))return;
        bool hasBox=VendorButtonVisible(check);
        string box=hasBox?Label(check):"";
        if(hasBox && box.Length==0 && yes->AtkUnitBase.AtkValues!=null && yes->AtkUnitBase.AtkValuesCount>8)
        {
            var entry=yes->AtkUnitBase.AtkValues[8];
            if(((int)entry.Type&15) is 8 or 10)box=TravelMenuText(entry.String.Value)??"";
        }
        bool warning=hasBox && VentureVendorPrompt.Warning(question,box,Label(yes->YesButton),Label(yes->NoButton));
        bool named=!hasBox && VentureGearPolicy.Prompt(question,ExchangeItemName(item),price);
        if(!named && !warning)
        {
            ventureStatus="Unverified shop prompt · "+question;
            return;
        }
        // Equipment warnings omit the item and the gil amount. Look up the
        // original row again on every frame, including after ticking the box.
        int matches=0,row=-1;
        for(int i=0;i<rows;i++)
        {
            if(!ShopUInt(shop,441+i,out var id) || id!=item)continue;
            if(!ShopUInt(shop,75+i,out var cost) || cost!=price)
                throw new InvalidOperationException("Price changed in the open vendor list.");
            matches++;row=i;
        }
        if(row!=selected.Row || matches!=1)throw new InvalidOperationException("Vendor row changed or ambiguous.");
        if(warning)
        {
            var agent=AgentShop.Instance();
            if(agent==null || !agent->IsAgentActive() ||
                !VentureVendorPrompt.Selection(selected.Row,agent->SelectedItemIndex,agent->SelectedItemStackSize,row,matches))
            {
                if(!selected.SelectionReported)
                {
                    selected.SelectionReported=true;
                    RecordTravelPrompt("Vendor selection mismatch",new{item,price,expectedRow=selected.Row,
                        active=agent!=null && agent->IsAgentActive(),selectedRow=agent==null?-1L:(long)agent->SelectedItemIndex,
                        quantity=agent==null?-1L:(long)agent->SelectedItemStackSize});
                }
                ventureStatus="Waiting to verify selected vendor row and quantity · "+SearchItemName(item);
                return;
            }
        }
        if(p.ChargeGear)
        {
            var b=run.Gear;
            CheckGearOrders(run);CheckGearStock(b);
            if(VentureSpace()<b.Buy.Count+2 || VentureGearPolicy.Shortfall(b.Rules with{Keep=b.Reserved},
                b.Price-b.Cost,0,gil,GearSpent(cid))!=0)throw new InvalidOperationException("Gear funds or space changed.");
        }
        else if(StarterNeeds(cid).FirstOrDefault(x=>x.Item==item && x.Price==price && x.Missing>0) is not {} need ||
            need.Missing>starterQuote.GetValueOrDefault(item) || VentureSpace()<2 || SupplyGearSets() is not {} sets ||
            sets.Contains(item) || SupplyReserved(item) || gil<price)
            throw new InvalidOperationException("Starter order, protection, space or gil changed.");
        selected.VerifiedDialog=(nint)yes;
        var step=VentureVendorPrompt.Next(warning,named,hasBox && check->IsChecked,yes->YesButton->IsEnabled,
            selected.Checked,selected.EquipmentSent,selected.PriceSent);
        if(step==VendorPromptStep.Check)
        {
            var evt=KeyboundButtonEvent(check);
            if(evt==null)return;
            selected.Checked=true;
            helperReplaying=true;
            try{check->SetChecked(true);}finally{helperReplaying=false;}
            SendKeyboundButtonEvent((AtkUnitBase*)yes,evt);
        }
        else if(step is VendorPromptStep.Equipment or VendorPromptStep.Price)
        {
            var evt=KeyboundButtonEvent(yes->YesButton);
            if(evt==null)return;
            if(step==VendorPromptStep.Equipment)selected.EquipmentSent=true;else selected.PriceSent=true;
            SendKeyboundButtonEvent((AtkUnitBase*)yes,evt);
        }
        else return;
        ventureStatus=$"{SearchItemName(item)} · {price:N0} gil · "+(step==VendorPromptStep.Check?
            "equipment warning checked":"waiting for purchase receipt");
        RecordTravelPrompt("Verified vendor prompt",new{item,price,row,step=step.ToString(),vendor=selected.Vendor});
        run.Next=now.AddMilliseconds(450);
    }
}
