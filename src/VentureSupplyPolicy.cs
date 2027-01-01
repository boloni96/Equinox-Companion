namespace EquinoxCompanion;

public sealed record VentureMaterialTargets(int Coke=0,int Sap=0,int Ore=0,int Potash=0,int Log=0,int Scheelite=0)
{
    internal Dictionary<uint,int> Desired()=>new()
        {[5530]=Coke,[5532]=Sap,[5119]=Ore,[5501]=Potash,[7596]=Log,[7597]=Scheelite};
}

// Local to a pairing and a machine. A remote plan change never grants spending or turn-in permission.
public sealed record SupplySettings(bool Enabled=false, bool Buy=false, bool Deliver=false,
    bool Assist=true, int Target=24, int Restock=8, int Recover=4, int Resume=8, int Reserve=1,
    int KeepSeals=10000, int Batch=99, int Daily=500, int Helpers=10, bool BagGear=false,
    int SaleLimit=0, bool ArmouryRewards=false)
{
    // Applies to ordinary restocks only. Existing saved settings keep their
    // permissions, seal floor and purchase limits when this field is absent.
    public bool BuyMaximum {get;init;}=true;
    // Applies to enabled orders and approved Quick recovery helpers.
    // Seals keep their separate floor, including during recovery.
    public bool UseReserveForAssignments {get;init;}=true;
    public bool BuyMaterials {get;init;}
    public int MaterialHours {get;init;}=120;
    public int MaterialDailySeals {get;init;}=90000;
    public bool WorkshopMaterials {get;init;}=true;
    public VentureMaterialTargets MaterialTargets {get;init;}=new();
    public bool ManualArmoury {get;init;}
    public bool ListRewards {get;init;}
    public bool StoreRewards {get;init;}
    public bool KeepAppearances {get;init;}=true;
    public bool Valid() => Reserve>=0 && Reserve<Recover && Recover<=Restock && Recover<Resume
        && Math.Max(Restock,Resume)<=Target && Target<=168 && KeepSeals is >=0 and <=100000
        && Batch is >=1 and <=999 && Daily is >=1 and <=65000 && Helpers is >=1 and <=10 && SaleLimit>=0;

    public int AffordableVentures(int tokens,int seals,int today)
    {
        if(!Enabled || !Buy || !Valid() || tokens is <0 or >=65000 || seals<=KeepSeals || today<0 || today>=Daily)
            return 0;
        return Math.Min((seals-KeepSeals)/200,Math.Min(Daily-today,65000-tokens));
    }
}
public sealed record SupplyRecord(long At,int Spent=0,int Bought=0,int Seals=0,int Quick=0,int FromQuick=0,int Gear=0)
{
    public int MaterialSeals {get;init;}
}
// Separate from cash flow. Null gear means unknown, zero means confirmed non-equipment.
public sealed record QuickReturn(long At,string Retainer,long Timer,uint? Gear,int Offer=0)
{
    // Null identifies old records with no FC attribution. An empty string
    // is a newly observed return away from home or without a verified FC.
    public string? Company {get;init;}
    public int Credits {get;init;}
}
internal readonly record struct QuickPerformance(int Rated,int Value,int Unrated)
{
    internal bool Trial=>Rated<8;
    internal bool CoversCost=>Value>400L*Rated;
}
public sealed record VentureStarterMove(string Owner,string Retainer,int Job,uint Item,int Bag,ushort Slot,
    int Before,int Attempts,long At,bool GearWindow=false);
internal enum StarterOutcome { Wait, Verified, Reopen, Retry, Hold }
internal enum EquipmentReceipt { Wait, Verified, Unchanged, Conflict }
internal static class VentureEquipmentPolicy
{
    // An absent command is different from an explicit refusal. Only a complete
    // native menu on an empty main hand can authorize the extra fallback.
    internal static bool MissingEquip(IReadOnlyList<string> labels,string equip)=>
        !string.IsNullOrWhiteSpace(equip) && labels.Count is >0 and <=32 &&
        labels.All(label=>!string.IsNullOrWhiteSpace(label) && label.Trim()!=equip.Trim());

    internal static bool EmptyHandFallback(bool missing,bool sameWindow,bool mainHandSource,
        int destination,uint previous,uint main,uint offhand)=>
        missing && sameWindow && mainHandSource && destination==0 && previous==0 && main==0 && offhand==0;

    // Before shopping a skipped retainer may also have reserved purchases.
    // Release only its copies, preserving route order and other reservations.
    internal static Queue<GearOffer> WithoutPurchases(IEnumerable<GearOffer> queue,GearChange[] skipped)
    {
        var remaining=queue.ToList();
        foreach(var change in skipped)
            if(change.Buy && !remaining.Remove(change.Offer))
                throw new InvalidOperationException("Gear shopping reservation changed.");
        return new(remaining);
    }

    internal static EquipmentReceipt Receipt(bool reselected,bool busy,bool stable,bool mainHasItem,
        int destination,uint replacement,uint old,int before,uint worn,uint source,int held)
    {
        if(!reselected || busy || !stable || held<0)return EquipmentReceipt.Wait;
        if(replacement==0 || before<=0 || old==replacement || destination is <0 or >12 or 5 ||
            destination==0 && mainHasItem!=(worn!=0))return EquipmentReceipt.Conflict;
        if(worn==replacement && source==old && held==before-1)return EquipmentReceipt.Verified;
        if(worn==old && source==replacement && held==before)return EquipmentReceipt.Unchanged;
        return EquipmentReceipt.Conflict;
    }
    internal static int EquipIndex(IReadOnlyList<string> labels,string equip,uint disabled,uint submenus)
    {
        if(string.IsNullOrWhiteSpace(equip) || labels.Count is 0 or >32)return -1;
        int index=-1;
        for(int i=0;i<labels.Count;i++)
        {
            if(labels[i]!=equip)continue;
            if(index!=-1 || ((disabled|submenus)&(1u<<i))!=0)return -1;
            index=i;
        }
        return index;
    }
}
internal sealed record VentureStarterReview(string Owner,string Key,int Job,VentureClassChoice[] Remaining);

internal static class VentureStarterPolicy
{
    internal static int AssignedJob(VentureSupplies state,string cid,VentureRetainer row)
    {
        string key=cid+"/"+row.Id;
        return row.Level==1 && row.Job>0 && row.Task==0 && !state.HeldStarters.ContainsKey(key) &&
            !state.Prepare.ContainsKey(key) && VentureSupplyPolicy.StarterJobs.Contains(row.Job) &&
            VentureSupplyPolicy.Cap(state.Owners.GetValueOrDefault(cid),row.Job)>0 ? row.Job:0;
    }

    internal static int ReviewJob(VentureSupplies state,string cid,VentureRetainer row)=>
        state.Prepare.GetValueOrDefault(cid+"/"+row.Id,AssignedJob(state,cid,row));

    // Older releases tried moving the item without opening the gear window.
    // A relog can reorder the Armoury Chest. Rebind only a unique, still-owned
    // unprotected starter after the same empty hand has been checked again.
    internal static bool Rebind(VentureStarterMove move,bool reopened,uint hand,int held,int eligible)=>
        !move.GearWindow && reopened && hand==0 && move.Before==1 && held==1 && eligible==1;

    // Freeze the saved, unlocked assignments when the user starts the batch.
    // The interrupted retainer is verified separately before any class choice.
    internal static VentureStarterReview Review(VentureSupplies state,string cid,string owner,
        VentureRetainer[] rows,VentureRetainer first,IReadOnlyDictionary<string,int>? prior=null)
    {
        string key=cid+"/"+first.Id;
        var levels=state.Owners.GetValueOrDefault(cid);
        var remaining=VentureSupplyPolicy.UnlockChoices(state,cid,rows,0,false)
            .Where(x=>x.Key!=key && !x.Suggested && VentureSupplyPolicy.Cap(levels,x.Job)>0).ToArray();
        if(prior!=null)
            remaining=[..remaining,..rows.Where(r=>r.Id!=first.Id && AssignedJob(state,cid,r)>0 &&
                prior.GetValueOrDefault(cid+"/"+r.Id)==r.Job).Select(r=>new VentureClassChoice(cid+"/"+r.Id,r.Job,false))];
        return new(owner,key,ReviewJob(state,cid,first),remaining);
    }

