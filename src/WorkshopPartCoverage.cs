using D=EquinoxCompanion.SubmarineDelivery;
using P=EquinoxCompanion.SubmarineProgression;
using W=EquinoxCompanion.WeeklySparePlan;
using X=EquinoxCompanion.SubmarineExchange;
using Supply=EquinoxCompanion.WorkshopUpgradeSupply;

namespace EquinoxCompanion;

public sealed partial class Plugin
{
    // Ownership is wider than dispatch access. A copy on another FC character
    // saves a craft, but still has to reach the operator before it can be fitted.
    private sealed class CompanyParts
    {
        internal readonly int[] Members=new int[41],Bags=new int[41],Chest=new int[41];
        internal readonly List<string> Locations=[];
        internal readonly int[] TabCounts=new int[41],ReservedLocal=new int[41];
        internal bool Local;
        internal int[] Loose()=>Enumerable.Range(0,41).Select(i=>Bags[i]+Chest[i]).ToArray();
        internal string Note(Supply.Result check)=>check.Needed.Length==0?"Already fitted":
            $"{check.FromBags.Length} in bags · {check.FromChest.Length} in chest · {check.Missing.Length} missing";
    }

    private Dictionary<string,CompanyParts> upgradeCompanyStock=[];
    private long nextSupplyCheck;
    private bool supplyCheckedMixed;
    private readonly Dictionary<string,Supply.Result> coveredShips=[];
    private readonly Dictionary<string,Supply.Result> coveredCompanies=[];
    private readonly Dictionary<string,SpareReview> mixedChecks=[];
    private readonly Dictionary<(PartGoal Goal,string Fc,int Rank),ushort[]?> workshopGoalCache=[];
    private string coverageKey="";

    private void ResetPartCoverage()
    {
        nextSupplyCheck=0;upgradeCompanyStock.Clear();coveredShips.Clear();coveredCompanies.Clear();
        mixedChecks.Clear();mixedStatus.Clear();mixedRead=0;workshopGoalCache.Clear();coverageKey="";
    }

