using Dalamud.Bindings.ImGui;
using FFXIVClientStructs.FFXIV.Client.Game;
using Lumina.Excel.Sheets;
using A=EquinoxCompanion.SubmarineJobOptimizer;
using B=EquinoxCompanion.SubmarineBuildSearch;
using L=EquinoxCompanion.SubmarineLevelKits;
using P=EquinoxCompanion.SubmarineProgression;
using V=EquinoxCompanion.SubmarineVoyagePolicy;
using X=EquinoxCompanion.SubmarineExchange;

namespace EquinoxCompanion;

public sealed partial class Plugin
{
    private (B.Part[] Parts,A.Route[] Routes) JobDefinitions()
    {
        LoadFleetLoot();
        var parts=DataManager.GetExcelSheet<SubmarinePart>();
        var defs=new B.Part[41];
        for(ushort id=1;id<=40;id++){
            var p=parts.GetRow(id);
            defs[id]=new(id,p.Rank,p.Components,p.Speed,p.Range,p.Surveillance,p.Retrieval,p.Favor,p.RepairMaterials);
        }
        var voyages=new List<A.Route>();
        foreach(var pay in P.Routes){
            var points=PopularVoyagePlans["Fight Club · "+pay.Route];
            var stops=fleetLoot!.Where(s=>points.Contains(s.Sector)&&s.Breakpoints.Length==5).ToArray();
            if(stops.Length!=points.Length)continue;
            var limits=Enumerable.Range(0,5).Select(i=>stops.Max(s=>s.Breakpoints[i])).ToArray();
            voyages.Add(new(pay,points.ToArray(),limits));
        }
        return (defs,voyages.ToArray());
    }

    // Capture the same gates, sector graph and rank bonuses as the dispatch planner.
    // Only immutable numbers are sent to the background comparison.
    private A.Request[] JobRequests(string fc,ShiftSub[] ships,P.Choice choice,P.Shift target,
        HashSet<int> open,byte milestone,A.Stock stock,int sharedFits=0)
    {
        var (defs,voyages)=JobDefinitions();
        var ranks=DataManager.GetExcelSheet<SubmarineRank>();
        var subs=ships.Select(s=>{
            var rank=ranks.GetRow((uint)s.Boat.Rank);
            var level=new B.Level(s.Boat.Rank,rank.Capacity,rank.SpeedBonus,rank.RangeBonus,
                rank.SurveillanceBonus,rank.RetrievalBonus,rank.FavorBonus);
            return new A.Vessel(s.Boat.Slot,level,s.Parts.ToArray(),
                (sharedFits&(1<<s.Boat.Slot))==0 && WorkshopTarget(fc,s.Boat) is {} t && t.Rank<=s.Boat.Rank);
        }).ToArray();
        var enabled=subs.Where((_,i)=>P.Enabled(ships[i].Boat)).ToArray();
        int leader=subs.Where(s=>(target.Mask&(1<<s.Slot))==0)
            .OrderByDescending(s=>s.Rank.Rank).ThenBy(s=>s.Slot).FirstOrDefault()?.Slot??-1;
        var requests=new List<A.Request>();
        bool Unlocked(byte id)=>open.Contains(id);
        foreach(var (g,l) in target.Pairs){
            var solo=target.SoloOrders?.GetValueOrDefault(g);
            var farmer=subs.First(s=>s.Slot==g);
            var leveler=subs.First(s=>s.Slot==l);
            bool seek=solo!=null?solo=="Level up + unlock":choice.OneUnlocker?l==leader:
                ships.First(s=>s.Boat.Slot==l).Boat.Mode=="Level up + unlock";
            uint rank=(uint)leveler.Rank.Rank;
            int slotStop=seek?V.SlotProgressStop(milestone,rank,Unlocked,id=>Sector(id).RankReq):0;
            var sites=new List<A.Site>();
            foreach(var s in DataManager.GetExcelSheet<SubmarineExploration>()){
                if(!s.StartingPoint && (s.RowId is 0 or >255 || !open.Contains((int)s.RowId) || s.ExpReward<=0))continue;
                int priority=0;
                if(seek && !s.StartingPoint){
                    var children=V.CurrentUnlockTargets(s.RowId,rank,Unlocked,id=>Sector(id).RankReq).ToArray();
                    priority=s.RowId==slotStop?3:children.Any(id=>Sector(id).Map.RowId!=s.Map.RowId)?2:children.Length>0?1:0;
                }
                sites.Add(new(s.RowId,s.Map.RowId,new(s.X,s.Y,s.Z),s.SurveyDistance,s.SurveyDurationmin,
                    s.RankReq,s.StartingPoint?0:s.ExpReward,priority));
            }
            requests.Add(new(new(defs,sites.ToArray(),voyages),farmer,leveler,stock,
                solo==null || P.Leveling(solo)?choice.BestGil:solo==P.Best,seek){
                SoloOrder=solo,Fleet=enabled,GilPriority=PrioritizeGil(fc)?target.Mask:0,GilPairs=target.Pairs,
                ProtectStarterKits=PrioritizeGil(fc)});
        }
        return requests.ToArray();
    }

