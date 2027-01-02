using K=EquinoxCompanion.SubmarineKits;

namespace EquinoxCompanion;

// A supply round is a set of bag targets. Journal subtracts the live counts
// once, on the receiving client, before either side starts the trade.
internal static class SubmarineDelivery
{
    internal sealed record Contact(SharedCharacter Character,string Account,string AccountLabel)
    {
        internal string PersonId {get;init;}="";
        internal bool SamePerson(Contact? other)=>PersonId.Length!=0 && PersonId==other?.PersonId;
        internal string Id=>Character.Id;
        internal string Label=>Character.Name+" @ "+Character.World;
        internal bool Synced=>Id.Length>0 && Character.AccountId.Length>0 && Character.GameAccountKey.Length>0 &&
            Character.ContentId.Length>0 && Character.ContentId!="0";
        internal bool SameService(Contact other)=>Account==other.Account ||
            Character.GameAccountKey.Length>0 && Character.GameAccountKey==other.Character.GameAccountKey;
        internal bool Floater=>SharedCharacterGrouping.Group(Character)=="Floaters";
        internal bool CanReceive(string fc)=>Synced && Character.FcMember!=false && Character.FcId==fc &&
            !string.IsNullOrWhiteSpace(fc) && fc!="0";
        internal bool CanDeliverTo(string fc)=>CanReceive(fc) && !DeliveryTeleport.Blocked(Character);
        internal Recipient Pick=>new(Id,Character.ContentId,Account,Character.GameAccountKey,Character.World);
    }

    internal sealed record Recipient(string Id,string ContentId,string Account,string Service,string World);

    // Journal supports one external service per round. The second carrier
    // on that service can then deliver to the source account in the same run.
    internal sealed record AccountRoute(string Key,string Label,string Outbound,string Returning);
    internal static AccountRoute[] AccountRoutes(Contact source,(Contact Member,int Count)[] accounts)
    {
        var result=new List<AccountRoute>();
        string Label((Contact Member,int Count) a)=>$"{a.Member.AccountLabel} · {a.Count} {(a.Count==1?"FC":"FCs")}";
        var home=accounts.FirstOrDefault(a=>a.Member.Account==source.Account);
        if(home.Member!=null)
            foreach(var other in accounts.Where(a=>!a.Member.SameService(source)))
                result.Add(new("both:"+other.Member.Account,$"Both accounts · {Label(other)} + {Label(home)}",
                    other.Member.Account,source.Account));
        foreach(var a in accounts){
            string key=a.Member.Account;
            bool same=a.Member.SameService(source);
            result.Add(new("only:"+key,Label(a)+(accounts.Length>1?" only":""),same?"":key,same?key:""));
        }
        return result.ToArray();
    }
    internal static Dictionary<(string Fc,int Number),string> ResolveRecipients(
        IReadOnlyDictionary<(string Fc,int Number),Recipient> picks,Contact[] contacts)
    {
        var byId=contacts.ToDictionary(c=>c.Id);
        // Keep an unavailable choice explicit. Only "Automatic" removes the override.
        return picks.ToDictionary(p=>p.Key,p=>byId.TryGetValue(p.Value.Id,out var contact) &&
            contact.CanDeliverTo(p.Key.Fc) && contact.Pick==p.Value ? contact.Id : "");
    }

    internal sealed record Target(Contact? Receiver,string Company,string Fc,int[] Slots,bool Verified,bool Registration,
        DeliveryItem[] Goal,DeliveryItem[] Missing)
    {
        internal bool NeedsVisit=>Slots.Length>0 && Missing.Length>0;
        internal bool Available=>Receiver?.CanDeliverTo(Fc)==true;
        internal DeliveryRoundStop Stop(bool checkEstate)=>new(Receiver!.Id,Goal,checkEstate && Receiver.Floater);
    }

    internal static Contact[] Contacts(SharedRoster roster)=>roster.People
        .SelectMany(p=>p.Characters.Select(c=>new Contact(c,p.Id+"/"+c.AccountId,p.Name+" / "+c.Account){PersonId=p.Id}))
        .GroupBy(c=>c.Id).Where(g=>g.Count()==1).Select(g=>g.Single()).ToArray();

