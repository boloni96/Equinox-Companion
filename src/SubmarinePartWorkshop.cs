using System.Numerics;
using Dalamud.Bindings.ImGui;
using Lumina.Excel.Sheets;
using Policy=EquinoxCompanion.SubmarineProgression;
using SearchBuilds=EquinoxCompanion.SubmarineBuildSearch;

namespace EquinoxCompanion;

public sealed partial class Plugin
{
    private bool focusPartWorkshop,showPartWorkshop;
    private readonly HashSet<string> partTargets=[];
    private string partQuery="",partPairing="",partReviewError="";
    private ulong partCrafter;
    private ushort[]? customShipParts;
    private int partPreset;
    private sealed record PartReview(string[] Lines,RetrievalEntry[] Missing,RetrievalEntry[] Bases,int Frames,bool Incomplete);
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
        partReview=null;partReviewError="";partQuery="";partTargets.Clear();
        partPairing=config.PairingKey;partCrafter=Player.ContentId;
        customShipParts=null;partPreset=2;
    }

    private void OpenPartWorkshop(string key,ushort[]? target)
    {
        StartPartReview();
        partTargets.Add(key);
        customShipParts=target;
        if(target!=null)partPreset=3;
        focusPartWorkshop=showPartWorkshop=true;
        OpenRetriever();
    }

    private PartReview MakePartReview(WorkshopQueueSave queue,RosterSub[] subs)
    {
        if(retrievalCatalog==null || partCrafter!=Player.ContentId || partPairing!=config.PairingKey ||
            queue.Character!=Player.ContentId || subs.Length==0 || subs.Length!=partTargets.Count)
            throw new InvalidOperationException("Check the selected submarines and crafting character again.");
        var lines=new List<string>();
        var desired=new List<uint>();
        var art=submarineArt.Value.Parts;
        uint ItemFor(int id)
        {
            var item=art.FirstOrDefault(p=>p.Id==id)?.Item??0;
            if(item<=0 || !retrievalCatalog.Projects.ContainsKey((uint)item))
                throw new InvalidOperationException("Workshop recipe unavailable for part "+id+".");
            return (uint)item;
        }
        foreach(var sub in subs){
            if(sub.Parts.Length!=4 || sub.Parts.Any(id=>id is 0 or >40) || sub.Row.Rank<=0)
                throw new InvalidOperationException(sub.Label+" · refresh rank and equipped parts first.");
            var rank=partPreset==1?CurrentSubCap():Math.Max(sub.Row.Rank,Policy.Start);
            var best=partPreset==2 && DataManager.GetExcelSheet<SubmarineRank>().TryGetRow((uint)rank,out var level)
                ?RankGilPlans(level,sub.Row.Fc,null).FirstOrDefault(p=>p.Daily>0):null;
            if(partPreset==2 && best==null)throw new InvalidOperationException($"No qualifying gil route for R{rank}.");
            var build=partPreset==3?null:best?.Choice.Build??BestGilBuild(rank,partPreset==1);
            var target=build?.Parts??customShipParts??throw new InvalidOperationException("Select a Ship build.");
            var duration=build==null?"Ship selection":best!=null ? $"R{rank} · {best.Summary}"+(best.Known?"":" · verify unlocks") :
                $"R{rank} · {(partPreset==1?"JORZ":"OJ")} · {build.Seconds/3600}h {build.Seconds/60%60:00}m";
            var swaps=0;
            for(int i=0;i<4;i++){
                if(target[i]==sub.Parts[i])continue;
                desired.Add(ItemFor(target[i]));
                swaps++;
            }
            lines.Add($"{sub.Label} · {Policy.Code(sub.Parts)} → {Policy.Code(target)} · {duration} · {swaps} swaps");
        }
        RefreshRetrievalStock();
        var stock=RetrievalBagTotals(new Dictionary<uint,int>()).ToDictionary(e=>e.Key,e=>e.Value);
        foreach(var s in retrievalStock)stock[s.Item]=stock.GetValueOrDefault(s.Item)+s.Quantity;
        foreach(var s in WorkshopRecordedChest(0,requireReady:true))stock[s.Item]=stock.GetValueOrDefault(s.Item)+s.Quantity;
        var projects=queue.Items.Select(i=>(i.ItemId,i.Quantity)).ToArray();
        var deficit=Policy.Outstanding(desired,stock,projects,queue.Completed);
        // Check the frame against the actual recipe. A mounted component is never counted as a spare.
        var withBases=desired.ToList();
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
            lines.Add($"Exchange {needed} × {retrievalCatalog.Projects[original].Name} for frames at the Material Supplier.");
            withBases.AddRange(Enumerable.Repeat(original,needed));
        }
        var bases=Policy.Outstanding(withBases,stock,projects,queue.Completed);
        RetrievalEntry Entry(uint item,int count)=>new(item,retrievalCatalog.Projects[item].Name,count);
        return new(lines.ToArray(),deficit.Select(p=>Entry(p.Key,p.Value)).ToArray(),
            bases.Where(p=>p.Value>deficit.GetValueOrDefault(p.Key))
                .Select(p=>Entry(p.Key,p.Value-deficit.GetValueOrDefault(p.Key))).ToArray(),frames,!retrievalStockComplete);
    }

    private void ReviewOrAdd(WorkshopQueueSave queue,RosterSub[] subs,int add)
    {
        try{
            partReviewError="";
            var before=partReview;
            partReview=MakePartReview(queue,subs);
            if(add==0 || before==null)return;
            if(!partReview.Lines.SequenceEqual(before.Lines) || !partReview.Missing.SequenceEqual(before.Missing) ||
                !partReview.Bases.SequenceEqual(before.Bases) || before.Incomplete!=partReview.Incomplete){
                partReviewError="The stock or selection changed. Check the updated quantities.";
                return;
            }
            var entries=add==1?partReview.Bases:partReview.Missing;
            if(entries.Length==0 || WorkshopUiBusy)return;
            AddWorkshopProjects(entries);
            workshopView=2;workshopMaterialView=0;
            PrepareWorkshopMaterials();
            partReview=null;
            ImGui.CloseCurrentPopup();
        }catch(Exception ex){partReview=null;partReviewError=ex.Message;}
    }

    private void DrawPartWorkshop(WorkshopQueueSave queue)
    {
        if(ImGui.Button($"Submarine upgrades · R85+ / R{CurrentSubCap()}…",new Vector2(-1,0))){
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
            if(ImGui.Combo("##upgrade-goal",ref partPreset,"Fastest OJ · R85 or current rank\0Fastest JORZ · rank cap\0Best gil/day · R85 or current rank\0"+
                (customShipParts==null?"":"Selected Ship build · "+Policy.Code(customShipParts)+"\0"))){
                partReview=null;partReviewError="";
            }
            ImGui.TextUnformatted(partPreset==3 ? "Exact parts from Ship · check route and rank before fitting." :
                partPreset==2 ? "Highest estimated gil/day · T3, optimal retrieval and favor" :
                "T3 · optimal retrieval · favor · shortest voyage, then fewer repair kits");
            ImGui.SetNextItemWidth(width);
            ImGui.InputTextWithHint("##upgrade-query","Submarine, FC, world or person…",ref partQuery,100);
            var visible=all.Where(s=>(s.Label+" "+s.Person+" "+s.Account).Contains(partQuery,StringComparison.OrdinalIgnoreCase)).ToArray();
            if(ImGui.SmallButton("Clear selection")){partTargets.Clear();partReview=null;}
            if(partPreset!=3){
                ImGui.SameLine();
                if(ImGui.SmallButton(partPreset==1?"Select visible at cap":"Select visible gil suggestions")){
                    partTargets.Clear();
                    foreach(var s in visible.Where(s=>partPreset==1?s.Row.Rank>=CurrentSubCap():s.SelectedOJ||s.Boat.Mode==Policy.OJ))
                        partTargets.Add(s.Key);
                    partReview=null;
                }
            }
            ImGui.BeginChild("upgrade-subs",new Vector2(width,ImGui.GetTextLineHeightWithSpacing()*6),true);
            foreach(var s in visible.OrderByDescending(s=>partTargets.Contains(s.Key))){
                bool include=partTargets.Contains(s.Key);
                if(ImGui.Checkbox($"{s.Label} · {s.Person} · {Policy.Code(s.Parts)}##{s.Key}",ref include)){
                    if(include)partTargets.Add(s.Key);else partTargets.Remove(s.Key);
                    partReview=null;partReviewError="";
                }
            }
            ImGui.EndChild();
            var subs=all.Where(s=>partTargets.Contains(s.Key)).ToArray();
            ImGui.BeginDisabled(WorkshopUiBusy||subs.Length==0);
            if(ImGui.Button($"Review {partTargets.Count} submarines"))ReviewOrAdd(queue,subs,0);
            ImGui.EndDisabled();
            ImGui.SameLine();ImGui.TextDisabled("Uses this crafter’s bags, retainers, FC chest and queue.");
            if(partReviewError!="")ImGui.TextWrapped(partReviewError);
            if(partReview is not {} review)return;
            ImGui.BeginChild("upgrade-review",new Vector2(width,ImGui.GetTextLineHeightWithSpacing()*8),true);
            foreach(var line in review.Lines)ImGui.TextWrapped(line);
            if(review.Incomplete)ImGui.TextWrapped("Incomplete retainer records. Refresh them to avoid making extras.");
            foreach(var e in review.Bases)ImGui.TextUnformatted($"Frame base · {e.Quantity} × {e.Name}");
            foreach(var e in review.Missing)ImGui.TextUnformatted($"{e.Quantity} × {e.Name}");
            if(review.Missing.Length==0)ImGui.TextUnformatted("All target parts are fitted, in stock or queued.");
            ImGui.EndChild();
            if(review.Frames>0)ImGui.TextUnformatted("Exchange spare base parts manually before crafting modified parts.");
            ImGui.BeginDisabled(WorkshopUiBusy);
            if(review.Bases.Length>0 && ImGui.Button("Queue missing frame bases first"))ReviewOrAdd(queue,subs,1);
            if(review.Missing.Length>0 && ImGui.Button("Queue missing upgrades and review materials"))ReviewOrAdd(queue,subs,2);
            ImGui.EndDisabled();
        }finally{ImGui.EndPopup();}
    }
}