    private static string JobSummary(A.Score before,A.Score after,bool gil)
    {
        var rate=after.Daily.ToString("N0")+(gil?" gil/day":" EXP/day");
        var when=after.Seconds>0?$" · {after.Seconds/3600}h {after.Seconds/60%60:00}m":"";
        var gain=before.Daily>0 && after.Daily!=before.Daily?$" ({(after.Daily/before.Daily-1)*100:+0.0;-0.0}%)":
            before.Daily==0 && after.Daily>0?" (ready)":"";
        var code=P.Code(after.Parts);
        if(!after.Parts.SequenceEqual(before.Parts))code=P.Code(before.Parts)+" → "+code;
        return code+" · "+(after.Daily==0?"no route":(gil?after.Route+" · ":"")+rate+gain+when);
    }

    private string jobPreviewKey="";
    private Task<A.Result[]>? jobPreview;
    private A.Request[] JobPreviewRequests(string fc,ShiftSub[] ships,P.Choice settings,long now,HashSet<int> sectors)
    {
        var spares=new int[41];
        for(int i=1;i<=4;i++)spares[i]=1;
        var stock=new A.Stock(spares,new int[41],0,false);
        var fleet=ships.Select(s=>s.Boat).ToArray();
        return new[]{now,now+P.Week}.Select(time=>P.PartShift(fleet,settings,CurrentSubCap(),time))
            .OfType<P.Shift>().SelectMany(shift=>JobRequests(fc,ships,settings,shift,sectors,0,stock)).ToArray();
    }
    private void DrawJobComparison(string fc,RosterSub[] crew)
    {
        ImGui.TextWrapped(!config.AutoFitSubmarineUpgrades?"Equipped parts only · auto-fit off":
            config.RestockSubmarinesFromChest?"Equipped parts, bags and accessible FC chest tabs":"Equipped parts and bags");
        if(ImGui.IsItemHovered())ImGui.SetTooltip(
            "Automatic compares normal and modified parts for both jobs.\n"+
            "On return, compare EXP/day and gil/day (R77+). Keep the unlock path.\n"+
            (PrioritizeGil(fc)?"Reserve upgrades for gil duty first. An EXP boat can give up speed for a better gil route.\n":
                "For a working pair, require a 1% combined gain without slowing either job.\n")+
            (config.AutoFitSubmarineUpgrades?
                "Keep a compatible spare. Return borrowed parts to their original FC tab.":
                "Enable Fit completed upgrades before departure to use loose parts."));
        if(crew.Length!=4 || crew.FirstOrDefault()?.Rotation is not {Active:true,Work:not null} plan ||
            crew.Any(s=>!X.Valid(s.Parts))){
            ImGui.TextWrapped("Fitted parts only · see Next refit for loose parts.");
            return;
        }
        var ships=crew.Select(s=>new ShiftSub(s.Row.Name,s.Boat,s.Parts,s.Row.Return)).ToArray();
        var sectors=crew[0].Sectors.ToHashSet();
        long now=DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        var fleet=ships.Select(s=>s.Boat).ToArray();
        var current=P.PartShift(fleet,plan.Settings,CurrentSubCap(),now);
        var next=P.PartShift(fleet,plan.Settings,CurrentSubCap(),now+P.Week);
        if(current==null || next==null)return;
        string key=JobStamp(fc,ships,plan.Settings,current.Mask)+"|"+string.Join(",",sectors.Order());
        bool busy=jobPreview is {IsCompleted:false};
        ImGui.BeginDisabled(busy);
        if(ImGui.SmallButton(busy?"Comparing shifts…":"Compare shifts · fitted parts only")){
            var requests=JobPreviewRequests(fc,ships,plan.Settings,now,sectors);
            jobPreviewKey=key;
            jobPreview=Task.Run(()=>requests.Select(A.Find).ToArray());
        }
        ImGui.EndDisabled();
        SameLineIfFits(32);
        WorkshopInfoHint("Each shift starts with today's fitted parts and recorded sectors. The comparison assumes temporary spares. Dispatch checks actual stock and unlocks.");
        if(jobPreviewKey!=key || jobPreview==null)return;
        if(jobPreview.IsFaulted){_=jobPreview.Exception;ImGui.TextWrapped("Refresh workshop records and try again.");return;}
        if(!jobPreview.IsCompletedSuccessfully)return;
        ImGui.TextDisabled("Assumes temporary spares");
        int index=0;
        foreach(var shift in new[]{current,next}){
            ImGui.Separator();
            ImGui.TextUnformatted((shift==current?"This week":"Next week")+" · Gil target "+shift.Label);
            foreach(var (g,l) in shift.Pairs){
                var result=jobPreview.Result[index++];
                var change=result.Pick;
                var exp=change?.Level??result.Level;
                ImGui.TextWrapped(ships[g].Name+" · "+JobSummary(result.Gil,change?.Gil??result.Gil,true));
                var route=exp.Daily>0?string.Join(" → ",exp.Route.Split(',').Select(id=>Sector(uint.Parse(id)).Location.ToString())):"";
                ImGui.TextWrapped(ships[l].Name+" · "+JobSummary(result.Level,exp,false)+" · "+route+(exp.Goal!=0?" · unlock":""));
                if(change==null)ImGui.TextDisabled(result.Note);
                else ImGui.TextWrapped("Temporary parts · "+string.Join(", ",change.Moves.Select(m=>m.Part)
                    .Distinct().Order().Select(i=>new[]{"hull","stern","bow","bridge"}[i])));
            }
        }
    }
}
