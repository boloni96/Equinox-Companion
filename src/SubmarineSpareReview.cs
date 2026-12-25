using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Colors;
using W=EquinoxCompanion.WeeklySparePlan;
using P=EquinoxCompanion.SubmarineProgression;
using X=EquinoxCompanion.SubmarineExchange;

namespace EquinoxCompanion;

public sealed partial class Plugin
{
    private SpareReview? spareReview;

    private void DrawSpareCheckButton(bool workshop)
    {
        var clicked=workshop?ImGui.Button("Check weekly 2+2 spares…",new Vector2(-1,0)):
            ImGui.SmallButton("Check weekly spares…");
        if(clicked){
            if(spareReview?.Work is not {IsCompleted:false} || spareReview.Owner!=Player.ContentId ||
                spareReview.Pairing!=config.PairingKey)spareReview=new(Player.ContentId,config.PairingKey);
            ImGui.OpenPopup("Weekly spare parts");
        }
        if(!ImGui.BeginPopup("Weekly spare parts"))return;
        try{
            float width=ImGui.GetFontSize()*40;
            ImGui.PushTextWrapPos(ImGui.GetCursorPosX()+width);
            try{
                if(ImGui.SmallButton("Close")){ImGui.CloseCurrentPopup();return;}
                if(spareReview is not {} review || !Player.IsLoaded || review.Owner!=Player.ContentId ||
                    review.Pairing!=config.PairingKey){
                    ImGui.TextWrapped("Log in as the crafter and open a new spare check.");return;
                }
                ImGui.SameLine();
                ImGui.BeginDisabled(review.Work is {IsCompleted:false});
                if(ImGui.SmallButton("Refresh"))review.Refresh=true;
                ImGui.EndDisabled();
                ImGui.SameLine();
                ImGui.TextUnformatted("Weekly 2+2 · All FCs");
                try{DrawSpareReview(review,width);}
                catch(Exception e){review.Notice=e.Message;}
                if(review.Notice.Length>0)ImGui.TextWrapped(review.Notice);
            }finally{ImGui.PopTextWrapPos();}
        }finally{ImGui.EndPopup();}
    }

