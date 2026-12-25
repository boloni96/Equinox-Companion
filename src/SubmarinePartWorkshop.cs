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
    private enum PartGoal { GilKit, MarketKit, FastOJ, CapJORZ, BestGil, Leveling, SelectedShip }
    private PartGoal partPreset;
    private int extraPartSets;
    private sealed record PartReview(string[] Lines,RetrievalEntry[] Missing,RetrievalEntry[] Bases,int Frames,bool Incomplete,
        Dictionary<string,string> Targets);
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
        partPairing=config.PairingKey;partCrafter=Player.ContentId;
        customShipParts=null;partPreset=PartGoal.GilKit;extraPartSets=0;workshopLevelParts=SubmarineLevelKits.Balanced();
    }

    private void OpenPartWorkshop(string key,ushort[]? target)
    {
        StartPartReview();
        partTargets.Add(key);
        customShipParts=target;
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
        var lines=new List<string>();
        var targets=new Dictionary<string,string>();
        var desired=new List<uint>();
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
            if(kit!=null){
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
            desired.AddRange(swaps.Select(id=>ItemFor(id)));
            lines.Add($"{sub.Label} · {Policy.Code(sub.Parts)} → {Policy.Code(target)} · {purpose} · {swaps.Length} swaps");
        }
        RefreshRetrievalStock();
        var stock=RetrievalBagTotals(new Dictionary<uint,int>()).ToDictionary(e=>e.Key,e=>e.Value);
        foreach(var s in retrievalStock)stock[s.Item]=stock.GetValueOrDefault(s.Item)+s.Quantity;
        foreach(var s in WorkshopRecordedChest(0,requireReady:true))stock[s.Item]=stock.GetValueOrDefault(s.Item)+s.Quantity;
        var projects=queue.Items.Select(i=>(i.ItemId,i.Quantity)).ToArray();
        var deficit=Policy.Outstanding(desired,stock,projects,queue.Completed);
        // Check the frame against the actual recipe. A mounted component is never counted as a spare.
        var withBases=desired.ToList();
        var baseStock=new Dictionary<uint,int>(stock);
        int frames=0;
        foreach(var (item,quantity) in deficit){
            var part=art.First(p=>p.Item==item);
            if(part.Id<=20)continue;
            uint frame=(uint)(26508+part.Id-21);
            int perPart=retrievalCatalog.Projects[item].Phases.SelectMany(p=>p).Where(s=>s.ItemId==frame).Sum(s=>s.RemainingQuantity);
            if(perPart==0)throw new InvalidOperationException("Check the frame recipe for "+part.Name+" before adding it.");
            var needed=Math.Max(0,perPart*quantity-stock.GetValueOrDefault(frame));
            if(needed==0)continue;
            frames+=needed;
            var original=ItemFor(part.Id-20);
            if(RetrievalHeld(original,RetrievalQuality.Any,3)>0)
                baseStock[original]=Math.Max(0,baseStock.GetValueOrDefault(original)-1);
            lines.Add($"Exchange {needed} × {retrievalCatalog.Projects[original].Name} for frames at the Material Supplier.");
            withBases.AddRange(Enumerable.Repeat(original,needed));
        }
        var bases=Policy.Outstanding(withBases,baseStock,projects,queue.Completed);
        if(upgradeSpares is {} reviewed)AppendUpgradeSpares(reviewed,lines,deficit,baseStock,queue);
        RetrievalEntry Entry(uint item,int count)=>new(item,retrievalCatalog.Projects[item].Name,count);
        return new(lines.ToArray(),deficit.Select(p=>Entry(p.Key,p.Value)).ToArray(),
            bases.Where(p=>p.Value>deficit.GetValueOrDefault(p.Key))
                .Select(p=>Entry(p.Key,p.Value-deficit.GetValueOrDefault(p.Key))).ToArray(),frames,!retrievalStockComplete,targets);
    }

    private void ReviewOrAdd(WorkshopQueueSave queue,RosterSub[] subs,int add)
    {
        try{
            partReviewError="";
            var before=partReview;
            if(upgradeSpares!=null)ValidateSpareReview(upgradeSpares);
            partReview=MakePartReview(queue,subs);
            if(add==0 || before==null)return;
            if(!partReview.Lines.SequenceEqual(before.Lines) || !partReview.Missing.SequenceEqual(before.Missing) ||
                !partReview.Bases.SequenceEqual(before.Bases) || before.Incomplete!=partReview.Incomplete ||
                before.Targets.Count!=partReview.Targets.Count || before.Targets.Any(x=>partReview.Targets.GetValueOrDefault(x.Key)!=x.Value)){
                partReviewError="The stock or selection changed. Check the updated quantities.";
                return;
            }
            if(add==3){
                if(WorkshopUiBusy || subs.Length==0 || partReview.Targets.Count!=FitTargetCount(subs))return;
                if(upgradeSpares!=null)ProtectWeeklySpares(upgradeSpares);
                foreach(var (key,value) in partReview.Targets)config.VoyageOrders[key]=value;
                VoyageEdited();
                partReview=null;
                return;
            }
            var entries=add==1?partReview.Bases:partReview.Missing;
            if(WorkshopUiBusy || entries.Length==0 && (add!=4 || WorkshopPolicy.Next(queue)==null))return;
            if(add==4)CheckFrameStart(queue,true);
            if(entries.Length>0)AddWorkshopProjects(entries);
            if(upgradeSpares!=null)ProtectWeeklySpares(upgradeSpares);
            if(add==4){
                queue.AutoFrames=true;SaveConfiguration();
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
        try{
            if(partCrafter!=Player.ContentId || partPairing!=config.PairingKey){ImGui.CloseCurrentPopup();return;}
            var view=GetFleetView();
            if(retrievalCatalog==null || view==null || submarineDisplayCache.Busy || submarineDisplayCache.Error.Length>0){
                ImGui.TextWrapped(submarineDisplayCache.Error.Length>0?submarineDisplayCache.Error:"Loading workshop and fleets…");return;
            }
            var all=RosterSubs(view);
            float width=ImGui.GetFontSize()*35;
            ImGui.SetNextItemWidth(width);
            int selected=(int)partPreset;
            if(ImGui.Combo("##upgrade-goal",ref selected,
                $"W+S+U+C+ · BEST + leveling · R{Policy.Start}+\0C+U+Y+C+ · Market Board · R{Policy.MarketRank}\0"+
                $"Fastest OJ · R{Policy.Start} or current rank\0Fastest JORZ · rank cap\0Best gil/day · R{Policy.Start} or current rank\0"+
                $"Leveling · {Policy.Code(workshopLevelParts)} · normal parts · 2+2\0"+
                (customShipParts==null?"":"Selected Ship build · "+Policy.Code(customShipParts)+"\0"))){
                partPreset=(PartGoal)selected;
                extraPartSets=0;partReview=null;partReviewError="";
            }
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
            var visible=all.Where(s=>(s.Label+" "+s.Person+" "+s.Account).Contains(partQuery,StringComparison.OrdinalIgnoreCase)).ToArray();
            if(ImGui.SmallButton("Clear selection")){partTargets.Clear();partReview=null;partReviewError="";}
            if(partPreset!=PartGoal.SelectedShip){
                var minimum=partPreset switch{
                    PartGoal.GilKit=>Policy.Start,
                    PartGoal.MarketKit=>Policy.MarketRank,
                    PartGoal.CapJORZ=>CurrentSubCap(),
                    _=>0};
                ImGui.SameLine();
                if(ImGui.SmallButton(partPreset==PartGoal.Leveling?"Select visible 2+2 levelers":
                    minimum>0?$"Select visible R{minimum}+":"Select visible gil suggestions")){
                    partTargets.Clear();
                    foreach(var s in visible.Where(s=>partPreset==PartGoal.Leveling?
                        SubmarineLevelKits.Training(s.Rotation,s.Boat,CurrentSubCap()):minimum>0?s.Row.Rank>=minimum:s.SelectedOJ||s.Effective==Policy.OJ))
                        partTargets.Add(s.Key);
                    partReview=null;partReviewError="";
                }
            }
            ImGui.BeginChild("upgrade-subs",new Vector2(width,ImGui.GetTextLineHeightWithSpacing()*6),true);
            foreach(var s in visible.OrderByDescending(s=>partTargets.Contains(s.Key))){
                bool include=partTargets.Contains(s.Key);
                var assigned=WorkshopTarget(s.Row.Fc,s.Boat);
                var suffix=assigned==null?"":$" · assigned {Policy.Code(assigned.Parts)} R{assigned.Rank}+"+(assigned.Once?" once":"");
                if(partPreset==PartGoal.Leveling && SubmarineLevelKits.Kept(s.Parts,workshopLevelParts) is {Length:>0} kept)
                    suffix=" · "+kept;
                if(ImGui.Checkbox($"{s.Label} · {s.Person} · {Policy.Code(s.Parts)}{suffix}##{s.Key}",ref include)){
                    if(include)partTargets.Add(s.Key);else partTargets.Remove(s.Key);
                    partReview=null;partReviewError="";
                }
            }
            ImGui.EndChild();
            var subs=all.Where(s=>partTargets.Contains(s.Key)).ToArray();
            var assignedKeys=subs.Where(s=>WorkshopTarget(s.Row.Fc,s.Boat)!=null)
                .Select(s=>X.TargetKey(s.Row.Fc,s.Boat)).ToArray();
            if(partPreset!=PartGoal.Leveling && assignedKeys.Length>0 && ImGui.SmallButton($"Clear assigned builds ({assignedKeys.Length})")){
                foreach(var key in assignedKeys)config.VoyageOrders[key]="Off";
                VoyageEdited();
                partReview=null;
            }
            ImGui.BeginDisabled(WorkshopUiBusy || upgradeSpares?.Work is {IsCompleted:false} || (subs.Length==0 && extraPartSets==0));
            var label=$"Review {partTargets.Count} submarines"+(extraPartSets>0?$" + {extraPartSets} sets":"");
            if(ImGui.Button(label))StartUpgradeReview(queue,view,subs);
            ImGui.EndDisabled();
            ImGui.SameLine();ImGui.TextDisabled("Uses this crafter’s bags, retainers, FC chest and queue.");
            PollUpgradeReview(queue,subs);
            if(partReview!=null && upgradeSpares is {} spareCheck)DrawUpgradeSpares(queue,subs,spareCheck);
            if(partReviewError!="")ImGui.TextWrapped(partReviewError);
            if(partReview is not {} review)return;
            ImGui.BeginChild("upgrade-review",new Vector2(width,ImGui.GetTextLineHeightWithSpacing()*8),true);
            foreach(var line in review.Lines)ImGui.TextWrapped(line);
            if(review.Incomplete)ImGui.TextWrapped("Incomplete retainer records. Refresh them to avoid making extras.");
            foreach(var e in review.Bases)ImGui.TextUnformatted($"Frame base · {e.Quantity} × {e.Name}");
            foreach(var e in review.Missing)ImGui.TextUnformatted($"{e.Quantity} × {e.Name}");
            if(review.Missing.Length==0)ImGui.TextUnformatted("All target parts are fitted, in stock or queued.");
            ImGui.EndChild();
            if(review.Frames>0)ImGui.TextWrapped("Frames use existing tokens first. Both exchange tools protect swap reservations and one bound copy per normal part. Binding is checked live.");
            if(upgradeSpares!=null)ImGui.TextWrapped("Weekly FCs fit the selected kit once, then share it. Other FCs keep assigned builds.");
            ImGui.BeginDisabled(WorkshopUiBusy);
            if(subs.Length>0){
                if(review.Targets.Count!=FitTargetCount(subs))ImGui.TextWrapped(partPreset==PartGoal.Leveling?
                    "Choose 2+2 weekly with part sharing in each FC and finish any pending exchanges.":"Refresh missing workshop registrations to assign builds.");
                else{
                    if(ImGui.Button(partPreset==PartGoal.Leveling?$"Use for 2+2 leveling · FCs {review.Targets.Count}":
                        upgradeSpares!=null?$"Fit on return · share weekly ({subs.Length})":$"Fit on return ({subs.Length})"))ReviewOrAdd(queue,subs,3);
                    if(ImGui.IsItemHovered())ImGui.SetTooltip(partPreset==PartGoal.Leveling?
                        "Apply to both leveling roles in each selected FC. Gil orders and saved refits stay saved. Clear in FC strategies.":
                        upgradeSpares!=null?"The first confirmed installation releases the build for weekly sharing. Only active 2+2 FCs with part sharing use this rule.":
                        "Assign these exact builds even for working subs. Clear assignments to restore the default R77 gil upgrade rule.\nChecks operator bags and eligible FC chest tabs at dispatch. Off subs and extra sets are excluded.");
                    ImGui.SameLine();
                    ImGui.TextDisabled(config.AutoFitSubmarineUpgrades?"Only complete builds · bags + available FC chest":"Auto-fit disabled in Submarines options");
                }
            }
            if(review.Bases.Length>0 && ImGui.Button("Queue missing frame bases first"))ReviewOrAdd(queue,subs,1);
            if(review.Missing.Length>0 && ImGui.Button(upgradeSpares==null?"Queue missing upgrades and review materials":"Queue missing upgrades + spares"))ReviewOrAdd(queue,subs,2);
            if(review.Missing.Length>0 || WorkshopPolicy.Next(queue)!=null){
                if(ImGui.Button(upgradeSpares==null?"Add missing upgrades + run full queue with automatic frames":"Add missing upgrades + spares and run queue with frames"))ReviewOrAdd(queue,subs,4);
                if(ImGui.IsItemHovered())ImGui.SetTooltip("Checks bags, retainers and accessible FC chest tabs. Exchanges consume loose originals. Also runs existing queued projects.");
            }
            ImGui.EndDisabled();
        }finally{ImGui.EndPopup();}
    }
}
