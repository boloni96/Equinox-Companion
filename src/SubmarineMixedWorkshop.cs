using Dalamud.Bindings.ImGui;
using A=EquinoxCompanion.SubmarineJobOptimizer;
using L=EquinoxCompanion.SubmarineLevelKits;
using P=EquinoxCompanion.SubmarineProgression;
using W=EquinoxCompanion.WeeklySparePlan;
using X=EquinoxCompanion.SubmarineExchange;

namespace EquinoxCompanion;

public sealed partial class Plugin
{
    private sealed record MixedInput(string Fc,P.Choice Settings,A.Request Request);
    private sealed record MixedResult(MixedInput Input,A.WorkshopPair Builds);

    private void DrawMixedFleets(RosterSub[] all,float width,WorkshopQueueSave queue)
    {
        var companies=all.GroupBy(s=>s.Row.Fc).Where(g=>Handoff(g.Key) is {Weekly:true,ShareParts:true})
            .Select(g=>g.OrderBy(s=>s.Boat.Slot).ToArray()).OrderBy(g=>g[0].Row.Company).ToArray();
        ImGui.SetNextItemWidth(width);
        ImGui.InputTextWithHint("##mixed-lookup","FC, world, owner or submarine…",ref partQuery,100);
        var visible=companies.Where(g=>g.Any(s=>(s.Label+" "+s.Master+" "+s.Person+" "+s.Account)
            .Contains(partQuery,StringComparison.OrdinalIgnoreCase))).ToArray();
        bool Ready(RosterSub[] crew)=>crew.Length==4 && crew.Where((s,i)=>s.Boat.Slot!=i || !P.Enabled(s.Boat) ||
            s.Boat.Registration==0 || s.Row.Rank<=0 || s.Row.Rank>=CurrentSubCap() || !X.Valid(s.Parts)).Count()==0;
        void Reset(){partReview=null;upgradeSpares=null;partReviewError="";}
        if(ImGui.SmallButton("Clear selection")){partTargets.Clear();Reset();}
        ImGui.SameLine();
        if(ImGui.SmallButton("Select visible FCs")){
            partTargets.Clear();
            foreach(var crew in visible.Where(Ready))foreach(var s in crew)partTargets.Add(s.Key);
            Reset();
        }
        if(queue.UpgradeBatches.Length>0){
            ImGui.SameLine();
            if(ImGui.SmallButton("Select saved 2+2")){
                var saved=W.Latest(queue.UpgradeBatches).GroupBy(f=>f.Fc)
                    .Where(g=>g.Count()==4 && g.Count(f=>f.Target.SequenceEqual(P.GilKit()))==2).ToArray();
                partTargets.Clear();partQuery="";Reset();
                foreach(var group in saved){
                    var crew=companies.FirstOrDefault(c=>c[0].Row.Fc==group.Key);
                    if(crew==null || !Ready(crew) || !crew.All(s=>group.Any(f=>f.Slot==s.Boat.Slot &&
                        f.Registration==s.Boat.Registration && f.Name==s.Row.Name)))continue;
                    foreach(var s in crew)partTargets.Add(s.Key);
                }
                if(saved.Length==0)partReviewError="No saved mixed 2+2 fleets in this queue.";
                else if(partTargets.Count!=saved.Length*4)
                    partReviewError="Some saved FCs changed. Check the selection and refresh their workshop records.";
            }
            if(ImGui.IsItemHovered())ImGui.SetTooltip("Load this crafter's saved 2+2 FCs. Review them to compare builds using current ranks and fitted parts.");
        }
        ImGui.SameLine();ImGui.TextDisabled($"{partTargets.Count/4} FCs selected");
        ImGui.BeginChild("mixed-fcs",new System.Numerics.Vector2(width,ImGui.GetTextLineHeightWithSpacing()*6),true);
        if(visible.Length==0)ImGui.TextWrapped("Choose 2+2 weekly and enable part sharing in FC strategies.");
        foreach(var crew in visible){
            var s=crew[0];
            bool use=crew.All(x=>partTargets.Contains(x.Key));
            bool ready=Ready(crew);
            string note=ready?$"{crew.Count(x=>x.Row.Rank>=P.Start)}/4 R{P.Start}+":"Check four enabled slots, builds and rank cap";
            ImGui.BeginDisabled(!ready);
            if(ImGui.Checkbox($"{s.Row.Company} · {s.Row.World} · {s.Master} · {note}##mixed{s.Row.Fc}",ref use)){
                foreach(var member in crew)if(use)partTargets.Add(member.Key);else partTargets.Remove(member.Key);
                Reset();
            }
            ImGui.EndDisabled();
        }
        ImGui.EndChild();
    }

