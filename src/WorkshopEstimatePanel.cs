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
    private (string Key,long Left)? GatherTimerSample()
    {
        workshopBagsOnly=workshopOtherList=workshopSavedTotals=false;workshopCoverage=null;
        if(!FleetBagsLoaded()){workshopClockHint="Bags loading";return null;}
        var runtime=GatherRuntime();
        var manager=runtime?.GetProperty("GatherListsManager")?.GetValue(null);
        if(manager==null){workshopClockHint="List unavailable";return null;}
        var active=GatherEstimateReader.Targets(manager,"ActiveItems");
        var live=GatherEstimateReader.LiveCounter(runtime!.Assembly.GetType("GatherBuddy.AutoGather.Extensions.GatherableExtensions"));
        var count=WorkshopGatherRetainers(true,out _);
        var settings=runtime.GetProperty("Config")?.GetValue(null);
        var auto=settings==null?null:GatherEstimateReader.Member(settings,"AutoGatherConfig");
        bool allowRetainers=auto==null || GatherEstimateReader.Member(auto,"CheckRetainers") is not false;
        var stock=GatherTimerStock();
        (string Key,long Left) Read(GatherEstimateReader.Target[] targets)
        {
            var bags=new Dictionary<uint,long>();
            var retained=new Dictionary<uint,long>();
            workshopSavedTotals=workshopBagsOnly=false;
            var measured=GatherEstimateReader.Measure(targets,r=>{
                long local;
                try{local=live==null?WorkshopGatherBagCount(r.Id):live(r with{Count=false});}
                catch(TargetInvocationException){local=WorkshopGatherBagCount(r.Id);}
                bags[r.Id]=local;
                if(!allowRetainers || !r.Count)return local;
                if(count!=null){
                    try{
                        long total=live!=null?live(r):local+count(r.Id);
                        if(total>=local){retained[r.Id]=total-local;return total;}
                    }catch(Exception){ /* Optional plugin reloading. */ }
                }
                if(stock.Retainers.TryGetValue(r.Id,out var known)){
                    workshopSavedTotals=true;
                    return local+known;
                }
                workshopBagsOnly=true;
                return local;
            });
            workshopCoverage=GatherEstimateReader.Cover(targets,stock,bags,retained);
            return measured;
        }
        (string Key,long Left)? main=active is {Length:>0}?Read(active):null;
        if(main is {Left:>0})return main;
        if(GatherEstimateReader.Targets(manager,"FallbackItems") is {Length:>0} fallback){
            workshopOtherList=true;
            var next=Read(fallback);
            return ("fallback/"+next.Key,next.Left);
        }
        if(main!=null)return main;
        workshopClockHint=active==null?"List unavailable":"No active targets";
        return null;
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
            void ClearTimer()
            {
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
            bool wasLocal=workshopBagsOnly,wasSaved=workshopSavedTotals;
            if(kind=="Turn-ins"){
                int total=workshopBatchThrough??queue!.Items.Sum(e=>e.Quantity);
                sample=(total.ToString(),Math.Max(0,total-queue!.Completed));
            }else if(kind=="Artisan"){
                if(ArtisanRead("IsListPaused"))pause="Paused";
                sample=ArtisanProgress();
            }else{
                sample=GatherTimerSample();
                workshopClockRead=now.AddSeconds(sample==null?8:2);
            }
            if(sample is not {} progress){
                workshopClock=null;
                if(workshopClockHint=="")workshopClockHint="List unavailable";
                return;
            }
            if(current==null || current.Owner!=owner || current.Kind!=kind || current.Key!=progress.Key || wasLocal!=workshopBagsOnly || wasSaved!=workshopSavedTotals)
                workshopClock=current=new(owner,kind,progress.Key,progress.Left,now);
            current.Sample(now,progress.Left,pause,kind=="GBR"?workshopCoverage?.Bags:null);
        }catch(Exception){
            workshopClock=null;workshopClockHint="Counts unavailable";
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
        var remaining=clock.ActiveEta;
        string eta=clock.Pause!=""?clock.Pause:remaining is {} seconds?
            seconds==0?"Finishing…":"~"+WorkshopEstimate.Duration(seconds,true)+" active":clock.Learning;
        string units=clock.Kind=="GBR"?"units":clock.Kind=="Artisan"?"crafts":"projects";
        string source=workshopSavedTotals?" · live bags + saved retainer pages":workshopBagsOnly?" · bags only":"";
        string tip=$"{clock.Kind} · {clock.Left:N0} {units} left{source} · {WorkshopEstimate.Duration(clock.Active)} working · {WorkshopEstimate.Duration(clock.Breaks)} paused";
        if(workshopOtherList)tip+="\nGatherBuddy fallback list";
        if(clock.PerHour is {} rate)tip+=$"\nPace · {rate:N0} {units} per active hour";
        if(remaining is >0){
            tip+="\nWhole list · ~"+WorkshopEstimate.Duration(remaining.Value)+" of active work";
            if(remaining<31536000 && clock.Pause=="")
                tip+="\nWithout further pauses · "+DisplayTime.Local(DateTimeOffset.UtcNow.AddSeconds(remaining.Value));
            if(clock.WithPausesEta is {} projected && projected is >0 and <31536000)
                tip+="\nAt the observed break rate · ~"+WorkshopEstimate.Duration(projected)+" · "+DisplayTime.Local(DateTimeOffset.UtcNow.AddSeconds(projected));
            else if(clock.Breaks>0 && clock.Pause=="")tip+="\nA separate estimate with pauses needs one active hour and two completed breaks.";
        }else if(remaining==null)tip+=clock.Kind=="GBR"?
            "\nLearning pace from three bag gains and two minutes of active gathering.":
            "\nTiming needs two decreases in the remaining count and 20 seconds of work.";
        tip+="\nThe icon excludes pauses. Timed nodes and different materials can change the pace.";
        string name=workshopSavedTotals?"GBR saved":workshopBagsOnly?"GBR bags":clock.Kind;
        string extra="";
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
