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
        string Hold,string Coverage,bool Verified,string Stamp,long Boundary,string Waiting,int OldTabs,int NextMask,ushort[] Returned,int SharedFits,
        WorkshopFitSelection[] Fits,Dictionary<uint,int[]> ChestTabs,bool Mixed);
    private sealed record SpareResult(SpareInput Input,W.Summary Current,W.Summary Next)
        : WeeklySpareCheck(Current,Next,Input.Hold,Input.Waiting,Input.Verified,Input.Returned)
    {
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
        internal Task<MixedResult[]>? Kits;
        internal readonly Dictionary<string,P.Choice> Pairs=[];
        internal readonly Dictionary<string,string> Rates=[];
        internal string Source="";
        internal bool Busy=>Work is {IsCompleted:false} || Kits is {IsCompleted:false};
        internal SpareResult[]? Rows;
        internal string Notice="",Filter="";
        internal bool OnlyNeed,RecentChest,AtRank,Refresh=true;
        internal readonly Dictionary<string,Dictionary<string,ushort[]>> Refits=[];
        internal DateTimeOffset At;
    }

    private W.Pages RecordedSparePages()
    {
        var pages=new W.Pages();
        foreach(var p in config.SharedRoster?.ItemLocations??[])pages.Observe(p.Key,p.At,p.Items,p.Stacks);
        var reads=DiscoveryReads();
        foreach(var e in reads.Kind("character.updated"))
            if(e.Character is {FcMember:not false,FreeCompany:{} company} && company.WorldId==e.Actor.HomeWorldId)
                pages.ObserveCompany(company,e.At);
        foreach(var e in reads.Kind("company.observed"))pages.ObserveCompany(e.Company,e.At);
        foreach(var e in reads.AllStorage())
            if(e.Storage is {} p)pages.Observe(p.Key,e.At,p.Items,p.Stacks);
        if(Player.IsLoaded)foreach(var (identity,p) in liveChestRecords)
            if(identity.Character==Player.ContentId && identity.World==Player.CurrentWorld.RowId)
                pages.Observe($"fc:{identity.Company}:{identity.Page}",p.At,[],p.Stacks);
        return pages;
    }

    // This capture runs on request or just before committing an action, never
    // in the draw loop. No stock from another operator is added to these bags.
    private sealed record SpareSnapshot(DeliveryBagIndex History,string Actor,Dictionary<TradeItemKey,int>? Bags,W.Pages Chest);
    private SpareInput[] ReadSpareInputs(FleetView view,SpareReview review,SpareSnapshot? snapshot=null)
    {
        if(view.Roster==null || review.Owner!=Player.ContentId || review.Pairing!=config.PairingKey)
            throw new InvalidOperationException("Character or pairing changed. Open a new spare check.");
        if(snapshot==null){
            RefreshRoundStock(true);
            snapshot=new(roundBags,roundLiveRecipient,roundLiveBags,RecordedSparePages());
        }
        var ids=Enumerable.Range(1,40).Select(i=>(Id:(ushort)i,Item:WeeklyItem((ushort)i)))
            .Where(p=>p.Item>0).ToDictionary(p=>p.Item,p=>p.Id);
        if(!K.Basic.All(ids.ContainsKey))throw new InvalidOperationException("Missing submarine component records.");
        var pages=snapshot.Chest;
        var rosterContacts=D.Contacts(view.Roster);
        var source=rosterContacts.FirstOrDefault(c=>c.Character.ContentId==review.Owner.ToString());
        var contacts=rosterContacts.Where(c=>c.Character.FcMember!=false && FleetOperator(c.Character).Voyages)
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
            var refits=review.Refits.GetValueOrDefault(fc);
            if(review.Refits.Count!=0 && refits==null)continue;
            var crew=subs[fc].OrderBy(s=>s.Boat.Slot).ToArray();
            var ships=crew.Select(s=>new ShiftSub(s.Row.Name,s.Boat,s.Parts,s.Row.Return)).ToArray();
            var plan=crew.FirstOrDefault()?.Rotation;
            var open=crew.FirstOrDefault()?.Sectors.ToHashSet()??[];
            bool pending=Loans(fc).Count>0 || config.PendingVoyageExchanges.ContainsKey(fc);
            var returned=new HashSet<ushort>();
            var fits=new List<WorkshopFitSelection>();
            Dictionary<uint,int[]> tabs=[];
            int sharedFits=0;
            bool mixed=review.Pairs.TryGetValue(fc,out var assignment);
            var preference=mixed?Array.Empty<ushort>():LevelPreference(fc);
            bool openOj=open.Contains(15) && open.Contains(10);
            string original=string.Join(",",ships.Select(s=>P.Code(s.Parts)));
            if(refits!=null && Handoff(fc) is {Weekly:true,ShareParts:true} weekly){
                for(int i=0;i<ships.Length;i++){
                    var sub=ships[i];
                    if(!refits.TryGetValue(crew[i].Key,out var target) || !P.Enabled(sub.Boat) ||
                        !X.Valid(sub.Parts) || !CanFitWeekly(Math.Max(P.Start,sub.Boat.Rank),target))continue;
                    if(sub.Boat.Slot is <0 or >3 || sub.Boat.Registration==0)continue;
                    fits.Add(new(fc,sub.Name,sub.Boat.Slot,sub.Boat.Registration,sub.Parts.ToArray(),target.ToArray()));
                    sharedFits|=1<<sub.Boat.Slot;

                    ships[i]=sub with{Parts=target,Boat=sub.Boat with{
                        Fit=openOj && OjBuildStatus(sub.Boat.Rank,target).Ready}};
                }
                var rebuilt=ships.Select(s=>s.Boat).ToArray();
                returned.UnionWith(W.LooseAfterFit(fits.ToArray()));
                var projected=mixed?assignment:L.Anchor(weekly,rebuilt,CurrentSubCap(),preference,slot=>ships[slot].Parts,utc);
                plan=P.PlanFleet(rebuilt,projected,CurrentSubCap(),utc);
            }
            var preview=review.AtRank || plan?.Work==null?W.AtStart(ships.Select(s=>s.Boat).ToArray(),plan,CurrentSubCap(),pending,
                preference,ships.Select(s=>s.Parts).ToArray(),
                slot=>openOj && OjBuildStatus(P.Start,ships[slot].Parts).Ready,utc):null;
            if(preview!=null){
                plan=preview.Plan;
                ships=ships.Select((s,i)=>s with{Boat=preview.Ships[i]}).ToArray();
            }
            var settings=plan?.Settings??Handoff(fc)??default;
            var boats=ships.Select(s=>s.Boat).ToArray();
            int mask=P.PartShift(boats,settings,CurrentSubCap(),utc)?.Mask??0;
            int nextMask=P.PartShift(boats,settings,CurrentSubCap(),utc+P.Week)?.Mask??0;
            long boundary=settings.Weekly?settings.WeeklyFrom+(settings.WeekIndex(utc)+1)*P.Week:0;
            var hold=crew.Length==0 && settings.Weekly?"Scan the four workshop slots":
                W.Hold(ships.Select(s=>s.Boat).ToArray(),plan,CurrentSubCap(),pending);
            if(hold=="" && ships.Any(s=>!X.Valid(s.Parts)))hold="Scan the fitted parts in the workshop";
            var members=contacts[fc].ToArray();
            var op=review.Picks.TryGetValue(fc,out var selected)?members.FirstOrDefault(m=>m.Pick==selected):
                D.UpgradeOperator(source,fc,members,null)??members.FirstOrDefault();
            if(hold=="" && op==null)hold="Check the FC operator and voyage permissions";
            int[] bags=new int[41],offers=new int[41];
            bool verified=false;
            int oldTabs=0;
            int? chestMask=null;
            string coverage="";
            if(hold=="" && op!=null){
                bool live=op.Id==snapshot.Actor && snapshot.Bags!=null;
                var (oldest,known)=snapshot.History.PartBags(op.Id);
                if(live){
                    foreach(var (item,id) in ids)bags[id]=snapshot.Bags!.GetValueOrDefault(new(item,false));
                }else foreach(var s in known)
                    if(ids.TryGetValue(s.ItemId,out var id))bags[id]=1;
                returned.RemoveWhere(id=>bags[id]>0);
                foreach(var id in returned)bags[id]=1;
                bool restock=config.RestockSubmarinesFromChest;
                var access=DisplayFleetAccess(op.Character);
                var scope=pages.Scope(fc,op.Character.World,access.ChestMask,now);
                chestMask=restock?scope.Mask:null;
                var chest=pages.Read(fc,restock,chestMask,ids,now,review.RecentChest);
                tabs=pages.Locations(fc,chestMask,restock,now,review.RecentChest);
                oldTabs=chest.OldTabs;
                offers=chest.Offers;
                bool bagOk=live || Fresh(oldest);
                bool chestOk=!restock || scope.Verified(chest.Count,chest.Expected,oldTabs,access.ChestAt,now);
                verified=bagOk && chestOk;
                coverage=live?"Live bags":oldest is {} at?(bagOk?"Bags · ":"Refresh bags · ")+DisplayTime.Local(at):"Bags incomplete";
                coverage+=!restock?" · Chest borrowing off":" · "+scope.Coverage(chest.Count,chest.Expected)+
                    (chest.Oldest is {} time?" · oldest "+DisplayTime.Local(time):"");
                if(oldTabs!=0)coverage+=(review.RecentChest?" · Ignored old tabs ":" · Reopen old tabs ")+
                    string.Join(", ",Enumerable.Range(1,5).Where(i=>(oldTabs&(1<<(i-1)))!=0));
                if(restock && (!access.ChestMask.HasValue || !Fresh(access.ChestAt)))coverage+=" · Check withdrawal rights";
            }
            string stamp=string.Join("|",JobStamp(fc,ships,settings,mask),boundary,op?.Pick,hold,verified,chestMask,
                original,nextMask,sharedFits,mixed,Handoff(fc),string.Join(",",returned.Order()),preview?.Waiting,oldTabs,oldTabs!=0 && review.RecentChest,
                string.Join(",",open.Order()),string.Join(",",bags.Select(n=>n>0?1:0)),string.Join(",",offers));
            inputs.Add(new(fleet,op,members,ships,settings,mask,open,new(bags,new int[41],4,false){Spares=offers},
                hold,coverage,verified,stamp,boundary,preview?.Waiting??"",oldTabs,nextMask,returned.Order().ToArray(),sharedFits,fits.ToArray(),tabs,mixed));
        }
        return inputs.ToArray();
    }

    private Func<SpareResult> PrepareSpareCheck(SpareInput input)
    {
        var ships=input.Ships;
        var stock=input.Stock;
        SpareResult Summarize(W.Pair[] pairs)=>new(input,W.Summarize(pairs.Take(pairs.Length/2),stock),
            W.Summarize(pairs.Skip(pairs.Length/2),stock));
        if(input.Hold.Length!=0)return ()=>Summarize([]);
        var preference=input.Mixed?Array.Empty<ushort>():LevelPreference(input.Fleet.Id);
        var boats=ships.Select(s=>s.Boat).ToArray();
        var masks=new[]{input.Boundary-1,input.Boundary}.Select(t=>P.PartShift(boats,input.Settings,CurrentSubCap(),t))
            .OfType<P.Shift>().ToArray();
        if(masks.Length!=2)return ()=>Summarize([new([],true),new([],true)]);
        if(L.Automatic(preference)){
            var requests=masks.SelectMany(mask=>JobRequests(input.Fleet.Id,ships,input.Settings,mask,
                input.Sectors,0,stock,input.SharedFits)).ToArray();
            return ()=>Summarize(requests.Select(W.Automatic).ToArray());
        }
        List<W.Pair> results=[];
        foreach(var mask in masks)
            foreach(var (g,l) in mask.Pairs){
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
        if(review.Pairs.Count!=0 && review.Source!="" &&
            review.Source!=MixedStamp(RosterSubs(view).Where(s=>review.Refits.GetValueOrDefault(s.Row.Fc)?.ContainsKey(s.Key)==true).ToArray(),
            DateTimeOffset.UtcNow.ToUnixTimeSeconds()))throw new InvalidOperationException("Fleet or sector records changed. Review the FCs again.");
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
        var bagParts=row.Current.Bags.Union(row.Next.Bags).Except(row.Input.Returned).Where(id=>id<=4).Select(WeeklyItem);
        return bagParts.Where(id=>owner!=roundLiveRecipient || roundStock==null ||
                (RoundOnHand(owner,new(id,false))??0)<=roundStock.GetValueOrDefault(new(id,false)))
            .Distinct().Order().Select(i=>new DeliveryItem(i,false,1)).ToArray();
    }

    private Dictionary<uint,int> SpareCrafts(SpareReview review,WorkshopQueueSave queue)
    {
        var reserve=SpareReserve(review,roundLiveRecipient);
        var plan=WorkshopPartPlan.Read(queue,WeeklyItem);
        var available=K.Basic.ToDictionary(id=>id,id=>plan.Loose(id,(roundStock?.GetValueOrDefault(new(id,false))??0)
            -(reserve.FirstOrDefault(r=>r.ItemId==id)?.Quantity??0),WorkshopPurpose.WeeklySpare));
        return W.Craft(SelectedSpares(review).Select(r=>r.Order),available,
            plan.Projects(WorkshopPurpose.WeeklySpare),0);
    }
}