    // The caller supplies voyage-capable operators in permission order.
    // A fleet's FC master may be on a different person's service account.
    internal static Contact? UpgradeOperator(Contact? source,string fc,IEnumerable<Contact> operators,
        string? saved,bool preferOwn=true)
    {
        var eligible=operators.Where(c=>c.CanReceive(fc)).ToArray();
        var original=string.IsNullOrEmpty(saved)?eligible.FirstOrDefault():eligible.FirstOrDefault(c=>c.Id==saved);
        if(!preferOwn || source==null || !source.Synced || original?.SamePerson(source)==true)return original;
        return eligible.FirstOrDefault(c=>c.Id==source.Id)??eligible.FirstOrDefault(c=>c.SamePerson(source))??original;
    }

    // Do not guess an Alt from the roster. Only reuse an unambiguous prior
    // carrier choice on a compatible account, still visible before launch.
    internal static string PreferredRelay(Contact source,Contact[] eligible,string round,string collection,
        IEnumerable<string> saved)
    {
        bool Allowed(string id)=>eligible.Any(c=>c.Id==id && c.Synced && !DeliveryTeleport.Blocked(c.Character) &&
            c.SamePerson(source) && !c.SameService(source));
        if(Allowed(round))return round;
        if(Allowed(collection))return collection;
        var candidates=saved.Where(Allowed).Distinct().Take(2).ToArray();
        return candidates.Length==1?candidates[0]:"";
    }

    internal sealed record Choice(Contact Member,K.Slot Slot)
    {
        internal (string Fc,int Number) Key=>(Slot.Fc,Slot.Number);
    }

    // Include other members' accounts even when automatic planning chose the master.
    internal static Choice[] Choices(IEnumerable<K.Slot> slots,Contact[] contacts,
        HashSet<(string Fc,int Number)> excluded,string carrierContentId)
    {
        var members=contacts.Where(c=>c.Character.ContentId!=carrierContentId && c.CanDeliverTo(c.Character.FcId))
            .ToLookup(c=>c.Character.FcId);
        return slots.DistinctBy(s=>(s.Fc,s.Number)).Where(s=>!s.Supplied && !excluded.Contains((s.Fc,s.Number)))
            .SelectMany(s=>members[s.Fc].Select(c=>new Choice(c,s))).OrderBy(o=>o.Member.Character.Name)
            .ThenBy(o=>o.Member.Character.World).ThenBy(o=>o.Slot.Number).ToArray();
    }

    // Workshop assignments last for the session. Checkmarks only apply to this round.
    internal sealed class Selection(Dictionary<(string Fc,int Number),Recipient> assignments)
    {
        private readonly HashSet<(string Fc,int Number)> selected=[];
        internal int Count=>selected.Count;
        internal bool Contains(Choice option)=>selected.Contains(option.Key) &&
            assignments.GetValueOrDefault(option.Key)==option.Member.Pick;
        internal bool Claimed(Choice option)=>selected.Contains(option.Key);
        internal void Clear()=>selected.Clear();
        internal void Clear(IEnumerable<Choice> options)
        {
            foreach(var option in options)if(Contains(option))selected.Remove(option.Key);
        }
        internal void Set((string Fc,int Number) key,Contact? member)
        {
            if(member==null){selected.Remove(key);return;}
            if(!member.CanDeliverTo(key.Fc))throw new InvalidOperationException("Choose a synced FC member with Teleport.");
            assignments[key]=member.Pick;
            selected.Add(key);
        }
        internal int SelectShown(IEnumerable<Choice> shown)
        {
            int ambiguous=0;
            foreach(var group in shown.GroupBy(o=>o.Key)){
                // One kit per slot. Keep an existing choice among the matches,
                // otherwise require a click if there is no single best recipient.
                var match=group.FirstOrDefault(o=>assignments.GetValueOrDefault(o.Key)==o.Member.Pick)
                    ??group.FirstOrDefault(o=>o.Member.Id==o.Slot.Holder?.Owner)
                    ??(group.Count()==1?group.First():null);
                if(match==null){ambiguous++;continue;}
                Set(group.Key,match.Member);
            }
            return ambiguous;
        }
        internal Target[] ForRound(string account,List<K.Slot> slots,Choice[] choices,Contact[] contacts)
        {
            var active=choices.Where(o=>o.Member.Account==account && o.Slot.Holder?.Owner==o.Member.Id && Contains(o))
                .Select(o=>o.Key).ToHashSet();
            selected.IntersectWith(active);
            if(active.Count==0)return [];
            // Reserve stock already allocated to unchecked slots, without buying their shortages.
            var excluded=slots.Select(s=>(s.Fc,s.Number)).Where(k=>!active.Contains(k)).ToHashSet();
            return Targets(slots,contacts,excluded).Where(t=>t.NeedsVisit && t.Available && t.Receiver!.Account==account).ToArray();
        }
    }

