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
    private readonly Dictionary<string,DateTimeOffset> supplyRetry=[];
    private sealed class SupplyVisit(int company, bool after, bool delivery, SupplyForecast forecast)
    {
        public readonly int Company=company;
        public readonly bool After=after;
        public bool Delivery=delivery,Teleported,Shard,Tab,Rank,Category,Asked,FilterRequested,FilterVerified;
        public bool RestockStarted;
        public VentureMaterialQuote? Material;
        public Guid SharedPlan;
        public string WorkshopKey="";
        public VentureOfficerApproach Approach=new();
        public bool PreferMaterials;
        public GcMaterialPage Page=new();
        public string MaterialIssue="";
        public string MaterialHold="";
        public readonly HashSet<uint> UnavailableMaterials=[];
        public SupplyForecast Forecast=forecast;
        public bool DailyStarted,DailyVerified;
        public int Before,Seals,Amount,Delivered;
        public readonly ExpertDeliveryScan Scan=new();
        public readonly HashSet<uint> QualityChecks=[];
        public uint ShopItem;
        public ulong Npc;
        public SupplyPiece? Piece,RoomFor;
        public int RoomRemaining;
        public int? RoomRewardLimit;
        public bool RoomStarted;
        public void SwitchOfficer(bool delivery,DateTimeOffset now)
        {
            Delivery=delivery;
            Approach=new();
            Tab=Rank=Category=Asked=FilterRequested=FilterVerified=false;
            Scan.Reset();Npc=0;Piece=null;Confirming=[];BeforeDelivery=null;
            To(SupplyPhase.Reach,now);
        }
        public SupplyPiece[]? Approved;
        public SupplyPiece[] Confirming=[];
        public Dictionary<(int Bag,int Slot),uint>? BeforeDelivery;
        public string DeliveryWait="";
        public SupplyPhase Phase;
        public DateTimeOffset Changed;
        public void To(SupplyPhase phase,DateTimeOffset now){Phase=phase;Changed=now;DeliveryWait="";}
    }
    private bool BeginSupply(VRun run,DateTimeOffset now,bool after)
    {
        var cid=run.Target.Id;
        var mode=run.Request.Action;
        bool auto=mode==SupplyAction.Normal,cleanup=mode==SupplyAction.Cleanup;
        SupplyPiece[]? selection=mode switch{
            SupplyAction.Normal or SupplyAction.Cleanup=>null,
            SupplyAction.Delivery=>run.Request.Batch??[],
            _=>supplyApproved
        };
        bool referencesOnly=false;
        IEnumerable<SupplyPiece> Preview()=>SupplyPreview(cid,delivery:run).Where(p=>
            (!referencesOnly || p.Automatic && run.BellPrices.TryGetValue(p.Receipt!,out var proof) &&
                proof.Matches(run.Owner,Player.HomeWorld.RowId,p,now)) &&
            (!cleanup || VentureRewardPolicy.InRun(p,run.Request.Batch)) &&
            (!cleanup || !after || VentureRewardPolicy.AfterListing(p,run.CleanupApproved,run.BellPrices)) &&
            (p.Receipt==null || !run.SaleHolds.Contains(p.Receipt)));
        if(run.Request.Joint || run.Request.AtBell || mode is SupplyAction.Scan or SupplyAction.Prepare or SupplyAction.Post ||
            (auto && !run.PendingDelivery && !(after && run.CheckFunding) && supplyRetry.GetValueOrDefault(cid)>now))return false;
        var cfg=SupplyFor(cid);
        if(auto && !cfg.Enabled)return false;
        bool Skip(string reason,bool empty=false)
        {
            run.PendingDelivery=false;
            if(cleanup){run.Supplied=true;VentureNote(run.Target.Name,reason);return false;}
            if(empty)supplyEmpty.Add(cid);else supplyEmpty.Remove(cid);
            supplyRetry[cid]=now.AddMinutes(20);
            if(auto){VentureNote(run.Target.Name,reason);return false;}
            SkipVentureStop(run,now,reason);return true;
        }
        if(VS.Review.Contains(cid))return Skip("Supplies on hold · "+VS.ReviewMessage(cid));
        if(Player.CurrentWorld.RowId!=Player.HomeWorld.RowId)return Skip("Visit the home world for supplies");
        SupplyObserve(cid);
        var (gc,rank,balance,max)=SupplyFunds();
        var roster=VSnapshot(cid);
        var f=roster==null?default:Forecast(cid,roster with{Tokens=VentureTokens()});
        bool shop=mode==SupplyAction.Shop;
        bool low=f.NeedsRestock(cfg);
        bool tight=auto && (VentureRewardPolicy.LowSpace(VentureSpace()) || run.CleanupSpace);
        // Read the returned retainer's real level before pricing a switch
        // from an 18-hour exploration to an hourly Quick Exploration.
        if(auto && !after && !tight && !run.PendingDelivery && roster!=null &&
            VentureSpace()>=5 && (VentureReturnChangesRate(cid,roster) || f.UsesReserve(cfg,f.DispatchCost)))return false;
        // No approved gear, price check, exchange or officer dialog is
        // carried through an FC chest journey. Restart from live data.
        bool materialTrip=auto && !low && (tight || run.PendingDelivery || after && workshopHelp!=null) &&
            CanAddMaterialTrip(run);
        if((cleanup || materialTrip) &&
            BeginMaterialChestCheck(run,now))return true;
        int today=SupplyToday(cid);
        bool canBuy=f.Buy(cfg,balance,today)>0;
        bool needsSeals=auto && f.NeedsDeliveryForRestock(cfg,balance,today,VS.Recovering.Contains(cid));
        // Finish a cheap reward already checked at the bell, even if a sale
        // freed up space or there are enough seals to buy Ventures. Do not
        // extend that exception to any other gear or wake an idle character.
        referencesOnly=auto && !tight && !needsSeals && run.PendingDelivery && CanUseWorldPrice(run,cfg) &&
            run.BellPrices.Count>0;
        if(auto && !low && !tight && !referencesOnly)
        {
            // The bell may have brought back some of the shortage. Quote
            // after the last reward, never before the first collection.
            if(!after || !materialTrip || gc==0 || balance>max || VentureSpace()<5 || !cfg.WorkshopMaterials ||
                workshopHelp is not {Id:var id} || id==Guid.Empty ||
                NextVentureMaterial(run,balance,[],false,id) is not {} shared)return false;
            StartWorkshopShop(run,now,gc,balance,shared);
            return true;
        }
        bool mayDeliver=cfg.Deliver && rank>=6 && max>0 && balance>=0 && balance<=max && (mode==SupplyAction.Delivery || cleanup ||
            tight || needsSeals || referencesOnly);
        if(needsSeals && mayDeliver && f.DispatchGap(cfg)>0 && run.PriceCheck==null &&
            (!RewardInventoryReady(now) || !VentureInventorySettled() || SupplySlots()==null))
        {
            ventureStatus=run.Target.Name+" · checking venture rewards before restocking";
            return true;
        }
        // Run this before filtering by Automatic. Only a verified price for
        // this drop in the current run can satisfy the price check.
        // Price the manual batch even if this character can only sell. The
        // decision to buy Ventures comes after price checks and any listings.
        bool price=mayDeliver || cleanup && !after;
        if(price && cfg.SaleLimit>0 && run.PriceCheck==null){
            var market=VentureMarket.Candidates(Preview(),cfg.SaleLimit,selection);
            run.PriceCheck=ventureMarket.Begin(Player.ContentId,Player.HomeWorld.RowId,market,now,run.BellPrices);
            if(run.PriceCheck!=null)previewRefresh=0;
        }
        if(price && run.PriceCheck is {Done:false} pending){
            ventureStatus=run.Target.Name+" · Checking home market · "+pending.Offset+"/"+pending.Items.Length+
                " · "+SearchItemName(pending.Items[pending.Offset]);
            return true;
        }
        run.PendingDelivery=false;
        var check=run.PriceCheck;
        run.PriceCheck=null;
        SupplyPiece[] approved=mayDeliver?VentureMarket.Approve(Preview(),selection,
            check,Player.ContentId,Player.HomeWorld.RowId):[];
        // A later price refresh must not turn a failed or unavailable sale
        // into a hand-in. Preserve only exact drops already cleared for GC.
        if(cleanup && !after && check is {Done:true,Aborted:false} && PostingBlock(cfg)==""){
            var compare=Preview().Where(p=>check.Tracks(run.Owner,Player.HomeWorld.RowId,p) &&
                VentureRewardPolicy.CanCompare(p,cfg,ventureMarket,Player.HomeWorld.RowId,now)).ToArray();
            if(compare.Length>0){
                run.CleanupQuote=check;
                run.CleanupApproved=approved;
                run.SupplyAfterPost=true;
                VentureNote(run.Target.Name,$"Home market · {check.Items.Length} checked · {compare.Length} to compare at a retainer · {approved.Length} ready for GC");
                return false;
            }
        }
        if(check!=null){
            int eligible=approved.Count(p=>p.Market);
            int kept=check.Items.Count(id=>!approved.Any(p=>p.Id==id));
            VentureNote(run.Target.Name,$"Gear prices · {check.Received.Count}/{check.Items.Length} priced · "+
                $"{cfg.SaleLimit:N0} gil limit · {eligible} eligible pieces · {kept} item types kept");
            foreach(var id in check.Items.Where(id=>!approved.Any(p=>p.Id==id)).Take(5)){
                string why=check.Received.Contains(id)?ventureMarket.Block(check.World,id,cfg.SaleLimit,now):"Price unavailable";
                VentureNote(run.Target.Name,$"Kept {SearchItemName(id)} · "+(why==""?"Gear or eligibility changed":why));
            }
        }
        bool deliver=approved.Length>0;
        VentureMaterialQuote? material=null;
        if(!shop)
        {
            // A ready retainer may supply the missing gear. Leave the post-bell check available.
            if(auto && !deliver && !canBuy && !after && (f.DispatchGap(cfg)==0 && f.Tokens>f.For(cfg.Reserve) ||
                roster?.Rows.Any(r=>r.Task>0 && r.Return<=SupplyNow && VOrder(VK(cid,r)).Enabled)==true))return false;
            if(gc==0 || rank==0 || max<=0)return Skip("Grand Company balance unavailable");
            if(!deliver && cleanup && f.RestockBatch(cfg,balance,today)==0 &&
                (material=NextVentureMaterial(run,balance,[],true))==null)
                return Skip("No eligible turn-ins · "+f.RestockHold(cfg,balance,today));
            if(!deliver && material==null && (mode==SupplyAction.Delivery || !canBuy || auto && !low))
                return Skip(auto && low && mayDeliver?DeliveryWaitReason(cid,balance,cfg):
                    "No eligible delivery or purchase within limits",auto && low && mayDeliver);
        }
        else
        {
            var needed=StarterNeeds(cid);
            if(!needed.Any(x=>x.Missing>0))return Skip("No missing starter gear");
            if(needed.Any(x=>x.Missing>starterQuote.GetValueOrDefault(x.Item)))return Skip("Starter list changed. Review the new cost.");
        }
        supplyEmpty.Remove(cid);
        if(auto && f.DispatchGap(cfg)>0)
            VentureNote(run.Target.Name,$"Ready assignments cost {f.DispatchCost} Ventures · {f.Tokens} in bags · reserve target {f.For(cfg.Reserve)} · "+
                (deliver?"checking Expert Delivery":"buying with existing seals"));
        if(auto && deliver && canBuy && !tight)
            VentureNote(run.Target.Name,$"Recovery · checking {approved.Length} verified venture rewards before restocking · {balance:N0} seals, {cfg.KeepSeals:N0} protected");
        run.Supplied=true;
        if(after)
        {
            run.SupplyAfterPost=false;
            if(auto)run.FundingChecked=true;
        }
        run.Visit=new(gc,after,deliver,f){Material=material,PreferMaterials=material!=null,Seals=balance,
            SharedPlan=material?.Plan??Guid.Empty,WorkshopKey=material?.WorkshopKey??""};
        if(deliver)run.Visit.Approved=approved;
        run.Visit.To(SupplyPhase.Reach,now);
        run.Go(VStage.Supplies,now,300);
        ventureStatus=run.Target.Name+" · "+(shop?"Starter equipment":deliver?"Expert Delivery":material!=null?"GC materials":"Restocking Ventures");
        return true;
    }
    private void EndSupply(VRun run,DateTimeOffset now,string reason)
    {
        var v=run.Visit!;
        if(run.Walking){StopIndependentWalk("Supply stop finished");run.Walking=false;}
        if(v.Shard && nativeAethernetTrip!=null)StopNativeAethernet(reason);
        run.Visit=null;
        var cid=run.Target.Id;
        if(IsWorkshopGcTrip(run))
        {
            SupplyObserve(cid);
            string message="Workshop GC · "+reason+run.MaterialResult;
            if(workshopSplit is {} split && split.Gc.Trip==run)
            {
                split.Gc.Released=true;
                split.Gc.Note=message;
            }
            StopVentures(message);
            return;
        }
        if(run.Request.Daily!=null)
        {
            if(!v.DailyVerified){run.Skipped++;run.LastSkip=reason;}
            VentureNote(run.Target.Name,reason);
            run.Go(VStage.Leave,now,40);
            return;
        }
        supplyRetry[cid]=now.AddMinutes(20);
        SupplyObserve(cid);
        var fresh=CaptureVentures(run.Target,now);
        if(v.Forecast.Known && VentureTokens()>=v.Forecast.For(SupplyFor(cid).Resume) && VS.Recovering.Remove(cid))
            VentureNote(run.Target.Name,"Recovery complete · saved assignments restored");
        VentureNote(run.Target.Name,reason);
        // A collection may have provided the first eligible hand-in. Retry
        // only withheld orders, once, and only after a verified purchase.
        if(run.Request.Action==SupplyAction.Normal && v.After && v.RestockStarted &&
            !run.RetriedAfterRestock && run.FundingHolds.Count>0 && fresh!=null &&
            !VS.Review.Contains(cid))
        {
            var cfg=SupplyFor(cid);
            var forecast=Forecast(cid,fresh);
            bool retry=false;
            foreach(var row in fresh.Rows)
            {
                if(!run.FundingHolds.Contains(row.Id) || row.Task!=0)continue;
                var key=VK(cid,row);
                var next=NextVenture(key,row,VOrder(key));
                if(next==null || next.Block(row)!="" || !VOrder(key).Enabled || !cfg.Enabled || !cfg.Buy ||
                    !cfg.Valid() || !forecast.Known || !forecast.CanAssign(cfg,next.Cost,true))continue;
                run.Done.Remove(row.Id);
                retry=true;
            }
            if(retry)
            {
                run.RetriedAfterRestock=true;
                run.Forecast=null;
                run.Helpers.Clear();
                run.Location=0;run.Bell=0;run.PublicBell=false;
                run.BellComplete=false;
                VentureNote(run.Target.Name,"Purchase verified · returning to the bell for held assignments");
                run.Go(VStage.Prepare,now,120);
                return;
            }
        }
        if(run.Request.Action==SupplyAction.Cleanup && !v.After){run.Go(VStage.Prepare,now,120);return;}
        if(v.After || run.Request.Action!=SupplyAction.Normal)run.Go(VStage.Leave,now,40);
        else run.Go(VStage.Prepare,now,120);
    }
    private static unsafe bool SupplyRadio(AtkUnitBase* addon,uint id)
    {
        var node=addon->GetNodeById(id);
        return node!=null && VentureClick(addon,(AtkComponentButton*)node->GetAsAtkComponentRadioButton());
    }
    private unsafe void SupplyReach(VRun run,SupplyVisit v,DateTimeOffset now)
    {
        bool shop=run.Request.Action==SupplyAction.Shop;
        var needs=shop?StarterNeeds(run.Target.Id).FirstOrDefault(x=>x.Missing>0):null;
        if(shop && needs==null){EndSupply(run,now,"Starting gear ready");return;}
        var (npc,zone,crystal,point)=v.Company switch{
            1=>(1002387u,128u,41u,new Vector3(93,40,75)),
            2=>(1002393u,132u,2u,new Vector3(-67,0,-8)),
            _=>(1002390u,130u,9u,new Vector3(-141,4,-106))};
        if(shop)
        {
            v.ShopItem=needs!.Item;
            npc=needs.Job is 16 or 17 or 18?1000218u:1000217u;
            zone=133;crystal=26;point=new(160,15,-45);
        }
        else if(v.Delivery)npc++;
        if(v.Shard)
        {
            if(nativeAethernetTrip!=null){ventureStatus=nativeAethernetStatus;return;}
            v.Shard=false;
            if(!nativeAethernetSucceeded){EndSupply(run,now,"Supply travel failed · "+nativeAethernetStatus);return;}
        }
        if(WorkflowTravelActive() || WorkflowWait(now)!=null || Objects.LocalPlayer is not {} self)return;
        if(Client.TerritoryType!=zone)
        {
            if(v.Teleported)return;
            v.Teleported=true;
            if(crystal is 26 or 41)
            {
                if(!BeginNativeAethernet(crystal,out var why)){EndSupply(run,now,why);return;}
                v.Shard=true;
            }
            else if(!RequestNativePublicTeleport(crystal)){EndSupply(run,now,"Company teleport unavailable");return;}
            run.Next=now.AddSeconds(2);return;
        }
        var target=Objects.FirstOrDefault(x=>x.Address!=0 && x.ObjectKind==ObjectKind.EventNpc && x.BaseId==npc && x.IsTargetable);
        if(target==null || !TargetWithinInteractionRange(target))
        {
            if(target==null && Vector3.Distance(self.Position,point)<7){EndSupply(run,now,"Supply NPC unavailable");return;}
            run.Walking=true;
            if(shop && WalkVentureMarket(run,self.Position,target?.Position??point,now,npc))return;
            if(!shop && zone==132)
            {
                var waypoint=v.Approach.Step(zone,npc,self.Position,now);
                if(v.Approach.Blocked)
                {
                    const string reason="Gridania officer access blocked after trying the west ramp";
                    if(!RecoverVentureTimeout(run,now,reason))EndSupply(run,now,reason);
                    return;
                }
                if(v.Approach.Changed)
                {
                    StopIndependentWalk("Changing the Gridania officer approach");
                    RecordTravelPrompt("Gridania officer approach",new{npc,step=waypoint?.ToString()??"officer"});
                }
                if(waypoint is {} step)
                {
                    ventureStatus=run.Target.Name+" · Gridania officer via the west ramp";
                    IndependentWalk(step,1.1f,now,allowFlight:false,geometryOnly:true,ventureWalk:run);
                    return;
                }
            }
            if(target==null)IndependentWalk(point,4,now,allowFlight:false,geometryOnly:true,ventureWalk:run);
            else IndependentWalk(target.Position,InteractionLimit(target),now,allowFlight:false,interactionTarget:target,useInteractionRegion:true,ventureWalk:run);
            return;
        }
        if(run.Walking){StopIndependentWalk("At supply NPC");run.Walking=false;}
        if(VisibleFollowAddon("GrandCompanyExchange") || VisibleFollowAddon("GrandCompanySupplyList") ||
           VisibleFollowAddon("ShopExchangeCurrencyDialog") || VisibleFollowAddon("GrandCompanySupplyReward") ||
           VisibleFollowAddon("SelectString") || VisibleFollowAddon("SelectIconString") || VisibleFollowAddon("Shop"))return;
        if(Targets.Target?.GameObjectId!=target.GameObjectId){Targets.Target=target;return;}
        v.Npc=target.GameObjectId;
        if(shop)run.Gear.VendorMenu=new();
        v.To(SupplyPhase.Open,now);
        TargetSystem.Instance()->InteractWithObject((FFXIVClientStructs.FFXIV.Client.Game.Object.GameObject*)target.Address,false);
    }
    private unsafe void TickSupplyVisit(VRun run,DateTimeOffset now)
    {
        var v=run.Visit!;
        string cid=run.Target.Id;
        var cfg=SupplyFor(cid);
        bool starter=run.Request.Action==SupplyAction.Shop;
        var funds=SupplyFunds();
        if(!starter && funds.Company!=v.Company || v.Phase is not (SupplyPhase.Reach or SupplyPhase.Exit) && Targets.Target?.GameObjectId!=v.Npc)
        {StopVentures("Supply vendor or company changed. Check the game window.",true);return;}
        if(run.Request.Daily!=null && v.Phase==SupplyPhase.List)
        {
            TickGcTourVisit(run,v,now);
            return;
        }
        if(VisibleFollowAddon("SelectYesno") && v.Phase is not (SupplyPhase.Confirm or SupplyPhase.StarterReceipt) &&
            !(v.Phase==SupplyPhase.Purchased && v.Material!=null))
        {StopVentures("Unexpected prompt during supply visit. Nothing else confirmed.",true);return;}
        if(v.Phase!=SupplyPhase.Reach && now-v.Changed>TimeSpan.FromSeconds(20))
        {
            var reason=v.DeliveryWait!=""?"Expert Delivery timed out · "+v.DeliveryWait:
                v.Phase==SupplyPhase.StarterReceipt && run.Selection is {Wait.Length:>0} pending?
                "Starter purchase unverified · "+pending.Wait+" · no repeat purchase.":
                "Supply step unverified · "+v.Phase+" · check the current menu.";
            if(IsWorkshopGcTrip(run) && v.Phase==SupplyPhase.Open && !VisibleFollowAddon("SelectYesno") &&
                !VisibleFollowAddon("GrandCompanySupplyList") && !VisibleFollowAddon("GrandCompanyExchange") &&
                !VisibleFollowAddon("GrandCompanySupplyReward") && !VisibleFollowAddon("ShopExchangeCurrencyDialog"))
            {EndSupply(run,now,reason);return;}
            if(!RecoverVentureTimeout(run,now,reason))StopVentures(reason,true);
            return;
        }
        if(v.Phase==SupplyPhase.Reach){SupplyReach(run,v,now);return;}
        if(WaitForVentureVendor(run,v.Npc,now))return;
        ventureStatus=run.Target.Name+" · "+(run.Request.Daily!=null?run.Title:starter?"Starter gear":v.Delivery?"Expert Delivery":
            IsWorkshopGcTrip(run)?"Workshop materials":"Venture restock")+" · "+v.Phase;
        var list=(AddonGrandCompanySupplyList*)SellerAddon("GrandCompanySupplyList");
        var shop=SellerAddon("GrandCompanyExchange");
        var menu=SellerAddon("SelectString");
        if(v.Phase==SupplyPhase.Exit)
        {
            if(VisibleFollowAddon("GrandCompanySupplyReward") || VisibleFollowAddon("ShopExchangeCurrencyDialog"))return;
            if(list!=null || shop!=null || VisibleFollowAddon("Shop"))
            {
                if(!v.Asked){CloseSellerAddon(starter?"Shop":v.Delivery?"GrandCompanySupplyList":"GrandCompanyExchange");v.Asked=true;}
                return;
            }
            if(starter && VisibleFollowAddon("SelectIconString") && Targets.Target?.GameObjectId==v.Npc)
            {CloseSellerAddon("SelectIconString");return;}
            if(menu!=null && Targets.Target?.GameObjectId==v.Npc){CloseSellerAddon("SelectString");return;}
            if(WorkflowWait(now)!=null)return;
            if(run.Request.Daily!=null){EndSupply(run,now,gcRequestTurnInStatus);return;}
            if(IsWorkshopGcTrip(run))
            {
                if(v.Delivery && PlanVentureMaterial(run,v,funds.Balance))
                {v.SwitchOfficer(false,now);return;}
                if(!v.Delivery && TryWorkshopGcOfficer(run,v,funds.Balance,now))return;
                EndSupply(run,now,$"{v.Delivered} verified deliveries · {v.UnavailableMaterials.Count} unavailable offers · rechecking stock");
                return;
            }
            if(v.RoomFor is {} blocked)
            {
                if(v.Delivery)
                {
                    v.SwitchOfficer(false,now);
                    ventureStatus=v.Material!=null?"Making seal space · buying materials":"Making seal space · buying Ventures";
                    return;
                }
                if(funds.Max-funds.Balance<VentureRewardPolicy.SealRoom(blocked.Seals))
                {
                    EndSupply(run,now,v.MaterialIssue.Length>0?"Gear kept · "+v.MaterialIssue:
                        "No seal space within purchase limits · remaining gear kept");return;
                }
                v.RoomFor=null;
                v.RoomRemaining=0;v.RoomStarted=false;v.PreferMaterials=false;v.RoomRewardLimit=null;
                v.SwitchOfficer(true,now);
                VentureNote(run.Target.Name,"Seal space verified · resuming Expert Delivery");
                return;
            }
            if(v.Delivery && v.MaterialHold.Length!=0)
            {
                EndSupply(run,now,"No seal space · remaining gear kept · "+v.MaterialHold);
                return;
            }
            if(v.Delivery && run.Request.Action is (SupplyAction.Normal or SupplyAction.Cleanup))
            {
                int tokens=VentureTokens();
                if(tokens<0)return;
                v.Forecast=v.Forecast with{Tokens=tokens};
                int today=SupplyToday(cid);
                int batch=v.Forecast.RestockBatch(cfg,funds.Balance,today);
                if(batch==0 && PlanVentureMaterial(run,v,funds.Balance))
                {
                    v.SwitchOfficer(false,now);return;
                }
                if(batch>0 && !VS.Review.Contains(cid))
                {
                    VentureNote(run.Target.Name,$"Restocking · {tokens} Ventures · {funds.Balance:N0} seals after delivery · next batch {batch}");
                    v.SwitchOfficer(false,now);return;
                }
                if(run.Request.Action==SupplyAction.Cleanup)
                    VentureNote(run.Target.Name,VS.Review.Contains(cid)?"Restock on hold · review pending":v.Forecast.RestockHold(cfg,funds.Balance,today));
            }
            if(starter && StarterNeeds(cid).Any(x=>x.Missing>0))
            {v.Asked=false;v.To(SupplyPhase.Reach,now);return;}
            EndSupply(run,now,starter?"Starter gear purchased":$"Supply visit finished · {v.Delivered} delivered · {VentureTokens()} Ventures");return;
        }
        if(starter){StarterShopTick(run,v,now);return;}
        if(v.Phase==SupplyPhase.Open)
        {
            if(v.Delivery && list!=null)v.To(SupplyPhase.List,now);
            else if(!v.Delivery && shop!=null)v.To(SupplyPhase.Shop,now);
            else if(v.Delivery && menu!=null && !v.Asked)
            {
                string option=DataManager.GetExcelSheet<NativeEventQuestText>(name:"custom/000/ComDefGrandCompanyOfficer_00073").GetRowOrDefault(69)?.Text??"";
                int pick=TransportChoices(menu).FindIndex(x=>RetainerMenuPolicy.Matches(x,option));
                if(pick>=0 && FleetChoiceEnabled(menu,pick)!=false){v.Asked=true;SelectTravelChoice(menu,pick);}
            }
            return;
        }
        v.Asked=false;
        if(run.Request.Daily!=null){StopVentures("Unexpected officer step. Review GC requests.");return;}
        if(v.Delivery)SupplyDeliverTick(run,v,now,funds.Balance,funds.Max);
        else SupplyBuyTick(run,v,now,funds.Balance);
    }
    private void SupplyPending(string cid,string action,bool vendor=false)
    {
        VS.BeginReview(cid,action,vendor);
        ventureDirty=true;
        SaveConfiguration();
    }
    private void SupplyVerified(string cid)
    {
        VS.EndReview(cid);
        receiptReasons.Remove(cid);
        receiptRetry.Remove(cid);
        ventureDirty=true;
    }
    private unsafe void SupplyDeliverTick(VRun run,SupplyVisit v,DateTimeOffset now,int seals,int max)
    {
        var cid=run.Target.Id;
        var cfg=SupplyFor(cid);
        var reward=(AddonGrandCompanySupplyReward*)SellerAddon("GrandCompanySupplyReward");
        void Waiting(string reason)
        {
            v.DeliveryWait=reason;
            ventureStatus+=" · "+reason;
        }
        if(v.Phase==SupplyPhase.Delivered)
        {
            if(!VentureInventorySettled()){Waiting("Waiting for inventory to settle");return;}
            var after=SupplySlots();
            if(VentureReceiptPolicy.DeliveredCopy(v.Piece!,v.Confirming,v.BeforeDelivery,after,
                v.Seals,seals,reward!=null) is not {} sent)
            {
                Waiting(reward!=null?"Deliver pressed · waiting for the dialog to close":
                    seals<=v.Seals?"Waiting for Company Seals":"Waiting for the delivered item to leave inventory");
                return;
            }
            var loot=VS.Loot.GetValueOrDefault(cid);
            if(sent.Verified && (loot==null || !VentureReceiptPolicy.Retire(loot,sent)))
            {StopVentures("Hand-in observed but the venture receipt changed. Check inventory before retrying.",true);return;}
            int delta=seals-v.Seals;
            long deliveredAt=SupplyNow;
            SupplyLog(cid,new(deliveredAt,Seals:delta,FromQuick:sent.Quick?delta:0,Gear:1));
            int credits=RecordDeliveryCredits(run.Owner,cid,sent,deliveredAt);
            SupplyVerified(cid);
            VentureNote(run.Target.Name,$"Delivered {SearchItemName(sent.Id)} · +{delta:N0} seals"+
                (credits>0?$" · ~{credits:N0} FC credits":""));
            v.Delivered++;run.TurnedIn++;v.Piece=null;
            v.Confirming=[];v.BeforeDelivery=null;
            v.Approved=v.Approved?.Where(x=>!x.SameDrop(sent)).ToArray();
            v.Scan.Reset();
            run.Deadline=now.AddSeconds(300);
            v.To(v.Approved is {Length:>0}?SupplyPhase.List:SupplyPhase.Exit,now);
            if(loot!=null)RefreshReceipts(loot,after!,SupplyNow);
            run.Next=now.AddSeconds(1);return;
        }
        if(!cfg.Deliver || run.Request.Action==SupplyAction.Normal && !cfg.Enabled || SupplyFunds().Rank<6)
        {StopVentures("Expert Delivery permission or rank changed.",true);return;}
        if(v.Phase==SupplyPhase.List)
        {
            if(reward!=null){StopVentures("Unexpected delivery window.",true);return;}
            var list=(AddonGrandCompanySupplyList*)SellerAddon("GrandCompanySupplyList");
            if(list==null){Waiting("Waiting for the officer's item list");return;}
            v.DeliveryWait="";
            if(list->SelectedTab!=2)
            {
                if(!v.Tab && VentureClick(&list->AtkUnitBase,(AtkComponentButton*)list->ExpertDeliveryRadioButton))v.Tab=true;
                return;
            }
            if(now-v.Changed<TimeSpan.FromMilliseconds(800))return;
            int filter=GearSetFilter(list,out bool filtered);
            if(!filtered)
            {
                if(v.FilterVerified || now-v.Changed>TimeSpan.FromSeconds(6))
                {
                    StopVentures("Could not verify Hide Gear Set Items. Remaining gear kept.",true);return;
                }
                if(filter>=0 && !v.FilterRequested)
                {
                    v.FilterRequested=true;
                    v.Changed=now;
                    VentureCallback(&list->AtkUnitBase,5,filter,true);
                    run.Next=now.AddMilliseconds(900);
                }
                return;
            }
            v.FilterVerified=true;
            var candidates=SupplyList(run,v,now);
            if(candidates==null){run.Next=now.AddMilliseconds(125);Waiting("Reading the officer’s item list");return;}
            var offers=candidates.Where(x=>v.Approved?.Any(p=>p.Approves(x))==true &&
                (run.Request.Action==SupplyAction.Delivery || x.Automatic)).ToArray();
            var selected=offers.FirstOrDefault(x=>VentureRewardPolicy.SealRoom(x.Seals)<=max-seals);
            if(selected!=null && IsWorkshopGcTrip(run) && !WorkshopGcNeedsSeals(run,seals))
            {
                v.To(SupplyPhase.Exit,now);
                return;
            }
            if(selected==null)
            {
                // Only switch counters for a verified item that the officer
                // is actually offering to take. Never buy for a guessed award.
                if(offers.Length>0 && !IsWorkshopGcTrip(run) && v.MaterialHold.Length==0)
                {
                    int today=SupplyToday(cid),tokens=VentureTokens();
                    if(tokens<0)return;
                    var blocked=offers.MinBy(p=>p.Seals)!;
                    int amount=VentureRewardPolicy.RoomBudget(cfg,tokens,seals,max,today,blocked.Seals);
                    bool material=PlanVentureMaterial(run,v,seals,blocked.Seals);
                    amount=VentureMaterialPolicy.ForSealRoom(cfg,v.Forecast with{Tokens=tokens},v.PreferMaterials,amount);
                    if((material || amount>0) && !VS.Review.Contains(cid))
                    {
                        v.RoomFor=blocked;v.RoomRemaining=amount;v.RoomStarted=false;
                        VentureNote(run.Target.Name,$"Making room for {SearchItemName(blocked.Id)} · {seals:N0}/{max:N0} seals · "+
                            (material?"crafting materials first":$"up to {amount:N0} Ventures this visit · {cfg.Batch} per exchange"));
                        v.To(SupplyPhase.Exit,now);return;
                    }
                    // Continue scanning for smaller rewards that still fit.
                    // Avoid checking the same stale storage on every page.
                    if(v.PreferMaterials)v.MaterialHold="No eligible GC material purchase. Check GC stock in Expert Delivery.";
                    else if(cfg.BuyMaterials && run.Request.Action==SupplyAction.Delivery)
                        v.MaterialHold="Check GC stock before delivering more gear.";
                }
                foreach(var offer in offers)v.Scan.Reasons[offer.Id]="Not enough room for seals";
                if(!v.Scan.Exhausted(now)){
                    run.Next=now.AddMilliseconds(125);
                    Waiting("Checking remaining Expert Delivery rows");return;
                }
                var kept=(v.Approved??[]).Select(x=>new{x.Id,x.Bag,x.Slot,
                    reason=v.Scan.Count==0?"Officer list empty":v.Scan.Reasons.GetValueOrDefault(x.Id,"No verified officer offer")}).ToArray();
                if(kept.Length>0){
                    foreach(var item in kept.Take(40))
                        VentureNote(run.Target.Name,$"Kept {SearchItemName(item.Id)} · {item.reason}");
                    if(kept.Length>40)VentureNote(run.Target.Name,$"Kept {kept.Length} items · showing the first 40 reasons");
                    RecordTravelPrompt("Expert Delivery kept gear",new{rows=v.Scan.Count,delivered=v.Delivered,
                        count=kept.Length,items=kept.Take(40).ToArray()});
                }
                v.To(SupplyPhase.Exit,now);return;
            }
            v.Confirming=offers.Where(p=>p.Id==selected.Id).ToArray();
            v.Piece=selected;v.Seals=seals;
            v.To(SupplyPhase.Reward,now);
            VentureCallback(&list->AtkUnitBase,1,selected.Index,true);return;
        }
        // GrandCompanySupplyList can become invisible as soon as the officer
        // opens GrandCompanySupplyReward. Never wait on its renderer here.
        if(v.Phase!=SupplyPhase.Reward || v.Piece is not {} p)
        {StopVentures("Expert Delivery selection missing. Gear kept.",true);return;}
        if(reward==null){Waiting("Waiting for the reward dialog");return;}
        var button=reward->DeliverButton;
        if(button==null || button->OwnerNode==null || !button->OwnerNode->AtkResNode.IsVisible() || !button->IsEnabled)
        {Waiting("Waiting for the Deliver button to become available");return;}
        // On this dialog value 4 is the full localized item name. If provided,
        // require agreement with the visible label and the exact selected item.
        var values=reward->AtkUnitBase.AtkValues;
        string? fullName=null;
        if(values!=null && reward->AtkUnitBase.AtkValuesCount>4 && ((int)values[4].Type&15) is 8 or 10)
            fullName=TravelMenuText(values[4].String.Value)??"";
        if(!VentureReceiptPolicy.DeliveryName(ExchangeItemName(p.Id),TravelNodeText(&reward->UldManager),fullName))
        {
            if(now-v.Changed<TimeSpan.FromSeconds(2)){Waiting("Checking the reward item name");return;}
            RecordTravelPrompt("Expert Delivery name mismatch",new{expected=p.Id,menu=ReadTravelMenuDiagnostic(&reward->AtkUnitBase)});
            StopVentures("Could not verify "+SearchItemName(p.Id)+" in the reward dialog. Gear kept.",true);
            return;
        }
        if(!VentureInventorySettled()){Waiting("Waiting for inventory to settle");return;}
        var current=SupplyPreview(cid,delivery:run);
        var deliveryBlock=VentureReceiptPolicy.DeliveryBlock(p,v.FilterVerified,v.Approved,run.Request.Action!=SupplyAction.Delivery,
            current,v.Seals,seals,max) ?? ExpertDeliveryScan.SlotBlock(p,DeliveryGear(p));
        if(deliveryBlock is {} block)
        {StopVentures("Expert Delivery · "+block+". Gear kept.",true);return;}
        if(p.VerifiedLocations!=null)
        {
            var slots=SupplySlots();
            if(slots==null || !VentureReceiptPolicy.OfficerCopies(v.Confirming,current,v.Approved) ||
                v.Confirming.Any(x=>ExpertDeliveryScan.SlotBlock(x,DeliveryGear(x))!=null ||
                    slots.GetValueOrDefault((x.Bag,x.Slot))!=x.Id) ||
                slots.Values.Count(id=>id==p.Id)!=v.Confirming.Length)
            {StopVentures("Matching pieces or approvals changed. Gear kept.",true);return;}
            v.BeforeDelivery=slots;
        }
        if(IsWorkshopGcTrip(run) && !WorkshopGcNeedsSeals(run,seals))
        {StopVentures("Workshop demand or budget changed · gear kept");return;}
        SupplyPending(cid,$"Expert Delivery · {SearchItemName(p.Id)} · {seals:N0} seals before delivery");
        v.To(SupplyPhase.Delivered,now);
        if(!VentureClick(&reward->AtkUnitBase,button))
        {
            // VentureClick returns false only when it sent no event.
            SupplyVerified(cid);
            StopVentures("Deliver button has no usable click event. Gear kept.",true);
        }
    }
    private static unsafe int VentureExchangeIndex(AtkUnitBase* shop)
    {
        if(!ShopUInt(shop,1,out var count) || count is <1 or >50)return -1;
        for(int i=0;i<count;i++)
            if(ShopUInt(shop,317+i,out uint id) && id==21072 && ShopUInt(shop,67+i,out var price) && price==200 &&
                ShopUInt(shop,417+i,out var rank) && rank<=SupplyFunds().Rank && shop->AtkValuesCount>467+i &&
                shop->AtkValues[467+i].Type==AtkValueType.Bool && shop->AtkValues[467+i].Bool)return i;
        return -1;
    }
    private unsafe void SupplyBuyTick(VRun run,SupplyVisit v,DateTimeOffset now,int seals)
    {
        if(v.Material!=null){TickMaterialExchange(run,v,now,seals);return;}
        if(IsWorkshopGcTrip(run)){v.To(SupplyPhase.Exit,now);return;}
        var cid=run.Target.Id;
        var cfg=SupplyFor(cid);
        int tokens=VentureTokens();
        if(tokens<0)return;
        if(v.Phase==SupplyPhase.Purchased)
        {
            if(!VentureSupplyPolicy.MatchReceipt(v.Before,tokens,v.Seals,seals,v.Amount))return;
            SupplyLog(cid,new(SupplyNow,Bought:v.Amount));
            if(v.RoomFor==null)v.RestockStarted=true;
            else {v.RoomRemaining-=v.Amount;v.RoomStarted=true;}
            run.TokensBought+=v.Amount;
            run.Deadline=now.AddSeconds(300);
            SupplyVerified(cid);
            VentureNote(run.Target.Name,$"Bought {v.Amount} Ventures · spent {v.Amount*200:N0} seals");
            v.Forecast=v.Forecast with{Tokens=tokens};
            v.To(SupplyPhase.Shop,now);run.Next=now.AddSeconds(1);
            return;
        }
        var shop=SellerAddon("GrandCompanyExchange");
        var dialog=SellerAddon("ShopExchangeCurrencyDialog");
        if(shop==null || !shop->IsReady)return;
        var forecast=v.Forecast with{Tokens=tokens};
        int allowed;
        if(v.RoomFor is {} offer)
        {
            var funds=SupplyFunds();
            bool authorized=funds.Rank>=6 && funds.Company==v.Company && funds.Balance==seals &&
                !VS.Review.Contains(cid) && v.RoomRemaining>0 && v.Approved?.Any(p=>p.Approves(offer))==true &&
                (run.Request.Action==SupplyAction.Delivery || offer.Verified) &&
                SupplyPreview(cid,delivery:run).Any(offer.Approves);
            allowed=authorized?VentureRewardPolicy.RoomBatch(cfg,tokens,seals,funds.Max,SupplyToday(cid),offer.Seals,
                v.RoomRemaining,v.RoomStarted):0;
            allowed=VentureMaterialPolicy.ForSealRoom(cfg,forecast,v.PreferMaterials,allowed);
        }
        else if(run.Request.Action is SupplyAction.Cleanup or SupplyAction.Normal)
            allowed=forecast.RestockBatch(cfg,seals,SupplyToday(cid),v.RestockStarted);
        else allowed=forecast.Buy(cfg,seals,SupplyToday(cid));
        // Recovery can remain flagged until EndSupply. Cap every automatic
        // receipt now, but keep the normal recovery gate for buying materials.
        if(run.Request.Action is (SupplyAction.Normal or SupplyAction.Cleanup) &&
            VentureMaterialPolicy.CanPlan(cfg,forecast,false))
        {
            allowed=VentureMaterialPolicy.LimitVentures(cfg,forecast,allowed);
            if(v.Phase==SupplyPhase.Shop && dialog==null && now-v.Changed>=TimeSpan.FromMilliseconds(700) &&
                VentureMaterialPolicy.Covered(cfg,forecast,VS.Recovering.Contains(cid)))
            {
                // Recheck between verified receipts at the same counter. Never
                // switch the type of purchase while a dialog is outstanding.
                if(!VentureInventorySettled())return;
                if(PlanVentureMaterial(run,v,seals)){v.To(SupplyPhase.Shop,now);return;}
                v.To(SupplyPhase.Exit,now);return;
            }
        }
        var row=VentureExchangeIndex(shop);
        if(v.Phase==SupplyPhase.Shop)
        {
            if(dialog!=null || now-v.Changed<TimeSpan.FromMilliseconds(700))return;
            if(allowed==0){v.To(SupplyPhase.Exit,now);return;}
            if(row<0)
            {
                if(!v.Rank){v.Rank=SupplyRadio(shop,37);return;}
                if(!v.Category){v.Category=SupplyRadio(shop,46);return;}
                return;
            }
            if(VS.Review.Contains(cid))throw new InvalidOperationException("Review last purchase first");
            v.Seals=seals;v.Before=tokens;v.Amount=allowed;
            var args=stackalloc AtkValue[9];
            for(int i=0;i<9;i++)args[i]=default;
            args[0].Type=AtkValueType.Int;
            args[1]=new(){Type=AtkValueType.Int,Int=row};
            args[2]=new(){Type=AtkValueType.Int,Int=1};
            args[4].SetBool(true);args[5].SetBool(true);
            args[6]=new(){Type=AtkValueType.UInt,UInt=21072};
            args[7]=new(){Type=AtkValueType.UInt,UInt=shop->AtkValues[167+row].UInt};
            args[8]=new(){Type=AtkValueType.UInt,UInt=200};
            v.To(SupplyPhase.Amount,now);
            shop->FireCallback(9,args,true);return;
        }
        if(row<0 || tokens!=v.Before || seals!=v.Seals || allowed<v.Amount)
        {StopVentures("Venture exchange changed. Nothing confirmed.",true);return;}
        if(v.Phase is SupplyPhase.Amount or SupplyPhase.Exchange)
        {
            if(dialog==null || !dialog->IsReady || dialog->UldManager.NodeListCount<=8 || dialog->UldManager.NodeList[8]==null)return;
            var amount=dialog->UldManager.NodeList[8]->GetAsAtkComponentNumericInput();
            if(amount==null)return;
            if(v.Phase==SupplyPhase.Amount){amount->SetValue(v.Amount);v.To(SupplyPhase.Exchange,now);return;}
            if(amount->Value!=v.Amount){StopVentures("Venture quantity changed.",true);return;}
            if(VentureClick(dialog,dialog->GetComponentButtonById(17)))v.To(SupplyPhase.Confirm,now);
            return;
        }
        var confirm=(AddonSelectYesno*)SellerAddon("SelectYesno");
        if(confirm==null || confirm->PromptText==null || confirm->YesButton==null || !confirm->YesButton->IsEnabled)return;
        string prompt=TravelMenuText(confirm->PromptText->NodeText.StringPtr)??"";
        if(prompt.Length==0)return;
        if(!VentureSupplyPolicy.ExchangePrompt(prompt,v.Amount))
        {StopVentures("Expected the exact Venture exchange amount. Check the confirmation.",true);return;}
        SupplyPending(cid,$"Exchange for {v.Amount:N0} Ventures · {200*v.Amount:N0} seals · {seals:N0} seals before exchange");
        v.To(SupplyPhase.Purchased,now);
        if(!VentureClick(&confirm->AtkUnitBase,confirm->YesButton))StopVentures("Review exchange dialog.",true);
    }
}
