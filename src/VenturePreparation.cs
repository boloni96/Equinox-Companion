using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.UI;
using FFXIVClientStructs.FFXIV.Component.GUI;
using Dalamud.Game.ClientState.Conditions;

namespace EquinoxCompanion;
public sealed partial class Plugin
{
    private static readonly int[] StarterJobs=VentureSupplyPolicy.StarterJobs;
    private sealed record SupplyNeed(int Job,uint Item,int Price,int Total,int Owned)
    {
        public int Missing=>Math.Max(0,Total-Owned);
    }
    private unsafe List<(InventoryType Bag,ushort Slot)> StarterSlots(uint item)
    {
        List<(InventoryType,ushort)> result=[];
        var inv=InventoryManager.Instance();
        var sets=SupplyGearSets();
        if(inv==null || sets==null || item==0 || sets.Contains(item) || SupplyReserved(item))return result;
        foreach(var bag in new[]{InventoryType.Inventory1,InventoryType.Inventory2,InventoryType.Inventory3,InventoryType.Inventory4,InventoryType.ArmoryMainHand})
        {
            var c=inv->GetInventoryContainer(bag);
            if(c==null || !c->IsLoaded || c->Items==null || c->Size is <1 or >100)continue;
            for(ushort i=0;i<c->Size;i++)
                if(c->Items[i].ItemId==item && c->Items[i].Condition>0 && PlainPiece(c->GetInventorySlot(i)))result.Add((bag,i));
        }
        return result;
    }
    private SupplyNeed[] StarterNeeds(string cid)
    {
        if(VSnapshot(cid) is not {} data || CurrentSharedCharacter()?.Id!=cid)return [];
        return data.Rows.Where(r=>r.Task==0 && (r.Job==0 || r.Gear<0))
            .Select(r=>(row:r,job:VS.Prepare.GetValueOrDefault(VK(cid,r))))
            .Where(x=>StarterJobs.Contains(x.job) && (x.row.Job==0 || x.row.Job==x.job) &&
                VentureSupplyPolicy.Cap(VS.Owners.GetValueOrDefault(cid),x.job)>0)
            .GroupBy(x=>x.job).Select(g=>{
                var (id,price)=VentureSupplyPolicy.Starter(g.Key);
                return new SupplyNeed(g.Key,id,price,g.Count(),StarterSlots(id).Count);
            }).ToArray();
    }
    private void SupplyPrepareList(VRun run,DateTimeOffset now,VentureRoster data)
    {
        string cid=run.Target.Id;
        if(run.Request.Action==SupplyAction.Prepare && VS.Review.Contains(cid) && !run.Gear.OwnedOnly)
            throw new InvalidOperationException("Verify the last gear or supply transaction before preparing.");
        if(run.Request.Action==SupplyAction.Prepare && !run.Gear.OwnedOnly)
        foreach(var row in data.Rows)
        {
            var id=VK(cid,row);
            if(run.Done.Contains(row.Id) || !VS.Prepare.TryGetValue(id,out int job) || !StarterJobs.Contains(job))continue;
            if(row.Job==0 && run.DeferredGuilds.Contains(job))continue;
            if(run.RefreshedStarters.Contains(id) && row.Job==0)
            {
                if(now-run.Started<TimeSpan.FromSeconds(5))return;
                VentureSkippedOrder(run,row,"Class still unconfirmed after refreshing the bell. Starter kept.");
                run.Done.Add(row.Id);
                continue;
            }
            uint item=VentureSupplyPolicy.Starter(job).Item;
            bool hasHand=row.Job==job && run.Gear.Readings.GetValueOrDefault(row.Id)?.FirstOrDefault()?.Item is >0;
            string skip=row.Job!=0 && row.Job!=job?"Class already assigned":row.Task!=0?"Already on a venture":
                VentureSupplyPolicy.Cap(VS.Owners.GetValueOrDefault(cid),job)<=0?"Class locked":
                !hasHand && StarterSlots(item).Count==0?(run.Gear.Deferred.Length>0?run.Gear.Deferred:
                    "Need an available "+SearchItemName(item)):"";
            if(skip!=""){VentureSkippedOrder(run,row,skip);run.Done.Add(row.Id);continue;}
            run.Port??=new(this){Character=Player.ContentId,World=Player.CurrentWorld.RowId};
            if(!run.Port.Prepare())return;
            run.Row=row;run.Id=id;run.Retainer=ulong.Parse(row.Id);run.PrepJob=job;run.Starter=item;
            run.PrepStage=row.Job==0?0:3;
            run.ClassConfirmed=default;
            run.Go(VStage.Select,now);
            ventureStatus="Preparing "+row.Name+" · "+VentureJob(job);return;
        }
        run.CheckedCharacters++;
        if(run.Request.Action==SupplyAction.Scan)run.ScannedRetainers+=data.Rows.Length;
        if(run.Gear.Deferred.Length>0)run.LastSkip=run.Target.Name+" · "+run.Gear.Deferred;
        VentureNote(run.Target.Name,$"Bell verified · {data.Rows.Length} retainers · {data.Rows.Count(r=>r.Job==0)} without a class");
        ReleaseVentureWork(run);
        if(!run.Request.AtBell)CloseSellerAddon("RetainerList");
        run.Go(VStage.Leave,now,40);
    }
    private unsafe void SupplyPrepareMenu(VRun run,DateTimeOffset now,int job,uint task)
    {
        var menu=SellerAddon("SelectString");
        var yes=(AddonSelectYesno*)SellerAddon("SelectYesno");
        int chosen=run.PrepJob;
        if(task!=0 || job!=0 && job!=chosen || VS.Prepare.GetValueOrDefault(run.Id)!=chosen)
            throw new InvalidOperationException("Retainer class or assignment changed.");
        // The class explanation comes before SelectYesno. Result and equipment
        // tutorials can also interrupt the return to the normal retainer menu.
        if(run.PrepStage==2 && job==chosen && yes==null){run.PrepStage=3;run.ClassConfirmed=now;}
        var page=RetainerMenuPolicy.PreparationPage(run.PrepStage);
        if(WaitForRetainerDialogue(run.Retainer,page,chosen))
        {
            ventureStatus=run.Row.Name+" · checking retainer dialogue · "+VentureJob(chosen);
            run.Next=now.AddMilliseconds(500);
            return;
        }
        if(run.PrepStage==0)
        {
            if(job!=0)throw new InvalidOperationException("Existing class kept");
            if(!RetrieverActive(run.Retainer) || menu==null)return;
            if(VentureChoice(2391)){run.PrepStage=1;return;}
            // Only dismiss a settled, positively identified retainer main menu.
            // An unexpected confirmation, sub-menu or transfer must remain untouched.
            if(yes!=null || now-run.Started<TimeSpan.FromSeconds(2))return;
            var labels=DataManager.GetExcelSheet<Lumina.Excel.Sheets.Addon>();
            string Label(uint id)=>labels.GetRow(id).Text.ExtractText();
            if(!RetainerMenuPolicy.ClassOptionMissing(TransportChoices(menu),Label(2378),Label(2379),Label(2383),Label(2391)))return;
            VentureSkippedOrder(run,run.Row,"Assign retainer class is missing · check the venture unlock · starter gear kept");
            run.Go(VStage.Close,now);
            return;
        }
        string title=DataManager.GetExcelSheet<Lumina.Excel.Sheets.ClassJob>().GetRow((uint)chosen).Name.ExtractText();
        if(run.PrepStage==1)
        {
            if(menu==null || title.Length==0)return;
            var entries=TransportChoices(menu);
            int index=entries.FindIndex(x=>RetainerMenuPolicy.Matches(x,title));
            if(index<0 || FleetChoiceEnabled(menu,index)==false)return;
            run.PrepStage=2;
            SelectTravelChoice(menu,index);return;
        }
        if(run.PrepStage==2)
        {
            if(yes==null || yes->PromptText==null)return;
            string text=TravelMenuText(yes->PromptText->NodeText.StringPtr)??"";
            if(text.Length==0)return;
            if(job!=0 || StarterSlots(run.Starter).Count==0 ||
               !RetainerMenuPolicy.ClassConfirmation(text,run.Row.Name,title))
                throw new InvalidOperationException("Unexpected class confirmation. Check the selected retainer and class.");
            if(VentureClick(&yes->AtkUnitBase,yes->YesButton)){run.PrepStage=3;run.ClassConfirmed=now;}
            return;
        }
        if(yes!=null || menu==null || !RetrieverActive(run.Retainer))return;
        var inv=InventoryManager.Instance();
        if(inv==null)return;
        var equipped=inv->GetInventoryContainer(InventoryType.RetainerEquippedItems);
        bool ready=equipped!=null && equipped->IsLoaded && equipped->Size>0 && equipped->Items!=null;
        if(run.ClassConfirmed!=default && RetainerMenuPolicy.RefreshClass(run.PrepStage,chosen,job,ready,
            true,run.RefreshedStarters.Contains(run.Id),now-run.ClassConfirmed))
        {
            var labels=DataManager.GetExcelSheet<Lumina.Excel.Sheets.Addon>();
            string Label(uint id)=>labels.GetRow(id).Text.ExtractText();
            if(!RetainerMenuPolicy.ClassOptionMissing(TransportChoices(menu),Label(2378),Label(2379),Label(2383),Label(2391)))return;
            run.RefreshedStarters.Add(run.Id);
            run.RefreshStarter=true;
            VentureNote(run.Target.Name,run.Row.Name+" · refreshing class and equipment at the bell");
            run.Go(VStage.Close,now);
            return;
        }
        if(job!=chosen || !ready)
        {
            ventureStatus=run.Row.Name+(job!=chosen?" · waiting for class confirmation":" · waiting for equipped items");
            TraceRetainerNavigation(ventureStatus);
            return;
        }
        var hand=equipped->Items[0].ItemId;
        if(hand!=0)
        {
            if(run.PrepStage==4)
            {
                if(hand!=run.Starter)throw new InvalidOperationException("Starter gear receipt changed");
                var source=inv->GetInventoryContainer(run.Gear.Bag);
                if(source==null || !source->IsLoaded || source->Items==null || source->Size<=run.Gear.Slot ||
                    source->Items[run.Gear.Slot].ItemId!=0)return;
                SupplyVerified(run.Target.Id);
                run.Equipped++;
            }
            run.Starters++;
            VS.Prepare.Remove(run.Id);
            string detail=run.Row.Name+" · "+VentureJob(job)+" · "+SearchItemName(hand)+
                (run.PrepStage==4?" · starter equipped and verified":" · existing main hand verified");
            VentureNote(run.Target.Name,detail);
            if(run.Gear.Checked)
            {
                run.Gear.Lines.Add(detail);
                VS.GearReports[run.Target.Id]=new(SupplyNow,run.Gear.Lines.ToArray(),run.Gear.Price,run.Gear.Outcome);
            }
            CaptureVentures(run.Target,now);
            run.Go(VStage.Close,now);return;
        }
        if(run.PrepStage!=3 || menu==null)return;
        var slots=StarterSlots(run.Starter);
        if(slots.Count==0)throw new InvalidOperationException("Starting item no longer available");
        run.PrepStage=4;
        (run.Gear.Bag,run.Gear.Slot)=slots[0];
        SupplyPending(run.Target.Id,$"Equip {SearchItemName(run.Starter)} on {run.Row.Name}");
        inv->MoveItemSlot(run.Gear.Bag,run.Gear.Slot,InventoryType.RetainerEquippedItems,0);
    }

