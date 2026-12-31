using System.Numerics;
using Dalamud.Bindings.ImGui;
using Lumina.Excel.Sheets;
using Policy=EquinoxCompanion.SubmarineProgression;
using SearchBuilds=EquinoxCompanion.SubmarineBuildSearch;
using X=EquinoxCompanion.SubmarineExchange;

namespace EquinoxCompanion;

public sealed partial class Plugin
{
    private bool focusPartWorkshop,showPartWorkshop;
    private readonly HashSet<string> partTargets=[];
    private string partQuery="",partPairing="",partReviewError="";
    private ulong partCrafter;
    private ushort[]? customShipParts;
    private string customShipKey="";
    private enum PartGoal { GilKit, MarketKit, FastOJ, CapJORZ, BestGil, Leveling, Mixed, SelectedShip }
    private PartGoal partPreset;
    private int extraPartSets;
    private bool includePlannedSubs;
    private WeeklySparePlan.UpgradeIndex? upgradeIndex;
    private RosterSub[]? upgradePlanRoster;
    private RosterSub[] unplannedSubs=[];
    private WeeklySparePlan.UpgradeIndex UpgradePlans(WorkshopQueueSave queue)
    {
        if(upgradeIndex==null || !ReferenceEquals(upgradeIndex.Source,queue.UpgradeBatches)){
            upgradeIndex=new(queue.UpgradeBatches);
            upgradePlanRoster=null;
        }
        return upgradeIndex;
    }

    private RosterSub[] DrawGilKitPlans(RosterSub[] all,WeeklySparePlan.UpgradeIndex plans)
    {
        if(partPreset!=PartGoal.GilKit || plans.Source.Length==0)return all;
        bool Planned(RosterSub s)=>plans.Find(s.Row.Fc,s.Boat.Slot,s.Boat.Registration)!=null;
        bool refresh=!ReferenceEquals(upgradePlanRoster,all);
        if(refresh){
            upgradePlanRoster=all;
            unplannedSubs=all.Where(s=>!Planned(s)).ToArray();
        }
        int count=all.Length-unplannedSubs.Length;
        if(count==0)return all;
        if(ImGui.Checkbox($"Include planned submarines ({count})###include-planned-subs",ref includePlannedSubs)){
            refresh=true;partReview=null;upgradeSpares=null;partReviewError="";
        }
        if(ImGui.IsItemHovered())ImGui.SetTooltip("Saved plans include all four submarines in each queued 2+2 fleet. Leave this off to keep those builds. Replanning a slot replaces its delivery target and leaves existing craft projects in the queue.");
        ImGui.SameLine();
        ImGui.TextDisabled(includePlannedSubs?"Can replace saved builds":"Skipped · plans kept");
        if(includePlannedSubs)return all;
        if(refresh && partTargets.Count!=0){
            foreach(var sub in all)
                if(Planned(sub) && partTargets.Remove(sub.Key)){
                    partReview=null;upgradeSpares=null;partReviewError="";
                }
        }
        return unplannedSubs;
    }
    private sealed record PartReview(string[] Lines,RetrievalEntry[] Missing,RetrievalEntry[] Bases,
        RetrievalEntry[] Spares,int Frames,bool Incomplete,Dictionary<string,string> Targets,WorkshopFitSelection[] Fits)
    {
        internal RetrievalEntry[] All=>WeeklySparePlan.Batch(Bases,Spares,Missing);
        internal RetrievalEntry[]? Revision {get;init;}
        internal int Saved {get;init;}
    }
    private PartReview? partReview;
    private SearchBuilds.Build BestGilBuild(int rank,bool cap)
    {
        if(!DataManager.GetExcelSheet<SubmarineRank>().TryGetRow((uint)rank,out var level))
            throw new InvalidOperationException("Rank data unavailable. Check Voyage planner.");
        return GilRouteBuild(level,cap?"JORZ":"OJ",null).Build??
            throw new InvalidOperationException($"No qualifying build at R{rank}.");
    }

    private void StartPartReview()
    {
        partReview=null;upgradeSpares=null;partReviewError="";partQuery="";partTargets.Clear();
        ResetPartCoverage();
        includePlannedSubs=false;upgradeIndex=null;
        partPairing=config.PairingKey;partCrafter=Player.ContentId;
        customShipParts=null;partPreset=PartGoal.GilKit;extraPartSets=0;workshopLevelParts=SubmarineLevelKits.Balanced();
    }

    private void OpenPartWorkshop(string key,ushort[]? target)
    {
        StartPartReview();
        partTargets.Add(key);
        includePlannedSubs=true; // Explicitly opened one submarine from its own row.
        customShipKey=key;customShipParts=target;
        if(target!=null)partPreset=PartGoal.SelectedShip;
        focusPartWorkshop=showPartWorkshop=true;
        OpenRetriever();
    }