    internal static DeliveryItem[] Sum(IEnumerable<DeliveryItem> items)=>items.GroupBy(i=>i.ItemId)
        .OrderBy(g=>g.Key).Select(g=>new DeliveryItem(g.Key,false,g.Sum(i=>i.Quantity))).ToArray();

    internal static Target[] Targets(IEnumerable<K.Slot> slots,Contact[] contacts,
        HashSet<(string Fc,int Number)> excluded)
    {
        var byId=contacts.ToDictionary(c=>c.Id);
        var rows=new List<Target>();
        foreach(var group in slots.DistinctBy(s=>(s.Fc,s.Number)).GroupBy(s=>(s.Fc,Owner:s.Holder?.Owner??""))){
            var first=group.First();
            List<DeliveryItem> goal=[],missing=[];
            List<int> pending=[];
            foreach(var slot in group){
                bool selected=!excluded.Contains((slot.Fc,slot.Number));
                if(selected && !slot.Supplied)pending.Add(slot.Number);
                void Add(uint id,int count,int shortage){
                    // Keep parts already assigned to another slot in this bag. Never
                    // use a second slot's three credits again for the third slot.
                    // A kit already in this FC's chest is not a delivery to the operator.
                    int bagGoal=count-(slot.FromChest?.GetValueOrDefault(id)??0);
                    var amount=selected?bagGoal:bagGoal-shortage;
                    if(amount>0)goal.Add(new(id,false,amount));
                    if(selected && shortage>0)missing.Add(new(id,false,shortage));
                }
                foreach(var part in new[]{K.Hull,K.Stern,K.Bow,slot.Upgrade?K.Unkiu:K.Shark})
                    Add(part,1,slot.Missing.Contains(part)?1:0);
                Add(K.Credit,slot.Cost,slot.CreditsMissing);
            }
            rows.Add(new(byId.GetValueOrDefault(group.Key.Owner),first.Company,first.Fc,pending.ToArray(),
                first.Known,first.Holder?.Registration==true,Sum(goal),Sum(missing)));
        }
        return rows.ToArray();
    }

    // A second carrier can receive the combined shortage for characters on the
    // crafter's own account. Its own workshop stock stays allocated to its FC.
    internal static DeliveryItem[] LoadForRelay(Target[] recipients,Target? relayKit)
    {
        var need=Sum(recipients.SelectMany(r=>r.Missing));
        return need.Select(i=>i with{Quantity=i.Quantity+
            (relayKit?.Goal.FirstOrDefault(x=>x.ItemId==i.ItemId)?.Quantity??0)}).ToArray();
    }