    internal static bool MayContinue(VentureSupplies state,string cid,string owner,VentureStarterReview? review,
        VentureRetainer row,int job,bool verified,bool refreshing,bool priorAssignment=false)
    {
        string key=cid+"/"+row.Id;
        return verified && review!=null && owner==review.Owner && key!=review.Key &&
            !state.Review.Contains(cid) && !state.PendingStarters.ContainsKey(cid) &&
            !state.PendingPurchases.ContainsKey(cid) && !state.PendingFits.ContainsKey(cid) &&
            row.Task==0 && !state.HeldStarters.ContainsKey(key) && job>0 &&
            (priorAssignment ? AssignedJob(state,cid,row)==job :
                (row.Job==0 || refreshing && row.Job==job) && state.Prepare.GetValueOrDefault(key)==job) &&
            VentureSupplyPolicy.Cap(state.Owners.GetValueOrDefault(cid),job)>0 &&
            review.Remaining.Any(x=>x.Key==key && !x.Suggested && x.Job==job);
    }

    internal static bool Matches(VentureSupplies state,string cid,string owner,VentureRetainer row,
        int job,uint item,string itemName)
    {
        var key=cid+"/"+row.Id;
        if(!state.Review.Contains(cid) || state.PendingPurchases.ContainsKey(cid) || state.VendorReviews.Contains(cid) ||
            state.PendingFits.ContainsKey(cid) || state.HeldStarters.ContainsKey(key) ||
            !ulong.TryParse(owner,out var character) || character==0 || !ulong.TryParse(row.Id,out var id) || id==0 ||
            string.IsNullOrWhiteSpace(row.Name) || ReviewJob(state,cid,row)!=job ||
            row.Job!=0 && row.Job!=job || item==0 || VentureSupplyPolicy.Starter(job).Item!=item)return false;
        if(state.PendingStarters.TryGetValue(cid,out var move))
            return move.Owner==owner && move.Retainer==row.Id && move.Item==item && move.Job==job &&
                move.Attempts is 1 or 2 && move.Before>0;
        // Older versions stored only the action text. Require the exact saved
        // starter, retainer name and owner-scoped choice, never a prefix match.
        return !string.IsNullOrWhiteSpace(itemName) &&
            state.ReviewDetails.GetValueOrDefault(cid)==$"Equip {itemName} on {row.Name}";
    }

    internal static StarterOutcome Observe(VentureStarterMove move,uint hand,uint source,int held,
        bool busy,bool eligible,bool reopened,long now)
    {
        if(busy || held<0 || now<move.At)return StarterOutcome.Wait;
        if(hand==move.Item && source==0 && held==move.Before-1)return StarterOutcome.Verified;
        if(now-move.At<5)return StarterOutcome.Wait;
        if(!reopened)return StarterOutcome.Reopen;
        return move.Attempts==1 && move.Before>0 && hand==0 && source==move.Item &&
            held==move.Before && eligible ? StarterOutcome.Retry : StarterOutcome.Hold;
    }
}

public sealed record SupplyOwner(int Company,int Rank,int Seals,int Max,int[] Levels);

// An enabled Level order only needs the switch. An off order also needs
// explicit selection before it can be enabled in Preparation.
internal enum LevelPreparation { Unchanged, Ready, OwnerCap, CheckBell, OnHold }
internal enum VentureQuickChoice { Ready, Train, NoClass, CheckBell, OwnerCap, OnHold }
internal static class VentureLevelPreparation
{
    // An explicit Quick choice applies independently to each retainer. A
    // trainee still uses the regular leveling order until Quick is verified.
    internal static VentureQuickChoice QuickChoice(VentureProfile profile,SupplyOwner? owner,bool held)
    {
        var row=profile.Row;
        if(row.Job<=0)return VentureQuickChoice.NoClass;
        if(held)return VentureQuickChoice.OnHold;
        if(!profile.Recorded || profile.NeedsBell || row.Level<=0)return VentureQuickChoice.CheckBell;
        int cap=VentureSupplyPolicy.Cap(owner,row.Job);
        if(cap>0 && row.Level>cap)return VentureQuickChoice.CheckBell;
        if(row.Level>=10)return VentureQuickChoice.Ready;
        if(cap<=0)return VentureQuickChoice.CheckBell;
        return cap<10?VentureQuickChoice.OwnerCap:VentureQuickChoice.Train;
    }

    internal static VentureOrder AssignQuick(VentureOrder current,bool enabled,VentureQuickChoice choice)
    {
        if(choice is not (VentureQuickChoice.Ready or VentureQuickChoice.Train))return current;
        bool train=choice==VentureQuickChoice.Train;
        var mode=train?VentureMode.Level:VentureMode.Quick;
        if(mode==current.Mode)return current with{Enabled=enabled,QuickAtTen=train};
        return new VentureOrder(enabled,mode,"",Guid.NewGuid().ToString("N")){QuickAtTen=train};
    }

    internal static bool ShowQuickOrder(VentureOrder order)=>order.Mode is VentureMode.Level or VentureMode.Quick;
    internal static bool NeedsQuickTraining(VentureOrder order,int level)=>order.Mode==VentureMode.Quick && level is >0 and <10;
    internal static bool Candidate(VentureOrder order)=>order.Mode==VentureMode.Level && !(order.Enabled && order.QuickAtTen);

    internal static LevelPreparation Inspect(VentureProfile profile,VentureOrder order,SupplyOwner? owner,bool held)
    {
        var row=profile.Row;
        if(!Candidate(order) || row.Job<=0)return LevelPreparation.Unchanged;
        if(held)return LevelPreparation.OnHold;
        int cap=VentureSupplyPolicy.Cap(owner,row.Job);
        if(!profile.Recorded || profile.NeedsBell || row.Level<=0 || cap<=0 || row.Level>cap)
            return LevelPreparation.CheckBell;
        return cap<10?LevelPreparation.OwnerCap:LevelPreparation.Ready;
    }