    private unsafe void StarterShopTick(VRun run,SupplyVisit v,DateTimeOffset now)
    {
        string cid=run.Target.Id;
        var shop=SellerAddon("Shop");
        var menu=SellerAddon("SelectString");
        if(v.Phase==SupplyPhase.Open)
        {
            if(shop!=null){v.To(SupplyPhase.StarterShop,now);return;}
            if(menu==null)return;
            var labels=TransportChoices(menu);
            string type=v.ShopItem is 2519 or 2545 or 2571?"Disciple of the Land Tools":
                v.ShopItem is 1995 or 2055 or 2142?"Disciple of Magic Arms":"Disciple of War Arms";
            var index=labels.FindIndex(s=>s.Contains(type,StringComparison.OrdinalIgnoreCase) ||
                s.StartsWith("Purchase ",StringComparison.OrdinalIgnoreCase) && (s.Contains("Lv. 1-9")||s.Contains("Lv. 1–9")));
            if(index>=0 && FleetChoiceEnabled(menu,index)!=false){SelectTravelChoice(menu,index);run.Next=now.AddSeconds(1);}
            return;
        }
        int gil=checked((int)InventoryManager.Instance()->GetGil());
        if(v.Phase==SupplyPhase.StarterReceipt)
        {
            if(VentureGearPolicy.Receipt(v.Seals,gil,v.Amount,v.Before,GearCount(v.ShopItem)))
            {
                SupplyVerified(cid);
                starterQuote[v.ShopItem]=Math.Max(0,starterQuote.GetValueOrDefault(v.ShopItem)-1);
                VentureNote(run.Target.Name,$"Bought {SearchItemName(v.ShopItem)} · {v.Amount} gil");
                v.To(SupplyPhase.Exit,now);v.Asked=false;return;
            }
            var yes=(AddonSelectYesno*)SellerAddon("SelectYesno");
            if(yes!=null && !v.Asked && gil==v.Seals && GearCount(v.ShopItem)==v.Before && yes->PromptText!=null)
            {
                var question=TravelMenuText(yes->PromptText->NodeText.StringPtr)??"";
                if(!VentureGearPolicy.Prompt(question,ExchangeItemName(v.ShopItem),v.Amount))
                    throw new InvalidOperationException("Starter purchase differs. Check the game prompt.");
                if(VentureClick(&yes->AtkUnitBase,yes->YesButton))v.Asked=true;
            }
            return;
        }
        if(shop==null || !ShopUInt(shop,2,out var count) || count is <1 or >122)return;
        var need=StarterNeeds(cid).FirstOrDefault(x=>x.Item==v.ShopItem && x.Missing>0);
        if(need==null || need.Missing>starterQuote.GetValueOrDefault(need.Item) || gil<need.Price || VentureSpace()<2 || SupplyGearSets() is not {} sets || sets.Contains(need.Item))
            throw new InvalidOperationException("Check bag space, gil and starter item protection.");
        for(int i=0;i<count;i++)
        {
            if(!ShopUInt(shop,441+i,out var item)||item!=need.Item || !ShopUInt(shop,75+i,out var price)||price!=need.Price)continue;
            v.Seals=gil;v.Amount=need.Price;v.Before=GearCount(need.Item);v.Asked=false;
            if(v.Before<0)return;
            v.To(SupplyPhase.StarterReceipt,now);
            StartVendorReview(cid,need.Item,need.Price,gil,v.Before,false);
            var args=stackalloc AtkValue[3];
            for(int j=0;j<3;j++)args[j]=new(){Type=AtkValueType.Int,Int=j==0?0:j==1?i:1};
            shop->FireCallback(3,args,true);return;
        }
        throw new InvalidOperationException("Expected starter item and price were not offered. Nothing purchased.");
    }
}
