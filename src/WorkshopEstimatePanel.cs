using FFXIVClientStructs.FFXIV.Client.UI.Info;
using System.Collections;
using System.Reflection;
using System.Runtime.CompilerServices;

namespace EquinoxCompanion;

public sealed partial class Plugin
{
    private WorkshopEstimate? workshopClock;
    private DateTimeOffset workshopClockNext,workshopClockRead;
    private string workshopClockHint="",workshopClockKind="";
    private ulong workshopClockOwner;
    private bool workshopBagsOnly,workshopOtherList,workshopSavedTotals;
    private DateTimeOffset workshopMonitorStart;
    private GatherEstimateReader.Coverage? workshopCoverage;
    private GatherEstimateReader.Stock? gatherTimerStock;
    private (ulong Owner,ulong Company,uint World,long Revision,DateTimeOffset Retainers) gatherTimerKey;
    private GatherEstimateReader.Stock GatherTimerStock()
    {
        ulong owner=Player.ContentId,company=GatherTimerCompany();
        uint world=Player.HomeWorld.RowId;
        var index=DiscoveryReads();
        var changed=config.OrganizerInventories.Where(x=>x.Character==owner).Select(x=>x.At).DefaultIfEmpty().Max();
        var key=(owner,company,world,index.GatherStorageRevision,changed);
        if(gatherTimerStock!=null && gatherTimerKey==key)return gatherTimerStock;
        using var timing=TimeStage("Workshop: storage totals");
        gatherTimerStock=GatherEstimateReader.Storage(owner,company,world,config.OrganizerInventories,
            index.StorageFor(owner.ToString()),index.AllStorage(),DateTimeOffset.UtcNow);
        gatherTimerKey=key;
        return gatherTimerStock;
    }
    private unsafe ulong GatherTimerCompany()
    {
        var member=CurrentSharedCharacter();
        if(member?.FcMember==false)return 0;
        ulong.TryParse(member?.FcId,out ulong saved);
        var fc=InfoProxyFreeCompany.Instance();
        if(fc==null || fc->Id==0)return saved;
        if(fc->HomeWorldId!=Player.HomeWorld.RowId || saved!=0 && saved!=fc->Id)return 0;
        return fc->Id;
    }

    // Normal GBR lists are not IPC-owned temporary runs. Observe the public
    // active target collection without touching the list or its enabled flags.
    private static Type? GatherRuntime()=>AppDomain.CurrentDomain.GetAssemblies()
        .Select(a=>a.GetType("GatherBuddy.GatherBuddy",false))
        .FirstOrDefault(t=>t?.GetProperty("GatherListsManager")?.GetValue(null)!=null);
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

