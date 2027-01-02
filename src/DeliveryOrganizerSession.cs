namespace EquinoxCompanion;

public sealed partial class Plugin
{
    // Ordinary handoffs and supply rounds exchange concrete items only.
    // Keep stays with the creating supplier, tied to the exact create reply.
    private (Task<DeliveryReply> Request,DeliveryOrganizerGuard Guard)? pendingDeliveryGuard;

    private void TrackDeliveryPlans(string source,IEnumerable<DeliveryOrganizerLoad> loads)
    {
        if(deliveryRequest is not {} request || deliveryReading)return;
        var keep=loads.SelectMany(load=>load.Keep).GroupBy(k=>(k.ItemId,k.Hq))
            .Select(group=>group.MaxBy(k=>k.Quantity)!).ToArray();
        if(keep.Length!=0)pendingDeliveryGuard=(request,new("",source,ShoppingScope,keep));
    }

    private DeliveryOrganizerGuard? DeliveryGuard(string id,string source)=>
        config.DeliveryOrganizerGuards.FirstOrDefault(g=>g.Session==id && g.Source==source && g.Scope==ShoppingScope);

    private void RememberDeliveryPlans(Task<DeliveryReply> request,DeliveryReply reply)
    {
        var pending=pendingDeliveryGuard;
        pendingDeliveryGuard=null;
        if(reply.Error.Length>0)return;
        var saved=config.DeliveryOrganizerGuards;
        if(pending is {} pair && pair.Request==request && reply.Session is {} created &&
            created.Plan.Source==pair.Guard.Source && created.Id.Length>0 && pair.Guard.Scope==ShoppingScope)
        {
            var guard=pair.Guard with{Session=created.Id};
            config.DeliveryOrganizerGuards=[guard,..saved.Where(g=>g.Session!=created.Id || g.Scope!=guard.Scope)];
            SaveConfiguration();
        }
        else if(saved.Length!=0)
        {
            bool Finished(DeliverySession s)=>s.Stopped || s.Status is "complete" or "stopped";
            bool Remove(DeliveryOrganizerGuard g)=>g.Scope==ShoppingScope &&
                (reply.Session is {} one && one.Id==g.Session && Finished(one) ||
                 reply.Sessions?.Any(s=>s.Id==g.Session && Finished(s))==true);
            if(!saved.Any(Remove))return;
            config.DeliveryOrganizerGuards=saved.Where(g=>!Remove(g)).ToArray();
            SaveConfiguration();
        }
    }
}
