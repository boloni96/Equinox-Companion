using Dalamud.Bindings.ImGui;
using D=EquinoxCompanion.SubmarineDelivery;

namespace EquinoxCompanion;

public sealed partial class Plugin
{
    private sealed record GcStop(D.Contact Member,GcRequest[] Rows)
    {
        internal Dictionary<uint,int> Need {get;}=GcRequestPolicy.Need(Rows);
    }
    private sealed record GcRoundDraft(string Pairing,long Reset,D.Contact Sender,GcStop[] Stops)
    {
        internal string Account="",Relay="";
        internal bool Suggested,PreferHq=true,AutoTurnIn,TurnInHq=true;
    }
    private GcRoundDraft? gcRoundDraft;

    private string PrepareGcRequestDelivery(SharedCharacter sender,(SharedCharacter Character,GcRequest[] Rows)[] recipients)
    {
        if(!config.SyncEnabled || config.PairingKey.Length!=64 || config.SharedRoster is not {} roster)
            return "Pair both clients with the same Journal first.";
        if(DeliveryWriting || deliveryRun.Length!=0 || roundAction.Length!=0 || menuDelivery!=null)
            return "Finish the current delivery first.";
        if(kitDraft!=null || spareDraft!=null)
        {
            OpenItemDelivery();
            return "Choose Back to deliveries in Item Delivery, then reopen the daily requests.";
        }
        var contacts=D.Contacts(roster);
        var source=contacts.FirstOrDefault(c=>c.Id==sender.Id);
        if(source==null || !source.Synced || !Player.IsLoaded || CurrentSharedCharacter()?.Id!=sender.Id ||
            source.Character.ContentId!=Player.ContentId.ToString() || sender.ContentId!=source.Character.ContentId)
            return "Log in on the synced carrier to review delivery.";
        var stops=new List<GcStop>();
        foreach(var group in recipients.GroupBy(r=>r.Character.Id))
        {
            var rows=group.SelectMany(r=>r.Rows).Where(r=>!r.Done && r.Item>1 && r.Quantity>0).Distinct().ToArray();
            if(rows.Length==0)continue;
            var member=contacts.FirstOrDefault(c=>c.Id==group.Key);
            if(member==null || !member.Synced || group.Any(r=>r.Character.ContentId!=member.Character.ContentId) ||
                (member.Account==source.Account)!=(member.Character.GameAccountKey==source.Character.GameAccountKey) ||
                member.Id!=source.Id && member.Character.ContentId==source.Character.ContentId)
                return $"Review the synced character and account for {group.First().Character.Name}.";
            if(rows.GroupBy(r=>r.Job).Any(g=>g.Count()>1))return $"Refresh daily requests for {member.Label}.";
            stops.Add(new(member,rows));
        }
        if(!stops.Any(s=>s.Member.Id!=source.Id && s.Need.Count>0))
            return "No other selected character needs a delivery.";
        gcRoundDraft=new(config.PairingKey,GcRequestPolicy.NextReset(DateTimeOffset.UtcNow.ToUnixTimeSeconds()),source,stops.ToArray());
        deliveryNotice="";
        OpenItemDelivery();
        return "Review daily requests in Item Delivery. No route has started.";
    }

    private bool DrawGcRequestDelivery()
    {
        if(gcRoundDraft is not {} draft)return false;
        if(kitDraft!=null || spareDraft!=null){gcRoundDraft=null;return false;}
        ImGui.TextUnformatted("Daily Grand Company requests");
        if(DeliveryWriting || roundAction.Length!=0){ImGui.TextDisabled("Creating the delivery…");return true;}
        SameLineIfFits(ButtonWidth("Back to deliveries"));
        if(ImGui.SmallButton("Back to deliveries")){gcRoundDraft=null;deliveryNotice="";return true;}
        try{DrawGcRequestRoute(draft);}
        catch(InvalidOperationException e){ImGui.TextWrapped(e.Message);}
        if(roundAction.Length!=0)gcRoundDraft=null;
        return true;
    }

