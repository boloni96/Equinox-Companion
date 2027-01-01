namespace EquinoxCompanion;

public sealed partial class Plugin
{
    private int MaterialSealsToday(string cid)=>VS.Ledger.GetValueOrDefault(cid)
        ?.Where(x=>x.At>=SupplyNow/86400*86400).Sum(x=>x.MaterialSeals)??0;

    private bool VentureReturnChangesRate(string cid,VentureRoster roster)
    {
        long now=SupplyNow;
        return roster.Rows.Any(row=>SupplyForecast.RepriceReturn(VOrder(VK(cid,row)),row,now));
    }

    private bool HasMaterialBudget(VRun run,SupplySettings cfg)
    {
        string cid=run.Target.Id;
        if(!cfg.BuyMaterials || run.Request.Action is not (SupplyAction.Normal or SupplyAction.Cleanup) ||
            run.Request.Joint || run.Request.AtBell || !Player.IsLoaded || run.Owner!=Player.ContentId ||
            Player.HomeWorld.RowId!=Player.CurrentWorld.RowId || VS.Review.Contains(cid) ||
            VSnapshot(cid) is not {} roster || VentureReturnChangesRate(cid,roster))return false;
        var forecast=Forecast(cid,roster with{Tokens=VentureTokens()});
        return VentureMaterialPolicy.Covered(cfg,forecast,VS.Recovering.Contains(cid));
    }

    private (string Id,SupplySettings Settings,long Until,string Text,int Revision,int Balance)? lastGcStockCheck;

    private void RememberGcStockCheck(string cid,SupplySettings cfg,string text)=>
        lastGcStockCheck=(cid,cfg,Environment.TickCount64+120000,text,Volatile.Read(ref workshopInventoryRevision),SupplyFunds().Balance);

    // A preview only reads the next quote. No route, gear selection, shared
    // hold, purchase or seller action is started by this button.
    private void PreviewGcStock(SharedPerson person,SharedCharacter c)
    {
        var cfg=SupplyFor(c.Id);
        void Show(string text)=>RememberGcStockCheck(c.Id,cfg,text);
        if(VentureBusy || !Player.IsLoaded || c.ContentId!=Player.ContentId.ToString() ||
            Player.CurrentWorld.RowId!=Player.HomeWorld.RowId)
        {Show("Wait for the original character on the home world.");return;}
        var request=new VRequest(ventureRevision,c.Id,person.Id,[c.Id],false,false,false,SupplyAction.Cleanup);
        var preview=new VRun(request,c,[c]){Owner=Player.ContentId};
        var quote=NextVentureMaterial(preview,SupplyFunds().Balance,[],preview:Show);
        if(quote!=null)
        {
            string source=quote.Order>0?$"Workshop batch {quote.Order}":quote.WorkshopKey.Length>0?"Workshop":"Personal stock";
            Show($"{source} · {quote.Amount:N0} × {quote.Name} · {quote.Amount*quote.Price:N0} seals");
        }
    }

    private VentureMaterialQuote? NextVentureMaterial(VRun run,int seals,HashSet<uint> skipped,bool explain=false,
        Guid sharedPlan=default,Action<string>? preview=null)
    {
        string cid=run.Target.Id;
        var cfg=SupplyFor(cid);
        VentureMaterialQuote? Hold(string message)
        {
            preview?.Invoke(message);
            if(explain)
            {
                RememberGcStockCheck(cid,cfg,message);
                VentureNote(run.Target.Name,"GC materials skipped · "+message);
            }
            return null;
        }
        if(!HasMaterialBudget(run,cfg))return Hold("Check Venture coverage, permissions and pending receipts.");
        var funds=SupplyFunds();
        if(funds.Rank<9)return Hold("Requires Second Lieutenant.");
        if(seals-cfg.KeepSeals<200)
            return Hold($"Need at least {cfg.KeepSeals+200:N0} seals including your reserve · have {seals:N0}.");
        if(!VentureInventorySettled())return Hold("Wait for inventory to settle.");
        int spent=MaterialSealsToday(cid);
        if(spent>=cfg.MaterialDailySeals)return Hold("Daily material seal limit reached.");
        try
        {
            bool currentOnly=IsWorkshopGcTrip(run);
            var workshop=WorkshopPurchaseNeeds(currentOnly);
            var started=run.Visit?.WorkshopKey??"";
            var source=VentureMaterialPolicy.Source(cfg.WorkshopMaterials,workshop.Projects,workshop.Id,
                sharedPlan,currentOnly,started.Length>0);
            if(source==VentureMaterialPolicy.Demand.Hold)
                return Hold(!cfg.WorkshopMaterials?"Workshop orders off · personal targets wait until the list is finished.":
                    "Workshop list changed or ended. Recheck the queue.");
            if(started.Length>0 && (workshop.Key!=started || workshop.Id!=sharedPlan))
                return Hold("Workshop list changed. Recheck the queue.");
            VentureMaterialQuote? Offer(Dictionary<uint,int> needs,Guid plan,WorkshopPurchaseOrder[] orders)
            {
                int excluded=0;
                foreach(var order in WorkshopPurchaseOrders.Offers(needs,orders,currentOnly))
                {
                    uint id=order.Item;
                    int price=order.Price;
                    int bit=VentureMaterialPolicy.MaterialBit(id);
                    if((excluded&bit)!=0)continue;
                    int shortage=currentOnly?Math.Min(order.Units,WorkshopGcUnits(run,plan,id)):order.Units;
                    int count=skipped.Contains(id)?0:VentureMaterialPolicy.Quantity(cfg,seals,spent,price,shortage,MaterialCapacity(id));
                    count=VentureRecoveryPolicy.RoomUnits(count,price,seals,funds.Max,run.Visit?.RoomRewardLimit);
                    if(count==0){excluded|=bit;continue;}
                    int before=MaterialBagCount(id);
                    if(before<0)throw new InvalidOperationException("Waiting for inventory.");
                    return new(id,SearchItemName(id),price,count,before)
                        {Plan=plan,WorkshopKey=workshop.Key,Order=order.Group,
                         Ineligible=order.Group>0?excluded:0,CurrentOnly=currentOnly};
                }
                return null;
            }
            if(source==VentureMaterialPolicy.Demand.Workshop)
            {
                if(Offer(workshop.Missing,workshop.Id,workshop.Orders) is {} order)return order;
                if(skipped.Count>0 && run.Visit is {MaterialIssue.Length:>0} visit)
                    return Hold(visit.MaterialIssue);
                return Hold(workshop.Missing.Values.Any(n=>n>0)?
                    "No eligible workshop exchange within current limits. Personal targets on hold.":
                    "Workshop GC needs covered. Personal targets wait until the list is finished.");
            }
            // Use personal stock only when no shared or active local list exists.
            var targets=cfg.MaterialTargets.Desired();
            if(targets.Values.Any(n=>n>0) && Offer(VentureStockShortages(targets),Guid.Empty,[]) is {} stock)return stock;
            return Hold("No eligible shortages within the remaining seals, daily limit and bag space.");
        }
        catch(Exception e) when(e is InvalidOperationException or ArgumentException or OverflowException)
        {
            return Hold(e.Message);
        }
    }

