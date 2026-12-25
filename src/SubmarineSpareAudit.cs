using A=EquinoxCompanion.SubmarineJobOptimizer;
using D=EquinoxCompanion.SubmarineDelivery;
using K=EquinoxCompanion.SubmarineKits;
using L=EquinoxCompanion.SubmarineLevelKits;
using P=EquinoxCompanion.SubmarineProgression;
using W=EquinoxCompanion.WeeklySparePlan;
using X=EquinoxCompanion.SubmarineExchange;

namespace EquinoxCompanion;

public sealed partial class Plugin
{
    private sealed record SpareInput(StrategyFleet Fleet,D.Contact? Member,D.Contact[] Operators,
        ShiftSub[] Ships,P.Choice Settings,int Mask,HashSet<int> Sectors,A.Stock Stock,
        string Hold,string Coverage,bool Verified,string Stamp,long Boundary,string Waiting,int OldTabs);
    private sealed record SpareResult(SpareInput Input,W.Summary Current,W.Summary Next)
    {
        internal uint[] Need=>Current.Missing.Union(Next.Missing).Order().ToArray();
        internal bool Preview=>Input.Waiting.Length>0;
        internal bool Verified=>!Preview && Input.Verified && !Current.Blocked && !Next.Blocked;
        internal bool UsesParts=>Need.Length>0 || Current.Bags.Length+Current.Chest.Length+Next.Bags.Length+Next.Chest.Length>0;
        internal bool CheckStock=>Input.Hold.Length==0 && UsesParts && !Input.Verified;
        internal W.Candidate Candidate=>new(Input.Fleet.Id,Input.Stamp,Verified);
        internal W.Order Order=>new(Input.Fleet.Id,Input.Member?.Id??"",Need,Verified);
    }
    private sealed class SpareReview(ulong owner,string pairing)
    {
        internal readonly ulong Owner=owner;
        internal readonly string Pairing=pairing;
        internal Dictionary<string,D.Recipient> Picks=[];
        internal Dictionary<string,string> Checked=[];
        internal Task<SpareResult[]>? Work;
        internal SpareResult[]? Rows;
        internal string Notice="",Filter="";
        internal bool OnlyNeed,RecentChest,Refresh=true;
        internal DateTimeOffset At;
    }

    private W.Pages RecordedSparePages()
    {
        var pages=new W.Pages();
        foreach(var p in config.SharedRoster?.ItemLocations??[])pages.Observe(p.Key,p.At,p.Items,p.Stacks);
        foreach(var e in DiscoveryReads().AllStorage())
            if(e.Storage is {} p)pages.Observe(p.Key,e.At,p.Items,p.Stacks);
        if(Player.IsLoaded)foreach(var (identity,p) in liveChestRecords)
            if(identity.Character==Player.ContentId && identity.World==Player.CurrentWorld.RowId)
                pages.Observe($"fc:{identity.Company}:{identity.Page}",p.At,[],p.Stacks);
        return pages;
    }