    internal static VentureOrder Enable(VentureProfile profile,VentureOrder order,SupplyOwner? owner,bool held)=>
        Inspect(profile,order,owner,held)!=LevelPreparation.Ready?order:
        profile.Row.Level>=10?order with{Enabled=true,Mode=VentureMode.Quick,QuickAtTen=false}:
            order with{Enabled=true,QuickAtTen=true};
}
public sealed record SupplyOverride(uint Original,string Reset,long Timer);
public sealed record SupplyStamp(uint Item,int Bag,int Slot,long At,bool Quick,string Retainer="",bool Retired=false)
{
    // Generated once for each observed drop. Old single-copy receipts have no key.
    public Guid Drop {get;init;}
    // A manual move invalidates approvals, even if another sort returns it to its original slot.
    public int Moves {get;init;}
    public string Ended {get;init;}="";
}
// Bind a manual wardrobe review to the condition and appearance of that copy.
// GC and sale permissions still use their existing plain-piece checks.
internal readonly record struct SupplyGearState(bool Hq,uint Bond,uint Dye1,uint Dye2,bool Materia,
    bool Applied,bool Special,bool Repair)
{
    internal bool Dyed=>Dye1!=0 || Dye2!=0;
    internal bool Modified=>Hq || Bond>0 || Dyed || Materia || Applied || Special;
    internal bool CanStore(bool skipDyed)=>!Materia && !Repair && !Applied && !Special && !(Dyed && skipDyed);
    internal string Block()
    {
        var reasons=new List<string>();
        if(Hq)reasons.Add("HQ");
        if(Bond>0)reasons.Add("spiritbond");
        if(Dyed)reasons.Add("dyed");
        if(Materia)reasons.Add("materia attached");
        if(Applied)reasons.Add("glamour applied");
        if(Special)reasons.Add("special item");
        if(Repair)reasons.Add("needs repair");
        return reasons.Count==0?"Check item condition":string.Join(" · ",reasons);
    }
}
internal sealed record SupplyPiece(uint Id,int Bag,int Slot,string Block,SupplyStamp? Receipt,bool Market,int Index=-1,int Seals=0)
{
    // Refreshing a preview reconstructs the locations. Compare by value so
    // unchanged groups do not lose their selections on every redraw.
    private readonly struct CopySlots((int Bag,int Slot)[]? slots) : IEquatable<CopySlots>
    {
        internal readonly (int Bag,int Slot)[]? Values=slots;
        public bool Equals(CopySlots other)=>Values.AsSpan().SequenceEqual(other.Values.AsSpan());
        public override bool Equals(object? obj)=>obj is CopySlots other && Equals(other);
        public override int GetHashCode()
        {
            var hash=new HashCode();
            if(Values!=null)foreach(var slot in Values)hash.Add(slot);
            return hash.ToHashCode();
        }
    }
    private readonly CopySlots copies;
    internal (int Bag,int Slot)[]? VerifiedLocations {get=>copies.Values;init=>copies=new(value);}
    public bool Quick=>Receipt?.Quick==true;
    public bool Verified=>Receipt is {Retired:false} r && r.Item==Id && r.Bag==Bag && r.Slot==Slot;
    internal uint Rarity {get;init;}
    internal bool RelicProtected=>RelicGearPolicy.Protected(Id,Rarity,true);
    internal bool CanDeliver=>!RelicProtected && Block=="";
    public bool Automatic=>Verified && CanDeliver;
    // Only set after every non-price check has passed. A price lookup is never approval.
    internal bool PriceCandidate {get;init;}
    // These flags carry no venture, GC or automatic posting permission.
    internal bool OtherTradable=>Receipt==null && Market && Id!=0;
    internal bool OtherHq {get;init;}
    internal bool Relinkable {get;init;}
    internal ulong RelinkCrafter {get;init;}
    internal bool OtherPostable {get;init;}
    internal bool CanPostOther=>OtherTradable && OtherPostable && !RelicProtected && !StoreReward &&
        (Bag is >=0 and <=3 && Slot is >=0 and <35 || Bag is >=3200 and <=3500 && Slot is >=0 and <100);
    internal bool SameOther(SupplyPiece p)=>CanPostOther && p.CanPostOther && OtherHq==p.OtherHq && SameDrop(p);
    internal bool StoreReward {get;init;}
    internal SupplyGearState GearState {get;init;}
    internal bool CollectionStored {get;init;}
    internal GearStorageDestination OtherStorage {get;init;}
    // A storage-only choice never grants permission to sell or exchange a piece.
    internal bool CanStoreSelected=>!CollectionStored && (Receipt==null || Verified) && (!OtherHq || GearState.Hq) &&
        GearState.CanStore(false) && (!GearState.Dyed || OtherStorage==GearStorageDestination.Dresser) &&
        VerifiedLocations is not {Length:>1} &&
        Id!=0 && Slot>=0 && Bag is (>=0 and <=3 or >=3200 and <=3500) &&
        OtherStorage is GearStorageDestination.Armoire or GearStorageDestination.Dresser;
    internal bool CanStoreOther=>Receipt==null && CanStoreSelected;
    internal bool DeliveryRarity=>SupportsDelivery(Rarity);
    internal static bool SupportsDelivery(uint rarity)=>rarity is 2 or 3;
    internal bool NonGcStorage=>CanStoreSelected && (!DeliveryRarity || GearState.Modified || RelicProtected);
    internal string RarityLabel=>Rarity switch{1=>"White",2=>"Green",3=>"Blue",4=>"Purple",_=>"Other"};
    internal bool MatchesRarity(int filter)=>filter switch
    {
        0=>true,1=>DeliveryRarity,2=>Rarity==2,3=>Rarity==3,4=>Rarity==1,5=>Rarity==4,
        6=>Rarity is not (1 or 2 or 3 or 4),_=>false
    };
    internal bool SameDrop(SupplyPiece live)=>Id==live.Id && Bag==live.Bag && Slot==live.Slot && Receipt==live.Receipt;
    public bool Approves(SupplyPiece live)=>CanDeliver && live.CanDeliver && SameDrop(live);
}
public sealed record SupplyDuration(uint Task,int Level,int Minutes);
public sealed class VentureSupplies
{
    public SupplySettings Defaults {get;set;}=new();
    public Dictionary<string,SupplySettings> Custom {get;set;}=[];
    public HashSet<string> Locked {get;set;}=[];
    public HashSet<string> Recovering {get;set;}=[];
    public HashSet<uint> Protect {get;set;}=[];
    public Dictionary<string,SupplyOwner> Owners {get;set;}=[];
    public Dictionary<string,SupplyOverride> Overrides {get;set;}=[];
    public Dictionary<string,int> Prepare {get;set;}=[];
    public bool ReviewedSingleClassDefaults {get;set;}
    public Dictionary<string,int> HeldStarters {get;set;}=[];
    public Dictionary<string,SupplyDuration> Timings {get;set;}=[];
    public Dictionary<string,List<SupplyRecord>> Ledger {get;set;}=[];
    public Dictionary<string,List<QuickReturn>> QuickReturns {get;set;}=[];
    public VentureCreditBook Credits {get;set;}=new();
    public Dictionary<string,List<SupplyStamp>> Loot {get;set;}=[];
    public Dictionary<string,long> RewardHistoryThrough {get;set;}=[];
    // Previous versions only checked the Armoury Chest. Keep its progress
    // separate so old bag returns can still be verified against live stock.
    public Dictionary<string,long> RewardBagHistoryThrough {get;set;}=[];
    public HashSet<string> Review {get;set;}=[];
    public Dictionary<string,string> ReviewDetails {get;set;}=[];
    public HashSet<string> VendorReviews {get;set;}=[];
    public Dictionary<string,VenturePurchase> PendingPurchases {get;set;}=[];
    public Dictionary<string,string> PendingFits {get;set;}=[];
    public Dictionary<string,VentureStarterMove> PendingStarters {get;set;}=[];
    public Dictionary<string,VentureBellResult> BellResults {get;set;}=[];
    public Dictionary<string,int> RetainerTargets {get;set;}=[];
    public HashSet<string> VentureQuestNeeded {get;set;}=[];
    public Dictionary<string,VentureGearRules> GearRules {get;set;}=[];
    public Dictionary<string,VentureGearBill> GearBills {get;set;}=[];
    public Dictionary<string,VentureGearReport> GearReports {get;set;}=[];
    public VentureSupplies Copy()=>new(){
        Defaults=Defaults, Custom=new(Custom), Locked=new(Locked), Recovering=new(Recovering), BellResults=new(BellResults),
        RetainerTargets=new(RetainerTargets),
        Protect=new(Protect), Owners=new(Owners), Overrides=new(Overrides), Prepare=new(Prepare),
        ReviewedSingleClassDefaults=ReviewedSingleClassDefaults, HeldStarters=new(HeldStarters),
        Timings=new(Timings), Ledger=Ledger.ToDictionary(x=>x.Key,x=>new List<SupplyRecord>(x.Value)),
        QuickReturns=QuickReturns.ToDictionary(x=>x.Key,x=>new List<QuickReturn>(x.Value)),
        Credits=Credits.Copy(),
        RewardHistoryThrough=new(RewardHistoryThrough), RewardBagHistoryThrough=new(RewardBagHistoryThrough),
        Loot=Loot.ToDictionary(x=>x.Key,x=>new List<SupplyStamp>(x.Value)), Review=new(Review),
        ReviewDetails=new(ReviewDetails), VendorReviews=new(VendorReviews), PendingFits=new(PendingFits),
        PendingPurchases=new(PendingPurchases), PendingStarters=new(PendingStarters),
        VentureQuestNeeded=new(VentureQuestNeeded),
        GearRules=new(GearRules), GearBills=new(GearBills), GearReports=new(GearReports)
    };