    private void OpenGilKitReview(RosterSub[] visible)
    {
        StartPartReview();
        foreach(var sub in visible.Where(s=>s.NeedsUpgrade))partTargets.Add(sub.Key);
        focusPartWorkshop=showPartWorkshop=true;
        OpenRetriever();
    }

    private PartReview MakePartReview(WorkshopQueueSave queue,RosterSub[] subs)
    {
        // Exact kits bypass the speed optimizer, including ties with an unmodified part.
        var kit=partPreset switch{
            PartGoal.GilKit=>Policy.GilKit(),
            PartGoal.MarketKit=>Policy.MarketKit(),
            PartGoal.Leveling=>workshopLevelParts,
            _=>null};
        var extras=kit==null?0:extraPartSets;
        if(retrievalCatalog==null || partCrafter!=Player.ContentId || partPairing!=config.PairingKey ||
            queue.Character!=Player.ContentId || (subs.Length==0 && extras==0) || subs.Length!=partTargets.Count)
            throw new InvalidOperationException("Check the selected submarines and crafting character again.");
        if(partPreset==PartGoal.GilKit && !includePlannedSubs &&
           subs.Any(s=>UpgradePlans(queue).Find(s.Row.Fc,s.Boat.Slot,s.Boat.Registration)!=null))
            throw new InvalidOperationException("A selected submarine already has a plan. Review the remaining submarines again.");
        var lines=new List<string>();
        var targets=new Dictionary<string,string>();
        var desired=new List<uint>();
        var fits=new List<WorkshopFitSelection>();
        var art=submarineArt.Value.Parts;
        uint ItemFor(int id)
        {
            var item=art.FirstOrDefault(p=>p.Id==id)?.Item??0;
            if(item<=0 || !retrievalCatalog.Projects.ContainsKey((uint)item))
                throw new InvalidOperationException("Workshop recipe unavailable for part "+id+".");
            return (uint)item;
        }
        if(kit!=null && extras>0){
            foreach(var part in kit)desired.AddRange(Enumerable.Repeat(ItemFor(part),extras));
            lines.Add($"{extras} extra full sets · {Policy.Code(kit)}");
        }
        foreach(var sub in subs){
            if(sub.Parts.Length!=4 || sub.Parts.Any(id=>id is 0 or >40) || sub.Row.Rank<=0)
                throw new InvalidOperationException(sub.Label+" · refresh rank and equipped parts first.");
            ushort[] target;
            string purpose;
            if(partPreset==PartGoal.Mixed){
                var plan=upgradeSpares??throw new InvalidOperationException("Review the selected FCs again.");
                target=plan.Refits[sub.Row.Fc][sub.Key];
                purpose=(sub.Row.Rank<Policy.Start?$"R{Policy.Start} preview · ":"")+plan.Rates[sub.Key];
            }else if(kit!=null){
                target=kit;
                purpose=partPreset==PartGoal.Leveling?"2+2 · normal leveling set":
                    partPreset==PartGoal.GilKit?$"BEST + leveling · R{Policy.Start}+":$"C → K → L · R{Policy.MarketRank}";
            }else if(partPreset==PartGoal.SelectedShip){
                target=customShipParts??throw new InvalidOperationException("Select a Ship build.");
                purpose="Ship selection";
            }else{
                var cap=partPreset==PartGoal.CapJORZ;
                var rank=cap?CurrentSubCap():Math.Max(sub.Row.Rank,Policy.Start);
                var best=partPreset==PartGoal.BestGil && DataManager.GetExcelSheet<SubmarineRank>().TryGetRow((uint)rank,out var level)
                    ?RankGilPlans(level,sub.Row.Fc,null).FirstOrDefault(p=>p.Daily>0):null;
                if(partPreset==PartGoal.BestGil && best==null)throw new InvalidOperationException($"No qualifying gil route for R{rank}.");
                var build=best?.Choice.Build??BestGilBuild(rank,cap);
                target=build.Parts;
                purpose=best!=null ? $"R{rank} · {best.Summary}"+(best.Known?"":" · verify unlocks") :
                    $"R{rank} · {(cap?"JORZ":"OJ")} · {build.Seconds/3600}h {build.Seconds/60%60:00}m";
            }
            fits.Add(new(sub.Row.Fc,sub.Row.Name,sub.Boat.Slot,sub.Boat.Registration,sub.Parts.ToArray(),target.ToArray()));
            var swaps=Policy.Upgrades(sub.Parts,target).ToArray();
            var minimum=partPreset switch{
                PartGoal.MarketKit=>Policy.MarketRank,
                PartGoal.CapJORZ=>CurrentSubCap(),
                _=>Policy.Start};
            if(partPreset==PartGoal.Leveling){
                if(Handoff(sub.Row.Fc) is {Weekly:true,ShareParts:true} &&
                    !config.PendingVoyageExchanges.ContainsKey(sub.Row.Fc) && SubmarineLevelKits.Normal(target))
                    targets[SubmarineLevelKits.Key(sub.Row.Fc)]=SubmarineLevelKits.Encode(target);
            }else if(sub.Boat.Registration!=0 && sub.Boat.Slot is >=0 and <=3 && X.Valid(target))
                targets[X.TargetKey(sub.Row.Fc,sub.Boat)]=X.Encode(new(minimum,target,SharedGilFit(sub.Row.Fc)));
            lines.Add($"{sub.Label} · {Policy.Code(sub.Parts)} → {Policy.Code(target)} · {purpose} · {swaps.Length} changes");
            if(swaps.Length>0){
                string Names(IEnumerable<ushort> ids)=>string.Join(", ",ids.Select(id=>SearchItemName(ItemFor(id))));
                if(swaps.Length<4)lines.Add("Keep fitted · "+Names(target.Where((id,i)=>sub.Parts[i]==id)));
                lines.Add("Fit · "+Names(swaps));
                lines.Add("Comes off · "+Names(sub.Parts.Where((id,i)=>target[i]!=id)));
            }
            if(target.SequenceEqual(Policy.GilKit()) && swaps.Length!=0 &&
                DataManager.GetExcelSheet<SubmarineRank>().TryGetRow((uint)Math.Max(Policy.Start,sub.Row.Rank),out var rankRow)){
                GilPlan? Confirmed(ushort[] parts)=>RankGilPlans(rankRow,sub.Row.Fc,parts)
                    .FirstOrDefault(r=>r.Daily>0 && r.Points.All(p=>sub.Sectors.Contains((int)p)));
                var before=Confirmed(sub.Parts);
                var after=Confirmed(target);
                string Format(GilPlan? plan)=>plan==null?"check route unlocks / parts":$"{plan.Route.Route} · {plan.Daily:N0}";
                lines.Add($"R{rankRow.RowId} gil/day · {Format(before)} → {Format(after)}"+
                    (after!=null && before!=null?$" ({after.Daily-before.Daily:+#,0;-#,0;0})":""));
            }
        }
        if(partPreset==PartGoal.Mixed && upgradeSpares?.Rows is {} rows)
        {
            if(rows.Sum(r=>r.Input.Fits.Length)!=fits.Count)
                throw new InvalidOperationException("Refresh the four workshop builds before planning 2+2.");
        }
        var view=GetFleetView();
        if(view==null || submarineDisplayCache.Busy || submarineDisplayCache.Error.Length>0)
            throw new InvalidOperationException("Waiting for a current fleet snapshot. Review again after sync.");
        var current=RosterSubs(view);
        if(subs.Any(s=>!current.Any(c=>c.Key==s.Key && c.Boat.Registration==s.Boat.Registration &&
            c.Boat.Slot==s.Boat.Slot && c.Parts.SequenceEqual(s.Parts) && c.Row.Rank==s.Row.Rank)))
            throw new InvalidOperationException("Submarine records changed. Review the current builds again.");
        ReadUpgradeSupply(view,current,queue,true);
        if(partPreset==PartGoal.Mixed){
            var fleets=MixedCompanies(current);
            CheckMixedSupply(fleets);
            if(upgradeSpares==null || upgradeSpares.Source!=MixedStamp(subs,DateTimeOffset.UtcNow.ToUnixTimeSeconds()) ||
                subs.Any(s=>mixedStatus.ContainsKey(s.Row.Fc)))
                throw new InvalidOperationException("Checking updated fleet stock. Review the FCs again.");
        }else CheckFixedSupply(current);
        DropCoveredTargets(current);
        if(subs.Length!=partTargets.Count)throw new InvalidOperationException("Already supplied selections were removed. Review the remaining builds.");
        RefreshRetrievalStock();
        var stock=RetrievalBagTotals(new Dictionary<uint,int>()).ToDictionary(e=>e.Key,e=>e.Value);
        foreach(var s in retrievalStock)stock[s.Item]=stock.GetValueOrDefault(s.Item)+s.Quantity;
        var local=upgradeCompanyStock.GetValueOrDefault(FrameCompany().ToString());
        foreach(var s in WorkshopRecordedChest(0,requireReady:true))
            if(local==null || !fleetPartItems.Value.ContainsKey(s.Item))stock[s.Item]=stock.GetValueOrDefault(s.Item)+s.Quantity;
        if(local!=null)foreach(var (item,id) in fleetPartItems.Value)
            stock[item]=stock.GetValueOrDefault(item)+local.TabCounts[id];
        AccountForCompanyParts(current,fits.ToArray(),desired,lines,stock);
        foreach(var (part,count) in WorkshopPartPlan.InactiveReservations(config.SavedWorkshopQueues,queue.Character,WeeklyItem))
            if(stock.TryGetValue(part,out int held))stock[part]=Math.Max(0,held-count);
        var available=WeeklySparePlan.AvailableForReview(queue,fits.ToArray(),stock,WeeklyItem);
        var deficit=Policy.Outstanding(desired,available,[],0);
        var spares=new Dictionary<uint,int>();
        if(upgradeSpares is {} reviewed)AppendUpgradeSpares(reviewed,lines);
        var bases=UpgradeOriginals(queue,desired,stock,deficit,spares,lines,out int frames);
        var missing=Entries(deficit,WorkshopPurpose.Upgrade);
        var revision=partPreset==PartGoal.Mixed && bases.Count+spares.Count==0?
            WeeklySparePlan.RevisedUpgrades(queue,fits.ToArray(),WeeklyItem,missing):null;
        int saved=0;
        if(revision!=null){
            var pending=revision.GroupBy(e=>e.ItemId).ToDictionary(g=>g.Key,g=>g.Sum(e=>e.Quantity));
            foreach(var g in queue.UpgradeBatches[0].Upgrades.GroupBy(e=>e.ItemId)){
                int skip=g.Sum(e=>e.Quantity)-pending.GetValueOrDefault(g.Key);
                if(skip>0)lines.Add($"Skip queued upgrade · {skip} × {g.First().Name}");
            }
            saved=queue.UpgradeBatches[0].Upgrades.Sum(e=>e.Quantity)-revision.Sum(e=>e.Quantity);
        }
        RetrievalEntry[] Entries(Dictionary<uint,int> counts,WorkshopPurpose purpose)=>counts.Select(p=>
            new RetrievalEntry(p.Key,retrievalCatalog.Projects[p.Key].Name,p.Value){Purpose=purpose}).ToArray();
        return new PartReview(lines.ToArray(),missing,
            Entries(bases,WorkshopPurpose.FrameOriginal),Entries(spares,WorkshopPurpose.WeeklySpare),
            frames,!retrievalStockComplete,targets,fits.ToArray()){Revision=revision,Saved=saved};
    }

