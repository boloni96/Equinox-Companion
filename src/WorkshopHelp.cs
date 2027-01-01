using Dalamud.Game.ClientState.Conditions;

namespace EquinoxCompanion;

public sealed partial class Plugin
{
    private sealed record HelpScope(string Path,SharedPerson Person,SharedCharacter Actor,ulong Buyer)
    {
        public bool Owns(ulong id)=>id!=0 && Person.Characters.Any(c=>c.ContentId==id.ToString());
    }
    private HelpScope? WorkshopHelpScope()
    {
        if(!Player.IsLoaded || Player.ContentId==0 || !VoyagesPaired || CurrentSharedCharacter() is not {} actor ||
            actor.ContentId!=Player.ContentId.ToString() || config.SharedRoster?.People.FirstOrDefault(p=>
                p.Characters.Any(c=>c.Id==actor.Id && c.ContentId==actor.ContentId)) is not {} person ||
            string.IsNullOrWhiteSpace(person.Id))return null;
        // Shared by this Windows user, including separate game profiles. No
        // pairing tokens or account credentials go into this file or its name.
        string root=Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        if(string.IsNullOrEmpty(root))return null;
        string label=Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(
            System.Text.Encoding.UTF8.GetBytes(person.Id)));
        return new(Path.Combine(root,"EquinoxCompanion","Workshop",label+".json"),person,actor,Player.ContentId);
    }

    private WorkshopHelpPlan? workshopHelp;
    private string workshopHelpMessage="";
    private DateTimeOffset workshopHelpDue,workshopHelpCheck;
    private ulong workshopHelpActor;
    private int workshopHelpRevision;
    private Task<WorkshopHelpPlan?>? workshopHelpRead;
    private string workshopHelpPath="";
    private bool CanShareWorkshopHelp()=>workshopHelpActor==Player.ContentId && workshopHelpPath.Length>0;

    private static WorkshopHelpPlan? ScopedPlan(HelpScope s,WorkshopHelpPlan? p)
    {
        if(p==null || p.Owner==0)return null;
        if(p.Person!=s.Person.Id || !s.Owns(p.Owner) || p.Id==Guid.Empty ||
            p.Rows==null || p.Orders==null || p.Helpers==null || p.Pending==null || p.Rows.Any(r=>r==null || r.Item==0 ||
            r.Missing<0 || r.Bags<0 || r.Stored<0) || p.Rows.DistinctBy(r=>r.Item).Count()!=p.Rows.Length ||
            p.Helpers.Any(h=>h.Value?.Bags==null || h.Value.Bags.Values.Any(n=>n<0)) ||
            p.Pending.Values.Any(h=>h==null || h.Amount is <1 or >999) || !p.ValidOrders())
            throw new InvalidOperationException("Check the shared workshop owner and stock.");
        return p;
    }

    private WorkshopHelper HelperBags(HelpScope s,WorkshopHelpPlan plan,DateTimeOffset now)
    {
        // Only loose NQ items in this character's own bags are portable.
        // Retainers and the FC chest are deducted by the main planner once.
        if(StorageOperationsPending())
            throw new InvalidOperationException("Waiting for the character's bags to settle.");
        var slots=MaterialBags();
        var ids=plan.Rows.Select(r=>r.Item).ToHashSet();
        var counts=slots.Where(x=>!x.Hq && ids.Contains(x.Item)).GroupBy(x=>x.Item)
            .ToDictionary(g=>g.Key,g=>g.Sum(x=>x.Quantity));
        if(ids.Any(CrystalStorage.IsItem))
            foreach(var (item,amount) in RetrievalBagTotals(quality:RetrievalQuality.NqOnly))
                if(CrystalStorage.IsItem(item) && ids.Contains(item))counts[item]=amount;
        return new(s.Actor.Name+" @ "+s.Actor.World,now,counts);
    }

    private WorkshopHelpPlan OwnerNeeds(HelpScope s,WorkshopQueueSave q,WorkshopHelpPlan? prior,DateTimeOffset now)
    {
        if(q.Character!=s.Buyer || !ReferenceEquals(config.WorkshopQueues.FirstOrDefault(x=>x.Character==s.Buyer),q))
            throw new InvalidOperationException("Reopen the queue on its crafting character.");
        int left=q.Items.Sum(x=>x.Quantity)-q.Completed;
        if(left<=0 || prior!=null && (prior.Queue!=q.Name || prior.Owner!=s.Buyer))return new();
        string signature=WorkshopHelpPlan.Key(q);
        bool same=prior!=null && prior.Signature==signature;
        int filter=q.BatchCheckpoint?.Quality??prior?.Quality??workshopWithdrawQuality;
        string issue="";
        WorkshopHelpRow[] rows;
        WorkshopPurchaseOrder[] orders=[];
        try
        {
            if(StorageOperationsPending() || WorkshopUiBusy)
                throw new InvalidOperationException("Waiting for workshop work or transfers to finish.");
            var demand=WorkshopMaterialNeeds(filter);
            rows=demand.Rows;
            orders=demand.Orders;
            left=demand.Projects;
        }
        catch(InvalidOperationException e)
        {
            issue=s.Actor.Name+" · "+e.Message;
            rows=signature==workshopHelpPreviewKey?workshopHelpPreview:same?prior!.Rows:[];
        }
        return new(){Owner=s.Buyer,Person=s.Person.Id,Queue=q.Name,OwnerName=s.Actor.Name+" @ "+s.Actor.World,
            Id=same?prior!.Id:Guid.NewGuid(),Signature=signature,Projects=left,At=now,Rows=rows,Orders=orders,Issue=issue,Quality=filter};
    }

    private void ShareWorkshopHelp(WorkshopQueueSave q)
    {
        try
        {
            var s=WorkshopHelpScope()??throw new InvalidOperationException("Wait for character sync.");
            var now=DateTimeOffset.UtcNow;
            PrepareWorkshopMaterials();
            var plan=OwnerNeeds(s,q,null,now);
            if(plan.Owner==0)throw new InvalidOperationException("Select an unfinished queue.");
            var index=deliveryStockCache.Read(config.SharedRoster,DiscoveryReads(),false).Bags;
            var wanted=plan.Rows.Select(r=>r.Item).ToHashSet();
            foreach(var alt in s.Person.Characters)
            {
                if(!ulong.TryParse(alt.ContentId,out var id) || id==0 || id==s.Buyer)continue;
                var (at,stacks)=index.PartBags(alt.Id);
                if(at==null || !WeeklySparePlan.Fresh(at,now))continue;
                var saved=stacks.Where(i=>wanted.Contains(i.ItemId) && i.Tradable!=false && i.Bound!=true)
                    .GroupBy(i=>i.ItemId).ToDictionary(g=>g.Key,g=>g.Sum(x=>x.Quantity));
                if(saved.Count>0)plan=plan.Observe(id,new(alt.Name+" @ "+alt.World,at.Value,saved));
            }
            workshopHelp=WorkshopHelpFile.Update<WorkshopHelpPlan>(s.Path,old=>ScopedPlan(s,old)==null?
                plan:throw new InvalidOperationException("A shared queue is already active. Refresh before changing it."));
            workshopHelpRead=null;
            workshopHelpMessage="";
            RefreshWorkshopHelp();
        }
        catch(InvalidOperationException e){workshopHelpMessage=e.Message;}
    }

    private void StopWorkshopHelp()
    {
        try
        {
            if(WorkshopHelpScope() is not {} s || workshopHelp is not {} current || current.Owner!=s.Buyer)return;
            WorkshopHelpFile.Update<WorkshopHelpPlan>(s.Path,p=>ScopedPlan(s,p)?.Id==current.Id?
                new():throw new InvalidOperationException("The shared plan has changed."));
            workshopHelp=null;
            workshopHelpRead=null;
            workshopHelpMessage="";
            RefreshWorkshopHelp();
        }
        catch(InvalidOperationException e){workshopHelpMessage=e.Message;}
    }

    private void RefreshWorkshopHelp()=>workshopHelpDue=workshopHelpCheck=default;

    // Poll only the small shared file. Never serialize the full Organizer or
    // scan the paired inventory index on a drawing or per-frame path.
    private void UpdateWorkshopHelp(DateTimeOffset now)
    {
        workshopHelpDue=now.AddSeconds(1);
        var s=WorkshopHelpScope();
        if(s==null || s.Buyer!=workshopHelpActor || s.Path!=workshopHelpPath){
            workshopHelpPath=s?.Path??"";
            workshopHelpActor=s?.Buyer??0;
            workshopHelp=null;workshopHelpRead=null;workshopHelpCheck=default;workshopHelpMessage="";
        }
        if(s==null || Conditions[ConditionFlag.LoggingOut])return;
        try
        {
            if(workshopHelpRead is {} task){
                if(!task.IsCompleted)return;
                workshopHelpRead=null;
                workshopHelp=ScopedPlan(s,task.GetAwaiter().GetResult());
                workshopHelpMessage="";
            }
            var p=workshopHelp;
            int revision=Volatile.Read(ref workshopInventoryRevision);
            bool changed=revision!=workshopHelpRevision;
            bool due=now>=workshopHelpCheck;
            var queue=p?.Owner==s.Buyer?config.WorkshopQueues.FirstOrDefault(x=>x.Character==s.Buyer):null;
            if(p!=null && p.Owner==s.Buyer && (queue==null || WorkshopHelpPlan.Key(queue)!=p.Signature))due=true;
            if(p!=null && (changed || due) && Player.CurrentWorld.RowId==Player.HomeWorld.RowId &&
                !Conditions[ConditionFlag.BetweenAreas] && !Conditions[ConditionFlag.BetweenAreas51] &&
                ventureRun?.Visit?.Material==null && !VS.Review.Contains(s.Actor.Id))
            {
                workshopHelpRevision=revision;
                workshopHelpCheck=now.AddSeconds(30);
                if(p.Owner==s.Buyer)
                {
                    if(retrievalCatalog==null && config.EnableRetriever){
                        if(retrievalCatalogTask?.IsCompletedSuccessfully==true){
                            retrievalCatalog=retrievalCatalogTask.Result;
                            retrievalCatalogTask=null;
                        }else LoadRetrievalCatalog();
                    }
                    var update=queue==null?new WorkshopHelpPlan():OwnerNeeds(s,queue,p,now);
                    workshopHelpRead=Task.Run(()=>WorkshopHelpFile.Update<WorkshopHelpPlan>(s.Path,current=>{
                        var old=ScopedPlan(s,current);
                        if(old==null || old.Id!=p.Id || old.At>now)return current;
                        if(update.Owner==0)return update;
                        var pending=new Dictionary<ulong,WorkshopHold>(old.Pending);
                        if(update.Issue.Length==0 && p.Pending.TryGetValue(s.Buyer,out var held) &&
                            pending.GetValueOrDefault(s.Buyer)==held)pending.Remove(s.Buyer);
                        if(old.Id==update.Id && old.Pending.Count==pending.Count && old.Issue==update.Issue && old.Rows.SequenceEqual(update.Rows) &&
                            old.Orders.SequenceEqual(update.Orders) && old.At>now.AddHours(-1))return current;
                        return update with{Helpers=old.Helpers,Pending=pending};
                    }));
                }else{
                    var live=HelperBags(s,p,now);
                    workshopHelpRead=Task.Run(()=>WorkshopHelpFile.Update<WorkshopHelpPlan>(s.Path,current=>
                        ScopedPlan(s,current) is {} old && old.Id==p.Id?
                            old.Observe(s.Buyer,live,reviewed:p.Pending.TryGetValue(s.Buyer,out var held) &&
                                old.Pending.GetValueOrDefault(s.Buyer)==held):current));
                }
                return;
            }
            workshopHelpRead=Task.Run(()=>File.Exists(s.Path)?WorkshopHelpFile.Read<WorkshopHelpPlan>(s.Path):null);
            workshopHelpDue=now.AddSeconds(p==null?6:2);
        }
        catch(InvalidOperationException e){workshopHelpMessage=e.Message;}
    }
}