    private void DrawGcRequestRoute(GcRoundDraft draft)
    {
        var source=draft.Sender;
        void Validate(D.Contact[] contacts)
        {
            if(DateTimeOffset.UtcNow.ToUnixTimeSeconds()>=draft.Reset)
                throw new InvalidOperationException("The daily reset passed. Capture the new requests before starting.");
            if(draft.Pairing!=config.PairingKey || source.Id!=CurrentSharedCharacter()?.Id ||
                source.Character.ContentId!=Player.ContentId.ToString() || !contacts.Any(c=>c.Pick==source.Pick))
                throw new InvalidOperationException("Carrier or pairing changed. Reopen daily requests.");
            foreach(var stop in draft.Stops)
            {
                var today=GcToday(stop.Member.Id);
                if(!contacts.Any(c=>c.Pick==stop.Member.Pick) || !stop.Rows.All(row=>today.Contains(row)))
                    throw new InvalidOperationException($"Requests or account changed for {stop.Member.Label}. Reopen daily requests.");
            }
        }
        if(config.SharedRoster is not {} roster)return;
        var contacts=D.Contacts(roster);
        Validate(contacts);
        RefreshRoundStock();
        if(roundLiveRecipient!=source.Id || roundStock==null){ImGui.TextWrapped("Waiting for the carrier's bags.");return;}
        var pending=draft.Stops.Where(s=>s.Member.Id!=source.Id && s.Need.Count>0).ToArray();
        var back=pending.Where(s=>s.Member.Account==source.Account).ToArray();
        var groups=pending.Where(s=>s.Member.Account!=source.Account).GroupBy(s=>s.Member.Account)
            .OrderByDescending(g=>g.First().Member.SamePerson(source)).ToArray();
        ImGui.TextWrapped($"Carrier · {source.Label} · Top up each character's own requests.");
        if(groups.Length>0)
        {
            if(draft.Account.Length==0)draft.Account=groups[0].Key;
            if(DrawReceivingAccount(groups.Select(g=>(g.Key,$"{g.First().Member.AccountLabel} · {g.Count()} recipients")).ToArray(),
                ref draft.Account)){draft.Relay="";draft.Suggested=false;}
        }
        var outbound=pending.Where(s=>s.Member.Account==draft.Account).ToArray();
        int outside=pending.Length-outbound.Length-back.Length;
        if(outside>0)ImGui.TextWrapped($"{outside} on other accounts need a separate round.");
        D.Contact? relay=null;
        if(back.Length>0)
        {
            var choices=contacts.Where(c=>c.Synced && !c.SameService(source) &&
                (draft.Account.Length==0 || c.Account==draft.Account)).ToArray();
            if(!draft.Suggested)
            {
                draft.Relay=D.PreferredRelay(source,choices,roundSecondCarrier,collectionMain==source.Id?collectionAlt:"",
                    config.DeliveryPlans.Select(p=>p.Round?.SecondCarrier??""));
                draft.Suggested=true;
            }
            DrawSecondCarrier(choices,ref draft.Relay,true);
            relay=choices.FirstOrDefault(c=>c.Id==draft.Relay);
            if(relay==null){ImGui.TextWrapped($"Choose a carrier on another account to reach the {back.Length} on your own account.");return;}
        }
        ImGui.Checkbox("Prefer HQ for crafted supplies",ref draft.PreferHq);
        if(ImGui.IsItemHovered())ImGui.SetTooltip("Falls back to the other quality when needed. Allow HQ at the Personnel Officer to hand in HQ items.");
        string receiving=relay?.Account??draft.Account;
        var visits=draft.Stops.Where(s=>s.Member.SamePerson(source) &&
            (s.Member.Account==source.Account || s.Member.Account==receiving)).ToArray();
        ImGui.BeginDisabled(visits.Length==0);
        ImGui.Checkbox("Auto turn-in after delivery",ref draft.AutoTurnIn);
        ImGui.EndDisabled();
        MarketHelp("After the final stop, each client visits its own selected characters. Other people's accounts run separately. Teleports may cost gil.");
        if(visits.Length==0)ImGui.TextDisabled("Only your own characters can start automatically.");
        else if(draft.AutoTurnIn)
        {
            ImGui.Checkbox("Use HQ first for turn-ins",ref draft.TurnInHq);
            MarketHelp("Off uses NQ only. Delivery's quality preference is separate.");
            ImGui.TextWrapped($"{visits.Length} characters · {visits.Sum(s=>s.Rows.Length)} requests · missing or protected items stay pending.");
            if(visits.Any(s=>s.Member.Account!=source.Account))
                ImGui.TextWrapped("Use updated Companion on both clients. Check the GC turn-ins shown when joining on the receiving client.");
            if(draft.PreferHq && !draft.TurnInHq)
                ImGui.TextColored(SupplyOrange,"HQ supplies can be delivered but will stay in bags.");
        }
        ImGui.TextWrapped("Only available tradable items are allocated. Each recipient checks their bags before trading.");
        var plan=BuildGcRequestRoute(source,draft.Stops,outbound,back,relay,draft.PreferHq,true);
        if(plan.Returns.Length==0)
            foreach(var stop in plan.Stops)
                DrawDeliveryLine(DeliverySummary(DeliveryCharacter(stop.Recipient)?.Name??"",stop.Items,stop.Recipient));
        DrawRelayLaunch(plan,()=>{
            var latest=D.Contacts(config.SharedRoster??throw new InvalidOperationException("Sync the roster first."));
            Validate(latest);
            if(relay!=null && !latest.Any(c=>c.Pick==relay.Pick) || roundStock==null || roundLiveRecipient!=source.Id)
                throw new InvalidOperationException("Carrier changed. Review the delivery again.");
            var fresh=BuildGcRequestRoute(source,draft.Stops,outbound,back,relay,draft.PreferHq,false);
            if(!fresh.Matches(plan))throw new InvalidOperationException("Bag quantities changed. Review the refreshed route.");
            if(draft.AutoTurnIn && visits.Length>0)CheckGcDeliveryStart(draft,visits,receiving);
            return fresh;
        });
        if(roundAction is "create" or "createRelay" && draft.AutoTurnIn && visits.Length>0)
            gcCreating=new(draft.Pairing,draft.Reset,draft.TurnInHq,source,visits);
    }