    private void ReviewOrAdd(WorkshopQueueSave queue,RosterSub[] subs,int add)
    {
        try{
            partReviewError="";
            var before=partReview;
            if(upgradeSpares!=null)ValidateSpareReview(upgradeSpares);
            partReview=MakePartReview(queue,subs);
            if(add==0 || before==null)return;
            if(!partReview.Fits.Select(f=>(f.Fc,f.Slot,f.Registration,f.Name)).SequenceEqual(before.Fits.Select(f=>(f.Fc,f.Slot,f.Registration,f.Name))) ||
                !partReview.Lines.SequenceEqual(before.Lines) || !partReview.Missing.SequenceEqual(before.Missing) ||
                !partReview.Bases.SequenceEqual(before.Bases) || !partReview.Spares.SequenceEqual(before.Spares) ||
                before.Incomplete!=partReview.Incomplete || before.Saved!=partReview.Saved ||
                !(before.Revision??[]).SequenceEqual(partReview.Revision??[]) ||
                before.Targets.Count!=partReview.Targets.Count || before.Targets.Any(x=>partReview.Targets.GetValueOrDefault(x.Key)!=x.Value)){
                partReviewError="The stock or selection changed. Check the updated quantities.";
                return;
            }
            if(add==3){
                if(WorkshopUiBusy || subs.Length==0 || partReview.Targets.Count!=FitTargetCount(subs))return;
                if(partPreset==PartGoal.Mixed){
                    if(fleetRun!=null || upgradeSpares==null || upgradeSpares.Pairs.Keys.Any(fc=>
                        config.PendingVoyageExchanges.ContainsKey(fc) || Loans(fc).Count>0))
                        throw new InvalidOperationException("Finish active fleet work, exchanges and loans before assigning mixed builds.");
                    AssignMixedKits(upgradeSpares);
                }
                if(upgradeSpares!=null)ProtectWeeklySpares(upgradeSpares);
                foreach(var (key,value) in partReview.Targets)config.VoyageOrders[key]=value;
                VoyageEdited();
                partReview=null;
                return;
            }
            var entries=partReview.All;
            if(WorkshopUiBusy || fleetRun!=null || StorageOperationsPending() || deliveryRun.Length!=0 ||
                (entries.Length==0 && (add==4 || subs.Length==0) && WorkshopPolicy.Next(queue)==null))return;
            if(queue.BatchCheckpoint!=null)throw new InvalidOperationException("Resume or forget the saved batch before changing the queue.");
            if(add==4)CheckFrameStart(queue,true);
            var receipt=subs.Length>0?UpgradeReceipt(partReview):null;
            if(add==5){
                if(receipt==null || partReview.Revision is not {} revised ||
                    spareDraft!=null || kitDraft!=null || queue.UpgradeBatches is not [var prior])return;
                var updated=receipt with{Originals=prior.Originals,Spares=prior.Spares,Upgrades=revised};
                queue.Items=WeeklySparePlan.Batch(updated.Originals,updated.Spares,updated.Upgrades);
                queue.UpgradeBatches=[updated];
                ResetWorkshopGatherPreview();workshopArtisanPreview=null;workshopArtisanNotice="";
                workshopPreparation=null;workshopPreparationNotice="";workshopNqWithdraw=[];workshopHqWithdraw=[];
                workshopStatus=$"Updated 2+2 · {partReview.Saved} fewer upgrades · {queue.Items.Sum(e=>e.Quantity)} projects";
            }else if(entries.Length>0)AddWorkshopProjects(entries);
            if(receipt!=null && add!=5){
                queue.UpgradeBatches=queue.UpgradeBatches.Append(receipt).TakeLast(100).ToArray();
                workshopStatus=UpgradeCount(partReview,"Queued");
            }
            if(upgradeSpares!=null)ProtectWeeklySpares(upgradeSpares);
            else SaveConfiguration();
            if(add==4){
                partReview=null;ImGui.CloseCurrentPopup();StartWorkshop(true);return;
            }
            workshopView=2;workshopMaterialView=0;
            PrepareWorkshopMaterials();
            partReview=null;
            ImGui.CloseCurrentPopup();
        }catch(Exception ex){partReview=null;partReviewError=ex.Message;}
    }