    // Legacy ledger totals cannot tell a failed delivery from a poor drop. Keep
    // them for accounting, but start the helper sample with observed results.
    internal void TrackQuick(string cid,long at,string retainer,long timer,uint? gear,string? company=null)
    {
        if(at<=0 || timer<=0 || string.IsNullOrWhiteSpace(retainer))return;
        if(!QuickReturns.TryGetValue(cid,out var rows))QuickReturns[cid]=rows=[];
        rows.RemoveAll(r=>r.At<at-7*86400);
        if(rows.Any(r=>r.Timer==timer && r.Retainer==retainer))return;
        rows.Add(new(at,retainer,timer,gear){Company=company});
    }

    // Price a return exactly once from a verified officer row. No credit to
    // the seal balance, no change to its receipt and no delivery permission.
    internal bool ObserveQuickOffer(string cid,SupplyPiece piece)
    {
        if(!piece.Automatic || !piece.Quick || piece.Index<0 || piece.Seals is <=0 or >10000 ||
            piece.Receipt is not {} stamp || !QuickReturns.TryGetValue(cid,out var rows))return false;
        int index=rows.FindLastIndex(r=>r.Retainer==stamp.Retainer && r.Gear==stamp.Item &&
            r.At>=stamp.At-1 && r.At<=stamp.At+1);
        if(index<0 || rows[index].Offer!=0)return false;
        rows[index]=rows[index] with{Offer=piece.Seals};
        return true;
    }

    internal QuickPerformance QuickSample(string cid,long now)
    {
        if(!QuickReturns.TryGetValue(cid,out var rows))return default;
        int rated=0,value=0,unrated=0;
        foreach(var r in rows)
        {
            if(r.At<now-7*86400 || r.At>now)continue;
            if(r.Gear==0)rated++;
            else if(r.Gear is >0 && r.Offer is >0 and <=10000){rated++;value+=r.Offer;}
            else unrated++;
        }
        return new(rated,value,unrated);
    }

    // Legacy holds require independent evidence. They never authorize another purchase.
    internal string ReviewMessage(string cid)
    {
        if(!Review.Contains(cid))return "";
        string action=PendingStarters.ContainsKey(cid)?"Starter gear awaiting a bell check":
            PendingFits.ContainsKey(cid)?"Gear move unverified":
            VendorReviews.Contains(cid)?"Vendor purchase unverified":
            !ReviewDetails.ContainsKey(cid)?"Previous transaction unverified (no saved details)":"Transaction unverified";
        return action+" · check items and balances in Preparation";
    }
    internal void BeginReview(string cid,string action,bool vendor=false)
    {
        if(!Review.Add(cid))throw new InvalidOperationException("Verify the previous transaction in Preparation first.");
        ReviewDetails[cid]=action;
        if(vendor)VendorReviews.Add(cid);
    }
    internal void EndReview(string cid)
    {
        Review.Remove(cid);
        ReviewDetails.Remove(cid);
        VendorReviews.Remove(cid);
        PendingPurchases.Remove(cid);
        PendingFits.Remove(cid);
        PendingStarters.Remove(cid);
    }
    // A fresh check may use stock already in bags during a purchase or legacy hold.
    // Keep that hold separate from the equipment move until BOTH slots are verified.
    internal bool CanFitOwned(string cid) => Review.Contains(cid) && GearRules.GetValueOrDefault(cid)?.Auto==true &&
        !PendingStarters.ContainsKey(cid) && !PendingFits.ContainsKey(cid) && (VendorReviews.Contains(cid) || !ReviewDetails.ContainsKey(cid));
    internal void BeginOwnedFit(string cid,string action)
    {
        if(!CanFitOwned(cid))throw new InvalidOperationException("Verify the last gear move before equipping.");
        PendingFits.Add(cid,action);
    }
    internal (SharedCharacter[] Ready,SharedCharacter[] Held) SplitPreparation(IEnumerable<SharedCharacter> selected,
        Func<SharedCharacter,bool>? hasIdleTarget=null,Func<SharedCharacter,bool>? canCheck=null)
    {
        var groups=selected.ToLookup(c=>Review.Contains(c.Id) && canCheck?.Invoke(c)!=true &&
            !(CanFitOwned(c.Id) && hasIdleTarget?.Invoke(c)==true));
        return (groups[false].ToArray(),groups[true].ToArray());
    }
}

// Only the first confirmed return can be priced against today's unspent
// balance. A later return may see different seals, gear and assignments.
internal readonly record struct VentureReturnCost(long At,int Cost)
{
    internal VentureReturnCost Include(VentureRetainer row,int cost,long now)
    {
        if(row.Job<=0 || row.Task==0 || row.Return<=now || cost<=0)return this;
        if(At==0 || row.Return<At)return new(row.Return,cost);
        return row.Return==At?new(At,Cost+cost):this;
    }
}

