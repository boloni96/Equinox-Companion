namespace EquinoxCompanion;

// The main character's stock is already deducted by the workshop planner.
// Helpers contribute their current bag counts, never an accumulated gain log.
internal sealed record WorkshopHelpRow(uint Item,string Name,int Bags,int Stored,int Missing);
internal sealed record WorkshopHelper(string Name,DateTimeOffset At,Dictionary<uint,int> Bags);
internal sealed record WorkshopHold(uint Item,int Amount,int Before);

internal sealed record WorkshopHelpPlan
{
    public string Person {get;init;}="";
    public ulong Owner {get;init;}
    public string OwnerName {get;init;}="";
    public string Queue {get;init;}="";
    public int Projects {get;init;}
    public int Quality {get;init;}
    public string Signature {get;init;}="";
    public Guid Id {get;init;}
    public DateTimeOffset At {get;init;}
    public string Issue {get;init;}="";
    public WorkshopHelpRow[] Rows {get;init;}=[];
    public Dictionary<ulong,WorkshopHelper> Helpers {get;init;}=[];
    public Dictionary<ulong,WorkshopHold> Pending {get;init;}=[];

    internal static string Key(WorkshopQueueSave q)=>string.Join("|",q.Character,q.World,q.House,q.Name,
        q.Completed,q.PendingCollection,q.ReadyToCollect,q.PendingDeposit,q.DepositInFlight,q.MaterialBufferPercent,
        q.AutoFrames,q.FrameBases,string.Join(",",q.Items.Select(x=>$"{x.ItemId}/{x.Quantity}/{x.RecipeId}/{x.Purpose}")));

    internal static WorkshopHelpRow[] Needs(WorkshopAmounts amounts,int buffer,IReadOnlyDictionary<uint,int> bags)
    {
        var required=WorkshopGatherList.WithBuffer(amounts.Plan,buffer).Missing;
        var rows=amounts.Plan.Rows.ToDictionary(r=>r.ItemId);
        return required.Select(r=>{
            int have=bags.GetValueOrDefault(r.ItemId);
            int stored=(int)Math.Clamp(rows[r.ItemId].Available-have,0,int.MaxValue);
            int missing=Math.Max(0,r.Quantity-amounts.MissingHq.GetValueOrDefault(r.ItemId));
            return new WorkshopHelpRow(r.ItemId,r.Name,have,stored,missing);
        }).Where(r=>r.Missing>0).ToArray();
    }

    internal int Remaining(uint item)
    {
        var missing=Rows.FirstOrDefault(r=>r.Item==item)?.Missing??0;
        long held=Helpers.Where(x=>x.Key!=Owner).Sum(x=>(long)x.Value.Bags.GetValueOrDefault(item))+
            Pending.Values.Where(x=>x.Item==item).Sum(x=>(long)x.Amount);
        return (int)Math.Clamp(missing-held,0,missing);
    }

    internal bool Fresh(DateTimeOffset now)=>At>=now.AddDays(-7) && At<=now.AddMinutes(5);
    internal void Check(string person,Guid expected,DateTimeOffset now)
    {
        if(Owner==0 || Id==Guid.Empty || Id!=expected || Person!=person || string.IsNullOrEmpty(person) ||
            Projects<=0 || Signature.Length==0)throw new InvalidOperationException("The shared workshop plan changed.");
        if(Issue.Length!=0)throw new InvalidOperationException(Issue);
        if(!Fresh(now))throw new InvalidOperationException($"Refresh {OwnerName}’s workshop stock.");
    }

    internal WorkshopHelpPlan Observe(ulong helper,WorkshopHelper stock,bool reviewed=false)
    {
        if(helper==0 || helper==Owner || stock.Bags.Any(p=>p.Value<0) ||
            Helpers.TryGetValue(helper,out var prior) && prior.At>=stock.At)return this;
        if(Pending.ContainsKey(helper) && !reviewed)return this;
        var bags=stock.Bags.Where(p=>p.Value>0 && Rows.Any(r=>r.Item==p.Key)).ToDictionary(p=>p.Key,p=>p.Value);
        if(!Pending.ContainsKey(helper) && (prior==null?bags.Count==0:
            prior.Bags.Count==bags.Count && bags.All(p=>prior.Bags.GetValueOrDefault(p.Key)==p.Value)))return this;
        var pending=new Dictionary<ulong,WorkshopHold>(Pending);
        pending.Remove(helper);
        var helpers=new Dictionary<ulong,WorkshopHelper>(Helpers){[helper]=stock with{Bags=bags}};
        return this with{Helpers=helpers,Pending=pending};
    }

    // Inside the exclusive update, compare with the newest remaining amount.
    // A different client can collect a reward between opening and confirming.
    internal WorkshopHelpPlan Claim(ulong buyer,VentureMaterialQuote quote)
    {
        if(buyer==0 || quote.Plan!=Id || Id==Guid.Empty || Pending.ContainsKey(buyer) ||
            quote.Price<=0 || VentureMaterialPolicy.UnitSeals(quote.Item)!=quote.Price ||
            quote.Amount is <1 or >999 || quote.Before<0 || Remaining(quote.Item)<quote.Amount ||
            buyer!=Owner && (Helpers.GetValueOrDefault(buyer)?.Bags.GetValueOrDefault(quote.Item)??0)!=quote.Before)
            throw new InvalidOperationException("Shared workshop needs changed. Check the material exchange.");
        return this with{Pending=new(Pending){[buyer]=new(quote.Item,quote.Amount,quote.Before)}};
    }

    internal WorkshopHelpPlan Received(ulong buyer,VentureMaterialQuote quote,DateTimeOffset now,string name)
    {
        if(quote.Plan!=Id || !Pending.TryGetValue(buyer,out var hold) ||
            hold!=new WorkshopHold(quote.Item,quote.Amount,quote.Before))return this;
        var pending=new Dictionary<ulong,WorkshopHold>(Pending);
        pending.Remove(buyer);
        var updated=this with{Pending=pending};
        if(Owner==buyer)
            return updated with{Rows=Rows.Select(r=>r.Item!=quote.Item?r:r with{
                Bags=checked(r.Bags+quote.Amount),Missing=Math.Max(0,r.Missing-quote.Amount)}).ToArray()};
        var bags=new Dictionary<uint,int>(Helpers.GetValueOrDefault(buyer)?.Bags??[])
            {[quote.Item]=checked(quote.Before+quote.Amount)};
        if(Helpers.TryGetValue(buyer,out var old) && now<=old.At)now=old.At.AddTicks(1);
        return updated.Observe(buyer,new(name,now,bags));
    }
}
