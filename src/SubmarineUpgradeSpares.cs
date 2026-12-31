using Dalamud.Bindings.ImGui;
using P=EquinoxCompanion.SubmarineProgression;
using W=EquinoxCompanion.WeeklySparePlan;

namespace EquinoxCompanion;

public sealed partial class Plugin
{
    // The old review used the pre-fit inventory for both fitted sets and
    // swap spares. Resolve aliases only for this operator's own FC. Never
    // delete a saved reserve or offer a reserved component for export.
    private HashSet<uint> ProjectedSpareAliases(string fc,SubmarineDelivery.Contact member,
        DeliveryBagIndex history,W.Pages pages,DateTimeOffset now,ushort[][] fitted,
        WorkshopSpareSelection? receipt=null,ushort[]? demand=null)
    {
        HashSet<uint> ignored=[];
        if(!member.CanReceive(fc) || Handoff(fc) is not {Weekly:true,ShareParts:true} ||
            !SubmarineLevelKits.Automatic(LevelPreference(fc)) || Loans(fc).Count!=0 ||
            config.PendingVoyageExchanges.ContainsKey(fc))return ignored;
        var local=config.LocalVoyageSpares.GetValueOrDefault(fc)??[];
        if(local.Length<2 && receipt is not {Estimate:true,Held.Length:>=2})return ignored;
        var (oldest,known)=history.PartBags(member.Id);
        if(!W.Fresh(oldest,now))return ignored;
        var ids=fleetPartItems.Value;
        ushort Part(uint item)=>ids.GetValueOrDefault(item);
        var tradable=new int[41];
        var bound=new HashSet<ushort>();
        foreach(var stack in known){
            ushort id=Part(stack.ItemId);
            if(id==0)continue;
            if(stack.Bound==false && stack.Tradable==true &&
               stack.Positions?.Any(p=>p.Bound==true || p.Tradable==false)!=true)tradable[id]+=stack.Quantity;
            else if(stack.Bound==true)bound.Add(id);
            else return ignored; // Unknown binding cannot prove an interchangeable spare.
        }
        var rights=DisplayFleetAccess(member.Character);
        if(config.RestockSubmarinesFromChest && W.Fresh(rights.ChestAt,now) && rights.ChestMask is int mask)
            for(int i=0;i<5;i++){
                if((mask&(1<<i))==0)continue;
                var (at,stacks)=pages.Latest($"fc:{fc}:{20000+i}");
                if(!W.Fresh(at,now))continue;
                foreach(var s in stacks??[])if(!s.Hq && s.Bound==true)bound.Add(Part(s.ItemId));
            }
        bool Requested(uint item)=>config.MissingVoyageSpares.GetValueOrDefault(fc)?.Contains(Part(item))==true ||
            config.OutboundVoyageSpares.Values.Any(m=>m.GetValueOrDefault(fc)?.Contains(item)==true) ||
            receipt?.Need.Contains(item)==true;
        var reserved=local.Select(Part).ToArray();
        foreach(var item in local)
            if(W.DuplicateLevelReserve(Part(item),reserved,tradable,bound,fitted,Requested(item),demand))ignored.Add(item);
        if(receipt is {Estimate:true} && receipt.Recipient==member.Id && demand!=null){
            var held=receipt.Held.Select(Part).ToArray();
            foreach(var item in receipt.Held)
                if(!bound.Contains(Part(item)) && !local.Contains(item) &&
                   W.LegacyKitOverlap(Part(item),true,held,demand,tradable,Requested(item)))ignored.Add(item);
        }
        return ignored;
    }

    private bool includeUpgradeSpares=true;
    private SpareReview? upgradeSpares;
    private string upgradeSpareKey="";
    private bool SharedGilFit(string fc)=>(partPreset==PartGoal.Mixed || partPreset==PartGoal.GilKit && includeUpgradeSpares) &&
        Handoff(fc) is {Weekly:true,ShareParts:true};
    private string UpgradeSelection()=>string.Join("|",partPreset,includeUpgradeSpares,extraPartSets,string.Join(",",partTargets.Order()));