internal readonly record struct SupplyForecast(double Rate,int Tokens,int Active,int Unknown)
{
    // Hourly consumption smooths an 18-hour trip over the whole day, but
    // the bell charges the full amount at dispatch. Count each ready job once.
    public int DispatchCost {get;init;}
    // Preview only. Never use a future job to trigger a supply trip.
    internal VentureReturnCost NextReturn {get;init;}
    internal int ReturnGap(SupplySettings s)=>DispatchCost==0 && NextReturn.At>0?
        (this with{DispatchCost=NextReturn.Cost}).DispatchGap(s):0;
    public static int CostDue(VentureRetainer row,int cost,long now)=>
        row.Job>0 && cost>0 && (row.Task==0 || row.Return>0 && row.Return<=now)?cost:0;
    public int DispatchGap(SupplySettings s)=>Known && DispatchCost>0?
        Math.Max(0,DispatchCost+For(s.Reserve)-Tokens):0;
    public bool NeedsRestock(SupplySettings s)=>Below(s.Restock) || DispatchGap(s)>0;
    public int TargetTokens(SupplySettings s)=>Known?
        Math.Min(65000,Math.Max(For(s.Target),DispatchCost+For(s.Reserve))):0;
    public bool Known=>Rate>0 && Tokens>=0 && Unknown==0;
    public double Hours=>Known?Tokens/Rate:0;
    public int For(int hours)=>Known ? Math.Clamp((int)Math.Ceiling(hours*Rate-1e-8),0,65000) : 0;
    public string Time=>Known ? $"{(int)Hours:N0}h {(int)Math.Floor(Hours*60+1e-7)%60:00}m" :
        Unknown>0 ? "Verify assignments" : "No active spend";
    public bool Below(int hours)=>Known && Tokens<For(hours);
    // Only the first exchange needs the low-stock or dispatch trigger.
    // Continue at the same counter after each verified receipt.
    public int RestockBatch(SupplySettings s,int seals,int today,bool started=false)=>
        started || NeedsRestock(s)?Buy(s,seals,today):0;
    public string RestockHold(SupplySettings s,int seals,int today)=>
        !s.Enabled || !s.Buy?"Venture purchases disabled":
        !s.Valid()?"Check Venture purchase settings":
        !Known?"Restock on hold · Venture balance or assignment rate unavailable":
        !NeedsRestock(s)?$"No restock needed · {Time} remaining · buy below {s.Restock}h":
        today<0?"Restock on hold · daily total unavailable":
        today>=s.Daily?"Daily Venture limit reached":
        Tokens>=65000?"Venture inventory limit reached":
        seals<s.KeepSeals+200?$"Need 200 spendable seals · {s.KeepSeals:N0} protected":"Venture target reached";
    public bool Recovery(SupplySettings s,bool prior)=>s.Enabled && s.Assist && Below(prior?s.Resume:s.Recover);
    public bool CanSpend(SupplySettings s,int cost)=>Tokens>=cost && (!s.Enabled || !Known || Tokens-cost>=For(s.Reserve));
    internal bool CanAssign(SupplySettings s,int cost,bool eligible)=>
        cost>0 && Tokens>=cost && (!s.Enabled || Unknown==0 && (CanSpend(s,cost) ||
            eligible && s.Valid() && s.UseReserveForAssignments && Known));
    internal bool UsesReserve(SupplySettings s,int cost)=>Known && CanAssign(s,cost,true) && !CanSpend(s,cost);
    internal static bool RecheckAfterBell(bool usedReserve,bool held,bool alreadyChecked,bool retried)=>
        (usedReserve || held) && !alreadyChecked && !retried;
    internal static bool RepriceReturn(VentureOrder order,VentureRetainer row,long now)=>
        row.Job>0 && row.Task!=0 && row.Return>0 && row.Return<=now && order.RecheckAfterReward(row.Level);
    internal int DispatchSealShortfall(SupplySettings s,int seals)
    {
        if(!Known || !s.Enabled || !s.Buy || !s.Valid() || seals<0)return 0;
        int units=s.UseReserveForAssignments?Math.Max(0,DispatchCost-Tokens):DispatchGap(s);
        return units==0?0:Math.Max(0,checked(units*200+s.KeepSeals)-seals);
    }
    public bool CanRetryDispatch(SupplySettings s,int cost)=>s.Enabled && s.Buy && s.Valid() && Known &&
        cost>0 && CanSpend(s,cost);
    public bool NeedsDeliveryForRestock(SupplySettings s,int seals,int today,bool recovering)
    {
        if(!s.Enabled || !s.Deliver || !s.Buy || !s.Valid() || !NeedsRestock(s) ||
           seals<0 || today<0 || today>=s.Daily)return false;
        // One shop visit can buy several batches. Only a shortage of spendable
        // seals can be fixed by turning in gear, never a batch or daily limit.
        int affordable=Math.Max(0,seals-s.KeepSeals)/200;
        if(affordable==0)return true;
        int needed=Math.Max(DispatchGap(s),Recovery(s,recovering)?For(s.Resume)-Tokens:0);
        return affordable<Math.Min(needed,s.Daily-today);
    }
    public int PurchaseTotal(SupplySettings s,int seals,int today)
    {
        if(!Known)return 0;
        int affordable=s.AffordableVentures(Tokens,seals,today);
        return s.BuyMaximum?affordable:Math.Min(affordable,Math.Max(0,TargetTokens(s)-Tokens));
    }
    public int Buy(SupplySettings s,int seals,int today)=>
        Math.Max(0,Math.Min(s.Batch,PurchaseTotal(s,seals,today)));
}

// Storage destinations keep the existing preparation safeguards. Expert Delivery
// checks independent exclusions and reservations even when an item has a destination.
internal readonly record struct VentureGearProtection(Configuration Config,VentureSupplies Supplies,
    ulong Owner,RetrievalEntry[] Plan,EntrustSelection? Entrust)
{
    internal string? DeliveryExclusion(uint id,uint category,bool listing=false)
    {
        if(Supplies.Protect.Contains(id))return "Expert Delivery exclusion";
        if(Config.DuplicateDepositExclusions.Contains(id))return "Duplicate deposit exclusion";
        if(Config.Seller.ExcludedItems.Contains(id))return "Seller exclusion";
        if(!listing && Config.Seller.MinimumPrices.ContainsKey(id))return "Seller minimum price";
        if(Config.ArmoireExcludedItems.GetValueOrDefault(Owner)?.Contains(id)==true)return "Armoire exclusion";
        if(Plan.Any(p=>p.ItemId==id))return "Current retrieval plan";
        if(Entrust?.Protected.Contains(id)==true)return "Protected in Organizer";
        foreach(var preset in Config.RetrievalPresets)
        {
            if(preset.Items.Any(i=>i.ItemId==id))return "Retrieval plan · "+preset.Name;
            if(preset.Entrust is not {} rules)continue;
            if(rules.Protected.Contains(id))return "Protected by plan · "+preset.Name;
            if(rules.Keep.GetValueOrDefault(id)>0)return "Keep item · "+preset.Name;
            if(rules.CategoryKeep.GetValueOrDefault(category)>0)return "Keep category · "+preset.Name;
        }
        return null;
    }

    internal bool ReservedForPreparation(uint id,uint category)=>
        DeliveryExclusion(id,category)!=null ||
        Config.RetainerAssignments.GetValueOrDefault(Owner)?.Any(x=>x.Items.Contains(id)||x.Categories.Contains(category))==true;
}

internal sealed record VentureClassChoice(string Key,int Job,bool Suggested);

internal static class VentureSupplyPolicy
{
    internal static string ReviewSummary(IReadOnlyList<string> names) => names.Count==0 ? "" :
        $" · {names.Count} awaiting review · "+string.Join(", ",names.Take(3))+(names.Count>3?$" +{names.Count-3}":"");

    internal static string PreparationSummary(int planned,int checkedCharacters,int empty,int locked,
        int skippedCharacters,int skippedRetainers,IReadOnlyList<string> held)
    {
        int remaining=planned-checkedCharacters-skippedCharacters-held.Count;
        return $"Preparation · {checkedCharacters}/{planned} characters checked"+ReviewSummary(held)+
            (empty>0?$" · {empty} without retainers":"")+(locked>0?$" · {locked} hiring locked":"")+
            (skippedCharacters>0?$" · {skippedCharacters} characters skipped":"")+
            (skippedRetainers>0?$" · {skippedRetainers} retainers skipped":"")+
            (remaining>0?$" · {remaining} remaining":"");
    }
    internal static readonly int[] StarterJobs=[1,2,3,4,5,6,7,26,29,16,17,18];
    private static int Role(int job) => job is 16 or 17 or 18 ? job : 0;
    internal static bool HasStarterMix(SupplyOwner owner) =>
        StarterJobs.Where(j=>Cap(owner,j)>0).Select(Role).Distinct().Skip(1).Any();

