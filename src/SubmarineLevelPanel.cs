using Dalamud.Bindings.ImGui;
using Lumina.Excel.Sheets;
using L=EquinoxCompanion.SubmarineLevelKits;
using P=EquinoxCompanion.SubmarineProgression;

namespace EquinoxCompanion;

public sealed partial class Plugin
{
    private string normalSource="",normalQuery="",normalError="";
    private Task<L.Pick[]>? normalSearch;
    private IEnumerator<L.Trial>? normalCapture;
    private readonly List<L.Trial> normalTrials=[];
    private ushort[] workshopLevelParts=L.Balanced();

    private bool PrioritizeGil(string fc)=>!config.BalancedWeeklyRefits.Contains(fc);

    private void SetGilPriority(string fc,bool enabled)
    {
        if(enabled)config.BalancedWeeklyRefits.Remove(fc);
        else config.BalancedWeeklyRefits.Add(fc);
        foreach(var key in weeklyReturns.Keys.Where(k=>k.Fc==fc).ToArray())weeklyReturns.Remove(key);
        weeklyPartNotes.Remove(fc);
        config.MissingVoyageSpares.Remove(fc);
        if(rankPreview.Company==fc){rankPreview.Stamp="";rankPreview.Check=0;}
    }

    private void DrawGilPriority(string fc)
    {
        bool busy=fleetRun?.Fc==fc || config.PendingVoyageExchanges.ContainsKey(fc) || Loans(fc).Count!=0;
        bool priority=PrioritizeGil(fc);
        ImGui.BeginDisabled(busy);
        if(ImGui.Checkbox("Prioritize gil/day",ref priority)){
            SetGilPriority(fc,priority);
            SaveConfiguration();
        }
        ImGui.EndDisabled();
        if(ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))ImGui.SetTooltip(
            "On · Reserve the best available builds for gil duty first. Level with the remaining parts.\n"+
            "Wait for a partner when a swap improves gil/day.\n"+
            "Off · Balance gil/day and EXP/day across each pair.\n"+
            "Saved for this FC on this client."+(busy?"\nFinish the fleet visit, swap or loan before changing priority.":""));
    }

    private string LevelKitStatus(ushort[] set,ushort[] fitted)
    {
        if(L.Automatic(set))return "Auto · EXP/day · "+P.Code(fitted);
        if(set.Length==0)return "Level · keep "+P.Code(fitted);
        if(set.SequenceEqual(fitted))return "Level · "+P.Code(set)+" fitted";
        return "Level · "+P.Code(set)+(config.AutoFitSubmarineUpgrades?" on return":" · auto-fit off");
    }

    private void SetLevelKit(string fc,ushort[]? set)
    {
        if(!P.HasCompany(fc) || Handoff(fc) is not {Weekly:true,ShareParts:true} ||
            config.PendingVoyageExchanges.ContainsKey(fc))return;
        string value=L.Encode(set);
        if(value==LevelSetting(fc))return;
        config.VoyageOrders[L.Key(fc)]=value;
        weeklyPartNotes.Remove(fc);
        VoyageEdited();
    }

    // Read Lumina and the normal voyage leg calculator only on the framework
    // thread. Copy one map/speed matrix per frame, then solve on plain arrays.
    private IEnumerable<L.Trial> NormalTrials(RosterSub sub)
    {
        var rank=DataManager.GetExcelSheet<SubmarineRank>().GetRow((uint)sub.Row.Rank);
        var sheet=DataManager.GetExcelSheet<SubmarinePart>();
        var slots=Enumerable.Range(0,4).Select(slot=>Enumerable.Range(0,5)
            .Select(type=>sheet.GetRow((uint)(4*type+(slot+2)%4+1)))
            .Select(p=>new L.Part((ushort)p.RowId,p.Rank,p.Components,p.Speed,p.Range,p.RepairMaterials)).ToArray()).ToArray();
        var candidates=L.Candidates(sub.Row.Rank,rank.Capacity,rank.SpeedBonus,rank.RangeBonus,slots,sub.Parts);
        var sectors=DataManager.GetExcelSheet<SubmarineExploration>();
        var maps=sectors.Where(r=>!r.StartingPoint && r.RowId is >0 and <=255 && r.RankReq<=sub.Row.Rank &&
            sub.Sectors.Contains((int)r.RowId)).GroupBy(r=>r.Map.RowId);
        foreach(var map in maps){
            var port=sectors.First(r=>r.StartingPoint && r.Map.RowId==map.Key);
            var rows=map.Prepend(port).ToArray();
            var stops=rows.Select(r=>(Id:r.RowId,XP:(long)r.ExpReward,Fuel:(int)r.CeruleumTankReq)).ToArray();
            foreach(var candidate in candidates){
                int speed=candidate.Speed;
                var legs=new (int Seconds,int Range)[rows.Length,rows.Length];
                for(int i=0;i<rows.Length;i++)for(int j=1;j<rows.Length;j++){
                    if(i==j)continue;
                    var leg=FleetLeg(rows[i],rows[j],speed);
                    legs[i,j]=(leg.Seconds+(int)(rows[j].SurveyDurationmin*4200.0/speed),leg.Distance);
                }
                yield return new(candidate,stops,legs);
            }
        }
    }

    private void ReviewLevelParts(RosterSub[] crew,ushort[] set)
    {
        StartPartReview();
        partPreset=PartGoal.Leveling;
        workshopLevelParts=set.ToArray();
        foreach(var sub in crew.Where(s=>L.Training(s.Rotation,s.Boat,CurrentSubCap())))partTargets.Add(sub.Key);
        partQuery=crew.FirstOrDefault()?.Row.Company??"";
        focusPartWorkshop=showPartWorkshop=true;
        ImGui.CloseCurrentPopup();
        OpenRetriever();
    }

    private void DrawLevelKits(string fc,RosterSub[] crew)
    {
        ImGui.PushID("normal-upgrades");
        ImGui.BeginDisabled(config.PendingVoyageExchanges.ContainsKey(fc));
        try{
            ushort[]? set=LevelPreference(fc);
            string label=set==null?"Off · original swaps":L.Automatic(set)?"Automatic · Best by job":set.Length==0?"Keep leveling sets":P.Code(set)+" · normal";
            ImGui.SetNextItemWidth(ImGui.GetFontSize()*15);
            if(ImGui.BeginCombo("2+2 leveling parts",label)){
                if(ImGui.Selectable("Automatic · Best by job",L.Automatic(set)))SetLevelKit(fc,L.ByJob());
                if(ImGui.Selectable("Off · original swaps",set==null))SetLevelKit(fc,null);
                if(ImGui.Selectable("Keep leveling sets",set?.Length==0))SetLevelKit(fc,[]);
                if(ImGui.Selectable("CSUU · reuse SSSU stern and bridge",set?.SequenceEqual(L.ReuseBridge())==true))SetLevelKit(fc,L.ReuseBridge());
                if(ImGui.Selectable("CSUW · balanced",set?.SequenceEqual(L.Balanced())==true))SetLevelKit(fc,L.Balanced());
                ImGui.EndCombo();
            }
            if(ImGui.IsItemHovered())ImGui.SetTooltip("Keep moves the leveling set with its job, including modified parts reused from a workshop refit. A chosen kit also checks bags and eligible FC chest tabs. Gil orders and saved refits stay saved. Capped subs leave the leveling pair.");
            if(L.Automatic(set)){
                DrawGilPriority(fc);
                DrawJobComparison(fc,crew);
            }
            else if(set!=null){
                ImGui.TextWrapped(set.Length==0?"Keep equipped parts while leveling. On a shift, trade leveling and gil sets using temporary spares.":
                    P.Code(set)+" follows the leveling jobs. "+(config.AutoFitSubmarineUpgrades?
                    "Checks complete sets in bags"+(config.RestockSubmarinesFromChest?" and the FC chest.":"."):
                    "Enable auto-fit for loose parts."));
            }
            if(!ImGui.TreeNode("Leveling upgrades · normal parts"))return;
            try{
                var options=crew.Where(s=>s.Row.Rank>=P.Start && s.Row.Rank<CurrentSubCap() && P.Enabled(s.Boat))
                    .OrderByDescending(s=>L.Training(s.Rotation,s.Boat,CurrentSubCap())).ThenBy(s=>s.Row.Rank).ToArray();
                var review=set is {Length:4}?set:crew.Any(s=>L.IsStarter(s.Parts))?L.ReuseBridge():L.Balanced();
                if(ImGui.SmallButton("Review "+P.Code(review)+" in FC workshop"))ReviewLevelParts(crew,review);
                if(options.Length==0){ImGui.TextWrapped("Choose an enabled R77+ sub below the rank cap to compare EXP.");return;}
                var source=options.FirstOrDefault(s=>s.Key==normalSource)??options[0];
                ImGui.SetNextItemWidth(ImGui.GetFontSize()*15);
                if(ImGui.BeginCombo("Rank and sectors",source.Row.Name+" · R"+source.Row.Rank)){
                    foreach(var entry in options)if(ImGui.Selectable(entry.Row.Name+" · R"+entry.Row.Rank,entry==source)){
                        normalSource=entry.Key;source=entry;
                    }
                    ImGui.EndCombo();
                }
                if(source.Sectors.Count==0){ImGui.TextWrapped("Open the voyage panel to refresh available sectors.");return;}
                var key=source.Key+"/"+source.Boat.Registration+"/"+source.Row.Rank+"/"+P.Code(source.Parts)+"/"+string.Join(",",source.Sectors.Order());
                if(key!=normalQuery && normalCapture!=null){normalCapture.Dispose();normalCapture=null;normalTrials.Clear();}
                var busy=normalSearch is {IsCompleted:false} || normalCapture!=null;
                ImGui.BeginDisabled(busy);
                if(ImGui.SmallButton(busy?"Comparing normal builds…":"Find best normal EXP/day")){
                    normalQuery=key;normalError="";normalTrials.Clear();normalSearch=null;
                    normalCapture=NormalTrials(source).GetEnumerator();
                }
                ImGui.EndDisabled();
                if(normalQuery!=key)return;
                if(normalCapture!=null){
                    try{
                        if(normalCapture.MoveNext())normalTrials.Add(normalCapture.Current);
                        else{
                            normalCapture.Dispose();normalCapture=null;
                            var trials=normalTrials.ToArray();normalTrials.Clear();
                            normalSearch=Task.Run(()=>L.Compare(trials));
                        }
                    }catch(Exception e){
                        normalCapture?.Dispose();normalCapture=null;normalTrials.Clear();
                        normalError="Could not read voyage data · "+e.Message;
                    }
                }
                if(normalError.Length!=0)ImGui.TextWrapped(normalError);
                if(normalSearch is {IsFaulted:true}){_=normalSearch.Exception;ImGui.TextWrapped("EXP comparison failed. Refresh the voyage panel.");}
                if(normalSearch is not {IsCompletedSuccessfully:true})return;
                if(normalSearch.Result.FirstOrDefault() is not {} best){ImGui.TextWrapped("No reachable voyage with the recorded sectors.");return;}
                var kit=best.Build.Parts;
                ImGui.TextWrapped($"{P.Code(kit)} · {best.Daily:N0} base XP/day · {best.Seconds/3600}h {best.Seconds/60%60:00}m · Speed {best.Build.Speed} · Range {best.Build.Range}");
                ImGui.TextWrapped(string.Join(" → ",best.Route.Select(id=>Sector(id).Location.ToString())));
                foreach(var other in normalSearch.Result.Where(p=>p!=best && (p.Build.Changes==0 || p.Build.Parts is [15,4,5,6] or [15,4,5,10]))){
                    var fitSummary=other.Build.Changes==0?"equipped":other.Build.Changes+(other.Build.Changes==1?" change":" changes");
                    ImGui.TextWrapped($"{P.Code(other.Build.Parts)} · {other.Daily:N0} XP/day · {other.Daily/best.Daily:P1} of best · {fitSummary}");
                }
                ImGui.TextWrapped("Up to five recorded stops. Unlocks and fuel can change the actual route. Selecting this set keeps it until you change it.");
                if(ImGui.SmallButton("Use "+P.Code(kit)+" for both levelers"))SetLevelKit(fc,kit);
                ImGui.SameLine();
                if(ImGui.SmallButton("Review parts"))ReviewLevelParts(crew,kit);
            }finally{ImGui.TreePop();}
        }finally{ImGui.EndDisabled();ImGui.PopID();}
    }
}
