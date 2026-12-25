using System.Collections;
using System.Reflection;
using System.Runtime.CompilerServices;
using Dalamud.Bindings.ImGui;

namespace EquinoxCompanion;

public sealed partial class Plugin
{
    private WorkshopEstimate? workshopClock;
    private DateTimeOffset workshopClockNext,workshopClockRead;
    private string workshopClockHint="";

    // Normal GBR lists are not IPC-owned temporary runs. Observe the public
    // active target collection without touching the list or its enabled flags.
    private static Type? GatherRuntime()=>AppDomain.CurrentDomain.GetAssemblies()
        .Select(a=>a.GetType("GatherBuddy.GatherBuddy",false)).FirstOrDefault(t=>t!=null);
    private static string GatherStopReason()
    {
        var engine=GatherRuntime()?.GetProperty("AutoGather")?.GetValue(null);
        return engine?.GetType().GetProperty("AutoStatus")?.GetValue(engine)?.ToString()??"";
    }
    private static (string Key,long Left)? GatherProgress(bool requireRetainers=false)
    {
        var manager=GatherRuntime()?.GetProperty("GatherListsManager",BindingFlags.Public|BindingFlags.Static)?.GetValue(null);
        if(manager==null || manager.GetType().GetProperty("ActiveItems")?.GetValue(manager) is not IEnumerable active)return null;
        var rows=new List<(uint Id,uint Goal,bool Count)>();
        var use=manager.GetType().GetMethod("UsesRetainerInventory",BindingFlags.Instance|BindingFlags.Public|BindingFlags.NonPublic);
        foreach(var entry in active){
            if(entry is not ITuple pair || pair.Length!=2 || pair[0] is not {} item || pair[1] is not uint amount)return null;
            var type=item.GetType();
            var idProp=type.GetProperty("ItemId")??type.GetInterface("GatherBuddy.Interfaces.IGatherable")?.GetProperty("ItemId");
            if(idProp?.GetValue(item) is not uint id || id==0)return null;
            rows.Add((id,amount,use?.Invoke(manager,[item]) is not false));
        }
        if(rows.Count==0)return null;
        var count=WorkshopGatherRetainers(true,out bool verified);
        if(!verified || requireRetainers && (count==null || rows.Any(r=>!r.Count)))return null;
        long left=0;
        foreach(var row in rows){
            long have=WorkshopGatherBagCount(row.Id);
            if(row.Count && count!=null)have+=count(row.Id);
            left+=Math.Max(0,(long)row.Goal-have);
        }
        return (string.Join(",",rows.OrderBy(r=>r.Id).Select(r=>r.Id+"x"+r.Goal)),left);
    }

    private static (string Key,long Left)? ArtisanProgress()
    {
        var source=ArtisanSource();
        const BindingFlags flags=BindingFlags.Public|BindingFlags.NonPublic|BindingFlags.Static;
        var list=source?.GetType("Artisan.CraftingLists.CraftingListUI")?.GetField("selectedList",flags)?.GetValue(null);
        var index=source?.GetType("Artisan.CraftingLists.CraftingListFunctions")?.GetField("CurrentIndex",flags)?.GetValue(null);
        if(list==null || index is not int pos || list.GetType().GetProperty("ID")?.GetValue(list) is not int id ||
            list.GetType().GetProperty("ExpandedList")?.GetValue(list) is not ICollection expanded ||
            expanded.Count==0 || pos<0 || pos>expanded.Count)return null;
        return (id+"/"+expanded.Count,expanded.Count-pos);
    }