    // Count existing and pending jobs first, then the pairs with just one gathering option.
    // Balance the rest in a stable order independent of filters and the logged-in character.
    internal static Dictionary<string,int> PairGatherers(VentureSupplies supplies,IEnumerable<string> characters,
        Func<string,VentureRoster?> roster,bool planUnlocks=false)
    {
        var result=new Dictionary<string,int>();
        var flexible=new List<string>();
        int miners=0,botanists=0;
        foreach(string cid in characters)
        {
            if(roster(cid)?.Rows is not {Length:2} rows)continue;
            bool gathering=false,empty=false;
            foreach(var row in rows)
            {
                int job=row.Job>0?row.Job:supplies.Prepare.GetValueOrDefault(cid+"/"+row.Id);
                if(job==16)miners++;
                if(job==17)botanists++;
                gathering|=job is 16 or 17 or 18;
                empty|=job==0;
            }
            if(!empty || gathering || !supplies.Owners.TryGetValue(cid,out var owner))continue;
            bool mine=Cap(owner,16)>0,botany=Cap(owner,17)>0;
            if(mine && botany || planUnlocks && !mine && !botany)flexible.Add(cid);
            else if(mine){result[cid]=16;miners++;}
            else if(botany){result[cid]=17;botanists++;}
        }
        foreach(var cid in flexible.Order(StringComparer.Ordinal))
        {
            if(miners<=botanists){result[cid]=16;miners++;}
            else{result[cid]=17;botanists++;}
        }
        return result;
    }
    // Allocate the roster before checking unlocks. An unavailable role keeps its space.
    private static int[] StarterTargets(SupplyOwner owner,int size,int preferredGatherer,bool planUnlocks)
    {
        int combat=StarterJobs.Where(j=>Role(j)==0).MaxBy(j=>Cap(owner,j));
        if(size==2)return [combat,(preferredGatherer==17 && planUnlocks ||
            (preferredGatherer==17 || Cap(owner,16)<=0) && Cap(owner,17)>0)?17:16];
        int[] desired=[combat,16,17,combat,16,17,18,combat,16,17];
        return desired.Take(size).ToArray();
    }
    internal static int RecommendStarter(SupplyOwner owner, int size, IEnumerable<int> assigned,int preferredGatherer=0,bool planUnlocks=false)
    {
        var counts=assigned.Where(j=>j>0).CountBy(Role).ToDictionary(x=>x.Key,x=>x.Value);
        foreach(int job in StarterTargets(owner,size,preferredGatherer,planUnlocks))
        {
            if(Cap(owner,job)<1 && !(planUnlocks && Role(job)>0 && Cap(owner,job)==0))continue;
            int group=Role(job);
            if(size==2 && group!=0 && counts.Keys.Any(j=>j!=0))continue;
            if(counts.GetValueOrDefault(group)==0)return job;
            counts[group]--;
        }
        return 0;
    }
    // A preview never grants a level or writes to the shopping list. Existing choices
    // count toward the composition even when they appear after the first empty slot.
    internal static VentureClassChoice[] UnlockChoices(VentureSupplies supplies,string cid,VentureRetainer[] rows,
        int preferredGatherer,bool suggest)
    {
        if(!supplies.Owners.TryGetValue(cid,out var owner) || !StarterJobs.Any(j=>Cap(owner,j)>0))return [];
        var assigned=rows.Select(r=>r.Job>0?r.Job:supplies.Prepare.GetValueOrDefault(cid+"/"+r.Id)).Where(j=>j>0).ToList();
        var result=new List<VentureClassChoice>();
        foreach(var row in rows)
        {
            string key=cid+"/"+row.Id;
            if(row.Job!=0 || row.Task!=0 || supplies.HeldStarters.ContainsKey(key))continue;
            int job=supplies.Prepare.GetValueOrDefault(key);
            bool proposed=job==0;
            if(proposed && suggest)
            {
                job=RecommendStarter(owner,rows.Length,assigned,preferredGatherer,true);
                if(job>0)assigned.Add(job);
            }
            if(StarterJobs.Contains(job))result.Add(new(key,job,proposed));
        }
        return result.ToArray();
    }
    // Only the suggestions applied at the first bell became saved choices.
    // A second visit must match them exactly, including any deferred blanks.
    internal static VentureClassChoice[] SavedAtBell(VentureClassChoice[] choices,HashSet<int> deferred)=>
        choices.Select(c=>c.Suggested && !deferred.Contains(c.Job)?c with{Suggested=false}:c).ToArray();

    internal static bool ChoicesMatch(VentureSupplies supplies,string cid,VentureRetainer[] rows,VentureClassChoice[] choices)
    {
        foreach(var choice in choices)
        {
            var row=rows.FirstOrDefault(r=>cid+"/"+r.Id==choice.Key);
            if(row==null || row.Job!=0 || row.Task!=0 || supplies.HeldStarters.ContainsKey(choice.Key) ||
                supplies.Prepare.GetValueOrDefault(choice.Key)!=(choice.Suggested?0:choice.Job))return false;
        }
        return rows.All(r=>r.Job!=0 || r.Task!=0 || !supplies.Prepare.ContainsKey(cid+"/"+r.Id) ||
            choices.Any(x=>x.Key==cid+"/"+r.Id && !x.Suggested));
    }
    internal static IEnumerable<(string Key,int Job)> SuggestStarters(VentureSupplies supplies,string cid,SupplyOwner owner,VentureRetainer[] rows,int preferredGatherer=0)
    {
        string Key(VentureRetainer row)=>cid+"/"+row.Id;
        var assigned=rows.Select(r=>r.Job>0?r.Job:supplies.Prepare.GetValueOrDefault(Key(r))).Where(j=>j>0).ToList();
        foreach(var row in rows)
        {
            var key=Key(row);
            if(row.Job!=0 || supplies.Prepare.ContainsKey(key))continue;
            int job=RecommendStarter(owner,rows.Length,assigned,preferredGatherer);
            if(job==0)yield break;
            assigned.Add(job);
            yield return (key,job);
        }
    }

    // Older versions saved automatic and manual suggestions identically. Keep
    // repeated one-class drafts recoverable, outside the actionable shopping list.
    internal static void HoldRepeatedStarters(VentureSupplies supplies,string cid,SupplyOwner owner,VentureRetainer[] rows)
    {
        var keys=rows.Where(r=>r.Job==0).Select(r=>cid+"/"+r.Id).Where(supplies.Prepare.ContainsKey).ToArray();
        if(keys.Length<2 || keys.Select(k=>supplies.Prepare[k]).Distinct().Count()!=1 ||
            (keys.Length<=3 && HasStarterMix(owner)))return;
        foreach(string key in keys)
            if(supplies.Prepare.Remove(key,out int job))supplies.HeldStarters[key]=job;
        // A quote that includes the suspended starter items is no longer valid.
        supplies.GearReports.Remove(cid);
    }
    public static int Minutes(int minutes,int gap,bool targeted)=>
        !targeted || minutes!=60 ? minutes : gap>=20?40:gap>=10?50:60;
    public static double Rate(int cost,int minutes)=>minutes<=0 || cost<=0?0:60d*cost/minutes;
    // Weight the remaining work by time, not by number of distinct steps. Bound the
    // calculation even for imported plans with hundreds of thousands of repeats.
    public static double PlanRate(VenturePlan plan,int index,int horizon,Func<uint,(int Cost,int Minutes)> lookup)
    {
        if(horizon<1 || index<0 || plan.Steps.Length==0)return 0;
        int length=plan.Length;
        if(length<=0)return 0;
        double spend=0;
        int elapsed=0;
        int steps=0;
        while(elapsed<horizon && ++steps<=256)
        {
            if(index>=length && plan.End==VentureEnd.Restart)index%=length;
            uint id=0;
            int count=1;
            if(index>=length)
            {
                if(plan.End==VentureEnd.Stop)break;
                id=plan.End==VentureEnd.Quick?VenturePolicy.Quick:plan.Steps[^1].Id;
                count=horizon;
            }
            else
            {
                int position=index;
                foreach(var step in plan.Steps)
                {
                    if(position<step.Runs){id=step.Id;count=step.Runs-position;break;}
                    position-=step.Runs;
                }
            }
            var task=lookup(id);
            if(task.Minutes<=0 || task.Cost<=0)break;
            int use=(int)Math.Min(horizon-elapsed,(long)count*task.Minutes);
            spend+=use*(double)task.Cost/task.Minutes;
            elapsed+=use;
            index+=count;
        }
        return elapsed==0?0:60*spend/elapsed;
    }
    public static uint Repeat(VentureRetainer row,VentureOrder order,VentureProgress? saved,SupplyOverride? temporary)
    {
        if(temporary!=null && temporary.Reset==order.Reset && (row.Task==0 ||
            row.Task==VenturePolicy.Quick && row.Return==temporary.Timer))return temporary.Original;
        return row.Task==0?saved?.Last??0:row.Task;
    }
    internal static uint? QuickGear((uint Id,int Count)[] rewards,Func<uint,bool?> equipment)
    {
        if(rewards.Length==0)return null;
        uint gear=0;
        foreach(var (id,count) in rewards)
        {
            if(id==0 || count<=0 || equipment(id) is not bool isGear)return null;
            if(!isGear)continue;
            if(count!=1 || gear!=0)return null;
            gear=id;
        }
        return gear;
    }
    // A helper takes the place of an existing order. Charge only its
    // additional cost against the budget left after all due orders.
    internal static bool FundHelper(int savedCost,int quickCost,ref int extra)
    {
        if(savedCost<=0 || quickCost!=2 || extra<0)return false;
        int add=Math.Max(0,quickCost-savedCost);
        if(add>extra)return false;
        extra-=add;
        return true;
    }
    internal static int HelperCount(SupplySettings cfg,SupplyForecast forecast,int candidates,
        QuickPerformance sample,int existing,int underway)
    {
        // Count temporary helpers already away across separate bell visits.
        int floor=cfg.UseReserveForAssignments && cfg.Buy && cfg.Deliver && cfg.Valid()?0:forecast.For(cfg.Reserve);
        int available=Math.Max(0,forecast.Tokens-floor)/2;
        int limit=Math.Min(available,Math.Min(candidates,cfg.Helpers-underway));
        if(!forecast.Known || !cfg.Enabled || !cfg.Assist || limit<=0)return 0;
        int running=existing+underway;
        if(sample.Trial)
        {
            int target=forecast.Below(cfg.Recover)?4:2;
            return Math.Clamp(target-running,0,limit);
        }
        if(!sample.CoversCost)return 0;
        double gross=(double)sample.Value/sample.Rated/200;
        // A helper replaces a normal assignment. Use the conservative full cost of Quick here.
        return Math.Clamp((int)Math.Ceiling((forecast.Rate+1-running*gross)/(gross-2)),0,limit);
    }
    public static bool ExchangePrompt(string text,int count)
    {
        if(count is <1 or >999)return false;
        var s=string.Concat(text.Where(c=>!char.IsWhiteSpace(c) && c!=',' && (c<'\uE000'||c>'\uF8FF'))).ToLowerInvariant();
        return s==$"exchange{count*200}sealsfor{count}ventures?" || count==1 &&
            (s=="exchange200sealsforaventure?" || s=="exchange200sealsfor1venture?" || s=="exchange200sealsforventure?");
    }
    public static bool MatchReceipt(int before,int after,int initial,int balance,int n)=>
        n>0 && before>=0 && initial>=n*200 && after-before==n && initial-balance==200*n;
    public static bool PriceAllowed(int limit,long median,long? ask,int samples,TimeSpan age)=>
        limit>0 && samples>=3 && age>=TimeSpan.Zero && age<=TimeSpan.FromMinutes(15)
        && median>0 && median<=limit && ask is >0 && ask<=limit;
    public static int Cap(SupplyOwner? owner,int job)=>owner!=null && job>0 && job<owner.Levels.Length?owner.Levels[job]:-1;
    public static (uint Item,int Price) Starter(int job)=>job switch{
        1=>(1601,63),2=>(1680,89),3=>(1749,94),4=>(1819,109),5=>(1889,89),6=>(1995,94),7=>(2055,71),
        26=>(2142,92),29=>(9184,151),16=>(2519,71),17=>(2545,69),18=>(2571,74),_=>(0,0)};
}