    internal static DeliveryRelayPlan Relay(Contact source,Contact second,Target[] outbound,Target[] returning,
        Target[] all,bool checkEstate,Func<string,TradeItemKey,int?> onHand,
        ManualDeliveryStock? stock=null,Func<TradeItemKey,DeliveryCopies?>? secondStock=null)
    {
        if(!source.Synced || !second.Synced || DeliveryTeleport.Blocked(second.Character) || source.SameService(second) ||
            outbound.Any(t=>t.Receiver==null || t.Receiver.Account!=second.Account || t.Receiver.SameService(source)) ||
            returning.Any(t=>t.Receiver==null || t.Receiver.Account!=source.Account || t.Receiver.SameService(second)))
            throw new InvalidOperationException("Review the two carriers and their receiving accounts.");
        var used=new HashSet<(string,int)>();
        DeliveryRoundStop Stop(Target target){
            if(!target.Available || !target.NeedsVisit || target.Slots.Any(n=>!used.Add((target.Fc,n))))
                throw new InvalidOperationException("Choose one synced recipient per open submarine slot.");
            return target.Stop(checkEstate) with{Kit=new(target.Fc,target.Slots)};
        }
        var own=all.FirstOrDefault(t=>t.Receiver?.Id==source.Id);
        var other=all.FirstOrDefault(t=>t.Receiver?.Id==second.Id);
        // Keep the second carrier's already allocated parts even when they were
        // not selected to receive a personal kit.
        var protectedStock=other==null?Array.Empty<DeliveryItem>():other.Goal.Select(i=>i with{
            Quantity=i.Quantity-(other.Missing.FirstOrDefault(m=>m.ItemId==i.ItemId)?.Quantity??0)
        }).Where(i=>i.Quantity>0).ToArray();
        var forward=outbound.Select(Stop).ToArray();
        var back=returning.Select(Stop).ToArray();
        return stock==null?DeliveryRelayPlan.Build(source.Id,second.Id,forward,back,true,onHand,own?.Goal,protectedStock)
            :stock.Relay(source.Id,second.Id,forward,back,true,secondStock??(_=>null),own?.Goal,protectedStock);
    }

    internal static DeliveryRoundStop[] Plan(Contact source,Target[] selected,Contact? relay,Target[] all,
        bool checkEstate,Func<string,TradeItemKey,int?> onHand)
    {
        if(!source.Synced)throw new InvalidOperationException("Sync the carrier and its service account first.");
        if(selected.Length==0)return [];
        if(selected.Any(t=>!t.Available || t.Receiver!.Id==source.Id || !t.NeedsVisit) ||
            selected.Select(t=>t.Receiver!.Id).Distinct().Count()!=selected.Length ||
            selected.Select(t=>t.Receiver!.Account).Distinct().Count()!=1)
            throw new InvalidOperationException("Review the receiving account and character assignments.");
        DeliveryRoundStop[] stops;
        if(selected.Any(t=>t.Receiver!.SameService(source))){
            if(relay==null || !relay.Synced || DeliveryTeleport.Blocked(relay.Character) || relay.SameService(source) ||
               selected.Any(t=>!t.Receiver!.SameService(source) || relay.SameService(t.Receiver)))
                throw new InvalidOperationException("Choose a carrier on another service account.");
            var own=all.FirstOrDefault(t=>t.Receiver?.Id==relay.Id);
            stops=[new(relay.Id,LoadForRelay(selected,own),false)];
        }else{
            if(relay!=null)throw new InvalidOperationException("Review the new receiving account.");
            stops=selected.Select(t=>t.Stop(checkEstate)).ToArray();
        }
        return DeliveryRoundStop.Visits(stops,true,onHand);
    }

    internal static bool Matches(DeliveryRoundStop[] a,DeliveryRoundStop[] b)=>a.Length==b.Length &&
        a.Zip(b).All(pair=>pair.First.Recipient==pair.Second.Recipient &&
            pair.First.CheckEstate==pair.Second.CheckEstate && pair.First.Items.SequenceEqual(pair.Second.Items));

    internal static DeliveryItem[] Shortages(DeliveryRoundStop[] stops,Func<string,TradeItemKey,int?> onHand,
        Dictionary<TradeItemKey,int> available,DeliveryItem[] reserve)
    {
        var amounts=Sum(stops.SelectMany(stop=>stop.Items.Select(i=>i with{
            Quantity=DeliverySupplyTotal.Missing(i.Quantity,onHand(stop.Recipient,new(i.ItemId,false)))??0})));
        return amounts.Where(i=>i.Quantity>0).Select(i=>i with{Quantity=i.Quantity+
            (reserve.FirstOrDefault(r=>r.ItemId==i.ItemId)?.Quantity??0)-available.GetValueOrDefault(new(i.ItemId,false))})
            .Where(i=>i.Quantity>0).ToArray();
    }
}