    private int FitTargetCount(RosterSub[] subs)=>partPreset==PartGoal.Leveling?
        subs.Select(s=>s.Row.Fc).Distinct().Count():subs.Length;

    private void DrawPartWorkshop(WorkshopQueueSave queue)
    {
        if(ImGui.Button($"Submarine upgrades · R{Policy.Start}+ / R{Policy.MarketRank}…",new Vector2(-1,0))){
            StartPartReview();showPartWorkshop=true;
        }
        if(showPartWorkshop){showPartWorkshop=false;ImGui.OpenPopup("Submarine upgrades");}
        if(!ImGui.BeginPopup("Submarine upgrades"))return;
        float width=ImGui.GetFontSize()*35;
        ImGui.PushTextWrapPos(ImGui.GetCursorPosX()+width);
        try{
            if(partCrafter!=Player.ContentId || partPairing!=config.PairingKey){ImGui.CloseCurrentPopup();return;}
            var view=GetFleetView();
            if(retrievalCatalog==null || view==null){
                ImGui.TextWrapped(submarineDisplayCache.Error.Length>0?submarineDisplayCache.Error:"Loading workshop and fleets…");return;
            }
            var all=RosterSubs(view);
            bool stale=submarineDisplayCache.Busy || submarineDisplayCache.Error.Length>0;
            try{ReadUpgradeSupply(view,all,queue,false);}
            catch(Exception e){ImGui.TextWrapped("Cannot check FC stock. "+e.Message);return;}
            ImGui.SetNextItemWidth(width);
            int selected=(int)partPreset;
            if(ImGui.Combo("##upgrade-goal",ref selected,
                $"W+S+U+C+ · BEST + leveling · R{Policy.Start}+\0C+U+Y+C+ · Market Board · R{Policy.MarketRank}\0"+
                $"Fastest OJ · R{Policy.Start} or current rank\0Fastest JORZ · rank cap\0Best gil/day · R{Policy.Start} or current rank\0"+
                $"Leveling · {Policy.Code(workshopLevelParts)} · normal parts · 2+2\0"+
                "2+2 · Gil/day + EXP/day · 2 W+S+U+C+ + 2 leveling\0"+
                (customShipParts==null?"":"Selected Ship build · "+Policy.Code(customShipParts)+"\0"))){
                if(partPreset==PartGoal.Mixed || (PartGoal)selected is PartGoal.Mixed or PartGoal.SelectedShip)partTargets.Clear();
                includePlannedSubs=false;upgradePlanRoster=null;
                coverageKey="";coveredShips.Clear();coveredCompanies.Clear();mixedRead=0;
                upgradeSpares=null;partPreset=(PartGoal)selected;
                extraPartSets=0;partReview=null;partReviewError="";
            }
            bool mixed=partPreset==PartGoal.Mixed;
            if(mixed){
                ImGui.TextWrapped("Per FC · two W+S+U+C+ and two leveling builds. Reuse fitted or released modified parts for higher EXP/day. Only normal parts can be added for leveling. Lower ranks preview R77.");
                stale|=DrawMixedFleets(all,width,queue);
            }else{
            var fixedKit=partPreset is PartGoal.GilKit or PartGoal.MarketKit or PartGoal.Leveling;
            if(fixedKit){
                if(partPreset==PartGoal.Leveling){
                    if(ImGui.SmallButton("CSUU · reuse SSSU")){
                        workshopLevelParts=SubmarineLevelKits.ReuseBridge();partReview=null;partReviewError="";
                    }
                    ImGui.SameLine();
                    if(ImGui.SmallButton("CSUW · extra range")){
                        workshopLevelParts=SubmarineLevelKits.Balanced();partReview=null;partReviewError="";
                    }
                    if(workshopLevelParts.SequenceEqual(SubmarineLevelKits.ReuseBridge()))
                        ImGui.TextWrapped("SSSU → CSUU keeps the Shark stern and Unkiu bridge. Add a Coelacanth hull and Unkiu bow per sub.");
                    ImGui.TextWrapped("Normal parts · "+string.Join(", ",workshopLevelParts.Select(id=>submarineArt.Value.Parts.First(p=>p.Id==id).Name)));
                    ImGui.TextWrapped("Choose the two levelers for crafting. Assign once per FC to follow both leveling jobs. Compare EXP/day in FC strategies → Details.");
                }else{
                    ImGui.TextUnformatted(partPreset==PartGoal.GilKit
                        ?"All modified · Whale hull, Shark stern, Unkiu bow, Coelacanth bridge"
                        :"All modified · Coelacanth hull, Unkiu stern, Syldra bow, Coelacanth bridge");
                    ImGui.TextUnformatted(partPreset==PartGoal.GilKit
                        ?"For 3+1 or 2+2 · check O + J unlocks. Select lower ranks to prepare ahead."
                        :"Northern Empty · C → K → L. Assign separately in Loot.");
                }
                if(partPreset==PartGoal.GilKit){
                    if(ImGui.Checkbox("Include weekly 2+2 spares",ref includeUpgradeSpares)){
                        upgradeSpares=null;partReview=null;partReviewError="";
                    }
                    if(ImGui.IsItemHovered())ImGui.SetTooltip("Check both shifts in selected sharing FCs. Reuse normal parts released after fitting, then check operator bags and FC chest. Extra sets have no assigned FC.");
                    if(includeUpgradeSpares)ImGui.TextDisabled("Reuses old parts. Queue or fit to protect spares from frame exchange.");
                }
                ImGui.SetNextItemWidth(ImGui.GetFontSize()*7);
                if(ImGui.InputInt("Extra full sets",ref extraPartSets)){
                    extraPartSets=Math.Clamp(extraPartSets,0,999/4);
                    partReview=null;partReviewError="";
                }
                if(ImGui.IsItemHovered())ImGui.SetTooltip("Adds full sets to the selected upgrades. Leave the selection empty to prepare stock only.");
            }else ImGui.TextUnformatted(partPreset==PartGoal.SelectedShip ? "Exact parts from Ship · check route and rank before fitting." :
                partPreset==PartGoal.BestGil ? "Highest estimated gil/day · T3, optimal retrieval and favor" :
                "T3 · optimal retrieval · favor · shortest voyage, then fewer repair kits");
            ImGui.SetNextItemWidth(width);
            ImGui.InputTextWithHint("##upgrade-query","Submarine, FC, world or person…",ref partQuery,100);
            CheckFixedSupply(all);
            DropCoveredTargets(all);
            var plans=UpgradePlans(queue);
            var visible=DrawGilKitPlans(all,plans).Where(s=>(partPreset!=PartGoal.SelectedShip || s.Key==customShipKey) &&
                (s.Label+" "+s.Person+" "+s.Account).Contains(partQuery,StringComparison.OrdinalIgnoreCase)).ToArray();
            if(ImGui.SmallButton("Clear selection")){partTargets.Clear();partReview=null;partReviewError="";}
            if(partPreset!=PartGoal.SelectedShip){
                var minimum=partPreset switch{
                    PartGoal.GilKit=>Policy.Start,
                    PartGoal.MarketKit=>Policy.MarketRank,
                    PartGoal.CapJORZ=>CurrentSubCap(),
                    _=>0};
                ImGui.SameLine();
                if(ImGui.SmallButton(partPreset==PartGoal.Leveling?"Select visible 2+2 levelers":
                    partPreset==PartGoal.GilKit && !includePlannedSubs?$"Select remaining R{minimum}+":
                    minimum>0?$"Select visible R{minimum}+":"Select visible gil suggestions")){
                    partTargets.Clear();
                    foreach(var s in visible.Where(s=>!coveredShips.ContainsKey(s.Key) && (partPreset switch{
                        PartGoal.GilKit=>plans.SelectGilKit(s.Row.Fc,s.Boat,s.Parts,includePlannedSubs),
                        PartGoal.Leveling=>SubmarineLevelKits.Training(s.Rotation,s.Boat,CurrentSubCap()),
                        _=>minimum>0?s.Row.Rank>=minimum:s.SelectedOJ||s.Effective==Policy.OJ})))
                        partTargets.Add(s.Key);
                    partReview=null;partReviewError="";
                }
                if(partPreset==PartGoal.GilKit && !includePlannedSubs && ImGui.IsItemHovered())
                    ImGui.SetTooltip("Select visible R77+ submarines that still need W+S+U+C+. Skips saved upgrade plans and already fitted W+S+U+C+ builds.");
            }
            ImGui.BeginChild("upgrade-subs",new Vector2(width,ImGui.GetTextLineHeightWithSpacing()*6),true);
            foreach(var s in visible){
                bool include=partTargets.Contains(s.Key);
                var assigned=WorkshopTarget(s.Row.Fc,s.Boat);
                var suffix=assigned==null?"":$" · assigned {Policy.Code(assigned.Parts)} R{assigned.Rank}+"+(assigned.Once?" once":"");
                if(partPreset==PartGoal.GilKit && includePlannedSubs && plans.Find(s.Row.Fc,s.Boat.Slot,s.Boat.Registration) is {} saved)
                    suffix=$" · planned {Policy.Code(saved.Target)}"+suffix;
                if(partPreset==PartGoal.Leveling && SubmarineLevelKits.Kept(s.Parts,workshopLevelParts) is {Length:>0} kept)
                    suffix=" · "+kept;
                var supplied=coveredShips.GetValueOrDefault(s.Key);
                string prefix=supplied==null?"":supplied.Needed.Length==0?"Fitted · ":"Supplied · ";
                ImGui.BeginDisabled(supplied!=null);
                if(ImGui.Checkbox($"{prefix}{s.Label} · {s.Person} · {Policy.Code(s.Parts)}{suffix}###upgrade-{s.Key}",ref include) && supplied==null){
                    if(include)partTargets.Add(s.Key);else partTargets.Remove(s.Key);
                    partReview=null;partReviewError="";
                }
                ImGui.EndDisabled();
                if(supplied!=null && ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
                    ImGui.SetTooltip(SupplyTip(s.Row.Fc,supplied));
            }
            ImGui.EndChild();
            }
            var subs=all.Where(s=>partTargets.Contains(s.Key)).ToArray();
            var assignedKeys=subs.Where(s=>WorkshopTarget(s.Row.Fc,s.Boat)!=null)
                .Select(s=>X.TargetKey(s.Row.Fc,s.Boat)).ToArray();
            if(partPreset!=PartGoal.Leveling && assignedKeys.Length>0 && ImGui.SmallButton($"Clear assigned builds ({assignedKeys.Length})") && !stale){
                foreach(var key in assignedKeys)config.VoyageOrders[key]="Off";
                VoyageEdited();
                partReview=null;
            }
            ImGui.BeginDisabled(WorkshopUiBusy || upgradeSpares?.Busy==true || (subs.Length==0 && extraPartSets==0));
            var label=mixed?$"Review {partTargets.Count/4} mixed FCs":$"Review {partTargets.Count} submarines"+(extraPartSets>0?$" + {extraPartSets} sets":"");
            if(ImGui.Button(label+"###upgrade-review-action")){
                if(stale)partReviewError="Still refreshing. Try again once the FC records are ready.";
                else StartUpgradeReview(queue,view,subs);
            }
            ImGui.EndDisabled();
            ImGui.SameLine();ImGui.TextDisabled("FC stock first · then crafter and queue");
            if(submarineDisplayCache.Error.Length>0)ImGui.TextWrapped(submarineDisplayCache.Error);
            if(!stale)PollUpgradeReview(queue,subs);
            if(partReview!=null && upgradeSpares is {} spareCheck)DrawUpgradeSpares(queue,subs,spareCheck);
            if(partReviewError!="")ImGui.TextWrapped(partReviewError);
            if(partReview is not {} review)return;
            ImGui.BeginChild("upgrade-review",new Vector2(width,ImGui.GetTextLineHeightWithSpacing()*8),true);
            foreach(var line in review.Lines)ImGui.TextWrapped(line);
            if(review.Incomplete)ImGui.TextWrapped("Incomplete retainer records. Refresh them to avoid making extras.");
            foreach(var e in review.Bases)ImGui.TextUnformatted($"Frame base · {e.Quantity} × {e.Name}");
            foreach(var e in review.Spares)ImGui.TextUnformatted($"Swap spare · {e.Quantity} × {e.Name}");
            foreach(var e in review.Missing)ImGui.TextUnformatted($"Upgrade · {e.Quantity} × {e.Name}");
            if(review.All.Length==0)ImGui.TextWrapped("No additional projects in this review. Check any excluded estimates above.");
            ImGui.EndChild();
            ImGui.TextWrapped(UpgradeCount(review,"To queue"));
            if(review.Frames>0)ImGui.TextWrapped("Frames use existing tokens first. Both exchange tools protect swap reservations and one bound copy per normal part. Binding is checked live.");
            if(mixed)ImGui.TextWrapped("Fit on return sets BEST and Keep leveling sets. A reused part must come off its current sub first. Queueing alone leaves duty unchanged.");
            else if(upgradeSpares!=null)ImGui.TextWrapped("Weekly FCs fit the selected kit once, then share it. Other FCs keep assigned builds.");
            ImGui.BeginDisabled(WorkshopUiBusy || stale);
            if(subs.Length>0){
                if(review.Targets.Count!=FitTargetCount(subs))ImGui.TextWrapped(partPreset==PartGoal.Leveling?
                    "Choose 2+2 weekly with part sharing in each FC and finish any pending exchanges.":"Refresh missing workshop registrations to assign builds.");
                else{
                    if(ImGui.Button(partPreset==PartGoal.Leveling?$"Use for 2+2 leveling · FCs {review.Targets.Count}":
                        mixed?"Fit 2+2 on return":upgradeSpares!=null?$"Fit on return · share weekly ({subs.Length})":$"Fit on return ({subs.Length})"))ReviewOrAdd(queue,subs,3);
                    if(ImGui.IsItemHovered())ImGui.SetTooltip(partPreset==PartGoal.Leveling?
                        "Apply to both leveling roles in each selected FC. Gil orders and saved refits stay saved. Clear in FC strategies.":
                        upgradeSpares!=null?"The first confirmed installation releases the build for weekly sharing. Only active 2+2 FCs with part sharing use this rule.":
                        "Assign these exact builds even for working subs. Clear assignments to restore the default R77 gil upgrade rule.\nChecks operator bags and eligible FC chest tabs at dispatch. Off subs and extra sets are excluded.");
                    ImGui.SameLine();
                    ImGui.TextDisabled(config.AutoFitSubmarineUpgrades?"Only complete builds · bags + available FC chest":"Auto-fit disabled in Submarines options");
                }
            }
            if(subs.Length>0 && CanOpenKitDelivery && spareDraft==null && kitDraft==null &&
                ImGui.Button("Review Item Delivery · upgrades + spares…",new Vector2(width,0))){
                try{
                    if(upgradeSpares!=null)ValidateSpareReview(upgradeSpares);
                    OpenPreparedDelivery([UpgradeReceipt(review)]);
                    ImGui.CloseCurrentPopup();
                }catch(InvalidOperationException ex){partReviewError=ex.Message;}
            }
            bool hasNew=review.All.Length!=0;
            ImGui.BeginDisabled(fleetRun!=null || StorageOperationsPending() || deliveryRun.Length!=0);
            if(review.Revision!=null){
                ImGui.BeginDisabled(spareDraft!=null || kitDraft!=null);
                if(ImGui.Button($"Update saved 2+2 · {queue.Items.Sum(e=>e.Quantity)} → {queue.Items.Sum(e=>e.Quantity)-review.Saved} projects",new Vector2(width,0)))
                    ReviewOrAdd(queue,subs,5);
                ImGui.EndDisabled();
                ImGui.TextWrapped("Updates the delivery builds, skips the listed upgrades and adds any new upgrades above. Assign fitting separately.");
            }else if(hasNew || subs.Length>0 || WorkshopPolicy.Next(queue)!=null){
                if((hasNew || subs.Length>0) && ImGui.Button(hasNew?
                    $"Queue all missing ({review.All.Sum(e=>e.Quantity)})":"Save plan for existing queue",new Vector2(width,0)))
                    ReviewOrAdd(queue,subs,2);
                if(ImGui.IsItemHovered())ImGui.SetTooltip("Add missing originals, swap spares and finished upgrades together. Keeps your existing queue. Fitting is assigned separately.");
                if(hasNew || WorkshopPolicy.Next(queue)!=null){
                    var runLabel=hasNew?"Queue all + run full queue":"Run full queue";
                    if(ImGui.Button(runLabel+(queue.AutoFrames?" · automatic frames on":" · automatic frames off")))ReviewOrAdd(queue,subs,4);
                    if(ImGui.IsItemHovered())ImGui.SetTooltip(queue.AutoFrames?
                        "Checks bags, retainers and accessible FC chest tabs before exchanging loose originals.":
                        "Automatic frames is off for this character. Supply any required frames or enable Automatic frames in the workshop.");
                }
            }
            ImGui.EndDisabled();
            ImGui.EndDisabled();
        }finally{ImGui.PopTextWrapPos();ImGui.EndPopup();}
    }
}
