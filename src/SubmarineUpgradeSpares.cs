using Dalamud.Bindings.ImGui;
using P=EquinoxCompanion.SubmarineProgression;
using W=EquinoxCompanion.WeeklySparePlan;

namespace EquinoxCompanion;

public sealed partial class Plugin
{
    private bool includeUpgradeSpares=true;
    private SpareReview? upgradeSpares;
    private string upgradeSpareKey="";
    private bool SharedGilFit(string fc)=>partPreset==PartGoal.GilKit && includeUpgradeSpares &&
        Handoff(fc) is {Weekly:true,ShareParts:true};
    private string UpgradeSelection()=>string.Join("|",partPreset,includeUpgradeSpares,extraPartSets,string.Join(",",partTargets.Order()));

    private void StartUpgradeReview(WorkshopQueueSave queue,FleetView view,RosterSub[] subs)
    {
        partReview=null;partReviewError="";upgradeSpares=null;
        try{
            var review=new SpareReview(Player.ContentId,config.PairingKey){AtRank=true,Refresh=false};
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
        if(review.Work is not {} work)return;
        if(!work.IsCompleted){ImGui.TextDisabled("Comparing weekly swaps after the selected refits…");return;}
        review.Work=null;
        if(!work.IsCompletedSuccessfully){
            _=work.Exception;upgradeSpares=null;partReviewError="Could not compare the shifts. Refresh the fleet and try again.";return;
        }
        review.Rows=work.Result;
        foreach(var row in review.Rows.Where(r=>r.Verified && r.Need.Length!=0))
            review.Checked[row.Input.Fleet.Id]=row.Input.Stamp;
        ReviewOrAdd(queue,subs,0);
    }

    private static ushort[] BagSpares(SpareResult r)=>r.Current.Bags.Union(r.Next.Bags).Except(r.Input.Returned).ToArray();
    private static ushort[] ChestSpares(SpareResult r)=>r.Current.Chest.Union(r.Next.Chest).ToArray();

    // Mounted originals are available only to this FC, after its refit. Never
    // add their item IDs to the crafter's inventory or the frame calculations.
    private void AppendUpgradeSpares(SpareReview review,List<string> lines,Dictionary<uint,int> deficit,
        Dictionary<uint,int> spendable,WorkshopQueueSave queue)
    {
        foreach(var r in review.Rows!){
            var input=r.Input;
            lines.Add($"{input.Fleet.Company} · {input.Fleet.World} · "+(r.Preview?$"R{P.Start} preview":"2+2 after refit"));
            if(input.Returned.Length>0)lines.Add("Available after fitting · "+SpareNames(input.Returned));
            if(input.Hold!=""){lines.Add(input.Hold);continue;}
            if(input.Member!=null)lines.Add(input.Member.Label+" · "+input.Coverage);
            var reuse=r.Current.Bags.Union(r.Next.Bags).Intersect(input.Returned).ToArray();
            if(reuse.Length>0)lines.Add("Reuse for swaps · "+SpareNames(reuse));
            if(BagSpares(r) is {Length:>0} bag)lines.Add("In bags · "+SpareNames(bag));
            if(ChestSpares(r) is {Length:>0} chest)lines.Add("In FC chest · "+SpareNames(chest));
            if(r.Current.Blocked || r.Next.Blocked)lines.Add("Check routes and builds before sharing.");
            else if(!r.UsesParts)lines.Add("No temporary parts needed for these shifts.");
            if(r.Need.Length!=0)lines.Add((review.Checked.ContainsKey(input.Fleet.Id)?"Include":"Excluded estimate")+" · "+
                string.Join(", ",r.Need.Select(KitPart)));
        }
        var pending=queue.Items.SelectMany(i=>Enumerable.Repeat(i.ItemId,i.Quantity)).Skip(queue.Completed)
            .GroupBy(id=>id).ToDictionary(g=>g.Key,g=>g.Count());
        var recipes=WorkshopFrameRecipes();
        var local=SpareReserve(review,roundLiveRecipient);
        foreach(var g in SelectedSpares(review).SelectMany(r=>r.Need).GroupBy(id=>id)){
            uint item=g.Key;
            var recipe=recipes.Values.FirstOrDefault(r=>r.Normal==item)??
                throw new InvalidOperationException("Verify the frame recipe for "+KitPart(item)+".");
            int frames=Math.Max(0,deficit.GetValueOrDefault(recipe.Modified)+pending.GetValueOrDefault(recipe.Modified)-
                spendable.GetValueOrDefault(recipe.Frame));
            int keep=local.Any(d=>d.ItemId==item)?1:0;
            int bags=Math.Max(0,(roundStock?.GetValueOrDefault(new(item,false))??0)-keep);
            int free=Math.Max(0,spendable.GetValueOrDefault(item)-keep);
            var (spares,bases)=W.ForUpgrade(g.Count(),bags,pending.GetValueOrDefault(item),free,frames);
            if(spares>0)deficit[item]=spares+bases;
            lines.Add($"{KitPart(item)} · {g.Count()} swap spares · {spares} to craft"+
                (spares>0 && bases>0?$" + {bases} for frames":""));
        }
    }

    private void DrawUpgradeSpares(WorkshopQueueSave queue,RosterSub[] subs,SpareReview review)
    {
        foreach(var row in review.Rows!.Where(r=>!r.Verified && r.Need.Length>0)){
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
