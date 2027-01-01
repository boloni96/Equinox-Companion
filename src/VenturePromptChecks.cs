using FFXIVClientStructs.FFXIV.Client.UI;
using FFXIVClientStructs.FFXIV.Client.UI.Agent;
using FFXIVClientStructs.FFXIV.Component.GUI;

namespace EquinoxCompanion;
public sealed partial class Plugin
{
    private static readonly string[] VentureWindows=[
        "SelectYesno","SelectOk","InputNumeric","Request","JournalAccept","JournalResult","DifficultySelectYesNo",
        "CutSceneSelectString","GrandCompanySupplyReward","ShopExchangeCurrencyDialog","ShopExchangeItemDialog",
        "RetainerTaskAsk","RetainerTaskResult","Talk","SelectIconString","SelectString","RetainerCharacter","ContextMenu"];

    private static bool VentureStepHandles(VRun run,string name)
    {
        var stage=run.Stage;
        bool bell=stage is >=VStage.Open and <=VStage.Close;
        bool gear=stage==VStage.Gear;
        bool supplies=stage==VStage.Supplies;
        // The daily hand-in verifies the exact request, stack and HQ prompt.
        // Keep all other confirmation windows under the ordinary guard.
        if(supplies && run.Request.Action==SupplyAction.GcRequests &&
            run.Visit is {Phase:SupplyPhase.List,DailyStarted:true,DailyVerified:false} &&
            name is "Request" or "SelectYesno")return true;
        return name switch
        {
            "RetainerCharacter"=>run.Equipment!=null,
            "ContextMenu"=>run.Equipment==null || run.Equipment.Phase is EquipmentPhase.Context or EquipmentPhase.Settle,
            "SelectYesno"=>stage==VStage.Wardrobe && run.Wardrobe is {Door:>0} or {OwnsStorage:true} ||
                gear && run.Gear.Phase==VentureGearPhase.Receipt ||
                supplies && run.Visit?.Phase is SupplyPhase.Confirm or SupplyPhase.StarterReceipt ||
                supplies && run.Visit is {Phase:SupplyPhase.Purchased,Material:not null} ||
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
        string phase=stage==VStage.Posting?"Listing/"+run.Posting?.Phase:
            stage==VStage.Gear?"Gear/"+run.Gear.Phase:
            stage==VStage.Supplies?"Supplies/"+run.Visit?.Phase:stage.ToString();
        bool leavingBell=!run.Request.AtBell && AtSummoningBell &&
            stage is VStage.Prepare or VStage.Locate;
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
            if(!delegated && blocked.Length==0 && !VentureStepHandles(run,name) &&
                !(leavingBell && name is ("Talk" or "SelectOk")))
            {blocked=name;blockedText=text;}
            windows+=(windows.Length>0?" + ":"")+name;
            key+="/"+name+(text.Length==0?"":" · "+text);
        }
        if(key!=run.PromptKey)
        {
            run.PromptKey=key;run.PromptWindow=windows;run.PromptAt=now;
            RecordTravelPrompt("Venture window",new{phase,windows,blocked,detail=key,
                retainer=stage==VStage.Open?0UL:run.Posting?.Retainer.Id ?? (run.ExitRetainer!=0?run.ExitRetainer:run.Retainer),
                item=run.Selection?.Receipt.Item,price=run.Selection?.Receipt.Price});
        }
        if(blocked.Length==0)return false;
        ventureStatus=$"{run.Target.Name} · {phase} · waiting for you to resolve {blocked}"+
            (blockedText.Length==0?"":" · "+blockedText);
        if((now>=run.Deadline || now-run.PromptAt>TimeSpan.FromSeconds(45)) &&
            !RecoverVentureTimeout(run,now,ventureStatus,blocked:true))
            StopVentures("Unverified game window · "+ventureStatus,true,recoverBell:true);
        return true;
    }

    private sealed class VendorSelection(VenturePurchase receipt,ulong vendor,uint shop,nint shopAddress,int row)
    {
        public readonly VenturePurchase Receipt=receipt;
        public readonly ulong Vendor=vendor;
        public readonly uint Shop=shop;
        public readonly int Row=row;
        public readonly nint ShopAddress=shopAddress;
        public readonly VentureGilOrder Order=new(row);
        public bool Checked,EquipmentSent,PriceSent;
        public nint Submission;
        public string LastCallback="";
        public string Wait="";
        public nint VerifiedDialog;
        public DateTimeOffset Cancelled;
    }

