using FFXIVClientStructs.FFXIV.Client.Game;
using Lumina.Excel.Sheets;
using A=EquinoxCompanion.SubmarineJobOptimizer;
using L=EquinoxCompanion.SubmarineLevelKits;
using P=EquinoxCompanion.SubmarineProgression;
using V=EquinoxCompanion.SubmarineVoyagePolicy;
using X=EquinoxCompanion.SubmarineExchange;

namespace EquinoxCompanion;

public sealed partial class Plugin
{
    private sealed class JobRun
    {
        public int Checked;
        public bool Scanned;
        public ChestStack[]? Available;
        public string Key="";
        public A.Request? Request;
        public Task<A.Result>? Search;
    }
    private sealed class JobChest(string stamp,A.Request[] requests,int home)
    {
        public readonly string Stamp=stamp;
        public readonly A.Request[] Requests=requests;
        public readonly int Home=home;
        public Task<ushort[]>? Shopping;
        public readonly HashSet<(uint Page,int Slot)> Reserved=[];
    }
    private string JobStamp(string fc,ShiftSub[] crew,P.Choice settings,int mask)=>
        string.Join("|",fc,P.Encode(settings),mask,LevelSetting(fc),config.AutoFitSubmarineUpgrades,
            config.RestockSubmarinesFromChest,string.Join(";",crew.Select(s=>
                $"{s.Boat.Slot}/{s.Boat.Registration}/{s.Boat.Rank}/{s.Boat.Mode}/{P.Code(s.Parts)}/"+
                config.VoyageOrders.GetValueOrDefault(X.TargetKey(fc,s.Boat)))));

    private bool SameJobs(string fc,string stamp)=>L.Automatic(LevelPreference(fc)) && SameSpareShift(fc,stamp);
    private bool SameSpareShift(string fc,string stamp)
    {
        if(!OwnFleetWorkshop() || CurrentSharedCharacter()?.FcId!=fc ||
            Handoff(fc) is not {Weekly:true,ShareParts:true} choice)return false;
        var crew=WorkshopShift(fc);
        var fleet=crew.Select(s=>s.Boat).ToArray();
        long now=DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        var shift=L.Automatic(LevelPreference(fc)) && config.AutoFitSubmarineUpgrades?
            P.JobShift(fleet,choice,CurrentSubCap(),now):P.PartShift(fleet,choice,CurrentSubCap(),now);
        return shift!=null && stamp==JobStamp(fc,crew,choice,shift.Mask);
    }

