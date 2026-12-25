using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Colors;
using W=EquinoxCompanion.WeeklySparePlan;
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
                .ThenBy(r=>r.Input.Boundary==0?long.MaxValue:r.Input.Boundary).ThenBy(r=>r.Input.Fleet.Company).ToArray();
            foreach(var r in review.Rows){
                string fc=r.Input.Fleet.Id;
                if(previous?.Any(p=>p.Input.Fleet.Id==fc && p.Input.Stamp==r.Input.Stamp)==true)continue;
                review.Checked.Remove(fc);
                if(previous==null && r.Verified && r.Need.Length>0)review.Checked[fc]=r.Input.Stamp;
            }
        }
        if(review.Rows is not {} rows)return;
        ImGui.TextWrapped($"{rows.Length} FCs · {rows.Count(r=>r.Input.Settings.Weekly)} weekly · "+
            $"{rows.Count(r=>r.Verified && r.Need.Length>0)} short · "+
            $"{rows.Count(r=>r.Input.Hold=="" && !r.Verified)} to verify · {DisplayTime.Local(review.At)}");
        ImGui.TextWrapped("Both shifts use today's fitted parts. Each FC reuses one spare per changed component. Live dispatch checks again after upgrades.");
        ImGui.SetNextItemWidth(width*.57f);
        ImGui.InputTextWithHint("##spareFilter","FC, world, character, account…",ref review.Filter,96);
        ImGui.SameLine();ImGui.Checkbox("Shortages only",ref review.OnlyNeed);
        var visible=rows.Where(r=>(!review.OnlyNeed || r.Need.Length!=0) &&
            r.Input.Fleet.Search.Contains(review.Filter.Trim(),StringComparison.OrdinalIgnoreCase)).ToArray();
        if(ImGui.SmallButton("Select verified shown"))
            foreach(var r in visible.Where(r=>r.Verified && r.Need.Length!=0))review.Checked[r.Input.Fleet.Id]=r.Input.Stamp;
        ImGui.SameLine();
        if(ImGui.SmallButton("Clear all"))review.Checked.Clear();
        ImGui.SameLine();
        ImGui.TextDisabled($"{visible.Length} shown");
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
        ImGui.TextWrapped("Incomplete scans, uncertain access and records over 7 days old need review. Tick a row to include its estimated shortage.");
        var selection=SelectedSpares(review);
        int hidden=selection.Count(r=>!visible.Contains(r));
        int estimated=selection.Count(r=>!r.Verified);
        if(selection.Length==0){ImGui.TextDisabled("No spare shortages selected.");return;}
        var demand=SubmarineDelivery.Sum(selection.SelectMany(r=>r.Order.Goal));
        ImGui.TextWrapped($"{selection.Length} FCs selected"+(hidden>0?$" · {hidden} hidden":"")+
            (estimated>0?$" · {estimated} unverified":"")+" · "+RoundAmounts(demand));
        if(HasSpareTransfer(review.Owner)){
            ImGui.TextWrapped("Finish your open part exchange or return borrowed parts before using this stock.");return;
        }
        var queue=WorkshopSaved();
        var crafts=SpareCrafts(review,queue);
        ImGui.TextWrapped("After tradable bags and unfinished projects · "+(crafts.Count==0?"covered":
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
            AddWorkshopProjects(fresh.Select(p=>new RetrievalEntry(p.Key,SearchItemName(p.Key),p.Value)).ToArray());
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
        var op=input.Member;
        if(row.Need.Length!=0){
            bool tick=review.Checked.GetValueOrDefault(fc)==input.Stamp;
            if(ImGui.Checkbox(title+"##spares",ref tick)){
                if(tick)review.Checked[fc]=input.Stamp;else review.Checked.Remove(fc);
            }
            ImGui.TextColored(ImGuiColors.ParsedGold,(row.Verified?"Missing":"Verify")+" · "+string.Join(" · ",row.Need.Select(KitPart)));
        }else ImGui.TextWrapped(title+" · "+(input.Hold.Length>0?input.Hold:
            row.Current.Blocked || row.Next.Blocked?"Check routes and builds":
            row.Current.Bags.Length+row.Current.Chest.Length+row.Next.Bags.Length+row.Next.Chest.Length==0?
                "No swap needed":!row.Verified?"Check stock":"Supplied"));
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
        ImGui.TextWrapped("Next shift · "+StrategySwap(input.Settings,input.Boundary-1)+" · Gil "+X.Labels(15^input.Mask));
        if(ImGui.TreeNode("Parts by shift")){
            void Line(string label,W.Summary s){
                var sources=new List<string>();
                if(s.Bags.Length>0)sources.Add("bags · "+SpareNames(s.Bags));
                if(s.Chest.Length>0)sources.Add("FC chest · "+SpareNames(s.Chest));
                if(s.Missing.Length>0)sources.Add("need · "+string.Join(", ",s.Missing.Select(KitPart)));
                if(s.Blocked)sources.Add("verify routes and builds");
                ImGui.TextWrapped(label+" · "+(sources.Count==0?"No spare needed":string.Join(" / ",sources)));
            }
            Line("On return",row.Current);Line("Next week",row.Next);
            ImGui.TreePop();
        }
    }
}