    private unsafe void SubmitVentureGear(VRun run,AtkUnitBase* shop,ulong vendor,int row)
    {
        var receipt=VS.PendingPurchases[run.Target.Id];
        var selected=new VendorSelection(receipt,vendor,shop->Id,(nint)shop,row);
        var args=stackalloc AtkValue[3];
        args[0]=new(){Type=AtkValueType.Int,Int=0};
        args[1]=new(){Type=AtkValueType.Int,Int=row};
        args[2]=new(){Type=AtkValueType.Int,Int=1};
        if(VisibleFollowAddon("SelectYesno") || run.Selection!=null ||
            !selected.Order.Issue(args[0].Int,args[1].Int,args[2].Int,Environment.TickCount64))
            throw new InvalidOperationException("Another purchase or confirmation is already open.");
        run.Selection=selected;
        RecordTravelPrompt("Retainer gil order",new{item=receipt.Item,price=receipt.Price,vendor,row,quantity=args[2].Int});
        bool replay=helperReplaying;
        selected.Submission=(nint)args;
        helperReplaying=true;
        try{shop->FireCallback(3,args,true);}
        finally{selected.Submission=0;helperReplaying=replay;}
    }

    private void VendorWait(VendorSelection selected,string reason)
    {
        ventureStatus=SearchItemName(selected.Receipt.Item)+" · "+reason;
        if(selected.Wait==reason)return;
        selected.Wait=reason;
        RecordTravelPrompt("Retainer vendor waiting",new{item=selected.Receipt.Item,price=selected.Receipt.Price,
            row=selected.Row,reason,selected.Checked,selected.EquipmentSent,selected.PriceSent});
    }

    private static unsafe bool VendorButtonVisible(AtkComponentButton* button)
    {
        if(button==null || button->OwnerNode==null)return false;
        int depth=0;
        for(var node=(AtkResNode*)button->OwnerNode;node!=null;node=node->ParentNode)
            if(++depth>64 || !node->IsVisible() || node->Alpha_2==0)return false;
        return true;
    }

    private unsafe string VendorPromptValue(AtkUnitBase* dialog,int index)
    {
        if(dialog->AtkValues==null || dialog->AtkValuesCount<=index)return "";
        var entry=dialog->AtkValues[index];
        return ((int)entry.Type&15) is 8 or 10 ? TravelMenuText(entry.String.Value)??"" : "";
    }

    private unsafe string VendorLabel(AtkComponentButton* button,AtkUnitBase* dialog,int index)
    {
        string value=button->ButtonTextNode==null?"":TravelMenuText(button->ButtonTextNode->NodeText.StringPtr)??"";
        if(!string.IsNullOrWhiteSpace(value))return value;
        return VendorPromptValue(dialog,index);
    }

    // Some SelectYesno layouts put the label in the dialog data rather than
    // ButtonTextNode. Resolve the actual checkbox, never a fixed node number.
    private static unsafe AtkComponentButton* VendorCheckbox(AddonSelectYesno* yes)
    {
        var check=(AtkComponentButton*)yes->ConfirmCheckBox;
        if(VendorButtonVisible(check) && check->AtkComponentBase.GetComponentType()==ComponentType.CheckBox)return check;
        var ui=&yes->AtkUnitBase.UldManager;
        if(ui->NodeList==null || ui->NodeListCount>256)return null;
        AtkComponentButton* found=null;
        for(int i=0;i<ui->NodeListCount;i++)
        {
            var node=ui->NodeList[i];
            if(node==null || (int)node->Type<1000 || !node->IsVisible())continue;
            var component=node->GetComponent();
            if(component==null || component->GetComponentType()!=ComponentType.CheckBox ||
                !VendorButtonVisible((AtkComponentButton*)component))continue;
            if(found!=null)return null;
            found=(AtkComponentButton*)component;
        }
        return found;
    }