public sealed record VentureGearRules(bool Auto=false,bool Withdraw=false,int Daily=0,int Keep=0,bool Yield=false);
public sealed record VentureGearBill(long Day,int Spent);
public sealed record VentureGearReport(long At,string[] Lines,int Price,string Outcome);

internal sealed record GearOffer(uint Item,int Slot,int Level,int Ilvl,int Gathering,int Perception,int Price,
    uint Npc,uint Shop,uint Topic,bool TwoHand=false);
internal sealed record GearWorn(int Slot,uint Item,int Ilvl,int Gathering,int Perception,bool Protected=false);
internal sealed record GearNeed(int Levels,int Gathering,int Perception,bool MainHand)
{
    public bool Met=>Levels<=0 && Gathering<=0 && Perception<=0 && !MainHand;
}
internal sealed record GearChange(GearWorn Old,GearOffer Offer,bool Buy);

// Navigation only. A click does not establish that the vendor changed menus.
internal sealed class GearVendorMenu
{
    private int step, attempts;
    private DateTimeOffset retryAt;
    public string Status { get; private set; } = "Waiting for the vendor menu";

    internal int Select(IReadOnlyList<string> options, string topic, string shop, DateTimeOffset now)
    {
        if (options.Count == 0) return -1;
        int index = -1, next = 0;
        string label = "";
        for (int i = 0; i < options.Count; i++)
        {
            string option = options[i];
            bool category = RetainerMenuPolicy.Matches(option, topic);
            bool section = RetainerMenuPolicy.Matches(option, shop);
            if (!category && !section) continue;
            if (index >= 0)
            {
                Status = "Ambiguous vendor options · no selection made";
                return -1;
            }
            next = section ? 2 : 1;
            index = i;
            label = option;
        }
        if (index < 0 || next < step)
        {
            Status = "Waiting for " + (step == 0 && topic.Length > 0 ? topic : shop);
            return -1;
        }
        if (step != next) { step = next; attempts = 0; }
        else if (now < retryAt) return -1;
        if (attempts >= 3)
        {
            Status = "Vendor did not open " + label;
            return -1;
        }
        attempts++;
        Status = label + (attempts == 1 ? "" : $" · retry {attempts - 1}/2");
        retryAt = now.AddSeconds(2);
        return index;
    }
}

internal enum GearReadiness { Wait, Submarines, TimersUnavailable, NoSpace, Ready }
internal enum VendorPromptStep { Unknown, Wait, Check, Equipment, Price }

// An ordinary gil shop sends (Buy, row, quantity) before it opens SelectYesno.
// Only accept a new dialog for this request. A second shop action or a
// replacement dialog without an intervening confirmation invalidates it.
internal sealed class VentureGilOrder(int row)
{
    private bool issued;
    private long until;
    private nint dialog;
    internal string Conflict { get; private set; }="";
    internal bool Invalid=>Conflict.Length!=0;
    internal bool NeedsItemName { get; private set; }
    private void Reject(string reason){if(!Invalid)Conflict=reason;}
    internal bool Issue(int action,int index,int quantity,long now)
    {
        if(issued || Invalid || action!=0 || index!=row || row is <0 or >=122 || quantity!=1)
        {Reject("invalid purchase request");return false;}
        issued=true;
        until=now+5000;
        return true;
    }
    internal void Callback(bool own,int action,int index,int quantity)
    {
        if(!issued || !own || action!=0 || index!=row || quantity!=1)
            Reject("different shop order");
    }
    // Only the same synchronously submitted argument buffer can be our order.
    // A shop UI notification has no authority to approve an unnamed warning.
    internal void Observe(bool sameShop,bool own,uint count,int? action,int? index,int? quantity)
    {
        if(!sameShop || !issued){Reject("different shop window");return;}
        if(count==3 && action==0 && index.HasValue && quantity.HasValue)
            Callback(own,0,index.Value,quantity.Value);
        else if(!own && count is >0 and <=16 && action is >0)
            NeedsItemName=true;
        else Reject("unrecognized shop callback");
    }
    internal void Open(nint window,long now)
    {
        if(!issued || window==0 || dialog!=0)Reject("unexpected confirmation window");
        else if(now>until)Reject("late confirmation window");
        dialog=window;
    }
    internal void Confirmed(long now)
    {
        dialog=0;
        until=now+5000;
    }
    internal bool Matches(nint window)=>issued && !Invalid && window!=0 && window==dialog;
    internal bool Warning(nint window,int liveRow,int matches,bool single,bool active,int selected,int quantity)
    {
        if(!Matches(window) || NeedsItemName || liveRow!=row || matches!=1 || !single)return false;
        // A blank exchange selection cannot supply the count for a gil order.
        // Use the exact one-piece request above. Reject a conflicting live order.
        if(!active || quantity==0 && (selected is -1 or 0 || selected==row))return true;
        return VentureVendorPrompt.Selection(row,selected,quantity,liveRow,matches);
    }
}