    private void ReadUpgradeSupply(FleetView view,RosterSub[] all,WorkshopQueueSave queue,bool force)
    {
        long ticks=Environment.TickCount64;
        if(!force && ticks<nextSupplyCheck && supplyCheckedMixed==(partPreset==PartGoal.Mixed) &&
            all.All(s=>upgradeCompanyStock.ContainsKey(s.Row.Fc)))return;
        using var timing=TimeStage("Workshop: FC upgrade stock");
        var now=DateTimeOffset.UtcNow;
        var roster=config.SharedRoster??view.Roster;
        var stock=all.Select(s=>s.Row.Fc).Distinct().ToDictionary(fc=>fc,_=>new CompanyParts());
        var ids=fleetPartItems.Value;
        var local=FrameCompany().ToString();
        var owner=Player.ContentId.ToString();
        var history=deliveryStockCache.Read(roster,DiscoveryReads(),force).Bags;
        var members=roster==null?Array.Empty<D.Contact>():D.Contacts(roster);
        foreach(var group in members.Where(c=>c.Character.FcMember!=false && c.Character.ContentId!=owner &&
            ulong.TryParse(c.Character.ContentId,out var cid) && cid!=0).GroupBy(c=>c.Character.ContentId)){
            // Never allocate an ambiguous character to two companies.
            if(group.Count()!=1)continue;
            var c=group.First();
            if(!stock.TryGetValue(c.Character.FcId,out var pool))continue;
            int count=0;
            foreach(var s in history.RecentBagItems(c.Id,now)){
                if(!ids.TryGetValue(s.ItemId,out var id))continue;
                pool.Members[id]+=s.Quantity;count+=s.Quantity;
            }
            if(count>0)pool.Locations.Add($"{c.Label} · {count} in bags");
        }
        var pages=RecordedSparePages();
        var reserves=new Dictionary<string,HashSet<uint>>();
        if(partPreset==PartGoal.Mixed)
            foreach(var group in all.GroupBy(s=>s.Row.Fc)){
                if(group.Key==local || config.LocalVoyageSpares.GetValueOrDefault(group.Key) is not {Length:>=2})continue;
                var equipped=group.Select(s=>s.Parts).ToArray();
                foreach(var member in members.Where(m=>m.Character.FcId==group.Key)){
                    var aliases=ProjectedSpareAliases(group.Key,member,history,pages,now,equipped);
                    if(aliases.Count!=0){reserves[group.Key]=aliases;break;}
                }
            }
        var plan=WorkshopPartPlan.Read(queue,WeeklyItem);
        var inactive=WorkshopPartPlan.InactiveReservations(config.SavedWorkshopQueues,queue.Character,WeeklyItem);
        var home=WorkshopHomeReserve(local);
        var outbound=new int[41];
        if(WorkshopPolicy.Next(queue)!=null && queue.UpgradeBatches.Length!=0){
            var prior=W.Latest(queue.UpgradeBatches).Where(f=>f.Fc!=local && X.Valid(f.Fitted) && X.Valid(f.Target)).ToArray();
            foreach(var id in W.Changes(prior))outbound[id]++;
            foreach(var (item,n) in plan.Projects(WorkshopPurpose.Upgrade))
                if(ids.TryGetValue(item,out var id))outbound[id]=Math.Max(0,outbound[id]-n);
        }
        foreach(var (fc,pool) in stock){
            pool.Local=fc==local;
            if(pool.Local && Player.IsLoaded && FleetBagsLoaded()){
                foreach(var s in FrameBags())if(!s.Hq && ids.TryGetValue(s.Item,out var id))pool.Bags[id]+=s.Quantity;
                if(pool.Bags.Sum()>0)pool.Locations.Add($"Crafter · {pool.Bags.Sum()} in live bags");
            }
            for(int i=0;i<5;i++){
                string key=$"fc:{fc}:{20000+i}";
                var (at,stacks)=pages.Latest(key);
                var page=config.FleetChestPages.GetValueOrDefault(key);
                var recorded=view.Index.ChestPages.GetValueOrDefault(key);
                if(recorded?.Parts!=null && (page==null || recorded.At>page.At && !(page.PartsPending>=recorded.At)))
                    page=recorded;
                var items=Supply.Tab(page,at,stacks,now,ids);
                foreach(var item in items)pool.Chest[ids[item]]++;
                if(items.Length>0)pool.Locations.Add($"FC tab {i+1} · {items.Length} parts");
            }
            foreach(var (item,id) in ids){
                // Protect registration projects, frame inputs, loans and saved spares.
                pool.TabCounts[id]=pool.Chest[id];
                int available=pool.Bags[id]+pool.Chest[id];
                if(pool.Local){
                    int free=plan.Loose(item,available-inactive.GetValueOrDefault(item),WorkshopPurpose.Upgrade);
                    pool.Bags[id]=Math.Min(pool.Bags[id],free);
                    pool.Chest[id]=free-pool.Bags[id];
                }
                int reserved=(config.LocalVoyageSpares.GetValueOrDefault(fc)?.Contains(item)==true &&
                    reserves.GetValueOrDefault(fc)?.Contains(item)!=true?1:0)+
                    Loans(fc).Count(l=>l.Item==item);
                if(pool.Local){
                    pool.ReservedLocal[id]=Math.Min(reserved,pool.Chest[id]+pool.Bags[id]);
                    // The queue budget separately protects outstanding destinations.
                    // For the picker, reserve them here without borrowing member bags.
                    int pledged=Math.Min(outbound[id],Math.Max(0,pool.Chest[id]+pool.Bags[id]-reserved-home.GetValueOrDefault(item)));
                    reserved+=pledged;
                }
                int used=Math.Min(pool.Chest[id],reserved);
                pool.Chest[id]-=used;reserved-=used;
                used=Math.Min(pool.Bags[id],reserved);
                pool.Bags[id]-=used;reserved-=used;
                pool.Members[id]=Math.Max(0,pool.Members[id]-reserved);
                pool.Bags[id]+=pool.Members[id];
            }
        }
        upgradeCompanyStock=stock;nextSupplyCheck=ticks+2000;supplyCheckedMixed=partPreset==PartGoal.Mixed;
        coverageKey="";mixedRead=0;
    }

    private ushort[]? WorkshopGoal(RosterSub ship)
    {
        switch(partPreset){
            case PartGoal.GilKit:return P.GilKit();
            case PartGoal.MarketKit:return P.MarketKit();
            case PartGoal.Leveling:return workshopLevelParts;
            case PartGoal.SelectedShip:return customShipParts;
            case PartGoal.Mixed:return null;
        }
        int rank=partPreset==PartGoal.CapJORZ?CurrentSubCap():Math.Max(P.Start,ship.Row.Rank);
        var key=(partPreset,partPreset==PartGoal.BestGil?ship.Row.Fc:"",rank);
        if(workshopGoalCache.TryGetValue(key,out var goal))return goal;
        try{
            if(partPreset==PartGoal.BestGil){
                if(!DataManager.GetExcelSheet<Lumina.Excel.Sheets.SubmarineRank>().TryGetRow((uint)rank,out var level))return null;
                goal=RankGilPlans(level,ship.Row.Fc,null).FirstOrDefault(p=>p.Daily>0)?.Choice.Build?.Parts;
            }else goal=BestGilBuild(rank,partPreset==PartGoal.CapJORZ).Parts;
        }catch(InvalidOperationException){goal=null;}
        return workshopGoalCache[key]=goal;
    }

    private static WorkshopFitSelection WorkshopFit(RosterSub s,ushort[] target)=>
        new(s.Row.Fc,s.Row.Name,s.Boat.Slot,s.Boat.Registration,s.Parts,target);