    // This capture runs on request or just before committing an action, never
    // in the draw loop. No stock from another operator is added to these bags.
    private SpareInput[] ReadSpareInputs(FleetView view,SpareReview review)
    {
        if(view.Roster==null || review.Owner!=Player.ContentId || review.Pairing!=config.PairingKey)
            throw new InvalidOperationException("Character or pairing changed. Open a new spare check.");
        RefreshRoundStock(true);
        var ids=Enumerable.Range(1,40).Select(i=>(Id:(ushort)i,Item:WeeklyItem((ushort)i)))
            .Where(p=>p.Item>0).ToDictionary(p=>p.Item,p=>p.Id);
        if(!K.Basic.All(ids.ContainsKey))throw new InvalidOperationException("Missing submarine component records.");
        var pages=RecordedSparePages();
        var contacts=D.Contacts(view.Roster).Where(c=>c.Character.FcMember!=false && FleetOperator(c.Character).Voyages)
            .OrderByDescending(c=>FleetOperator(c.Character).VerifiedVoyages)
            .ThenByDescending(c=>c.Character.FcMaster || PairedMasterId(c.Character.FcId,c.Character.World)==c.Id)
            .ThenByDescending(c=>c.Synced).ThenBy(c=>c.Floater).ThenBy(c=>c.Label).ThenBy(c=>c.Id)
            .ToLookup(c=>c.Character.FcId);
        var now=DateTimeOffset.UtcNow;
        long utc=now.ToUnixTimeSeconds();
        bool Fresh(DateTimeOffset? at)=>W.Fresh(at,now);
        var subs=RosterSubs(view).ToLookup(s=>s.Row.Fc);
        var inputs=new List<SpareInput>();
        foreach(var fleet in StrategyFleets(view)){
            string fc=fleet.Id;
            var crew=subs[fc].OrderBy(s=>s.Boat.Slot).ToArray();
            var ships=crew.Select(s=>new ShiftSub(s.Row.Name,s.Boat,s.Parts,s.Row.Return)).ToArray();
            var plan=crew.FirstOrDefault()?.Rotation;
            var open=crew.FirstOrDefault()?.Sectors.ToHashSet()??[];
            bool pending=Loans(fc).Count>0 || config.PendingVoyageExchanges.ContainsKey(fc);
            var preview=W.AtStart(crew.Select(s=>s.Boat).ToArray(),plan,CurrentSubCap(),pending,
                LevelPreference(fc),crew.Select(s=>s.Parts).ToArray(),
                slot=>open.Contains(15) && open.Contains(10) && OjBuildStatus(P.Start,crew[slot].Parts).Ready,utc);
            if(preview!=null){
                plan=preview.Plan;
                ships=ships.Select((s,i)=>s with{Boat=preview.Ships[i]}).ToArray();
            }
            var settings=plan?.Settings??Handoff(fc)??default;
            int mask=settings.Target(utc);
            long boundary=settings.Weekly?settings.WeeklyFrom+(settings.WeekIndex(utc)+1)*P.Week:0;
            var hold=crew.Length==0 && settings.Weekly?"Scan the four workshop slots":
                W.Hold(ships.Select(s=>s.Boat).ToArray(),plan,CurrentSubCap(),pending);
            if(hold=="" && ships.Any(s=>!X.Valid(s.Parts)))hold="Scan the fitted parts in the workshop";
            var members=contacts[fc].ToArray();
            var op=review.Picks.TryGetValue(fc,out var selected)?members.FirstOrDefault(m=>m.Pick==selected):members.FirstOrDefault();
            if(hold=="" && op==null)hold="Check the FC operator and voyage permissions";
            int[] bags=new int[41],offers=new int[41];
            bool verified=false;
            int oldTabs=0;
            string coverage="";
            if(hold=="" && op!=null){
                bool live=op.Id==roundLiveRecipient && roundLiveBags!=null;
                var (oldest,known)=roundBags.PartBags(op.Id);
                if(live){
                    foreach(var (item,id) in ids)bags[id]=roundLiveBags!.GetValueOrDefault(new(item,false));
                }else foreach(var s in known)
                    if(ids.TryGetValue(s.ItemId,out var id))bags[id]=1;
                bool restock=config.RestockSubmarinesFromChest;
                var access=DisplayFleetAccess(op.Character);
                var chest=pages.Read(fc,restock,access.ChestMask,ids,now,review.RecentChest);
                oldTabs=chest.OldTabs;
                offers=chest.Offers;
                bool bagOk=live || Fresh(oldest);
                bool chestOk=!restock || access.ChestMask.HasValue && chest.Count==chest.Expected &&
                    oldTabs==0 && Fresh(access.ChestAt);
                verified=bagOk && chestOk;
                coverage=live?"Live bags":oldest is {} at?(bagOk?"Bags · ":"Refresh bags · ")+DisplayTime.Local(at):"Bags incomplete";
                coverage+=!restock?" · Chest borrowing off":chest.Expected==0?" · No withdrawal access":
                    $" · FC tabs {chest.Count}/{chest.Expected}"+(chest.Oldest is {} time?" · oldest "+DisplayTime.Local(time):"");
                if(oldTabs!=0)coverage+=(review.RecentChest?" · Ignored old tabs ":" · Reopen old tabs ")+
                    string.Join(", ",Enumerable.Range(1,5).Where(i=>(oldTabs&(1<<(i-1)))!=0));
                if(restock && (!access.ChestMask.HasValue || !Fresh(access.ChestAt)))coverage+=" · Check withdrawal rights";
            }
            string stamp=string.Join("|",JobStamp(fc,ships,settings,mask),boundary,op?.Pick,hold,verified,
                preview?.Waiting,oldTabs,oldTabs!=0 && review.RecentChest,
                string.Join(",",open.Order()),string.Join(",",bags.Select(n=>n>0?1:0)),string.Join(",",offers));
            inputs.Add(new(fleet,op,members,ships,settings,mask,open,new(bags,new int[41],4,false){Spares=offers},
                hold,coverage,verified,stamp,boundary,preview?.Waiting??"",oldTabs));
        }
        return inputs.ToArray();
    }