    private void DrawSpareReview(SpareReview review,float width)
    {
        if(review.Refresh){
            var view=GetFleetView();
            if(view?.Roster==null || submarineDisplayCache.Busy || submarineDisplayCache.Error.Length>0){
                ImGui.TextWrapped(submarineDisplayCache.Error.Length>0?submarineDisplayCache.Error:"Waiting for paired fleet records…");return;
            }
            review.Refresh=false;review.Work=null;review.Notice="";
            var checks=ReadSpareInputs(view,review).Select(PrepareSpareCheck).ToArray();
            review.At=DateTimeOffset.UtcNow;
            review.Work=Task.Run(()=>checks.Select(check=>check()).ToArray());
        }
        if(review.Work is {} work){
            if(!work.IsCompleted){ImGui.TextDisabled("Comparing both shifts…");return;}
            review.Work=null;
            if(!work.IsCompletedSuccessfully){
                _=work.Exception;review.Rows=null;review.Notice="Could not compare the weekly shifts. Refresh fleet records and try again.";return;
            }
            var previous=review.Rows;
            review.Rows=work.Result.OrderByDescending(r=>r.Need.Length!=0).ThenBy(r=>r.Input.Hold.Length!=0)
                .ThenBy(r=>r.Preview).ThenBy(r=>r.Input.Boundary==0?long.MaxValue:r.Input.Boundary)
                .ThenBy(r=>r.Input.Fleet.Company).ToArray();
            foreach(var id in review.Checked.Keys.Where(id=>review.Rows.All(r=>r.Input.Fleet.Id!=id)).ToArray())
                review.Checked.Remove(id);
            foreach(var r in review.Rows){
                string fc=r.Input.Fleet.Id;
                if(previous?.Any(p=>p.Input.Fleet.Id==fc && p.Input.Stamp==r.Input.Stamp)==true)continue;
                review.Checked.Remove(fc);
                if(previous==null && r.Verified && r.Need.Length>0)review.Checked[fc]=r.Input.Stamp;
            }
        }
        if(review.Rows is not {} rows)return;
        ImGui.TextWrapped($"{rows.Length} FCs · {rows.Count(r=>r.Input.Settings.Weekly)} weekly · "+
            $"{rows.Count(r=>r.Verified && r.Need.Length>0)} confirmed short · "+
            $"{rows.Count(r=>!r.Verified && r.Need.Length>0)} estimated short · {rows.Count(r=>r.CheckStock)} stock checks");
        ImGui.TextWrapped("One spare per changed component per FC. A ready pair can share while the rest level.");
        if(ImGui.Checkbox($"Preview all four at R{P.Start}+",ref review.AtRank)){review.Refresh=true;return;}
        if(ImGui.IsItemHovered())ImGui.SetTooltip("Project lower ranks with today's parts and unlocks. FCs without an active pair already show this estimate.");
        if(rows.Any(r=>r.Input.OldTabs!=0) || review.RecentChest){
            if(ImGui.Checkbox("Ignore old FC chest tabs",ref review.RecentChest)){
                review.Refresh=true;return;
            }
            if(ImGui.IsItemHovered())ImGui.SetTooltip("Estimate what you would need without chest records older than 7 days. Reopen the listed tabs in game and refresh for current stock.");
            ImGui.SameLine();
            ImGui.TextDisabled("Checked · "+DisplayTime.Local(review.At));
        }
        ImGui.SetNextItemWidth(width*.57f);
        ImGui.InputTextWithHint("##spareFilter","FC, world, character, account…",ref review.Filter,96);
        ImGui.SameLine();ImGui.Checkbox("Shortages only",ref review.OnlyNeed);
        var visible=rows.Where(r=>(!review.OnlyNeed || r.Need.Length!=0) &&
            r.Input.Fleet.Search.Contains(review.Filter.Trim(),StringComparison.OrdinalIgnoreCase)).ToArray();
        var choices=visible.Where(r=>r.Need.Length>0).Select(r=>r.Candidate).ToArray();
        var addable=W.Unchecked(choices,review.Checked);
        int estimates=addable.Count(c=>!c.Verified);
        ImGui.BeginDisabled(addable.Length==0);
        bool select=ImGui.SmallButton(choices.Length==0?"No shortages shown":addable.Length==0?
            $"All {choices.Length} selected":$"Select shown ({addable.Length})");
        ImGui.EndDisabled();
        if(select){
            foreach(var c in addable)review.Checked[c.Fc]=c.Stamp;
            review.Notice="";
        }
        ImGui.SameLine();
        ImGui.BeginDisabled(review.Checked.Count==0);
        if(ImGui.SmallButton("Clear all")){review.Checked.Clear();review.Notice="";}
        ImGui.EndDisabled();
        ImGui.SameLine();
        ImGui.TextDisabled($"{visible.Length} shown · {choices.Length} selectable"+
            (estimates>0 && !select?$" · includes {estimates} est.":""));
        if(choices.Length==0)ImGui.TextWrapped(visible.Length==0?"No matching FCs. Clear the filters to see all FCs.":
            visible.Any(r=>r.CheckStock)?"Recorded stock covers the swaps. Verify the listed scans before crafting.":
            "Only missing parts can be selected. See the reason beside each FC.");
        ImGui.BeginChild("SpareCompanies",new Vector2(width,ImGui.GetTextLineHeightWithSpacing()*14),true);
        try{
            foreach(var row in visible){
                ImGui.PushID(row.Input.Fleet.Id);
                try{DrawSpareCompany(review,row);}
                finally{ImGui.PopID();}
                ImGui.Separator();
            }
        }finally{ImGui.EndChild();}
        if(review.Refresh)return;
        if(rows.Any(r=>r.CheckStock))
            ImGui.TextWrapped("Check incomplete or older-than-7-day scans in game. Refresh reads the latest saved records.");
        var selection=SelectedSpares(review);
        int hidden=selection.Count(r=>!visible.Contains(r));
        int estimated=selection.Count(r=>!r.Verified);
        if(rows.Any(r=>r.UsesParts) && !WorkshopUiBusy && fleetRun==null && deliveryRun.Length==0 &&
            !StorageOperationsPending() && ImGui.SmallButton("Protect swap parts / refresh reservations")){
            ValidateSpareReview(review);
            ProtectWeeklySpares(review);
            review.Notice="Updated frame protection for covered FCs and selected shortages.";
        }
        if(selection.Length==0){
            if(choices.Length>0)ImGui.TextDisabled("Tick an FC or use Select shown to plan crafting and delivery.");
            return;
        }
        var demand=SubmarineDelivery.Sum(selection.SelectMany(r=>r.Order.Goal));
        ImGui.TextWrapped($"{selection.Length} FCs selected"+(hidden>0?$" · {hidden} hidden":"")+
            (estimated>0?$" · {estimated} unverified":"")+" · "+RoundAmounts(demand));
        if(HasSpareTransfer(review.Owner)){
            ImGui.TextWrapped("Finish your open part exchange or return borrowed parts before using this stock.");return;
        }
        var queue=WorkshopSaved();
        var crafts=SpareCrafts(review,queue);
        ImGui.TextWrapped("After tradable bags and available projects · "+(crafts.Count==0?"covered":
            string.Join(" · ",crafts.Select(p=>$"{p.Value} × {KitPart(p.Key)}"))));
        if(retrievalCatalog==null)LoadRetrievalCatalog();
        bool blocked=WorkshopUiBusy || fleetRun!=null || StorageOperationsPending() || deliveryRun.Length!=0;
        if(blocked)ImGui.TextWrapped("Finish active workshop, fleet, storage or delivery work to add these parts.");
        ImGui.BeginDisabled(blocked || retrievalCatalog==null || crafts.Count==0);
        bool add=ImGui.Button($"Queue {crafts.Values.Sum()} missing spare parts",new Vector2(width,0));
        ImGui.EndDisabled();
        if(add){
            ValidateSpareReview(review);
            var fresh=SpareCrafts(review,queue);
            if(fresh.Count!=crafts.Count || fresh.Any(p=>crafts.GetValueOrDefault(p.Key)!=p.Value))
                throw new InvalidOperationException("Available parts changed. Check the new quantities first.");
            AddWorkshopProjects(fresh.Select(p=>new RetrievalEntry(p.Key,SearchItemName(p.Key),p.Value){Purpose=WorkshopPurpose.WeeklySpare}).ToArray());
            ProtectWeeklySpares(review);
            workshopView=2;workshopMaterialsOwner=Player.ContentId;workshopRetryAt=default;
            workshopArtisanPreview=null;workshopArtisanNotice="";
            review.Notice="Spare projects added. The delivery selection is still available.";
        }
        var outbound=selection.Where(r=>r.Input.Member?.Character.ContentId!=Player.ContentId.ToString()).ToArray();
        bool synced=outbound.All(r=>r.Input.Member?.CanReceive(r.Input.Fleet.Id)==true);
        ImGui.BeginDisabled(blocked || !CanOpenKitDelivery || !synced || outbound.Length==0 || kitDraft!=null || spareDraft!=null);
        bool deliver=ImGui.Button($"Add to Item Delivery · {outbound.Length} operators…",new Vector2(width,0));
        ImGui.EndDisabled();
        if(deliver){
            ValidateSpareReview(review);
            ProtectWeeklySpares(review);
            spareDraft=new(review,outbound,roundCheckEstate);
            deliveryNotice="";OpenItemDelivery();ImGui.CloseCurrentPopup();
        }
        if(!synced)ImGui.TextWrapped("Sync the selected operators or untick those FCs for delivery.");
        else if(outbound.Length<selection.Length)ImGui.TextDisabled("The crafter keeps their own spares.");
        if(kitDraft!=null || spareDraft!=null)ImGui.TextWrapped("Finish the open Item Delivery draft or go back to deliveries first.");
    }