    private void StartUpgradeReview(WorkshopQueueSave queue,FleetView view,RosterSub[] subs)
    {
        partReview=null;partReviewError="";upgradeSpares=null;
        try{
            var review=new SpareReview(Player.ContentId,config.PairingKey){AtRank=true,Refresh=false};
            if(partPreset==PartGoal.Mixed){
                BeginMixedKits(review,subs);
                upgradeSpareKey=UpgradeSelection();upgradeSpares=review;return;
            }
            foreach(var group in subs.Where(s=>SharedGilFit(s.Row.Fc) && P.Enabled(s.Boat)).GroupBy(s=>s.Row.Fc))
                review.Refits[group.Key]=group.ToDictionary(s=>s.Key,_=>P.GilKit());
            if(review.Refits.Count==0){ReviewOrAdd(queue,subs,0);return;}
            var checks=ReadSpareInputs(view,review).Select(PrepareSpareCheck).ToArray();
            if(checks.Length!=review.Refits.Count)
                throw new InvalidOperationException("Refresh the selected FC workshop records before reviewing spares.");
            upgradeSpareKey=UpgradeSelection();
            review.Work=Task.Run(()=>checks.Select(check=>check()).ToArray());
            upgradeSpares=review;
        }catch(Exception e){partReviewError=e.Message;}
    }

    private void PollUpgradeReview(WorkshopQueueSave queue,RosterSub[] subs)
    {
        if(upgradeSpares is not {} review)return;
        if(upgradeSpareKey!=UpgradeSelection()){upgradeSpares=null;partReview=null;return;}
        if(review.Kits is {} kits){
            if(!kits.IsCompleted){ImGui.TextDisabled("Comparing normal builds and reusable parts by EXP/day…");return;}
            review.Kits=null;
            try{
                FinishMixedKits(review,subs,kits.GetAwaiter().GetResult());
                var view=GetFleetView()??throw new InvalidOperationException("Waiting for fleet data.");
                var checks=ReadSpareInputs(view,review).Select(PrepareSpareCheck).ToArray();
                if(checks.Length!=review.Refits.Count)throw new InvalidOperationException("Check paired workshop records.");
                review.Work=Task.Run(()=>checks.Select(check=>check()).ToArray());
            }catch(Exception e){partReviewError=e.Message;upgradeSpares=null;return;}
        }
        if(review.Work is not {} work)return;
        if(!work.IsCompleted){ImGui.TextDisabled("Comparing weekly swaps after the selected refits…");return;}
        review.Work=null;
        if(!work.IsCompletedSuccessfully){
            _=work.Exception;upgradeSpares=null;partReviewError="Could not compare the shifts. Refresh the fleet and try again.";return;
        }
        review.Rows=work.Result;
        foreach(var row in review.Rows.Where(r=>r.Complete && r.Input.Verified && r.Need.Length!=0))
            review.Checked[row.Input.Fleet.Id]=row.Input.Stamp;
        ReviewOrAdd(queue,subs,0);
    }

    private static ushort[] BagSpares(SpareResult r)=>r.BagParts;
    private static ushort[] ChestSpares(SpareResult r)=>r.ChestParts;

    // Mounted originals are available only to this FC, after its refit. Never
    // add their item IDs to the crafter's inventory or the frame calculations.
    private void AppendUpgradeSpares(SpareReview review,List<string> lines)
    {
        foreach(var r in review.Rows!){
            var input=r.Input;
            lines.Add($"{input.Fleet.Company} · {input.Fleet.World} · "+(r.Preview?$"R{P.Start} preview":"2+2 after refit"));
            lines.Add(r.Status(true));
            var consumed=W.ReuseForTraining(input.Fits);
            if(consumed.Length>0)lines.Add("Reuse for leveling · "+SpareNames(consumed));
            var released=W.LooseAfterFit(input.Fits);
            if(released.Length>0)lines.Add("Released after fitting · "+string.Join(", ",released.GroupBy(id=>id)
                .Select(g=>$"{g.Count()} × {SearchItemName(WeeklyItem(g.Key))}")));
            if(input.Hold!="")continue;
            if(input.Member!=null)lines.Add(input.Member.Label+" · "+input.Coverage);
            var reuse=r.Reused;
            if(reuse.Length>0)lines.Add("Reuse for swaps · "+SpareNames(reuse));
            if(BagSpares(r) is {Length:>0} bag)lines.Add((r.CheckStock?"Verify bags · ":"In bags · ")+SpareNames(bag));
            if(ChestSpares(r) is {Length:>0} chest)lines.Add((r.CheckStock?"Verify FC chest · ":"In FC chest · ")+SpareNames(chest));
            if(r.Complete && !r.UsesParts && W.SameBuild(input.Ships.Select(s=>s.Parts)))
                lines.Add("Same build · rotate jobs only · EXP/day stays active · 0 spares");
            if(r.Need.Length!=0)lines.Add((review.Checked.ContainsKey(input.Fleet.Id)?"Include":"Excluded estimate")+" · "+
                string.Join(", ",r.Need.Select(KitPart)));
        }
    }

