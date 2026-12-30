using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.Game.UI;
using FFXIVClientStructs.FFXIV.Client.UI;
using FFXIVClientStructs.FFXIV.Client.UI.Agent;
using FFXIVClientStructs.FFXIV.Component.GUI;

namespace EquinoxCompanion;

public sealed partial class Plugin
{
    private enum GcHandInStep { List, Request, Pick, Inserted, Reward, Receipt }
    private sealed class GcHandIn(string character,ulong owner,long reset,GcRequest[] rows,bool allowHq)
    {
        public readonly string Character=character;
        public readonly ulong Owner=owner;
        public readonly long Reset=reset;
        public readonly bool AllowHq=allowHq;
        public readonly GcRequest[] Rows=rows;
        public VRun? Route;
        public int Index,Sent,Balance,Before,Stack,Slot;
        public uint Officer,Request;
        public InventoryType Bag;
        public bool Hq,TabClicked,HqApproved;
        public string Skipped="";
        public GcHandInStep Step;
        public DateTimeOffset Next,Deadline;
        public GcRequest Row=>Rows[Index];
        public int Tab=>Row.Job<16?0:1;
        public void Go(GcHandInStep step,DateTimeOffset now)
        {
            Step=step;
            Next=now.AddMilliseconds(step==GcHandInStep.List?450:170);
            Deadline=now.AddSeconds(12);
        }
    }
    private GcHandIn? gcHandIn;
    private string gcRequestTurnInStatus="";
    private bool GcRequestTurnInBusy=>gcHandIn!=null;
    private void CancelGcRequestTurnIn()=>EndGcHandIn("Stopped · check the officer window before continuing.");
    private void EndGcHandIn(string reason)
    {
        gcHandIn=null;
        gcRequestTurnInStatus=reason;
    }
    private void BeginGcRequestTurnIn(string characterId,long resetUnix,int job,uint itemId,int quantity,bool allowHq=false)=>
        BeginGcRequestTurnIn(characterId,resetUnix,[new GcRequest(job,itemId,quantity,false,false,0,0)],allowHq);
    private unsafe void BeginGcRequestTurnIn(string characterId,long resetUnix,GcRequest[] requests,bool allowHq=false,VRun? route=null)
    {
        if(GcRequestTurnInBusy)return;
        var now=DateTimeOffset.UtcNow;
        var rows=requests.Where(r=>!r.Done).OrderBy(r=>r.Job).ToArray();
        if(!GcRequestPolicy.Valid(rows) || resetUnix!=GcRequestPolicy.NextReset(now.ToUnixTimeSeconds()) ||
            resetUnix!=GcPanelDay())
        {EndGcHandIn("Refresh today's supply and provisioning requests.");return;}
        if(!Player.IsLoaded || CurrentSharedCharacter()?.Id!=characterId || Player.HomeWorld.RowId!=Player.CurrentWorld.RowId ||
            !GcHandInContext(route,characterId) || WorkshopInProgress)
        {EndGcHandIn("Use the selected character on their Home World after other work finishes.");return;}
        var officer=SellerAddon("GrandCompanySupplyList");
        if(officer==null || !TryReadGcRequests(out var current))
        {EndGcHandIn("Open Supply and Provisioning Missions at your Personnel Officer.");return;}
        if(VisibleFollowAddon("Request") || VisibleFollowAddon("GrandCompanySupplyReward") || VisibleFollowAddon("SelectYesno"))
        {EndGcHandIn("Close the existing request or confirmation first.");return;}
        if(rows.Any(r=>!current.Any(live=>SameGcRequest(live,r))))
        {EndGcHandIn("The officer's requests changed. Refresh the list.");return;}
        gcHandIn=new(characterId,Player.ContentId,resetUnix,rows,allowHq){Officer=officer->Id,Route=route};
        gcHandIn.Go(GcHandInStep.List,now);
        gcRequestTurnInStatus="Checking daily requests…";
    }
    private static bool SameGcRequest(GcRequest live,GcRequest row)=>
        live.Job==row.Job && live.Item==row.Item && live.Quantity==row.Quantity;
    private void AdvanceGcHandIn(GcHandIn run,DateTimeOffset now,string? skip=null)
    {
        if(run.Route is {} route)
        {
            if(skip==null)route.TurnedIn++;
            VentureNote(route.Target.Name,SearchItemName(run.Row.Item)+" · "+(skip??"GC hand-in verified"),run.Row.Item,skip==null?run.Row.Quantity:0);
        }
        if(skip==null)run.Sent++;
        else run.Skipped=SearchItemName(run.Row.Item)+" · "+skip;
        if(++run.Index>=run.Rows.Length)
        {
            if(run.Route?.Visit is {} visit)visit.DailyVerified=true;
            EndGcHandIn($"Verified {run.Sent}/{run.Rows.Length} turn-ins"+(run.Skipped==""?"":" · Last skipped · "+run.Skipped));
            return;
        }
        run.Request=0;
        run.TabClicked=run.HqApproved=false;
        run.Go(GcHandInStep.List,now);
    }
    private unsafe void TickGcRequestTurnIn(DateTimeOffset now)
    {
        if(gcHandIn is not {} run || now<run.Next)return;
        run.Next=now.AddMilliseconds(150);
        try
        {
            if(!Player.IsLoaded || run.Owner==0 || run.Owner!=Player.ContentId || CurrentSharedCharacter()?.Id!=run.Character ||
                Player.HomeWorld.RowId!=Player.CurrentWorld.RowId || run.Reset!=GcRequestPolicy.NextReset(now.ToUnixTimeSeconds()) ||
                run.Reset!=GcPanelDay() || !GcHandInContext(run.Route,run.Character) || WorkshopInProgress)
            {EndGcHandIn("Character, daily reset or active task changed. Check the officer window.");return;}
            gcRequestTurnInStatus=$"{run.Index+1}/{run.Rows.Length} · {SearchItemName(run.Row.Item)} · {run.Step}";
            if(now>=run.Deadline)
            {EndGcHandIn("Could not verify "+gcRequestTurnInStatus+". Check the officer window before continuing.");return;}
            if(GcRequestOwner(out _))ProcessGcHandIn(run,now);
        }
        catch(Exception e){EndGcHandIn("Stopped at the officer · "+e.Message);}
    }
    // Never let the picker substitute a different copy or use the Armoury Chest.
    // Check protections both before opening the request and before submitting it.
    private unsafe bool GcBagStack(GcHandIn run,bool bind)
    {
        var inv=InventoryManager.Instance();
        var row=run.Row;
        if(inv==null || VS.Protect.Contains(row.Item) ||
            DataManager.GetExcelSheet<Lumina.Excel.Sheets.Item>().GetRowOrDefault(row.Item) is not {} data ||
            data.IsCollectable)return false;
        bool gear=data.EquipSlotCategory.RowId!=0;
        if(gear && (RelicGearPolicy.Protected(row.Item,data.Rarity,true) ||
            SupplyGearSets()?.Contains(row.Item)!=false ||
            GearProtections().DeliveryExclusion(row.Item,OrganizeCategory(row.Item))!=null))return false;
        bool found=false;
        for(int b=0;b<4;b++)
        {
            var bag=inv->GetInventoryContainer((InventoryType)b);
            if(bag==null || !bag->IsLoaded || bag->Size!=35 || bag->Items==null)return false;
            for(int i=0;i<bag->Size;i++)
            {
                var item=&bag->Items[i];
                if(item->IsSymbolic || item->ItemId!=row.Item || item->Quantity<row.Quantity)continue;
                bool hq=item->Flags==InventoryItem.ItemFlags.HighQuality;
                if((hq ? !run.AllowHq : item->Flags!=InventoryItem.ItemFlags.None) ||
                    gear && (!PlainPiece(item,hq) || item->Condition<30000))continue;
                if(!bind)
                {
                    if(run.Bag==(InventoryType)b && run.Slot==i && run.Hq==hq && run.Stack==item->Quantity)found=true;
                    continue;
                }
                if(found && (!hq || run.Hq))continue;
                run.Bag=(InventoryType)b;run.Slot=i;run.Hq=hq;run.Stack=item->Quantity;found=true;
            }
        }
        return found;
    }
    private unsafe bool GcOfferMatches(GcHandIn run)
    {
        var inventory=InventoryManager.Instance();
        if(inventory==null)return false;
        var handIn=inventory->GetInventoryContainer(InventoryType.HandIn);
        if(handIn==null || !handIn->IsLoaded || handIn->Items==null || handIn->Size<1)return false;
        var offered=handIn->GetInventorySlot(0);
        if(offered==null)return false;
        if(offered->IsSymbolic)
        {
            // The live bag stack at this exact address was rechecked this frame.
            return offered->LinkedInventoryType==(ushort)run.Bag && offered->LinkedItemSlot==run.Slot;
        }
        if(offered->ItemId!=run.Row.Item || offered->Quantity<run.Row.Quantity ||
            offered->Flags!=(run.Hq?InventoryItem.ItemFlags.HighQuality:InventoryItem.ItemFlags.None))return false;
        if(DataManager.GetExcelSheet<Lumina.Excel.Sheets.Item>().GetRowOrDefault(run.Row.Item) is not {} item)return false;
        // An unlinked equipment copy gives no proof of its original slot.
        return item.EquipSlotCategory.RowId==0 || PlainPiece(offered,run.Hq) &&
            SupplySlots()?.Values.Count(id=>id==run.Row.Item)==1;
    }
    private unsafe void ProcessGcHandIn(GcHandIn run,DateTimeOffset now)
    {
        var row=run.Row;
        var funds=SupplyFunds();
        var reward=(AddonGrandCompanySupplyReward*)SellerAddon("GrandCompanySupplyReward");
        var request=(AddonRequest*)SellerAddon("Request");
        var yes=(AddonSelectYesno*)SellerAddon("SelectYesno");
        var officer=(AddonGrandCompanySupplyList*)SellerAddon("GrandCompanySupplyList");
        if(funds.Company==0 || funds.Max<=0 || funds.Balance<0)return;
        if(officer!=null && (officer->Id!=run.Officer ||
            run.Step is not (GcHandInStep.List or GcHandInStep.Receipt) && officer->SelectedTab!=run.Tab))
        {EndGcHandIn("Officer window or tab changed. Review the request.");return;}
        if(run.Step==GcHandInStep.Receipt)
        {
            if(reward!=null || request!=null || yes!=null || officer==null || funds.Balance<=run.Balance ||
                !TryReadGcRequests(out var after) || !after.Any(r=>SameGcRequest(r,row) && r.Done) ||
                RetrievalHeld(row.Item,run.Hq?RetrievalQuality.HqOnly:RetrievalQuality.NqOnly)!=run.Before-row.Quantity)return;
            var current=CurrentSharedCharacter();
            if(current==null || !GcSave(current,GcRequestPolicy.Save(GcSnapshot(run.Character),now.ToUnixTimeSeconds(),true,after)))
            {EndGcHandIn("Check the hand-in receipt. Character synchronization changed.");return;}
            AdvanceGcHandIn(run,now);return;
        }
        if(run.Step==GcHandInStep.List)
        {
            if(reward!=null || request!=null || yes!=null)
            {EndGcHandIn("An unrelated request is open.");return;}
            if(officer==null || !TryReadGcRequests(out var live))return;
            var entry=live.FirstOrDefault(r=>SameGcRequest(r,row));
            if(entry==null){EndGcHandIn("Officer request changed. Refresh the list.");return;}
            if(entry.Done){AdvanceGcHandIn(run,now,"already submitted");return;}
            if(!GcBagStack(run,true))
            {AdvanceGcHandIn(run,now,"need one complete unprotected stack of an allowed quality in bags");return;}
            if(entry.Seals<=0 || entry.Seals>1000000 ||
                VentureRewardPolicy.SealRoom(entry.Seals*(run.Hq?2:1))>funds.Max-funds.Balance)
            {AdvanceGcHandIn(run,now,"check seal room");return;}
            if(officer->SelectedTab!=run.Tab)
            {
                if(run.TabClicked)return;
                var tab=run.Tab==0?officer->SupplyRadioButton:officer->ProvisioningRadioButton;
                if(VentureClick(&officer->AtkUnitBase,(AtkComponentButton*)tab))
                {run.TabClicked=true;run.Next=now.AddMilliseconds(600);}
                return;
            }
            var list=officer->SupplyProvisioningList;
            var supply=AgentGrandCompanySupply.Instance();
            if(supply==null || supply->SelectedTab!=run.Tab || list==null || list->OwnerNode==null ||
                !list->OwnerNode->AtkResNode.IsVisible() || list->ListLength is <1 or >8 ||
                run.Tab==1 && list->ListLength>3)return;
            // Display order can differ from the fixed job order. Match the
            // active tab's item and quantity columns before selecting a row.
            static int Column(AtkUnitBase* panel,int offset)
            {
                if(panel->AtkValues==null || offset>=panel->AtkValuesCount)return -1;
                var value=panel->AtkValues[offset];
                return value.Type is AtkValueType.Int or AtkValueType.UInt ? value.Int : -1;
            }
            int index=-1;
            for(int i=0;i<list->ListLength;i++)
            {
                int item=Column(&officer->AtkUnitBase,425+i),quantity=Column(&officer->AtkUnitBase,385+i);
                if(item<0 || quantity<0)return;
                if(item!=row.Item || quantity!=row.Quantity)continue;
                if(index>=0){EndGcHandIn("More than one officer row matches "+SearchItemName(row.Item)+".");return;}
                index=i;
            }
            if(index<0)return;
            run.Balance=funds.Balance;
            run.Before=RetrievalHeld(row.Item,run.Hq?RetrievalQuality.HqOnly:RetrievalQuality.NqOnly);
            run.Go(GcHandInStep.Request,now);
            VentureCallback(&officer->AtkUnitBase,1,index,true);return;
        }
        if(funds.Balance!=run.Balance || !GcBagStack(run,false) ||
            RetrievalHeld(row.Item,run.Hq?RetrievalQuality.HqOnly:RetrievalQuality.NqOnly)!=run.Before)
        {EndGcHandIn("Seal balance, protection or bag stack changed. Review the request.");return;}
        if(yes!=null)
        {
            var prompt=WorkshopPolicy.NormalizePrompt(yes->PromptText==null?"":TravelMenuText(yes->PromptText->NodeText.StringPtr)??"");
            var quality=DataManager.GetExcelSheet<Lumina.Excel.Sheets.Addon>().GetRowOrDefault(102434)?.Text.ExtractText()??"";
            if(run.Step!=GcHandInStep.Reward || !run.Hq || !run.AllowHq || reward!=null ||
                prompt.Length==0 || prompt!="Do you really want to trade a high-quality item?" &&
                prompt!=WorkshopPolicy.NormalizePrompt(quality))
            {EndGcHandIn("Unexpected confirmation. Review it in game.");return;}
            if(!run.HqApproved && NativeEventButton((AtkUnitBase*)yes,yes->YesButton))run.HqApproved=true;
            return;
        }
        if(run.Step==GcHandInStep.Reward)
        {
            if(request!=null || reward==null)return;
            var values=reward->AtkUnitBase.AtkValues;
            if(values==null || reward->AtkUnitBase.AtkValuesCount<=4 || ((int)values[4].Type&15) is not (8 or 10) ||
                values[4].String.Value==null)return;
            string Clean(string text)
            {
                var name=text.Replace("\u00ad","").Trim();
                return run.Hq?name.TrimEnd('\ue03c').TrimEnd():name;
            }
            var full=Clean(TravelMenuText(values[4].String.Value)??"");
            if(!VentureReceiptPolicy.DeliveryName(Clean(ExchangeItemName(row.Item)),
                TravelNodeText(&reward->UldManager).Select(Clean),full))return;
            if(VentureClick(&reward->AtkUnitBase,reward->DeliverButton))run.Go(GcHandInStep.Receipt,now);
            return;
        }
        if(reward!=null){EndGcHandIn("Unexpected reward dialog. Check the selected item.");return;}
        var agent=AgentNpcTrade.Instance();
        var ui=UIState.Instance();
        if(request==null || agent==null || !agent->IsAgentActive() || agent->GetAddonId()!=request->Id || ui==null)return;
        var trade=&ui->NpcTrade;
        if(trade->Requests.Count!=1 || request->EntryCount!=1 || trade->Requests.Items[0].ItemId!=row.Item ||
            trade->Requests.Items[0].RequiredQuantity!=row.Quantity || trade->Requests.Items[0].WantCollectible ||
            trade->Requests.Items[0].WantMateriaFilledSlots!=0 || run.Request!=0 && run.Request!=request->Id)
        {EndGcHandIn("Requested item, quantity or window changed. Nothing submitted.");return;}
        if(run.Step==GcHandInStep.Request)
        {
            if(agent->SelectedTurnInSlot>=0 || request->HandOverButton!=null && request->HandOverButton->IsEnabled)
            {EndGcHandIn("An item is already selected. Review the request.");return;}
            run.Request=request->Id;
            run.Go(GcHandInStep.Pick,now);
            agent->SelectTurnInSlot(0);return;
        }
        if(run.Step==GcHandInStep.Pick)
        {
            if(agent->SelectedTurnInSlot!=0 || agent->SelectedTurnInSlotItemOptions is <1 or >140)return;
            for(int i=0;i<agent->SelectedTurnInSlotItemOptions;i++)
            {
                var item=agent->SelectedTurnInSlotItemOptionValues[i].Value;
                if(item==null || item->IsSymbolic || item->ItemId!=row.Item || item->Container!=run.Bag ||
                    item->Slot!=run.Slot || item->Quantity!=run.Stack ||
                    (item->Flags==InventoryItem.ItemFlags.HighQuality)!=run.Hq)continue;
                var args=stackalloc AtkValue[4];
                for(int j=0;j<4;j++)args[j]=new(){Type=AtkValueType.Int};
                args[1].Int=i;
                var result=new AtkValue();
                run.Go(GcHandInStep.Inserted,now);
                agent->ReceiveEvent(&result,args,4,1);return;
            }
            EndGcHandIn("The chosen bag stack is unavailable in this request.");return;
        }
        if(agent->SelectedTurnInSlot>=0 || request->HandOverButton==null || !request->HandOverButton->IsEnabled)return;
        if(!GcOfferMatches(run)){EndGcHandIn("Could not verify the offered stack. Review the hand-in.");return;}
        if(NativeEventButton((AtkUnitBase*)request,request->HandOverButton))run.Go(GcHandInStep.Reward,now);
    }
}