    private static int JobPairMask(A.Request q)=>(1<<q.Gil.Slot)|(1<<q.Level.Slot);
    private Dictionary<uint,int> JobReservations()
    {
        string fc=FrameCompany().ToString();
        var owner=Player.ContentId;
        var reserve=FrameSpareReserve(fc,owner);
        var counts=reserve.Outbound;
        foreach(var id in reserve.Local)counts[id]=counts.GetValueOrDefault(id)+1;
        var queue=config.WorkshopQueues.FirstOrDefault(q=>q.Character==owner);
        if(queue!=null){
            var plan=WorkshopPartPlan.Read(queue,WeeklyItem);
            for(ushort id=1;id<=40;id++){
                var item=WeeklyItem(id);
                if(item==0)continue;
                counts[item]=counts.GetValueOrDefault(item)+plan.Finished(item,WorkshopPurpose.FrameOriginal)+
                    plan.Finished(item,WorkshopPurpose.Upgrade);
            }
            foreach(var group in WeeklySparePlan.Changes(WeeklySparePlan.Latest(queue.UpgradeBatches))
                .Select(WeeklyItem).GroupBy(id=>id))counts[group.Key]=Math.Max(counts.GetValueOrDefault(group.Key),group.Count());
        }
        if(GetFleetView()?.Index is {} index){
            var (registered,unlocked)=index.RegistrationSlots(fc);
            int pending=Math.Max(0,Math.Min(4,(int)unlocked)-(int)registered);
            if(pending>0){
                foreach(var item in SubmarineKits.Items.Where(i=>i!=SubmarineKits.Credit))
                    counts[item]=Math.Max(counts.GetValueOrDefault(item),Math.Min(pending,RetrievalHeld(item)));
            }
        }
        return counts;
    }
    private int[] ReservedBagParts(int[] bags)=>Enumerable.Range(0,41)
        .Select(i=>i==0?0:Math.Max(0,WeeklyHeld((ushort)i)-bags[i])).ToArray();
    private int[] JobBagParts()
    {
        var quantities=new int[41];
        var reserved=JobReservations();
        for(ushort id=1;id<=40;id++)if(WeeklyItem(id)!=0)
            quantities[id]=Math.Max(0,WeeklyHeld(id)-reserved.GetValueOrDefault(WeeklyItem(id)));
        return quantities;
    }
    private unsafe A.Request[] DispatchJobs(FleetRun run,ShiftSub[] crew,P.Choice settings,P.Shift target,int[] bags)
    {
        var open=DataManager.GetExcelSheet<SubmarineExploration>().Where(s=>!s.StartingPoint && s.RowId is >0 and <=255 &&
            HousingManager.IsSubmarineExplorationUnlocked((byte)s.RowId)).Select(s=>(int)s.RowId).ToHashSet();
        byte milestone=V.SlotSectors.FirstOrDefault(id=>!HousingManager.IsSubmarineExplorationExplored(id));
        return JobRequests(run.Fc,crew,settings,target,open,milestone,new(bags,new int[41],0,config.AutoFitSubmarineUpgrades));
    }
    private bool PrepareJobParts(FleetRun run,DateTimeOffset now,P.Choice settings,P.Shift target,ShiftSub[] crew,Action<FleetStep,string> step)
    {
        var jobs=run.Jobs;
        long utc=now.ToUnixTimeSeconds();
        int home=0;
        foreach(var (g,l) in target.Pairs){
            int pair=(1<<g)|(1<<l);
            var members=crew.Where(s=>(pair&(1<<s.Boat.Slot))!=0).ToArray();
            if((jobs.Checked&pair)!=0 || members.Any(s=>run.Attempted.Contains(s.Name)))continue;
            if(members.Any(s=>s.Return<0) || !members.Any(s=>s.Return<=utc && InFleetRound(run,s.Name,s.Return,now)))continue;
            foreach(var s in members.Where(s=>s.Return<=utc)){
                home|=1<<s.Boat.Slot;
                run.WeeklyNames.Add(s.Name);
                if(V.PendingReport(s.Return,utc,run.Collected.Contains(s.Name)))run.WeeklyReports.Add(s.Name);
            }
        }
        if(home==0 || run.WeeklyReports.Count!=0)return false;
        var stamp=JobStamp(run.Fc,crew,settings,target.Mask);
        if(jobs.Search is {IsCompleted:false}){
            fleetMessage="2+2 · Comparing gil/day and EXP/day";return true;
        }
        var bags=JobBagParts();
        int room=FrameBags().Count(r=>r.Item==0);
        string key=stamp+"|"+home+"|"+room+"|"+string.Join(",",bags);
        if(!jobs.Scanned && config.RestockSubmarinesFromChest){
            jobs.Scanned=true;
            var pairs=DispatchJobs(run,crew,settings,target,bags).Where(q=>(JobPairMask(q)&home)!=0).ToArray();
            run.Upgrades=config.AutoFitSubmarineUpgrades?new([]){Jobs=new(stamp,pairs,home)}:new([]){SpareStamp=stamp};
            run.RestockGoals=[];
            run.Step=FleetStep.Restock;run.Deadline=now.AddMinutes(5);
            fleetMessage="2+2 · Checking FC chest for available parts";
            return true;
        }
        if(jobs.Search==null || jobs.Key!=key){
            var request=DispatchJobs(run,crew,settings,target,bags).First(q=>(JobPairMask(q)&home)!=0);
            var offers=config.RestockSubmarinesFromChest && jobs.Available!=null?SpareOffers(jobs.Available):null;
            request=request with{Items=request.Items with{Spares=offers,Room=room,ReservedBags=ReservedBagParts(bags)}};
            jobs.Key=key;jobs.Request=request;jobs.Search=Task.Run(()=>A.Live(request));
            fleetMessage="2+2 · Comparing available builds";return true;
        }
        var query=jobs.Request!;
        var completed=jobs.Search;
        jobs.Search=null;jobs.Request=null;
        int mask=JobPairMask(query);
        jobs.Checked|=mask;
        if(!completed.IsCompletedSuccessfully){
            _=completed.Exception;
            LogVoyage("","2+2 · Could not compare builds. Keeping fitted parts.");return true;
        }
        var result=completed.Result;
        var a=crew.First(s=>s.Boat.Slot==query.Gil.Slot);var b=crew.First(s=>s.Boat.Slot==query.Level.Slot);
        bool solo=query.SoloOrder!=null;
        string pairName=solo?a.Name:a.Name+" + "+b.Name;
        bool homeA=(home&(1<<a.Boat.Slot))!=0,homeB=(home&(1<<b.Boat.Slot))!=0;
        if(!solo)ObserveJobDecision(run.Fc,now,a,b,homeA,homeB,result);
        if(!solo && query.Items.Spares!=null)SpareNeeds(run,mask,result.Missing);
        if(result.Pick is not {} change){
            var note=pairName+" · "+(result.Missing.Length>0?SpareRequest(result.Missing):result.Note);
            weeklyPartNotes[run.Fc]=note;
            LogVoyage("",note);return true;
        }
        if(change.Linked && (!homeA || !homeB)){
            var first=homeA?a:b;var later=homeA?b:a;
            run.Attempted.Add(first.Name);
            weeklyReturns[(run.Fc,first.Name)]=(first.Return,later.Return,later.Name,settings.WeeklyFrom,LevelSetting(run.Fc),settings.WaitKey(utc));
            var note=$"2+2 · {first.Name} waiting for {later.Name} until {DisplayTime.Local(DateTimeOffset.FromUnixTimeSeconds(later.Return))} · shared parts";
            weeklyPartNotes[run.Fc]=note;LogVoyage(first.Name,note);return true;
        }
        var moves=change.Moves.Where(m=>(home&(1<<m.Slot))!=0).ToArray();
        if(moves.Length==0)return true;
        bool two=moves.Any(m=>m.Slot!=moves[0].Slot);
        var firstSub=two || moves[0].Slot==a.Boat.Slot?a:b;
        var inventory=moves.SelectMany(m=>new[]{m.From,m.To}).Distinct().ToDictionary(id=>id,WeeklyHeld);
        if(inventory.Keys.Any(id=>WeeklyItem(id)==0))return true;
        if(homeA && (!solo || query.SoloGil))LogVoyage(a.Name,"2+2 · "+JobSummary(change.BeforeGil,change.Gil,true));
        if(homeB && (!solo || !query.SoloGil))LogVoyage(b.Name,"2+2 · "+JobSummary(change.BeforeLevel,change.Level,false));
        run.ProposedExchange=new(run.Owner,firstSub.Boat.Slot,two?b.Boat.Slot:-1,firstSub.Boat.Registration,
            two?b.Boat.Registration:0,firstSub.Name,two?b.Name:"",firstSub.Parts,two?b.Parts:[],moves,inventory,!two)
            {JobStamp=stamp};
        if(!solo && BorrowForExchange(run,now,stamp,mask))return true;
        step(FleetStep.RotateParts,"2+2 · Fitting the selected builds for "+(two?pairName:firstSub.Name));
        return true;
    }

