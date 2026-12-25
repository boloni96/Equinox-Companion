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
    // Capture the same gates, sector graph and rank bonuses as the dispatch planner.
    // Only immutable numbers are sent to the background comparison.
    private A.Request[] JobRequests(string fc,ShiftSub[] ships,P.Choice choice,int target,
        HashSet<int> open,byte milestone,A.Stock stock)
    {
        LoadFleetLoot();
        var parts=DataManager.GetExcelSheet<SubmarinePart>();
        var ranks=DataManager.GetExcelSheet<SubmarineRank>();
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
        var subs=ships.Select(s=>{
            var rank=ranks.GetRow((uint)s.Boat.Rank);
            var level=new B.Level(s.Boat.Rank,rank.Capacity,rank.SpeedBonus,rank.RangeBonus,
                rank.SurveillanceBonus,rank.RetrievalBonus,rank.FavorBonus);
            return new A.Vessel(s.Boat.Slot,level,s.Parts.ToArray(),WorkshopTarget(fc,s.Boat)!=null);
        }).ToArray();
        int leader=subs.Where(s=>(target&(1<<s.Slot))==0)
            .OrderByDescending(s=>s.Rank.Rank).ThenBy(s=>s.Slot).First().Slot;
        var requests=new List<A.Request>();
        bool Unlocked(byte id)=>open.Contains(id);
        foreach(var (g,l) in X.Pairs(target)){
            bool seek=choice.OneUnlocker?l==leader:ships[l].Boat.Mode=="Level up + unlock";
            uint rank=(uint)ships[l].Boat.Rank;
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
            requests.Add(new(new(defs,sites.ToArray(),voyages.ToArray()),subs[g],subs[l],stock,choice.BestGil,seek));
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
    private A.Request[] JobPreviewRequests(string fc,ShiftSub[] ships,P.Choice settings,int target,HashSet<int> sectors)
    {
        var spares=new int[41];
        for(int i=1;i<=4;i++)spares[i]=1;
        var stock=new A.Stock(spares,new int[41],0,false);
        return JobRequests(fc,ships,settings,target,sectors,0,stock)
            .Concat(JobRequests(fc,ships,settings,15^target,sectors,0,stock)).ToArray();
    }
    private void DrawJobComparison(string fc,RosterSub[] crew)
    {
        ImGui.TextWrapped("Automatic · Compare both jobs on return. Keep the unlock path. After qualification, require a 1% combined gain with no loss to either job.");
        ImGui.TextWrapped(config.AutoFitSubmarineUpgrades?
            "Uses equipped parts and bags"+(config.RestockSubmarinesFromChest?" plus accessible FC chest tabs.":"."):
            "Equipped parts only. Enable Fit completed upgrades before departure to include loose parts.");
        if(crew.Length!=4 || crew.FirstOrDefault()?.Rotation is not {Active:true,Capped:0,Settings.FirstPair:>0} plan ||
            crew.Any(s=>s.Boat.Rank<P.Start || s.Boat.Rank>=CurrentSubCap() || !X.Valid(s.Parts))){
            ImGui.TextWrapped("Needs four enabled R77+ subs below cap, two gil-ready builds and a workshop scan.");
            return;
        }
        var ships=crew.Select(s=>new ShiftSub(s.Row.Name,s.Boat,s.Parts,s.Row.Return)).ToArray();
        var sectors=crew[0].Sectors.ToHashSet();
        int target=plan.Settings.Target(DateTimeOffset.UtcNow.ToUnixTimeSeconds());
        string key=JobStamp(fc,ships,plan.Settings,target)+"|"+string.Join(",",sectors.Order());
        bool busy=jobPreview is {IsCompleted:false};
        ImGui.BeginDisabled(busy);
        if(ImGui.SmallButton(busy?"Comparing shifts…":"Compare both shifts")){
            var requests=JobPreviewRequests(fc,ships,plan.Settings,target,sectors);
            jobPreviewKey=key;
            jobPreview=Task.Run(()=>requests.Select(A.Find).ToArray());
        }
        ImGui.EndDisabled();
        if(jobPreviewKey!=key || jobPreview==null)return;
        if(jobPreview.IsFaulted){_=jobPreview.Exception;ImGui.TextWrapped("Refresh workshop records and try again.");return;}
        if(!jobPreview.IsCompletedSuccessfully)return;
        ImGui.TextWrapped("Each shift starts from today's fitted parts and recorded sectors. Assumes temporary spares. Live dispatch checks stock and actual unlocks.");
        int index=0;
        foreach(int mask in new[]{target,15^target}){
            ImGui.Separator();
            ImGui.TextUnformatted((mask==target?"This week":"Next week")+" · Gil "+X.Labels(mask));
            foreach(var (g,l) in X.Pairs(mask)){
                var result=jobPreview.Result[index++];
                var change=result.Pick;
                var exp=change?.Level??result.Level;
                ImGui.TextWrapped(ships[g].Name+" · "+JobSummary(result.Gil,change?.Gil??result.Gil,true));
                var route=exp.Daily>0?string.Join(" → ",exp.Route.Split(',').Select(id=>Sector(uint.Parse(id)).Location.ToString())):"";
                ImGui.TextWrapped(ships[l].Name+" · "+JobSummary(result.Level,exp,false)+" · "+route+(exp.Goal!=0?" · unlock":""));
                if(change==null)ImGui.TextDisabled(result.Note);
                else ImGui.TextWrapped("Temporary spares in bags · "+string.Join(", ",change.Moves.Select(m=>m.Part)
                    .Distinct().Order().Select(i=>new[]{"hull","stern","bow","bridge"}[i])));
            }
        }
    }
}