    private static string UpgradeCount(PartReview review,string label)=>
        $"{label} · {review.Bases.Sum(e=>e.Quantity)} frame originals + {review.Missing.Sum(e=>e.Quantity)} upgrades + {review.Spares.Sum(e=>e.Quantity)} spares";

    private WorkshopUpgradeBatch UpgradeReceipt(PartReview review)
    {
        var fits=review.Fits;
        var checks=upgradeSpares;
        var companies=(checks?.Rows??[]).Select(r=>new WorkshopSpareSelection(r.Input.Fleet.Id,r.Input.Fleet.Company,
            r.Input.Member?.Label??"",r.Need,checks!.Checked.GetValueOrDefault(r.Input.Fleet.Id)==r.Input.Stamp,!r.Verified){
                Recipient=r.Input.Member?.Id??"",
                Held=BagSpares(r).Union(ChestSpares(r)).Select(WeeklyItem).ToArray()
            }).ToArray();
        return new(DateTimeOffset.UtcNow,fits,companies,review.Bases,review.Missing,review.Spares);
    }

    private Dictionary<uint,int> UpgradeOriginals(WorkshopQueueSave queue,List<uint> desired,Dictionary<uint,int> stock,
        Dictionary<uint,int> deficit,Dictionary<uint,int> spares,List<string> lines,out int frames)
    {
        frames=0;
        var bases=new Dictionary<uint,int>();
        var plan=WorkshopPartPlan.Read(queue,WeeklyItem);
        var recipes=WorkshopFrameRecipes();
        var requests=upgradeSpares==null?Array.Empty<SpareResult>():SelectedSpares(upgradeSpares);
        var required=requests.SelectMany(r=>r.Need).GroupBy(id=>id).ToDictionary(g=>g.Key,g=>g.Count());
        var local=FrameCompany().ToString();
        var held=FrameSpareReserve(local,queue.Character);
        var prior=config.OutboundVoyageSpares.GetValueOrDefault(queue.Character);
        var selected=requests.Select(r=>r.Input.Fleet.Id).ToHashSet();
        var here=upgradeSpares?.Rows?.FirstOrDefault(r=>r.Input.Fleet.Id==local);
        if(here!=null){
            held.Local.UnionWith(BagSpares(here).Union(ChestSpares(here)).Select(WeeklyItem));
            // A selected shortage is already in the demand below.
            if(selected.Contains(local))held.Local.ExceptWith(here.Need);
        }
        var modified=desired.Where(id=>submarineArt.Value.Parts.Any(p=>p.Item==id && p.Id>20)).Distinct().ToArray();
        if(modified.Any(id=>!recipes.ContainsKey(id)) || required.Keys.Any(id=>!recipes.Values.Any(r=>r.Normal==id)))
            throw new InvalidOperationException("Check the workshop frame recipes before preparing these parts.");
        foreach(var recipe in recipes.Values){
            uint item=recipe.Normal;
            int need=required.GetValueOrDefault(item);
            bool upgrade=modified.Contains(recipe.Modified);
            if(!upgrade && need==0)continue;
            int available=stock.GetValueOrDefault(item);
            int bound=RetrievalHeld(item,RetrievalQuality.Any,3)>0?1:0;
            int other=prior?.Count(p=>!selected.Contains(p.Key) && p.Value.Contains(item))??0;
            int normalFits=Math.Max(0,desired.Count(id=>id==item)-deficit.GetValueOrDefault(item)-
                plan.Count(item,WorkshopPurpose.Upgrade));
            int protect=(held.Local.Contains(item) && bound==0?1:0)+normalFits;
            int loose=Math.Max(0,available-bound);
            int tradable=roundStock?.GetValueOrDefault(new(item,false))??0;
            var budget=W.AllocateParts(plan,recipe,deficit.GetValueOrDefault(recipe.Modified),
                stock.GetValueOrDefault(recipe.Frame),loose,tradable,protect,other,need);
            // A spare-only review must not pull unrelated frame projects into the selection.
            if(upgrade && budget.Frames>0){
                frames+=budget.Frames;
                lines.Add($"Frames · {budget.Frames} × {SearchItemName(item)} needed for pending and new upgrades · {budget.Bases} to craft");
                if(budget.Bases>0)bases[item]=budget.Bases;
            }
            if(need==0)continue;
            if(budget.Spares>0)spares[item]=budget.Spares;
            lines.Add($"{KitPart(item)} · {need} swap spares · {budget.Spares} to craft");
        }
        return bases;
    }