    // Read every permitted page before choosing a single withdrawal. A second pair
    // cannot reserve items the first pair needs. Loans are collected separately
    // after both partners are home and the exact exchange has been chosen.
    private void StartJobShopping(UpgradeVisit visit,JobChest work,DateTimeOffset now)
    {
        var bags=JobBagParts();
        var reserved=JobReservations();
        var chest=new int[41];
        for(ushort id=1;id<=40;id++){
            uint item=WeeklyItem(id);
            if(item==0)continue;
            chest[id]=visit.Stock.Where(s=>s.Item==item).Sum(s=>s.Quantity);
            int keep=Math.Max(0,reserved.GetValueOrDefault(item)-WeeklyHeld(id));
            if(id<=4 && work.Requests.Any(r=>r.SoloOrder==null) && WeeklyHeld(id)==0)keep=Math.Max(1,keep);
            foreach(var s in visit.Stock.Where(s=>s.Item==item).OrderByDescending(s=>s.CanDeposit)){
                if(keep<=0)break;
                work.Reserved.Add((s.Container,s.Slot));
                keep-=s.Quantity;chest[id]-=s.Quantity;
            }
        }
        if(!chest.Any(n=>n>0)){StopChest("FC chest checked · no additional permanent upgrades.");return;}
        int room=new uint[]{0,1,2,3}.SelectMany(ReadChestContainer).Count(s=>s.Item==0);
        if(room==0){StopChest("No bag space for submarine upgrades.");return;}
        chestPageIndex=0;
        var stock=new A.Stock(bags,chest,room,true){Spares=SpareOffers(visit.Stock),ReservedBags=ReservedBagParts(bags)};
        work.Shopping=Task.Run(()=>A.Shopping(work.Requests,work.Home,stock));
        chestDeadline=now.AddSeconds(40);
        chestStatus="2+2 · Comparing accessible FC chest parts";
    }
    private void FinishJobShopping(FleetRun run,UpgradeVisit visit,JobChest work,DateTimeOffset now)
    {
        var task=work.Shopping!;
        if(now>chestDeadline){StopChest("2+2 · Part comparison timed out.");return;}
        if(!task.IsCompleted || !FleetBagsLoaded() || StorageOperationsPending())return;
        work.Shopping=null;
        if(!task.IsCompletedSuccessfully || !JobBagParts().SequenceEqual(work.Requests[0].Items.Bags)){
            _=task.Exception;StopChest("2+2 · Check bag stock and retry the comparison.");return;
        }
        if(task.Result.Length==0){StopChest("2+2 · No chest parts needed.");return;}
        chestGoals=task.Result.GroupBy(id=>id).ToDictionary(g=>WeeklyItem(g.Key),g=>WeeklyHeld(g.Key)+g.Count());
        run.RestockGoals=new(chestGoals);
        chestPages=chestPages.Where(p=>visit.Stock.Any(s=>s.Container==p && chestGoals.ContainsKey(s.Item))).ToArray();
        if(chestPages.Length==0){StopChest("No accessible upgrade parts.");return;}
        chestPageIndex=0;
        BeginChestPage(now);
        chestStatus="2+2 · Collecting parts for the selected builds";
    }
}