    private string MixedStamp(RosterSub[] subs,long now)=>string.Join("|",subs.OrderBy(s=>s.Key).Select(s=>
        string.Join("/",s.Key,s.Boat.Slot,s.Boat.Registration,s.Row.Rank,s.Boat.Mode,P.Code(s.Parts),
            Handoff(s.Row.Fc),Handoff(s.Row.Fc)?.WeekIndex(now),LevelSetting(s.Row.Fc),string.Join(",",s.Sectors.Order()))));

    private void BeginMixedKits(SpareReview review,RosterSub[] subs)
    {
        long now=DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        var jobs=new List<MixedInput>();
        review.Source=MixedStamp(subs,now);
        foreach(var g in subs.GroupBy(s=>s.Row.Fc)){
            var crew=g.OrderBy(s=>s.Boat.Slot).ToArray();
            var settings=W.MixedChoice(Handoff(g.Key)??default,crew.Select(s=>s.Boat).ToArray(),
                crew.Select(s=>s.Parts).ToArray(),CurrentSubCap(),now);
            var ships=crew.Select(s=>new ShiftSub(s.Row.Name,s.Boat with{Rank=Math.Max(P.Start,s.Row.Rank)},s.Parts,s.Row.Return)).ToArray();
            int mask=settings.Target(now);
            var shift=new P.Shift(mask,X.Pairs(mask).ToArray());
            review.Pairs[g.Key]=settings;
            var requests=JobRequests(g.Key,ships,settings,shift,crew[0].Sectors.ToHashSet(),0,new(new int[41],new int[41],0,false),15);
            jobs.AddRange(requests.Select(q=>new MixedInput(g.Key,settings,q)));
        }
        review.Kits=Task.Run(()=>jobs.GroupBy(j=>j.Fc).SelectMany(group=>{
            var pair=group.ToArray();
            var builds=A.WorkshopFleet(pair.Select(j=>j.Request).ToArray());
            return pair.Select((j,i)=>new MixedResult(j,builds[i]));
        }).ToArray());
    }

    private void FinishMixedKits(SpareReview review,RosterSub[] subs,MixedResult[] results)
    {
        if(review.Source!=MixedStamp(subs,DateTimeOffset.UtcNow.ToUnixTimeSeconds()))
            throw new InvalidOperationException("Fleet or shift changed. Review these FCs again.");
        foreach(var result in results){
            var q=result.Input.Request;
            var fc=result.Input.Fc;
            if(!review.Refits.TryGetValue(fc,out var targets))review.Refits[fc]=targets=[];
            var farmer=subs.Single(s=>s.Row.Fc==fc && s.Boat.Slot==q.Gil.Slot);
            var leveler=subs.Single(s=>s.Row.Fc==fc && s.Boat.Slot==q.Level.Slot);
            var farm=result.Builds.Farmer;
            if(result.Builds.Leveler is not {} exp)throw new InvalidOperationException(
                leveler.Label+" · No verified EXP route. Refresh sector and rank records.");
            targets[farmer.Key]=P.GilKit();
            targets[leveler.Key]=exp.Parts;
            review.Rates[farmer.Key]=farm==null?"Verify O + J, rank and range before farming":
                $"{farm.Route} · {farm.Daily:N0} gil/day";
            string rate=result.Builds.NormalLeveler is {} baseline?
                $"Reuse · {P.Code(baseline.Parts)} {baseline.Daily:N0} → {P.Code(exp.Parts)} {exp.Daily:N0} base EXP/day (+{(exp.Daily/baseline.Daily-1)*100:N2}%)":
                $"{exp.Daily:N0} base EXP/day";
            review.Rates[leveler.Key]=(q.Unlock?"Level + unlock":"Level")+" · "+rate;
        }
    }

    private void AssignMixedKits(SpareReview review)
    {
        foreach(var (fc,choice) in review.Pairs){
            config.VoyageOrders[P.Key(fc)]=P.Encode(choice);
            config.VoyageOrders[L.Key(fc)]=L.Encode([]);
        }
    }
}