    // Only for display. Storage and automatic restart still use GatherProgress(true)
    // and require the original list and verified retainer inventory.
    private sealed class TimerRead(Type runtime,object manager,uint world,GatherEstimateReader.Stock stock,
        GatherEstimateReader.Target[] primary,bool allowRetainers,Func<uint,uint>? count)
    {
        internal readonly Type Runtime=runtime;
        internal readonly object Manager=manager;
        internal readonly uint World=world;
        internal readonly bool AllowRetainers=allowRetainers;
        internal readonly GatherEstimateReader.Stock Stock=stock;
        internal SplitGatherSession? Split {get;init;}
        internal readonly GatherEstimateReader.CountBatch Primary=new(primary);
        internal GatherEstimateReader.CountBatch? Fallback;
        internal GatherEstimateReader.CountBatch Batch=>Fallback??Primary;
        internal bool Saved,BagsOnly;
        internal readonly Dictionary<uint,long> Bags=[],Retained=[];
        private readonly Func<GatherEstimateReader.Target,long>? live=GatherEstimateReader.LiveCounter(
            runtime.Assembly.GetType("GatherBuddy.AutoGather.Extensions.GatherableExtensions"));
        internal long Read(GatherEstimateReader.Target r)
        {
            long local;
            try{local=live==null?WorkshopGatherBagCount(r.Id):live(r with{Count=false});}
            catch(TargetInvocationException){local=WorkshopGatherBagCount(r.Id);}
            Bags[r.Id]=local;
            if(!AllowRetainers||!r.Count)return local;
            if(count!=null){
                try{
                    long total=live!=null?live(r):local+count(r.Id);
                    if(total>=local){Retained[r.Id]=total-local;return total;}
                }catch(Exception){ /* Optional plugin reloading. */ }
            }
            if(Stock.Retainers.TryGetValue(r.Id,out var known)){Saved=true;return local+known;}
            BagsOnly=true;return local;
        }
    }
    private TimerRead? gatheringRead;
    private static bool TimerRetainersEnabled(Type runtime)
    {
        var settings=runtime.GetProperty("Config")?.GetValue(null);
        var auto=settings==null?null:GatherEstimateReader.Member(settings,"AutoGatherConfig");
        return auto==null||GatherEstimateReader.Member(auto,"CheckRetainers") is not false;
    }
    private (string Key,long Left)? GatherTimerSample(out TimerRead? completed)
    {
        completed=null;
        using var sampleTiming=TimeStage("Workshop: GBR counts");
        if(!FleetBagsLoaded()){gatheringRead=null;workshopClockHint="Bags loading";return null;}
        var scan=gatheringRead;
        if(scan==null){
            var runtime=GatherRuntime();
            var manager=runtime?.GetProperty("GatherListsManager")?.GetValue(null);
            if(manager==null){workshopClockHint="List unavailable";return null;}
            var active=GatherEstimateReader.Targets(manager,"ActiveItems");
            scan=new TimerRead(runtime!,manager,Player.HomeWorld.RowId,GatherTimerStock(),active??[],
                TimerRetainersEnabled(runtime!),WorkshopGatherRetainers(true,out _)){Split=splitGatherSession};
            gatheringRead=scan;
        }else if(scan.World!=Player.HomeWorld.RowId||
            !ReferenceEquals(scan.Manager,scan.Runtime.GetProperty("GatherListsManager")?.GetValue(null))){
            gatheringRead=null;workshopClockHint="List changed";return null;
        }
        if(!scan.Batch.Advance(scan.Read))return null;
        var progress=scan.Batch.Finish();
        if(scan.Fallback==null&&progress.Left==0&&GatherEstimateReader.Targets(scan.Manager,"FallbackItems") is {Length:>0} fallback){
            scan.Fallback=new(fallback);
            scan.Saved=scan.BagsOnly=false;scan.Bags.Clear();scan.Retained.Clear();
            return null;
        }
        gatheringRead=null;
        if(scan.Batch.Rows.Length==0){workshopClockHint="No active targets";return null;}
        // A list edit, quality of the count source, or refreshed saved pages can
        // invalidate a partial sample. Never show it as a completed measurement.
        if(!scan.Primary.Matches(GatherEstimateReader.Targets(scan.Manager,"ActiveItems")??[])||
            scan.Fallback!=null&&!scan.Fallback.Matches(GatherEstimateReader.Targets(scan.Manager,"FallbackItems"))||
            scan.AllowRetainers!=TimerRetainersEnabled(scan.Runtime)||!ReferenceEquals(scan.Stock,GatherTimerStock())){
            workshopClockHint="List or storage changed";return null;
        }
        workshopOtherList=scan.Fallback!=null;workshopSavedTotals=scan.Saved;workshopBagsOnly=scan.BagsOnly;
        workshopCoverage=GatherEstimateReader.Cover(scan.Batch.Rows,scan.Stock,scan.Bags,scan.Retained);
        completed=scan;
        return workshopOtherList?("fallback/"+progress.Key,progress.Left):progress;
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
        if(now<workshopClockNext&&gatheringRead==null)return;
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
                gatheringRead=null;
                ClearWorkshopTime();
                current!.Sample(now,current.Left,pause.Length>0?pause:"Returning");
                return;
            }
            void ClearTimer()
            {
                gatheringRead=null;
                ClearWorkshopTime();
                workshopClock=null;workshopClockKind=workshopClockHint="";
                workshopClockOwner=0;workshopClockRead=default;
                workshopBagsOnly=workshopOtherList=workshopSavedTotals=false;workshopCoverage=null;
            }
            if(!Player.IsLoaded || !config.EnableRetriever || Player.ContentId==0){ClearTimer();return;}
            var owner=Player.ContentId;
            var queue=workshopActive;
            if(WorkshopInProgress && workshopQueueRun && queue!=null && queue.Character==owner)
                kind="Turn-ins";
            else if(ArtisanInstalled() && ArtisanRead("IsListRunning"))kind="Artisan";
            else if(GatherBuddyLoaded() && AutoGatherEnabled())kind="GBR";
            else{ClearTimer();return;}
            if(kind!=workshopClockKind || owner!=workshopClockOwner){
                ClearTimer();current=null;
                workshopClockKind=kind;workshopClockOwner=owner;workshopMonitorStart=now;
            }
            if(kind=="GBR" && now<workshopClockRead)return;
            workshopClockHint="";
            (string Key,long Left)? sample;
            TimerRead? completed=null;
            bool wasLocal=workshopBagsOnly,wasSaved=workshopSavedTotals;
            if(kind=="Turn-ins"){
                int total=workshopBatchThrough??queue!.Items.Sum(e=>e.Quantity);
                sample=((workshopBatchThrough.HasValue?"batch/":"queue/")+total,Math.Max(0,total-queue!.Completed));
            }else if(kind=="Artisan"){
                // A waiting venture or fleet does not itself pause a running list.
                pause=ArtisanRead("IsListPaused")?"Paused":"";
                sample=ArtisanProgress();
            }else{
                sample=GatherTimerSample(out completed);
                if(gatheringRead!=null)return;
                workshopClockRead=now.AddSeconds(sample!=null?2:workshopClockHint=="List or storage changed"?1:8);
            }
            if(sample is not {} progress){
                ClearWorkshopTime();
                workshopClock=null;
                if(workshopClockHint=="")workshopClockHint="List unavailable";
                return;
            }
            if(current==null || current.Owner!=owner || current.Kind!=kind || current.Key!=progress.Key || wasLocal!=workshopBagsOnly || wasSaved!=workshopSavedTotals)
                workshopClock=current=new(owner,kind,progress.Key,progress.Left,now);
            current.Sample(now,progress.Left,pause,kind=="GBR"?workshopCoverage?.Bags:null);
            if(completed?.Split!=null)PublishSplitLiveCounts(completed,current,now);
            try{RefreshWorkshopTime(current,now);}
            catch(Exception){ClearWorkshopTime();}
        }catch(Exception){
            ClearWorkshopTime();
            gatheringRead=null;workshopClock=null;workshopClockHint="Counts unavailable";
            if(kind=="")workshopClockKind="";
            workshopClockNext=now.AddSeconds(10);
        }
    }
    private void DrawOrganizerFooter()=>DrawOrganizerInfo();

    private (string Units,string Time,string Detail,string Extra)? WorkshopIndicator()
    {
        var clock=workshopClock;
        if(!Player.IsLoaded || workshopClockOwner!=Player.ContentId || workshopClockKind=="")return null;
        if(clock==null){
            var elapsed=DateTimeOffset.UtcNow-workshopMonitorStart;
            var duration=$"{(int)Math.Max(0,elapsed.TotalMinutes)}:{Math.Abs(elapsed.Seconds):00}";
            return (workshopClockKind+" · "+duration,workshopClockHint,
                workshopClockKind+" · elapsed "+duration+" · "+workshopClockHint+". No estimate until targets are available.","");
        }
        var view=ReadWorkshopTime();
        var remaining=clock.ActiveEta;
        string eta=clock.Pause!=""?clock.Pause:remaining is {} seconds?
            seconds==0?"Finishing…":"~"+WorkshopEstimate.Duration(seconds,true)+" active":clock.Learning;
        if(view?.Current is {} current && (current.Added>0 || current.Partial))
            eta=WorkshopTimeText(remaining,current);
        string units=clock.Kind=="GBR"?"units":clock.Kind=="Artisan"?"crafts":"projects";
        bool batch=clock.Kind=="Turn-ins" && clock.Key.StartsWith("batch/",StringComparison.Ordinal);
        string source=workshopSavedTotals?" · live bags + saved retainer pages":workshopBagsOnly?" · bags only":"";
        string tip=$"{clock.Kind} · {clock.Left:N0} {units} left{source} · {WorkshopEstimate.Duration(clock.Active)} working · {WorkshopEstimate.Duration(clock.Breaks)} paused";
        if(workshopOtherList)tip+="\nGatherBuddy fallback list";
        if(clock.PerHour is {} rate)tip+=$"\nPace · {rate:N0} {units} per active hour";
        if(remaining is >0){
            tip+=(batch?"\nCurrent batch · ~":view?.All!=null?"\nCurrent load · ~":"\nWhole list · ~")+WorkshopEstimate.Duration(remaining.Value)+" of active work";
            if(remaining<31536000 && clock.Pause=="")
                tip+="\nWithout further pauses · "+DisplayTime.Local(DateTimeOffset.UtcNow.AddSeconds(remaining.Value));
            if(view?.Current!=null)tip+=WorkshopVisitDetail(view.Current,view.At);
            else if(clock.WithPausesEta is {} projected && projected is >0 and <31536000)
                tip+="\nAt the observed break rate · ~"+WorkshopEstimate.Duration(projected)+" · "+DisplayTime.Local(DateTimeOffset.UtcNow.AddSeconds(projected));
            else if(clock.Breaks>0 && clock.Pause=="")tip+="\nA separate estimate with pauses needs one active hour and two completed breaks.";
        }else if(remaining==null)tip+=clock.Kind=="GBR"?
            "\nLearning pace from three bag gains and two minutes of active gathering.":
            "\nTiming needs two decreases in the remaining count and 20 seconds of work.";
        if(view?.All!=null)tip+="\n\n"+WorkshopGroupDetail(view);
        if(view?.Current!=null || view?.Total!=null)
            tip+="\nUses recorded returns and past visit times on this client. Excludes the trip back and future assignments.";
        else tip+="\nTimes on the icon exclude pauses.";
        tip+="\nTimed nodes and different materials can change the pace.";
        string name=batch?"Batch":clock.Kind=="Turn-ins"?"Queue":workshopSavedTotals?"GBR saved":workshopBagsOnly?"GBR bags":clock.Kind;
        string extra="";
        if(view?.All is {} all)
        {
            name="Load";
            extra=all.ActiveSeconds==null?"Group · learning":"Group "+WorkshopTimeText(all.ActiveSeconds,view.Total);
        }
        if(clock.Kind=="GBR" && workshopCoverage is {} coverage){
            tip+=$"\nMatching stock · bags {coverage.Bags:N0} · retainers {coverage.Retainers:N0}"+
                $" · saddlebags {coverage.Saddles:N0} · FC chest {coverage.Company:N0}"+
                $"\nCompanion · {coverage.Need:N0} still needed after recorded storage";
            if(coverage.Need<clock.Left){
                extra=coverage.Need==0?"Stock covers list":$"After stock · {coverage.Need:N0} left";
                if(remaining>0 && coverage.Need>0)tip+=" · ~"+WorkshopEstimate.Duration(remaining.Value*coverage.Need/clock.Left)+" active";
            }
            tip+="\nSaved pages can be incomplete or outdated. No withdrawal or change to the GatherBuddy list.";
        }
        return ($"{name} · {clock.Left:N0} left",eta,tip,extra);
    }
}