    private void TickWorkshopEstimate(DateTimeOffset now)
    {
        if(now<workshopClockNext)return;
        workshopClockNext=now.AddSeconds(2);
        string kind="";
        try{
            var current=workshopClock;
            string pause=gatherStorageTrip!=null?"Storage":fleetRun!=null || fleetTour!=null?"Submarines":
                VentureBusy?"Ventures":"";
            bool held=current!=null && (current.Kind=="GBR" &&
                (config.FleetGatherResumeCharacter==current.Owner || gatherStorageTrip?.Owner==current.Owner) ||
                current.Kind=="Artisan" && artisanPause?.Owner==current.Owner);
            if(held){
                current!.Sample(now,current.Left,pause.Length>0?pause:"Returning");
                return;
            }
            workshopClockHint="";
            if(!Player.IsLoaded || !config.EnableRetriever){workshopClock=null;return;}
            var owner=Player.ContentId;
            (string Key,long Left)? sample;
            if(WorkshopInProgress && workshopQueueRun && workshopActive is {} q && q.Character==owner){
                kind="Turn-ins";
                int total=workshopBatchThrough??q.Items.Sum(e=>e.Quantity);
                sample=(total.ToString(),Math.Max(0,total-q.Completed));
            }else if(ArtisanInstalled() && ArtisanRead("IsListRunning")){
                kind="Artisan";
                if(ArtisanRead("IsListPaused"))pause="Paused";
                sample=ArtisanProgress();
            }else if(GatherBuddyLoaded() && AutoGatherEnabled()){
                kind="GBR";
                if(current?.Kind==kind && current.Owner==owner && now<workshopClockRead)return;
                workshopClockRead=now.AddSeconds(8);
                sample=GatherProgress();
            }else{workshopClock=null;return;}
            if(sample is not {} progress){
                workshopClock=null;workshopClockHint=kind+" · waiting for live list counts";return;
            }
            if(current==null || current.Owner!=owner || current.Kind!=kind || current.Key!=progress.Key)
                workshopClock=current=new(owner,kind,progress.Key,progress.Left,now);
            current.Sample(now,progress.Left,pause);
        }catch(Exception){
            workshopClock=null;
            if(kind.Length>0)workshopClockHint=kind+" · progress unavailable";
            workshopClockNext=now.AddSeconds(10);
        }
    }
    private static string WorkshopDuration(double seconds)
    {
        if(seconds<60)return "<1m";
        if(seconds>86400*365)return ">1 year";
        var t=TimeSpan.FromSeconds(seconds);
        return t.Days>0?$"{t.Days}d {t.Hours}h":$"{t.Hours}h {t.Minutes:00}m";
    }
    private void DrawOrganizerFooter()
    {
        DrawOrganizerInfo();
        var clock=workshopClock;
        if(!Player.IsLoaded || clock!=null && clock.Owner!=Player.ContentId)return;
        string title=workshopClockHint,tip="";
        if(clock!=null){
            bool interruptions=fleetWatch!=null || ventureWatcher.Length>0 || clock.Breaks>0;
            var remaining=clock.RemainingSeconds(interruptions);
            title=clock.Kind+" · "+(clock.Pause!=""?clock.Pause:remaining is {} s?
                s==0?"Finishing…":"~"+WorkshopDuration(s):"Learning pace…");
            string units=clock.Kind=="GBR"?"units":clock.Kind=="Artisan"?"crafts":"projects";
            tip=$"{clock.Left:N0} {units} left · {WorkshopDuration(clock.Active)} working · {WorkshopDuration(clock.Breaks)} paused";
            if(remaining is >0 and <31536000 && clock.Pause=="")
                tip+="\nEstimated finish · "+DisplayTime.Local(DateTimeOffset.UtcNow.AddSeconds(remaining.Value));
            else if(remaining==null)tip+="\nWaiting for two progress samples and at least 20 seconds of work.";
            tip+="\nAuto Submarines "+(fleetWatch!=null?"on":"off")+" · Auto Ventures "+(ventureWatcher.Length>0?"on":"off")+
                "\nIncludes observed interruptions at the current pace. Timed nodes and future breaks can change the estimate.";
        }
        if(title=="")return;
        ImGui.SameLine();
        float gap=ImGui.GetStyle().ItemSpacing.X;
        float room=ImGui.GetContentRegionAvail().X-Math.Max(32,ImGui.GetFrameHeight())-gap;
        if(room<=40)return;
        float Width(string s)=>ImGui.CalcTextSize(s).X;
        float statusWidth=room-Width(title)-gap;
        if(windowStatus.Length>0 && statusWidth>38)
        {
            ImGui.TextUnformatted(BoundedUiText.Fit(windowStatus,statusWidth,Width));
            if(ImGui.IsItemHovered())ImGui.SetTooltip(BoundedUiText.Prefix(windowStatus,4096));
            ImGui.SameLine();
        }
        else if(windowStatus.Length>0)tip=windowStatus+"\n"+tip;
        windowStatus="";
        ImGui.TextUnformatted(BoundedUiText.Fit(title,room,Width));
        if(ImGui.IsItemHovered())ImGui.SetTooltip(title+"\n"+tip);
    }
}
