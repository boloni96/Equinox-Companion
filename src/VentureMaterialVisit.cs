namespace EquinoxCompanion;

public sealed partial class Plugin
{
    private int MaterialSealsToday(string cid)=>VS.Ledger.GetValueOrDefault(cid)
        ?.Where(x=>x.At>=SupplyNow/86400*86400).Sum(x=>x.MaterialSeals)??0;

    private bool HasMaterialBudget(VRun run,SupplySettings cfg)
    {
        string cid=run.Target.Id;
        if(!cfg.BuyMaterials || run.Request.Action is not (SupplyAction.Normal or SupplyAction.Cleanup) ||
            run.Request.Joint || run.Request.AtBell || !Player.IsLoaded || run.Owner!=Player.ContentId ||
            Player.HomeWorld.RowId!=Player.CurrentWorld.RowId || VS.Review.Contains(cid) ||
            VSnapshot(cid) is not {} roster)return false;
        var forecast=Forecast(cid,roster with{Tokens=VentureTokens()});
        return VentureMaterialPolicy.Covered(cfg,forecast,VS.Recovering.Contains(cid));
    }

    private VentureMaterialQuote? NextVentureMaterial(VRun run,int seals,HashSet<uint> skipped,bool explain=false,Guid sharedPlan=default)
    {
        string cid=run.Target.Id;
        var cfg=SupplyFor(cid);
        if(!HasMaterialBudget(run,cfg) || SupplyFunds().Rank<9 || seals<=cfg.KeepSeals ||
            !VentureInventorySettled())return null;
        int spent=MaterialSealsToday(cid);
        if(spent>=cfg.MaterialDailySeals)return null;
        try
        {
            bool currentOnly=IsWorkshopGcTrip(run);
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
                    if(count==0){excluded|=bit;continue;}
                    int before=MaterialBagCount(id);
                    if(before<0)throw new InvalidOperationException("Waiting for inventory.");
                    return new(id,SearchItemName(id),price,count,before)
                        {Plan=plan,Order=order.Group,Ineligible=order.Group>0?excluded:0,CurrentOnly=currentOnly};
                }
                return null;
            }
            if(cfg.WorkshopMaterials)
            {
                var workshop=WorkshopPurchaseNeeds(currentOnly);
                if(sharedPlan!=Guid.Empty && sharedPlan!=workshop.Id)return null;
                if(Offer(workshop.Missing,workshop.Id,workshop.Orders) is {} order)return order;
            }
            if(currentOnly || sharedPlan!=Guid.Empty)return null;
            // A helper's own FC chest is unrelated to the main queue. Read it
            // only if there is a separate personal crafting or resale target.
            var targets=cfg.MaterialTargets.Desired();
            if(targets.Values.Any(n=>n>0) && Offer(VentureStockShortages(targets),Guid.Empty,[]) is {} stock)return stock;
            if(explain)VentureNote(run.Target.Name,"No eligible material shortages within the available seals and bag space");
        }
        catch(InvalidOperationException e)
        {
            if(explain)VentureNote(run.Target.Name,"GC materials skipped · "+e.Message);
        }
        return null;
    }

    private bool PlanVentureMaterial(VRun run,SupplyVisit v,int seals)
    {
        v.PreferMaterials=HasMaterialBudget(run,SupplyFor(run.Target.Id));
        if(!v.PreferMaterials)return false;
        v.Material=NextVentureMaterial(run,seals,v.UnavailableMaterials,true,v.SharedPlan);
        if(v.Material==null)return false;
        v.MaterialRank=v.MaterialCategory=false;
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

    private void MaterialPurchased(VRun run,SupplyVisit v,DateTimeOffset now)
    {
        var quote=v.Material!;
        string cid=run.Target.Id;
        int paid=checked(quote.Price*quote.Amount);
        SupplyLog(cid,new(SupplyNow){MaterialSeals=paid});
        SupplyVerified(cid);
        SaveConfiguration();
        RecordWorkshopPurchase(quote,now);
        VentureNote(run.Target.Name,$"Bought {quote.Amount:N0} × {quote.Name} · spent {paid:N0} seals",quote.Item,quote.Amount);
        run.Deadline=now.AddSeconds(300);
        ContinueMaterialVisit(run,v,now);
    }

    private void SkipMaterialExchange(VRun run,SupplyVisit v,DateTimeOffset now,string reason)
    {
        var quote=v.Material!;
        v.UnavailableMaterials.Add(quote.Item);
        VentureNote(run.Target.Name,$"Skipped {quote.Name} · {reason}");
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
        // Only a still-blocked, approved hand-in can require a fallback.
        // Material quantities are not Venture units. Recalculate from seals.
        if(v.RoomFor is {} blocked)
        {
            var cid=run.Target.Id;
            int affordable=VentureRewardPolicy.RoomBudget(SupplyFor(cid),VentureTokens(),funds.Balance,
                funds.Max,SupplyToday(cid),blocked.Seals);
            v.RoomRemaining=VentureMaterialPolicy.RoomMinimum(affordable,funds.Balance,funds.Max,blocked.Seals);
            if(v.RoomRemaining>0)
            {
                v.Rank=v.Category=false;
                v.To(SupplyPhase.Shop,now);
                return;
            }
        }
        v.To(SupplyPhase.Exit,now);
    }
}