    private void CheckFixedSupply(RosterSub[] all)
    {
        string key=partPreset+"/"+P.Code(workshopLevelParts)+"/"+rosterRevision;
        if(coverageKey==key)return;
        coverageKey=key;coveredShips.Clear();
        foreach(var group in all.GroupBy(s=>s.Row.Fc)){
            var pool=upgradeCompanyStock[group.Key];
            var subs=group.Where(s=>(partPreset!=PartGoal.SelectedShip || s.Key==customShipKey) &&
                    s.Boat.Slot is >=0 and <=3 && X.Valid(s.Parts) && s.Row.Rank>0)
                .OrderByDescending(s=>partPreset==PartGoal.Leveling && SubmarineLevelKits.Training(s.Rotation,s.Boat,CurrentSubCap()))
                .ThenByDescending(s=>s.Row.Rank).ThenBy(s=>s.Boat.Slot).ToArray();
            if(subs.Select(s=>s.Boat.Slot).Distinct().Count()!=subs.Length)continue;
            var fits=new List<WorkshopFitSelection>();
            foreach(var s in subs)if(WorkshopGoal(s) is {} goal && X.Valid(goal))fits.Add(WorkshopFit(s,goal));
            var supplied=Supply.Supplied(fits.ToArray(),pool.Bags,pool.Chest);
            foreach(var s in subs)if(supplied.TryGetValue(s.Boat.Slot,out var result))coveredShips[s.Key]=result;
        }
    }

    private void DropCoveredTargets(IEnumerable<RosterSub> all)
    {
        bool changed=false;
        foreach(var s in all)
            if(partPreset==PartGoal.Mixed?coveredCompanies.ContainsKey(s.Row.Fc):coveredShips.ContainsKey(s.Key))
                changed|=partTargets.Remove(s.Key);
        if(!changed)return;
        partReview=null;upgradeSpares=null;
        partReviewError="Already supplied selections were removed. Remaining quantities use this FC’s own stock first.";
    }

    private string SupplyTip(string fc,Supply.Result check)
    {
        var pool=upgradeCompanyStock[fc];
        if(check.Needed.Length==0)return "All required parts are fitted in this FC.";
        return pool.Note(check)+"\n"+string.Join("\n",pool.Locations)+
            "\nRecorded stock avoids duplicate projects. Transfer parts to the operator if needed.";
    }

    // Reserve supplied rows before using this crafter's general stock.
    // Count other members only in their own FC, never as global inventory.
    private void AccountForCompanyParts(RosterSub[] all,WorkshopFitSelection[] fits,
        List<uint> desired,List<string> lines,Dictionary<uint,int> stock)
    {
        bool mixed=partPreset==PartGoal.Mixed;
        var local=FrameCompany().ToString();
        var home=WorkshopHomeReserve(local);
        var bound=RetrievalBagTotals(quality:RetrievalQuality.Any,tradeFilter:3);
        var recorded=RecordedSparePages();
        foreach(var page in Enumerable.Range(0,5)){
            var (_,rows)=recorded.Latest($"fc:{local}:{20000+page}");
            foreach(var r in rows??[])if(r.Bound==true && fleetPartItems.Value.ContainsKey(r.ItemId))
                bound[r.ItemId]=bound.GetValueOrDefault(r.ItemId)+r.Quantity;
        }
        foreach(var group in all.GroupBy(s=>s.Row.Fc)){
            var pool=upgradeCompanyStock[group.Key];
            var selected=fits.Where(f=>f.Fc==group.Key).ToArray();
            if(!pool.Local && selected.Length==0)continue;
            var locks=new List<Supply.Result>();
            if(mixed){
                if(coveredCompanies.TryGetValue(group.Key,out var supplied))locks.Add(supplied);
            }else foreach(var s in group)
                if(coveredShips.TryGetValue(s.Key,out var claim))locks.Add(claim);
            var free=Supply.Remaining(pool.Bags,pool.Chest,pool.Members,locks);
            if(pool.Local)for(ushort id=1;id<=40;id++){
                var item=WeeklyItem(id);
                int held=free.Reserved[id]+pool.ReservedLocal[id];
                int applying=selected.Length==0?0:W.DeliveryChanges(selected,mixed).Count(i=>i==id);
                int retain=Math.Max(0,Math.Max(home.GetValueOrDefault(item),bound.GetValueOrDefault(item))-applying);
                held=Math.Max(held,retain);
                if(held==0)continue;
                stock[item]=Math.Max(0,stock.GetValueOrDefault(item)-held);
            }
            if(selected.Length==0)continue;
            var company=group.First().Row.Company+" · "+group.First().Row.World;
            var result=Supply.Evaluate(selected,mixed,free.Bags,free.Chest);
            if(result.Covered)throw new InvalidOperationException(company+" · FC already supplied. Refresh the selection.");
            var external=pool.Local?Supply.Evaluate(selected,mixed,free.Members,new int[41]):result;
            desired.AddRange(external.Missing.Select(WeeklyItem));
            lines.Add(company+" · FC stock · "+pool.Note(result));
            if(result.FromBags.Length+result.FromChest.Length>0)
                lines.Add("Recorded locations · "+string.Join(" · ",pool.Locations)+". Verify access or transfer to the operator before fitting.");
        }
    }
}