    private DeliveryRelayPlan BuildGcRequestRoute(D.Contact source,GcStop[] all,GcStop[] outbound,GcStop[] back,
        D.Contact? relay,bool preferHq,bool preview)
    {
        // Keep each carrier's own turn-ins. A single pool pays for the outward
        // stops, the handoff and the return stops, even for shared item IDs.
        DeliveryItem[] Reserve(string id)
        {
            var keep=new List<DeliveryItem>();
            var own=all.FirstOrDefault(s=>s.Member.Id==id);
            if(own==null)return [];
            foreach(var request in own.Rows.GroupBy(r=>r.Item))
            {
                int remaining=request.Sum(r=>r.Quantity);
                foreach(bool hq in new[]{preferHq,!preferHq})
                {
                    int amount=Math.Min(remaining,RoundOnHand(id,new(request.Key,hq))??0);
                    if(amount>0)keep.Add(new(request.Key,hq,amount));
                    remaining-=amount;
                }
            }
            return keep.ToArray();
        }
        var reserve=Reserve(source.Id);
        var left=new Dictionary<TradeItemKey,int>();
        // A daily capture can know the number already held before a complete
        // bag scan is available. Use that count in the allocation as well as
        // the target, so e.g. 3 held + 7 in the carrier's bags reaches 10.
        var captured=new Dictionary<(string,TradeItemKey),int>();
        int? OnHand(string owner,TradeItemKey key)
        {
            if(owner==relay?.Id)return RelayOnHand(owner,key);
            return RoundOnHand(owner,key)??(captured.TryGetValue((owner,key),out int count)?(int?)count:null);
        }
        int Available(TradeItemKey key)
        {
            if(left.TryGetValue(key,out int value))return value;
            if(!roundReserved.TryGetValue(key.Item,out int garden))roundReserved[key.Item]=garden=GardenDeliveryReserve(key.Item);
            int keep=reserve.FirstOrDefault(i=>i.ItemId==key.Item && i.Hq==key.Hq)?.Quantity??0;
            return left[key]=Math.Max(0,(roundStock?.GetValueOrDefault(key)??0)-garden-keep);
        }
        DeliveryRoundStop Goal(GcStop stop)
        {
            var items=new List<DeliveryItem>();
            foreach(var (id,need) in stop.Need)
            {
                if(need<=0)continue;
                int target=stop.Rows.Where(r=>r.Item==id).Sum(r=>r.Quantity);
                var hasNq=RoundOnHand(stop.Member.Id,new(id,false));
                var hasHq=RoundOnHand(stop.Member.Id,new(id,true));
                int nq=hasNq??0,hq=hasHq??0;
                int gap=Math.Min(need,Math.Max(0,target-nq-hq));
                if(gap==0)continue;
                // The Journal expects a bag target per quality. Subtract
                // the other quality once, then let the receiver check live.
                bool high=preferHq && stop.Rows.Any(r=>r.Item==id && r.Job<16);
                var first=new TradeItemKey(id,high);
                var other=new TradeItemKey(id,!high);
                var key=Available(first)<gap && Available(other)>Available(first)?other:first;
                left[key]=Math.Max(0,Available(key)-gap);
                int held=key.Hq?hq:nq;
                if(hasNq==null && hasHq==null && !key.Hq && stop.Member.Id!=relay?.Id)
                    captured[(stop.Member.Id,key)]=held=target-need;
                items.Add(new(id,key.Hq,held+gap));
            }
            return new(stop.Member.Id,items.ToArray(),false);
        }
        var forward=outbound.OrderBy(s=>s.Member.Id==relay?.Id).Select(Goal).Where(s=>s.Items.Length>0).ToArray();
        DeliveryRelayPlan plan;
        var returning=back.Select(Goal).Where(s=>s.Items.Length>0).ToArray();
        var stock=new ManualDeliveryStock(key=>{
            int available=roundStock?.GetValueOrDefault(key)??0;
            return new DeliveryCopies(available,available);
        },id=>roundReserved.GetValueOrDefault(id),OnHand);
        if(relay!=null && returning.Length>0)
        {
            var keep=Reserve(relay.Id);
            for(int i=0;i<forward.Length;i++)
                if(forward[i].Recipient==relay.Id)
                    forward[i]=forward[i] with{Items=forward[i].Items.UnionBy(keep,x=>(x.ItemId,x.Hq)).ToArray()};
            plan=stock.Relay(source.Id,relay.Id,forward,returning,true,key=>ManualCopies(relay.Id,key),reserve,keep);
        }
        else
        {
            var direct=stock.Allocate(forward,true,protectedStock:reserve);
            plan=new(source.Id,"",true,DeliveryRoundStop.Visits(direct,true,OnHand),[],reserve,[]);
        }
        if(preview)DrawDeliverySkips(stock);
        return plan;
    }
}