    private void DrawSpareCompany(SpareReview review,SpareResult row)
    {
        var input=row.Input;
        string fc=input.Fleet.Id;
        string title=input.Fleet.Company+" · "+input.Fleet.World;
        if(row.Preview)title+=$" · R{P.Start} preview · {input.Waiting}";
        var op=input.Member;
        if(row.Need.Length!=0){
            bool tick=review.Checked.GetValueOrDefault(fc)==input.Stamp;
            if(ImGui.Checkbox(title+"##spares",ref tick)){
                if(tick)review.Checked[fc]=input.Stamp;else review.Checked.Remove(fc);
            }
            ImGui.TextColored(ImGuiColors.ParsedGold,(row.Verified?"Missing":row.Preview?$"At R{P.Start} · estimate":"Estimate")+" · "+string.Join(" · ",row.Need.Select(KitPart)));
        }else ImGui.TextWrapped(title+" · "+(input.Hold.Length>0?input.Hold:
            row.Current.Blocked || row.Next.Blocked?"Check routes and builds":
            !row.UsesParts?"No swap needed":row.CheckStock?"Verify recorded spares":"Supplied"));
        if(input.Hold.Length!=0 && (op!=null || !review.Picks.ContainsKey(fc)))return;
        if(input.Operators.Length>1 || op==null){
            ImGui.SetNextItemWidth(-1);
            if(ImGui.BeginCombo("##operator",op==null?"Choose operator":op.Label+" · "+op.AccountLabel)){
                foreach(var c in input.Operators)
                    if(ImGui.Selectable(c.Label+" · "+c.AccountLabel+"##"+c.Id,op?.Id==c.Id)){
                        review.Picks[fc]=c.Pick;review.Refresh=true;
                    }
                ImGui.EndCombo();
            }
        }else ImGui.TextWrapped(op.Label+" · "+op.AccountLabel);
        if(input.Hold.Length!=0)return;
        ImGui.TextWrapped(input.Coverage);
        if(row.Preview)
            ImGui.TextWrapped($"R{P.Start} projection · Both shifts are estimates. Check again after leveling.");
        else
            ImGui.TextWrapped("Next shift · "+StrategySwap(input.Settings,input.Boundary-1)+" · Gil "+X.Labels(input.NextMask));
        if(row.CheckStock){
            var bag=row.Current.Bags.Union(row.Next.Bags).ToArray();
            var chest=row.Current.Chest.Union(row.Next.Chest).ToArray();
            if(bag.Length>0)ImGui.TextWrapped("Bags cover · "+SpareNames(bag));
            if(chest.Length>0)ImGui.TextWrapped("FC chest records cover · "+SpareNames(chest));
        }
        if(ImGui.TreeNode("Parts by shift")){
            void Line(string label,W.Summary s){
                var sources=new List<string>();
                if(s.Bags.Length>0)sources.Add("bags · "+SpareNames(s.Bags));
                if(s.Chest.Length>0)sources.Add("FC chest · "+SpareNames(s.Chest));
                if(s.Missing.Length>0)sources.Add("need · "+string.Join(", ",s.Missing.Select(KitPart)));
                if(s.Blocked)sources.Add("verify routes and builds");
                ImGui.TextWrapped(label+" · "+(sources.Count==0?"No spare needed":string.Join(" / ",sources)));
            }
            Line(row.Preview?"Gil "+X.Labels(input.Mask):"On return",row.Current);
            Line(row.Preview?"Gil "+X.Labels(input.NextMask):"Next week",row.Next);
            ImGui.TreePop();
        }
    }
}