    private Func<SpareResult> PrepareSpareCheck(SpareInput input)
    {
        var ships=input.Ships;
        var stock=input.Stock;
        SpareResult Summarize(W.Pair[] pairs)=>new(input,W.Summarize(pairs.Take(2),stock),W.Summarize(pairs.Skip(2),stock));
        if(input.Hold.Length!=0)return ()=>Summarize([]);
        var preference=LevelPreference(input.Fleet.Id);
        int[] masks=[input.Mask,15^input.Mask];
        if(L.Automatic(preference)){
            var requests=masks.SelectMany(mask=>JobRequests(input.Fleet.Id,ships,input.Settings,mask,
                input.Sectors,0,stock)).ToArray();
            return ()=>Summarize(requests.Select(W.Automatic).ToArray());
        }
        List<W.Pair> results=[];
        foreach(int mask in masks)
            foreach(var (g,l) in X.Pairs(mask)){
                var a=ships[g];var b=ships[l];
                results.Add(W.Classic(WeeklyOptions(a,b,preference),g,l,a.Parts,b.Parts,stock,
                    (slot,parts)=>CanFitWeekly(ships[slot].Boat.Rank,parts),a.Boat.Fit));
            }
        return ()=>Summarize(results.ToArray());
    }

    private static SpareResult[] SelectedSpares(SpareReview review)=>(review.Rows??[])
        .Where(r=>r.Need.Length>0 && review.Checked.GetValueOrDefault(r.Input.Fleet.Id)==r.Input.Stamp).ToArray();

    private bool HasSpareTransfer(ulong owner)=>config.VoyageSpareLoans.Values.Any(list=>list.Any(l=>l.Operator==owner)) ||
        config.PendingVoyageExchanges.Values.Any(x=>x.Operator==owner);

    private void ValidateSpareReview(SpareReview review)
    {
        var view=GetFleetView();
        if(view?.Roster==null || submarineDisplayCache.Busy || submarineDisplayCache.Error.Length>0)
            throw new InvalidOperationException("Waiting for paired fleet records. Try again after sync.");
        if(HasSpareTransfer(review.Owner))
            throw new InvalidOperationException("Finish your open part exchange or return borrowed parts before using this stock.");
        var fresh=ReadSpareInputs(view,review).ToDictionary(i=>i.Fleet.Id);
        if(review.Rows==null || review.Rows.Length!=fresh.Count || review.Rows.Any(r=>
            fresh.GetValueOrDefault(r.Input.Fleet.Id)?.Stamp!=r.Input.Stamp))
            throw new InvalidOperationException("Stock, operators or weekly plans changed. Refresh the spare check before continuing.");
    }

    // A tradable Shark used by the carrier's own rotation is still spoken for.
    // A bound copy in the same bag already protects that requirement.
    private DeliveryItem[] SpareReserve(SpareReview review,string owner)
    {
        var row=review.Rows?.FirstOrDefault(r=>r.Input.Member?.Id==owner);
        if(row==null)return [];
        var bagParts=row.Current.Bags.Union(row.Next.Bags).Where(id=>id<=4).Select(WeeklyItem);
        return bagParts.Where(id=>owner!=roundLiveRecipient || roundStock==null ||
                (RoundOnHand(owner,new(id,false))??0)<=roundStock.GetValueOrDefault(new(id,false)))
            .Distinct().Order().Select(i=>new DeliveryItem(i,false,1)).ToArray();
    }

    private Dictionary<uint,int> SpareCrafts(SpareReview review,WorkshopQueueSave queue)
    {
        var reserve=SpareReserve(review,roundLiveRecipient);
        var available=K.Basic.ToDictionary(id=>id,id=>Math.Max(0,(roundStock?.GetValueOrDefault(new(id,false))??0)
            -(reserve.FirstOrDefault(r=>r.ItemId==id)?.Quantity??0)));
        return W.Craft(SelectedSpares(review).Select(r=>r.Order),available,
            queue.Items.Select(i=>(i.ItemId,i.Quantity)),queue.Completed);
    }
}