    private bool PlanVentureMaterial(VRun run,SupplyVisit v,int seals,int? blockedReward=null)
    {
        v.PreferMaterials=HasMaterialBudget(run,SupplyFor(run.Target.Id));
        if(!v.PreferMaterials)return false;
        // Decide only at a fresh quote or after a verified receipt. Keep
        // the same ceiling through confirmation, including stock rechecks.
        v.RoomRewardLimit=null;
        if(!CanAddMaterialTrip(run))
        {
            v.RoomRewardLimit=blockedReward??v.RoomFor?.Seals;
            if(v.RoomRewardLimit is not int reward || VentureRecoveryPolicy.RoomDeficit(seals,SupplyFunds().Max,reward)==0)
                return false;
        }
        v.Material=NextVentureMaterial(run,seals,v.UnavailableMaterials,true,v.SharedPlan);
        if(v.Material==null)return false;
        v.WorkshopKey=v.Material.WorkshopKey;
        v.SharedPlan=v.Material.Plan;
        lastGcStockCheck=null;
        v.Page=new();
        v.Seals=seals;
        return true;
    }

    private bool MaterialQuoteStillValid(VRun run,SupplyVisit v,int seals)
    {
        if(v.Delivery || v.Material==null || !v.PreferMaterials || v.Seals!=seals)return false;
        if(v.RoomFor is {} offer && (!offer.Verified || !SupplyFor(run.Target.Id).Deliver ||
            v.Approved?.Any(p=>p.Approves(offer))!=true || !SupplyPreview(run.Target.Id,delivery:run).Any(offer.Approves)))
            return false;
        return v.Material==NextVentureMaterial(run,seals,v.UnavailableMaterials,sharedPlan:v.SharedPlan);
    }

    private static string MaterialOrderLabel(VentureMaterialQuote quote)=>
        quote.Order>0?$" · workshop batch {quote.Order}":quote.WorkshopKey.Length>0?" · workshop":" · personal stock";

    private void MaterialPurchased(VRun run,SupplyVisit v,DateTimeOffset now)
    {
        var quote=v.Material!;
        string cid=run.Target.Id;
        int paid=checked(quote.Price*quote.Amount);
        lastGcStockCheck=null;
        run.MaterialUnits+=quote.Amount;
        run.MaterialSpent+=paid;
        SupplyLog(cid,new(SupplyNow){MaterialSeals=paid});
        SupplyVerified(cid);
        SaveConfiguration();
        RecordWorkshopPurchase(quote,now);
        VentureNote(run.Target.Name,$"Bought {quote.Amount:N0} × {quote.Name} · spent {paid:N0} seals"+MaterialOrderLabel(quote),quote.Item,quote.Amount);
        run.Deadline=now.AddSeconds(300);
        ContinueMaterialVisit(run,v,now);
    }

    private void SkipMaterialExchange(VRun run,SupplyVisit v,DateTimeOffset now,string reason)
    {
        var quote=v.Material!;
        v.UnavailableMaterials.Add(quote.Item);
        v.MaterialIssue=$"Skipped {quote.Name}"+MaterialOrderLabel(quote)+" · "+reason;
        run.MaterialIssue=v.MaterialIssue;
        VentureNote(run.Target.Name,v.MaterialIssue);
        ContinueMaterialVisit(run,v,now);
    }

    private void ContinueMaterialVisit(VRun run,SupplyVisit v,DateTimeOffset now)
    {
        var funds=SupplyFunds();
        v.Material=null;
        run.Next=now.AddSeconds(1);
        if(PlanVentureMaterial(run,v,funds.Balance))
        {
            v.To(SupplyPhase.Shop,now);
            return;
        }
        // A partial, exhausted or rejected material order cannot turn into
        // a Venture purchase. Exit checks actual seal space before returning.
        v.To(SupplyPhase.Exit,now);
    }
}
