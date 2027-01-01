namespace EquinoxCompanion;

public sealed partial class Plugin
{
    // A published queue is a source of demand only. The active character's
    // permissions, Venture supply, seal limits, bag space and rank still apply.
    private (Guid Id,Dictionary<uint,int> Missing,WorkshopPurchaseOrder[] Orders,int Projects,string Key)
        WorkshopPurchaseNeeds(bool currentOnly=false)
    {
        var s=WorkshopHelpScope()??throw new InvalidOperationException("Waiting for character sync.");
        var plan=ScopedPlan(s,WorkshopHelpFile.Read<WorkshopHelpPlan>(s.Path));
        if(plan==null)
        {
            var demand=WorkshopMaterialNeeds();
            string key=demand.Projects>0?WorkshopHelpPlan.Key(config.WorkshopQueues.First(q=>q.Character==s.Buyer)):"";
            return (Guid.Empty,demand.Rows.ToDictionary(x=>x.Item,x=>x.Missing),demand.Orders,demand.Projects,key);
        }
        var now=DateTimeOffset.UtcNow;
        plan.Check(s.Person.Id,plan.Id,now);
        if(currentOnly && plan.Owner!=s.Buyer)
            throw new InvalidOperationException("The active shared workshop belongs to another character.");
        if(plan.Pending.ContainsKey(s.Buyer))
            throw new InvalidOperationException("Check the pending material exchange on this character.");
        if(plan.Owner==s.Buyer)
        {
            var q=config.WorkshopQueues.FirstOrDefault(x=>x.Character==s.Buyer);
            if(q==null || WorkshopHelpPlan.Key(q)!=plan.Signature)
                throw new InvalidOperationException("Refresh the changed workshop queue.");
            var demand=WorkshopMaterialNeeds(plan.Quality);
            plan=plan with{Rows=demand.Rows,Orders=demand.Orders,Projects=demand.Projects};
        }
        else plan=plan.Observe(s.Buyer,HelperBags(s,plan,now));
        return (plan.Id,plan.SealNeeds(),plan.Orders,plan.Projects,plan.Signature);
    }

    // Persist a reservation only after verifying the exact game prompt. Re-read
    // inside the lock in case a different character has just bought the balance.
    private void ReserveWorkshopPurchase(VentureMaterialQuote quote)
    {
        if(quote.Plan==Guid.Empty)return;
        var s=WorkshopHelpScope()??throw new InvalidOperationException("Wait for the current character to sync.");
        var now=DateTimeOffset.UtcNow;
        var plan=ScopedPlan(s,WorkshopHelpFile.Read<WorkshopHelpPlan>(s.Path))??
            throw new InvalidOperationException("The shared plan has ended.");
        plan.Check(s.Person.Id,quote.Plan,now);
        var owner=plan.Owner==s.Buyer;
        if(owner && (config.WorkshopQueues.FirstOrDefault(q=>q.Character==s.Buyer) is not {} queue ||
            WorkshopHelpPlan.Key(queue)!=plan.Signature))throw new InvalidOperationException("The workshop queue changed.");
        var live=owner?null:HelperBags(s,plan,now);
        var demand=owner?WorkshopMaterialNeeds(plan.Quality):null;
        workshopHelp=WorkshopHelpFile.Update<WorkshopHelpPlan>(s.Path,current=>{
            var p=ScopedPlan(s,current)??throw new InvalidOperationException("The shared plan has ended.");
            p.Check(s.Person.Id,quote.Plan,now);
            if(p.Owner!=plan.Owner || p.Signature!=plan.Signature)
                throw new InvalidOperationException("The workshop queue changed.");
            p=owner?p with{Rows=demand!.Rows,Orders=demand.Orders,Projects=demand.Projects,At=now}:p.Observe(s.Buyer,live!);
            return p.Claim(s.Buyer,quote);
        });
    }

    private void RecordWorkshopPurchase(VentureMaterialQuote quote,DateTimeOffset now)
    {
        if(quote.Plan==Guid.Empty || WorkshopHelpScope() is not {} s)return;
        try
        {
            workshopHelp=WorkshopHelpFile.Update<WorkshopHelpPlan>(s.Path,current=>
                ScopedPlan(s,current) is {} p?p.Received(s.Buyer,quote,now,s.Actor.Name+" @ "+s.Actor.World):current);
        }
        catch(InvalidOperationException e)
        {
            // The confirmed game receipt still counts towards the seal cap.
            // Leave its hold in place until the next verified live bag read.
            VentureNote(s.Actor.Name,"Refreshing shared materials · "+e.Message);
        }
        RefreshWorkshopHelp();
    }
}