    private unsafe void CheckVendorPrompt(VRun run,AtkUnitBase* shop,uint item,int price,long gil,int count,DateTimeOffset now)
    {
        var cid=run.Target.Id;
        var yes=(AddonSelectYesno*)SellerAddon("SelectYesno");
        if(run.Selection is not {} selected || !VS.VendorReviews.Contains(cid) ||
            !VS.PendingPurchases.TryGetValue(cid,out var p) || selected.Receipt!=p || p.Item!=item || p.Price!=price ||
            p.Owner!=Player.ContentId.ToString() || !VS.Review.Contains(cid) || VS.PendingFits.ContainsKey(cid))
            throw new InvalidOperationException("Vendor reservation changed. Check the pending receipt.");
        if(count!=p.Before || gil!=p.Gil)
        {VendorWait(selected,"waiting for both item and gil changes");return;}
        if(selected.Cancelled!=default)
        {
            if(VisibleFollowAddon("SelectYesno") || now-selected.Cancelled<TimeSpan.FromSeconds(2) || StorageOperationsPending())return;
            SupplyVerified(cid);
            SaveConfiguration();
            StopVentures("Vendor purchase cancelled · unchanged item count and gil verified · no retry",true);
            return;
        }
        if(yes==null || !yes->AtkUnitBase.IsReady)
        {VendorWait(selected,"waiting for shop confirmation or receipt");return;}
        if(!selected.Order.Matches((nint)yes))
        {VendorWait(selected,selected.Order.Invalid?selected.Order.Conflict:"waiting for the matching shop dialog");return;}
        if(shop==null || (nint)shop!=selected.ShopAddress || shop->Id!=selected.Shop ||
            selected.Vendor==0 || Targets.Target is not {} npc || npc.GameObjectId!=selected.Vendor ||
            !TargetWithinInteractionRange(npc) || !ShopUInt(shop,2,out var rows) || rows is <1 or >122)
        {VendorWait(selected,"waiting for the original vendor and stock list");return;}
        if(!ventureSynced){VendorWait(selected,"waiting for venture sync");return;}
        if(VisibleFollowAddon("Talk") || VisibleFollowAddon("SelectOk") || VisibleFollowAddon("InputNumeric") ||
            VisibleFollowAddon("Request") || VisibleFollowAddon("JournalAccept") || VisibleFollowAddon("JournalResult") ||
            VisibleFollowAddon("SelectString") || VisibleFollowAddon("SelectIconString") ||
            VisibleFollowAddon("ShopExchangeCurrencyDialog") || VisibleFollowAddon("ShopExchangeItemDialog"))
        {VendorWait(selected,"another window is open");return;}
        var dialog=&yes->AtkUnitBase;
        string question=yes->PromptText==null?"":TravelMenuText(yes->PromptText->NodeText.StringPtr)??"";
        if(string.IsNullOrWhiteSpace(question))question=VendorPromptValue(dialog,0);
        if(!VendorButtonVisible(yes->YesButton) || !VendorButtonVisible(yes->NoButton))
        {VendorWait(selected,"waiting for both confirmation buttons");return;}
        var check=VendorCheckbox(yes);
        bool hasBox=check!=null;
        string box=hasBox?VendorLabel(check,dialog,8):"";
        bool warning=hasBox && VentureVendorPrompt.Warning(question,box,
            VendorLabel(yes->YesButton,dialog,1),VendorLabel(yes->NoButton,dialog,2));
        bool named=!hasBox && VentureGearPolicy.Prompt(question,ExchangeItemName(item),price);
        if(!named && !warning)
        {
            VendorWait(selected,"unverified shop "+(hasBox?"warning":"prompt")+" · "+question);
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
            if(selected.Order.NeedsItemName)
            {VendorWait(selected,"shop changed before an unnamed equipment warning");return;}
            var agent=AgentShop.Instance();
            bool active=agent!=null && agent->IsAgentActive();
            int index=active?agent->SelectedItemIndex:-1,quantity=active?agent->SelectedItemStackSize:0;
            bool single=DataManager.GetExcelSheet<Lumina.Excel.Sheets.Item>().GetRowOrDefault(item)?.StackSize==1;
            if(!selected.Order.Warning((nint)yes,row,matches,single,active,index,quantity))
            {
                VendorWait(selected,$"selection mismatch · expected row {row} × 1 · observed {index} × {quantity}");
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
            if(!check->IsEnabled){VendorWait(selected,"waiting for the equipment checkbox to enable");return;}
            selected.Checked=true;
            bool previous=helperReplaying;
            helperReplaying=true;
            try{check->SetChecked(true);}finally{helperReplaying=previous;}
            if(!yes->YesButton->IsEnabled && check->IsChecked)
            {
                var evt=KeyboundButtonEvent(check);
                if(evt!=null)SendKeyboundButtonEvent(dialog,evt);
            }
        }
        else if(step is VendorPromptStep.Equipment or VendorPromptStep.Price)
        {
            var evt=KeyboundButtonEvent(yes->YesButton);
            if(evt==null){VendorWait(selected,"waiting for the confirmation button action");return;}
            if(step==VendorPromptStep.Equipment)selected.EquipmentSent=true;else selected.PriceSent=true;
            selected.Order.Confirmed(Environment.TickCount64);
            SendKeyboundButtonEvent(dialog,evt);
        }
        else
        {
            VendorWait(selected,warning && !check->IsChecked?"waiting for the checkbox to stay checked":
                !yes->YesButton->IsEnabled?"waiting for OK to enable":"waiting for the shop to finish");
            return;
        }
        selected.Wait="";
        ventureStatus=$"{SearchItemName(item)} · {price:N0} gil · "+(step==VendorPromptStep.Check?
            "equipment warning checked":"waiting for purchase receipt");
        RecordTravelPrompt("Verified vendor prompt",new{item,price,row,step=step.ToString(),vendor=selected.Vendor});
        run.Next=now.AddMilliseconds(450);
    }
}