internal static class VentureVendorPrompt
{
    internal static bool Warning(string prompt,string check,string accept,string cancel)
    {
        static string Label(string value)=>string.Join(" ",value.Split((char[]?)null,StringSplitOptions.RemoveEmptyEntries));
        return Label(prompt)=="You cannot currently equip this item. Proceed with the transaction?" &&
            Label(check)=="Purchase despite being unable to equip." && Label(accept)=="OK" && Label(cancel)=="Cancel";
    }
    internal static bool Selection(int row,long selected,long quantity,int matchingRow,int matches)=>
        row is >=0 and <122 && selected==row && matchingRow==row && matches==1 && quantity==1;

    // The warning and the price confirmation can arrive in either order.
    internal static VendorPromptStep Next(bool warning,bool price,bool checkedBox,bool enabled,
        bool sentCheck,bool sentEquipment,bool sentPrice)
    {
        if(warning==price)return VendorPromptStep.Unknown;
        if(price)return enabled && !sentPrice?VendorPromptStep.Price:VendorPromptStep.Wait;
        if(sentEquipment)return VendorPromptStep.Wait;
        if(!checkedBox)return sentCheck?VendorPromptStep.Wait:VendorPromptStep.Check;
        return enabled?VendorPromptStep.Equipment:VendorPromptStep.Wait;
    }
}

internal static class VentureGearPolicy
{
    internal static bool MayInspect(VentureRetainer row,bool prepare,long now) =>
        row.Job>0 && (row.Task==0 || !prepare && row.Return>0 && row.Return<=now);
    internal static bool CanEquip(uint task,uint liveTask) => task==0 && liveTask==0;

    internal static GearReadiness Ready(int free,int missing,bool? priority,TimeSpan elapsed)
    {
        if(priority==true)return GearReadiness.Submarines;
        if(priority==null)return elapsed<TimeSpan.FromSeconds(15)?GearReadiness.Wait:GearReadiness.TimersUnavailable;
        return free<missing+2?GearReadiness.NoSpace:GearReadiness.Ready;
    }

    // Only an idle, assigned retainer can take a reserved upgrade before shopping.
    // Starters stay reserved until the class and the main hand can be checked together.
    internal static bool FitBeforeShopping(uint task,int starter,GearChange[] changes)=>
        task==0 && starter==0 && changes.Any(c=>!c.Buy);

    internal static GearChange[] Fitting(GearChange[] changes,bool beforeShopping)=>
        beforeShopping?changes.Where(c=>!c.Buy).ToArray():changes;

    // Apply only the expected effects of a verified two-slot swap. An unrelated
    // inventory change must still fail the stock check before withdrawing or buying.
    internal static void AccountForSwap(Dictionary<uint,int> expected,GearChange moved)
    {
        if(moved.Buy || expected.GetValueOrDefault(moved.Offer.Item)<=0)
            throw new InvalidOperationException("Unexpected gear reservation. Check the shopping list.");
        expected[moved.Offer.Item]--;
        if(expected.ContainsKey(moved.Old.Item))expected[moved.Old.Item]++;
    }

    // Total level points preserve fractional item levels until all twelve slots are counted.
    public static GearChange[] Plan(GearNeed need,GearWorn[] worn,IEnumerable<GearOffer> offers,
        int level,Dictionary<uint,int> owned,bool ownedOnly=false)
    {
        if(need.Met)return [];
        var old=worn.ToDictionary(x=>x.Slot);
        var candidates=offers.Where(x=>x.Item>0 && x.Price>0 && x.Level<=level && x.Ilvl>0 &&
            old.TryGetValue(x.Slot,out var slot) && !slot.Protected && slot.Item!=x.Item &&
            x.Ilvl>=slot.Ilvl && x.Gathering>=slot.Gathering && x.Perception>=slot.Perception &&
            !(x.TwoHand && old.GetValueOrDefault(1)?.Item>0)).DistinctBy(x=>(x.Item,x.Slot)).ToList();
        var available=new Dictionary<uint,int>(owned);
        var result=new List<GearChange>();
        var used=new HashSet<int>();
        while(!need.Met)
        {
            var choice=candidates.Where(x=>!used.Contains(x.Slot)).Select(x=>{
                var slot=old[x.Slot];
                int power=Math.Min(Math.Max(0,need.Levels),x.Ilvl-slot.Ilvl);
                int gather=Math.Min(Math.Max(0,need.Gathering),x.Gathering-slot.Gathering);
                int perception=Math.Min(Math.Max(0,need.Perception),x.Perception-slot.Perception);
                return (Item:x,Owned:available.GetValueOrDefault(x.Item)>0,Main:need.MainHand && x.Slot==0,Gain:power+gather+perception);
            }).Where(x=>(x.Main || x.Gain>0) && (!ownedOnly || x.Owned)).OrderByDescending(x=>x.Main).ThenByDescending(x=>x.Owned)
                .ThenByDescending(x=>x.Gain).ThenBy(x=>x.Item.Price).ThenBy(x=>x.Item.Item).FirstOrDefault();
            if(choice.Item is not {} piece)
            {
                if(ownedOnly)break; // An available upgrade can help even if the full set is missing.
                return []; // Never spend on an unattainable set.
            }
            var prior=old[piece.Slot];
            if(choice.Owned)available[piece.Item]--;
            result.Add(new(prior,piece,!choice.Owned));
            used.Add(piece.Slot);
            if(piece.TwoHand)used.Add(1);
            if(piece.Slot==1)candidates.RemoveAll(x=>x.TwoHand);
            need=new(need.Levels-(piece.Ilvl-prior.Ilvl),need.Gathering-(piece.Gathering-prior.Gathering),
                need.Perception-(piece.Perception-prior.Perception),need.MainHand && piece.Slot!=0);
        }
        foreach(var change in result.Where(x=>!x.Buy))owned[change.Offer.Item]--;
        return result.ToArray();
    }

    public static long Shortfall(VentureGearRules rules,long price,long fare,long gil,int spent)
    {
        if(!rules.Auto || price<0 || fare<0 || gil is <0 or >999999999 || spent<0 || rules.Keep<0 ||
            rules.Daily<0 || price>999999999 || fare>999999999 || price+fare+rules.Keep>999999999 ||
            rules.Daily>0 && price+spent>rules.Daily)return -1;
        return Math.Max(0,price+fare+rules.Keep-gil);
    }
    public static (ulong Id,uint Amount)[] Funding(IEnumerable<(ulong Id,uint Gil)> sources,long need)
    {
        if(need<=0 || need>999999999)return [];
        var moves=new List<(ulong,uint)>();
        foreach(var source in sources.Where(x=>x.Id!=0 && x.Gil>0).DistinctBy(x=>x.Id).OrderByDescending(x=>x.Gil))
        {
            uint amount=(uint)Math.Min(need,source.Gil);
            moves.Add((source.Id,amount));
            need-=amount;
            if(need==0)return moves.ToArray();
        }
        return [];
    }
    public static bool Receipt(long before,long after,int cost,int oldCount,int newCount)=>
        cost>0 && before>=cost && after==before-cost && oldCount>=0 && newCount==oldCount+1;
    public static bool Prompt(string question,string name,int price)
    {
        if(price<=0 || string.IsNullOrWhiteSpace(name) || !question.StartsWith("Purchase ",StringComparison.OrdinalIgnoreCase))return false;
        var match=System.Text.RegularExpressions.Regex.Match(question,@"\bfor\s+([0-9,]+)\s+gil\s*\?\s*$",System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        if(!match.Success || !int.TryParse(match.Groups[1].Value.Replace(",",""),out var amount) || amount!=price)return false;
        var item=question[9..match.Index].Trim();
        return new[]{"","a ","an ","1 ","one ","a pair of ","a set of "}.Any(prefix=>item.Equals(prefix+name,StringComparison.OrdinalIgnoreCase));
    }
}