    private void DrawUpgradeSpares(WorkshopQueueSave queue,RosterSub[] subs,SpareReview review)
    {
        var rows=review.Rows!;
        int stockChecks=rows.Count(r=>r.CheckStock),unresolved=rows.Count(r=>!r.Complete);
        if(stockChecks+unresolved>0)
            ImGui.TextWrapped($"Swap spares · {stockChecks} FCs need stock checks · {unresolved} unresolved. See each FC in the review before crafting.");
        var estimates=rows.Where(r=>!r.Verified && r.Need.Length>0).ToArray();
        if(estimates.Length>0){
            int omitted=estimates.Count(r=>!review.Checked.ContainsKey(r.Input.Fleet.Id));
            ImGui.TextWrapped($"{estimates.Length} estimated FCs · {omitted} excluded. Verify incomplete stock before crafting.");
            if(ImGui.SmallButton(omitted>0?"Include all estimates":"Exclude all estimates")){
                foreach(var r in estimates){
                    if(omitted>0)review.Checked[r.Input.Fleet.Id]=r.Input.Stamp;
                    else review.Checked.Remove(r.Input.Fleet.Id);
                }
                ReviewOrAdd(queue,subs,0);
            }
        }
        foreach(var row in estimates){
            bool selected=review.Checked.ContainsKey(row.Input.Fleet.Id);
            if(ImGui.Checkbox($"Include estimated spares · {row.Input.Fleet.Company} · {row.Input.Fleet.World}##{row.Input.Fleet.Id}",ref selected)){
                if(selected)review.Checked[row.Input.Fleet.Id]=row.Input.Stamp;
                else review.Checked.Remove(row.Input.Fleet.Id);
                ReviewOrAdd(queue,subs,0);
            }
        }
        bool busy=WorkshopUiBusy || fleetRun!=null || StorageOperationsPending() || deliveryRun.Length!=0;
        var outbound=SelectedSpares(review).Where(r=>r.Input.Member?.Character.ContentId!=Player.ContentId.ToString()).ToArray();
        bool synced=outbound.All(r=>r.Input.Member?.CanReceive(r.Input.Fleet.Id)==true);
        ImGui.BeginDisabled(busy);
        bool save=ImGui.SmallButton("Protect swap parts");
        ImGui.EndDisabled();
        bool deliver=false;
        if(outbound.Length>0){
            ImGui.SameLine();
            ImGui.BeginDisabled(busy || !synced || !CanOpenKitDelivery || kitDraft!=null || spareDraft!=null);
            deliver=ImGui.SmallButton($"Add spares to Item Delivery · {outbound.Length} FCs…");
            ImGui.EndDisabled();
            if(!synced)ImGui.TextDisabled("Sync the recipient before delivery.");
        }
        if(!save && !deliver)return;
        try{
            ValidateSpareReview(review);
            ProtectWeeklySpares(review);
            partReviewError="Swap parts protected from both frame exchange options.";
            if(deliver){
                spareDraft=new(review,outbound,roundCheckEstate);
                deliveryNotice="";OpenItemDelivery();ImGui.CloseCurrentPopup();
            }
        }catch(Exception e){partReview=null;partReviewError=e.Message;}
    }
}
