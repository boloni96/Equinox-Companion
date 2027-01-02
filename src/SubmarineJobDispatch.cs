using FFXIVClientStructs.FFXIV.Client.Game;
using Lumina.Excel.Sheets;
using A=EquinoxCompanion.SubmarineJobOptimizer;
using L=EquinoxCompanion.SubmarineLevelKits;
using P=EquinoxCompanion.SubmarineProgression;
using V=EquinoxCompanion.SubmarineVoyagePolicy;
using X=EquinoxCompanion.SubmarineExchange;
using Visits=EquinoxCompanion.SubmarinePartVisits;

namespace EquinoxCompanion;

public sealed partial class Plugin
{
    private sealed class JobRun
    {
        public int Checked;
        public readonly HashSet<string> Deferred = [];
        public readonly HashSet<string> SavedDeferred = [], Recheck = [];
        public readonly SubmarineJobSpares.PartCheck Parts=new();
        public SavedJobCheck? Preview;
        public bool Scanned;
        public uint ChestSpares;
        public ChestStack[]? Available;
        public DateTimeOffset? ConfirmedAt;
        public A.Stock? TrainingBags;
        public int[]? TrainingChest;
        public bool TrainingVerified;
        public string Key="";
        public A.Request? Request;
        public Task<A.Result>? Search;
    }
    private sealed record SavedJobCheck(string Key,Visits.Survey Pages,A.Stock Stock,uint Held,Task<bool> Work);
    private sealed class JobChest(string stamp,A.Request[] requests,int home)
    {
        public readonly string Stamp=stamp;
        public readonly A.Request[] Requests=requests;
        public readonly int Home=home;
        public string Label=>Stamp.StartsWith(CustomStampPrefix,StringComparison.Ordinal)?"Saved voyages":"2+2";
        public Task<ushort[]>? Shopping;
        public readonly A.PickupDemand Demand=new();
        public readonly HashSet<(uint Page,int Slot)> Reserved=[];
    }
    private string JobStamp(string fc,ShiftSub[] crew,P.Choice settings,int mask)=>
        string.Join("|",fc,P.Encode(settings),mask,LevelSetting(fc),PrioritizeGil(fc),config.AutoFitSubmarineUpgrades,
            config.RestockSubmarinesFromChest,string.Join(";",crew.Select(s=>
                $"{s.Boat.Slot}/{s.Boat.Registration}/{s.Boat.Rank}/{s.Boat.Mode}/{P.Code(s.Parts)}/"+
                config.VoyageOrders.GetValueOrDefault(X.TargetKey(fc,s.Boat)))));

    private P.Shift? LiveFittingShift(string fc,ShiftSub[] crew,P.Choice settings,long utc)=>
        P.FittingShift(crew.Select(s=>s.Boat).ToArray(),settings,CurrentSubCap(),utc,PrioritizeGil(fc),
            slot=>crew.First(s=>s.Boat.Slot==slot).Parts,slot=>crew.First(s=>s.Boat.Slot==slot).Return);

    private bool SameJobs(string fc,string stamp)=>stamp.StartsWith(CustomStampPrefix,StringComparison.Ordinal)
        ?config.AutoFitSubmarineUpgrades && OwnFleetWorkshop() && CurrentSharedCharacter()?.FcId==fc &&
            stamp==CustomStamp(fc,WorkshopShift(fc))
        :L.Automatic(LevelPreference(fc)) && SameSpareShift(fc,stamp);
    private bool SameSpareShift(string fc,string stamp)
    {
        if(!OwnFleetWorkshop() || CurrentSharedCharacter()?.FcId!=fc ||
            Handoff(fc) is not {Weekly:true,ShareParts:true} choice)return false;
        var crew=WorkshopShift(fc);
        var fleet=crew.Select(s=>s.Boat).ToArray();
        long now=DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        var shift=L.Automatic(LevelPreference(fc)) && config.AutoFitSubmarineUpgrades?
            LiveFittingShift(fc,crew,choice,now):P.PartShift(fleet,choice,CurrentSubCap(),now);
        return shift!=null && stamp==JobStamp(fc,crew,choice,shift.Mask);
    }

    private static int JobPairMask(A.Request q)=>(1<<q.Gil.Slot)|(1<<q.Level.Slot);
    private FrameReserve JobReservations(string fc,ulong owner,Dictionary<uint,int>? hard=null)
    {
        var reserve=FrameSpareReserve(fc,owner,dispatch:true);
        var counts=reserve.Outbound;
        // Only local weekly coverage is interchangeable. Orders, registrations,
        // crafting inputs and outstanding loans remain exact commitments.
        foreach(var ledger in config.VoyageSpareLoans.Values)
            foreach(var loan in ledger.Where(l=>l.Operator==owner))
                counts[loan.Item]=counts.GetValueOrDefault(loan.Item)+1;
        if(hard!=null)foreach(var entry in counts)hard[entry.Key]=entry.Value;
        var queue=config.WorkshopQueues.FirstOrDefault(q=>q.Character==owner);
        if(queue!=null){
            var plan=WorkshopPartPlan.Read(queue,WeeklyItem);
            bool remoteOnly=!queue.UpgradeBatches.Any(b=>b.Fits.Any(f=>f.Fc==fc));
            for(ushort id=1;id<=40;id++){
                var item=WeeklyItem(id);
                if(item==0)continue;
                counts[item]=counts.GetValueOrDefault(item)+plan.Finished(item,WorkshopPurpose.FrameOriginal)+
                    plan.Finished(item,WorkshopPurpose.Upgrade);
                if(hard!=null)hard[item]=hard.GetValueOrDefault(item)+plan.Finished(item,WorkshopPurpose.FrameOriginal)+(remoteOnly?plan.Finished(item,WorkshopPurpose.Upgrade):0);
            }
            foreach(var group in WeeklySparePlan.Changes(WeeklySparePlan.Latest(queue.UpgradeBatches))
                .Select(WeeklyItem).GroupBy(id=>id))counts[group.Key]=Math.Max(counts.GetValueOrDefault(group.Key),group.Count());
        }
        if(GetFleetView()?.Index is {} index){
            var (registered,unlocked)=index.RegistrationSlots(fc);
            int pending=Math.Max(0,Math.Min(4,(int)unlocked)-(int)registered);
            if(pending>0){
                foreach(var item in SubmarineKits.Items.Where(i=>i!=SubmarineKits.Credit)){
                    counts[item]=Math.Max(counts.GetValueOrDefault(item),pending);
                    if(hard!=null)hard[item]=Math.Max(hard.GetValueOrDefault(item),pending);
                }
            }
        }
        return reserve;
    }
    private A.Stock JobBagStock(uint? extraLocal=null)
    {
        string fc=FrameCompany().ToString();
        var bags=JobInventory(fc,Player.ContentId,WeeklyHeld,extraLocal??0);
        // Only an uninterrupted, completed scan/pickup by this operator can
        // back a fitting with a spare still in the chest. Never use a saved
        // survey as a receipt, or reuse a checked-out temporary loan.
        if(extraLocal==null || bags.LocalSpares==0 || !config.RestockSubmarinesFromChest ||
            fleetRun is not {} run || run.Fc!=fc || run.Owner!=Player.ContentId ||
            !run.Jobs.Scanned || run.Jobs.Available is not {} remaining ||
            run.Jobs.ConfirmedAt is not {} at || DateTimeOffset.UtcNow-at>TimeSpan.FromMinutes(5) ||
            CurrentSharedCharacter() is not {} member || member.FcId!=fc ||
            DisplayFleetAccess(member).ChestMask is not int rights)return bags;
        bool Verified(uint page)=>(rights & (1<<(int)(page-20000)))!=0 &&
            config.FleetChestPages.GetValueOrDefault($"fc:{fc}:{page}") is {Parts:not null,PartsPending:null};
        var loans=Loans(fc);
        var counts=SubmarineJobSpares.Remaining(remaining.Where(s=>!loans.Any(l=>l.Item==s.Item &&
            l.Page==s.Container && l.Slot==s.Slot)),fleetPartItems.Value,bags,Verified);
        return bags with{ConfirmedSpareStock=counts};
    }

    // A saved page can increase a reservation, but cannot release a duplicate
    // from bags. Match all available copies to the live visit after withdrawals.
    private A.Stock? SavedFarmStock(FleetRun run,A.Stock bags,DateTimeOffset now,out bool verified)
    {
        verified=false;
        if(!config.RestockSubmarinesFromChest || KnownUpgradeParts(run,now) is not {} pages)return null;
        var stock=Visits.Available(pages,bags,bags.Room,false,0);
        if(run.Jobs.Available is not {} left || run.Jobs.ConfirmedAt is not {} at ||
            now<at || now-at>TimeSpan.FromMinutes(5) || run.Owner!=Player.ContentId ||
            CurrentSharedCharacter() is not {} member || member.FcId!=run.Fc ||
            DisplayFleetAccess(member).ChestMask is not int mask)return stock;
        var counts=new int[41];
        var seen=new HashSet<(uint,int)>();
        foreach(var s in left){
            if(!SubmarinePartCopies.Single(s) || s.Container is <20000 or >20004 ||
                !fleetPartItems.Value.TryGetValue(s.Item,out var id) || !seen.Add((s.Container,s.Slot)))continue;
            int bit=1<<(int)(s.Container-20000);
            if((mask&pages.Mask&bit)==0 || config.FleetChestPages.GetValueOrDefault($"fc:{run.Fc}:{s.Container}")
                is not {Parts:not null,PartsPending:null})continue;
            counts[id]++;
        }
        verified=counts.SequenceEqual(stock.Chest);
        return stock;
    }

    private bool SavedTrainingCurrent(FleetRun run,DateTimeOffset now)
    {
        if(run.Jobs.TrainingBags is not {} before)return false;
        var bags=JobBagStock(run.Jobs.ChestSpares);
        if(!bags.SameBags(before))return false;
        var check=SavedFarmStock(run,bags,now,out bool verified);
        return (!run.Jobs.TrainingVerified || verified) &&
            (check?.Chest??[]).SequenceEqual(run.Jobs.TrainingChest??[]);
    }

    private A.Stock JobInventory(string fc,ulong owner,Func<ushort,int> quantity,uint extraLocal,ShiftSub[]? preview=null)
    {
        int[]? claims=null;
        if(config.AutoFitSubmarineUpgrades && deliveryRun.Length==0 &&
            Handoff(fc) is {Weekly:true,ShareParts:true} && L.Automatic(LevelPreference(fc)) &&
            config.WorkshopQueues.FirstOrDefault(q=>q.Character==owner) is {UpgradeBatches.Length:>0} queue &&
            (preview!=null || Player.IsLoaded && Player.ContentId==owner && OwnFleetWorkshop() &&
                FrameCompany().ToString()==fc)){
            var recipient=queue.UpgradeBatches.Reverse().SelectMany(b=>b.Companies).FirstOrDefault(c=>c.Fc==fc)?.Recipient;
            if(!string.IsNullOrEmpty(recipient) && DeliveryCharacter(recipient) is {} op &&
                op.ContentId==owner.ToString() && op.FcId==fc && op.FcMember!=false)
                claims=WeeklySparePlan.LocalFittings(queue,fc,recipient,(preview??WorkshopShift(fc))
                    .Select(s=>(s.Boat.Slot,s.Boat.Registration,s.Parts)).ToArray());
        }
        if(config.AutoFitSubmarineUpgrades && deliveryRun.Length==0 && Handoff(fc) is {Weekly:true,ShareParts:true}
            && L.Automatic(LevelPreference(fc)) && Player.IsLoaded && Player.ContentId==owner &&
            FrameCompany().ToString()==fc && (preview!=null || OwnFleetWorkshop())){
            var actual=(preview??WorkshopShift(fc)).Select(s=>s.Parts).ToArray();
            if(actual.Length==4 && actual.All(SubmarineExchange.Valid)){
                var due=WorkshopHomeStock.Reserve(actual,LevelPreference(fc));
                claims??=new int[41];
                for(int id=1;id<=40;id++)claims[id]=Math.Max(claims[id],due[id]);
            }
        }
        Dictionary<uint,int>? hard=claims==null?null:new();
        int[]? protectedCounts=hard==null?null:new int[41];
        var reserved=JobReservations(fc,owner,hard);
        var held=new int[41];
        var committed=new int[41];
        for(ushort id=1;id<=40;id++){
            var item=WeeklyItem(id);
            if(item==0)continue;
            held[id]=quantity(id);
            committed[id]=reserved.Outbound.GetValueOrDefault(item);
            if(hard!=null)protectedCounts![id]=hard.GetValueOrDefault(item);
            if(!reserved.Local.Contains(item))continue;
            if(id<=20)extraLocal|=SubmarineJobSpares.Flag(id);
            else{
                committed[id]++;
                if(protectedCounts!=null)protectedCounts[id]++;
            }
        }
        return SubmarineJobSpares.Inventory(held,committed,extraLocal,config.AutoFitSubmarineUpgrades,claims,protectedCounts);
    }
    private int[] JobSpareOffers(ChestStack[] available,A.Stock bags)
    {
        var offers=SpareOffers(available);
        // A loan needs an unambiguous receipt. A same-name part already in
        // bags but reserved for an order cannot stand in for the chest copy.
        for(ushort id=1;id<=20;id++)
            if(offers[id]!=0 && bags.Bags[id]==0 && WeeklyHeld(id)>0)offers[id]=0;
        return offers;
    }
    private unsafe A.Request[] DispatchJobs(FleetRun run,ShiftSub[] crew,P.Choice settings,P.Shift target,A.Stock stock)
    {
        var open=DataManager.GetExcelSheet<SubmarineExploration>().Where(s=>!s.StartingPoint && s.RowId is >0 and <=255 &&
            HousingManager.IsSubmarineExplorationUnlocked((byte)s.RowId)).Select(s=>(int)s.RowId).ToHashSet();
        byte milestone=V.SlotSectors.FirstOrDefault(id=>!HousingManager.IsSubmarineExplorationExplored(id));
        return JobRequests(run.Fc,crew,settings,target,open,milestone,stock);
    }
    private bool PrepareJobParts(FleetRun run,DateTimeOffset now,P.Choice settings,P.Shift target,ShiftSub[] crew,Action<FleetStep,string> step)
    {
        var jobs=run.Jobs;
        long utc=now.ToUnixTimeSeconds();
        int home=0;
        foreach(var (g,l) in target.Pairs){
            int pair=(1<<g)|(1<<l);
            var members=crew.Where(s=>(pair&(1<<s.Boat.Slot))!=0).ToArray();
            // The second report can arrive while a different pair is being
            // serviced on this same visit. Re-open only our own deferred work.
            foreach(var early in members){
                var key=(run.Fc,early.Name);
                bool recorded=weeklyReturns.TryGetValue(key,out var wait);
                // The tour can prune a due timer before this visit finishes.
                if(!recorded && !jobs.Deferred.Contains(early.Name))continue;
                var other=members.FirstOrDefault(s=>s.Name==wait.Partner);
                if(recorded && other!=null && other.Return==wait.Until && utc<wait.Until && early.Return==wait.Return &&
                    wait.Anchor==settings.WeeklyFrom && wait.Mask==settings.WaitKey(utc) &&
                    wait.Level==LevelSetting(run.Fc)){
                    jobs.Deferred.Add(early.Name);
                    run.Attempted.Add(early.Name);
                    continue;
                }
                weeklyReturns.Remove(key);
                jobs.Deferred.Remove(early.Name);
                run.Attempted.Remove(early.Name);
                jobs.Checked&=~pair;
                jobs.Scanned=false;
                jobs.Available=null;
            }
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
        return CompareJobParts(run,now,crew,home,stamp,step,
            stock=>DispatchJobs(run,crew,settings,target,stock).Where(q=>(JobPairMask(q)&home)!=0).ToArray(),settings);
    }

    // Resolve one fitting at a time. Preview the whole group for the chest trip,
    // then rebuild the next request from actual inventory after every receipt.
    private bool CompareJobParts(FleetRun run,DateTimeOffset now,ShiftSub[] crew,int home,string stamp,
        Action<FleetStep,string> step,Func<A.Stock,A.Request[]> capture,P.Choice? weekly)
    {
        var jobs=run.Jobs;
        bool custom=weekly==null;
        string label=custom?"Saved voyages":"2+2";
        var settings=weekly.GetValueOrDefault();
        long utc=now.ToUnixTimeSeconds();
        if(jobs.Search is {IsCompleted:false} || jobs.Preview is {Work.IsCompleted:false}){
            fleetMessage=custom?"Saved voyages · Comparing rewards and EXP/day":"2+2 · Comparing gil/day and EXP/day";return true;
        }
        var stock=JobBagStock(jobs.ChestSpares);
        int room=FrameBags().Count(r=>r.Item==0);
        string key=stamp+"|"+home+"|"+room;
        if(jobs.Search==null || jobs.Key!=key || jobs.Request==null || !stock.SameBags(jobs.Request.Items)){
            var pairs=capture(stock);
            if(custom)foreach(var s in crew)
                if((home&(1<<s.Boat.Slot))!=0 && !pairs.Any(q=>q.Level.Slot==s.Boat.Slot) &&
                    (!P.Leveling(s.Boat.Mode) || SavedLevelOrder(run.Fc,s,crew))){
                    run.UpgradeChecked.Add(s.Name);
                    LogVoyage(s.Name,"Saved voyages · Check rank, pinned builds or loot data. Keeping fitted parts.");
                }
            if(pairs.Length==0)return false;
            if(!jobs.Scanned && config.RestockSubmarinesFromChest){
                var previous=jobs.Preview;
                jobs.Preview=null;
                if(previous!=null)_=previous.Work.Exception;
                var saved=KnownUpgradeParts(run,now);
                string? skip=null;
                if(custom && room==0)skip="no bag space for more parts";
                else if(saved==null && jobs.Parts.JustChecked(now))
                    skip=$"no parts on {jobs.Parts.Read} tabs just checked";
                else if(saved!=null){
                    if(saved.Empty)skip=$"no parts in {saved.Tabs} saved FC tab(s)";
                    else{
                        uint held=0;
                        for(ushort id=1;id<=20;id++)if(WeeklyHeld(id)>0)held|=SubmarineJobSpares.Flag(id);
                        if(previous==null || previous.Key!=key || !saved.Same(previous.Pages) ||
                           !stock.SameBags(previous.Stock) || previous.Held!=held){
                            var supply=Visits.Available(saved,stock,room,pairs.Any(q=>q.SoloOrder==null),held);
                            jobs.Preview=new(key,saved,stock,held,Task.Run(()=>Visits.Needed(pairs,home,supply)));
                            fleetMessage=label+" · Comparing saved FC parts with bags and fitted builds";
                            return true;
                        }
                        if(custom && !previous.Work.IsCompletedSuccessfully)
                            skip="saved parts comparison unavailable";
                        else if(previous.Work.IsCompletedSuccessfully && !previous.Work.Result)
                            skip=$"no useful pickup in {saved.Tabs} saved FC tab(s)";
                    }
                }
                if(skip==null){
                    jobs.Scanned=true;
                    run.Upgrades=config.AutoFitSubmarineUpgrades?new([]){Jobs=new(stamp,pairs,home)}:new([]){SpareStamp=stamp};
                    run.RestockGoals=[];
                    run.Step=FleetStep.Restock;run.Deadline=now.AddMinutes(5);
                    fleetMessage=label+" · Checking FC chest for available parts";
                    LogVoyage("",fleetMessage+(saved==null?" · incomplete or outdated records":" · verifying possible upgrade or loan"));
                    return true;
                }
                LogVoyage("",label+" · Skipped FC chest visit · "+skip);
            }
            var request=pairs[0];
            var offers=config.RestockSubmarinesFromChest && jobs.Available!=null?JobSpareOffers(jobs.Available,stock):null;
            request=request with{Home=home,Items=stock with{Spares=offers,Room=room}};
            A.Stock? survey=null;
            bool verified=false;
            if(custom && request.Custom==null){
                survey=SavedFarmStock(run,request.Items,now,out verified);
                jobs.TrainingBags=request.Items;
                jobs.TrainingChest=survey?.Chest;
                jobs.TrainingVerified=verified;
            }else if(request.GilPriority!=0 && config.RestockSubmarinesFromChest &&
                KnownUpgradeParts(run,now) is {Empty:false} records){
                uint held=0;
                for(ushort id=1;id<=20;id++)if(WeeklyHeld(id)>0)held|=SubmarineJobSpares.Flag(id);
                survey=Visits.Available(records,stock,room,request.SoloOrder==null,held);
            }
            jobs.Key=key;jobs.Request=request;jobs.Search=Task.Run(()=>custom?
                A.SavedDeparture(request,request.Partners,home,survey,verified).Result:A.Departure(request,survey));
            fleetMessage=label+" · Comparing available builds";return true;
        }
        var query=jobs.Request!;
        var completed=jobs.Search;
        jobs.Search=null;jobs.Request=null;
        int mask=JobPairMask(query);
        if(custom)run.UpgradeChecked.Add(crew.First(s=>s.Boat.Slot==query.Level.Slot).Name);
        else jobs.Checked|=mask;
        if(!completed.IsCompletedSuccessfully){
            _=completed.Exception;
            LogVoyage("",label+" · Could not compare builds. Keeping fitted parts.");return true;
        }
        var result=completed.Result;
        var a=crew.First(s=>s.Boat.Slot==query.Gil.Slot);
        var b=crew.First(s=>s.Boat.Slot==(custom && result.PartnerSlot>=0?result.PartnerSlot:query.Level.Slot));
        bool solo=query.SoloOrder!=null;
        string pairName=solo && a==b?a.Name:a.Name+" + "+b.Name;
        bool homeA=(home&(1<<a.Boat.Slot))!=0,homeB=(home&(1<<b.Boat.Slot))!=0;
        if(!solo)ObserveJobDecision(run.Fc,now,a,b,homeA,homeB,result);
        if(!solo && query.Items.Spares!=null)SpareNeeds(run,mask,result.Missing);
        if(result.Pick is not {} change){
            var note=pairName+" · "+(result.Missing.Length>0?SpareRequest(result.Missing):result.Note);
            if(!custom)weeklyPartNotes[run.Fc]=note;
            LogVoyage("",custom?label+" · "+note:note);return true;
        }
        if(change.Linked && (!homeA || !homeB)){
            var first=homeA?a:b;var later=homeA?b:a;
            if(custom){
                if(!homeA || b.Return<=utc || run.Jobs.Recheck.Contains(a.Name)){
                    LogVoyage(a.Name,"Custom plan · Partner changed, rechecking available builds.");
                    return true;
                }
                savedVoyageWaits[(run.Fc,a.Name)]=new(a.Return,b.Return,b.Name,a.Boat.Mode,b.Boat.Mode,
                    Paths:WaitPaths(a.Boat.Mode,b.Boat.Mode));
                jobs.SavedDeferred.Add(a.Name);
                run.Attempted.Add(a.Name);
                LogVoyage(a.Name,$"Custom plan · Waiting for {b.Name} until {DisplayTime.Local(DateTimeOffset.FromUnixTimeSeconds(b.Return))} · {P.Code(change.Level.Parts)} · {result.Note}");
                return true;
            }
            if(X.WaitUntil(first.Return,later.Return,utc,true)==0){
                jobs.Checked&=~mask;
                return true;
            }
            run.Attempted.Add(first.Name);
            jobs.Deferred.Add(first.Name);
            weeklyReturns[(run.Fc,first.Name)]=(first.Return,later.Return,later.Name,settings.WeeklyFrom,LevelSetting(run.Fc),settings.WaitKey(utc));
            var note=$"2+2 · {first.Name} waiting for {later.Name} until {DisplayTime.Local(DateTimeOffset.FromUnixTimeSeconds(later.Return))} · shared parts";
            weeklyPartNotes[run.Fc]=note;LogVoyage(first.Name,note);return true;
        }
        var moves=change.Moves.Where(m=>(home&(1<<m.Slot))!=0).ToArray();
        if(moves.Length==0)return true;
        // A complete bag build can still use a bound duplicate from a saved
        // tab. Ask for a live check before recording any exchange or loan.
        if(!jobs.Scanned && CheckBoundParts(run,now,SubmarinePartCopies.StartingCopies(moves)
            .SelectMany(p=>Enumerable.Repeat(WeeklyItem(p.Key),p.Value)))){
            jobs.Scanned=true;
            if(custom)run.UpgradeChecked.Remove(a.Name);
            else jobs.Checked&=~mask;
            run.Upgrades=config.AutoFitSubmarineUpgrades?new([]){Jobs=new(stamp,capture(stock)
                .Where(q=>(JobPairMask(q)&home)!=0).ToArray(),home)}:new([]){SpareStamp=stamp};
            run.RestockGoals=[];
            run.Step=FleetStep.Restock;run.Deadline=now.AddMinutes(5);
            fleetMessage=label+" · Checking recorded FC parts for bound copies";
            LogVoyage("",fleetMessage);
            return true;
        }
        bool two=moves.Any(m=>m.Slot!=moves[0].Slot);
        var firstSub=two || moves[0].Slot==a.Boat.Slot?a:b;
        var inventory=moves.SelectMany(m=>new[]{m.From,m.To}).Distinct().ToDictionary(id=>id,WeeklyHeld);
        if(change.Replacements is {} swaps)
            foreach(var id in swaps.Values)inventory.TryAdd(id,WeeklyHeld(id));
        if(inventory.Keys.Any(id=>WeeklyItem(id)==0))return true;
        if(custom && query.Custom==null)
            LogVoyage(a.Name,"Saved voyage · farming parts reserved · "+JobSummary(change.BeforeLevel,change.Level,false));
        else if(custom)LogVoyage(a.Name,$"{query.SoloOrder} · {P.Code(a.Parts)} → {P.Code(change.Level.Parts)} · {result.Note}");
        else{
            if(homeA && (!solo || query.SoloGil))LogVoyage(a.Name,"2+2 · "+JobSummary(change.BeforeGil,change.Gil,true));
            if(homeB && (!solo || !query.SoloGil))LogVoyage(b.Name,"2+2 · "+JobSummary(change.BeforeLevel,change.Level,false));
        }
        run.ProposedExchange=new(run.Owner,firstSub.Boat.Slot,two?b.Boat.Slot:-1,firstSub.Boat.Registration,
            two?b.Boat.Registration:0,firstSub.Name,two?b.Name:"",firstSub.Parts,two?b.Parts:[],moves,inventory,!two)
            {JobStamp=stamp,SpareChanges=change.Replacements};
        if(!solo && BorrowForExchange(run,now,stamp,mask))return true;
        step(FleetStep.RotateParts,label+" · Fitting the selected builds for "+(two?pairName:firstSub.Name));
        return true;
    }

    // Read every permitted page before choosing a single withdrawal. A second pair
    // cannot reserve items the first pair needs. Loans are collected separately
    // after both partners are home and the exact exchange has been chosen.
    private void StartJobShopping(FleetRun run,UpgradeVisit visit,JobChest work,DateTimeOffset now)
    {
        run.Jobs.ConfirmedAt=null;
        var bags=JobBagStock();
        if(!bags.SameBags(work.Requests[0].Items)){StopChest(work.Label+" · Stock or reservations changed.");return;}
        var chest=new int[41];
        bool paired=work.Requests.Any(r=>r.SoloOrder==null);
        for(ushort id=1;id<=40;id++){
            uint item=WeeklyItem(id);
            if(item==0)continue;
            chest[id]=visit.Stock.Where(s=>s.Item==item).Sum(s=>s.Quantity);
            int keep=chest[id]-bags.AvailableChest(id,chest[id]);
            if(id<=4 && paired && chest[id]>keep && WeeklyHeld(id)==0)
                run.Jobs.ChestSpares|=SubmarineJobSpares.Flag(id);
            foreach(var s in visit.Stock.Where(s=>s.Item==item).OrderByDescending(s=>s.CanDeposit)){
                if(keep<=0)break;
                work.Reserved.Add((s.Container,s.Slot));
                keep-=s.Quantity;chest[id]-=s.Quantity;
            }
        }
        var available=visit.Stock.Where(s=>!work.Reserved.Contains((s.Container,s.Slot))).ToArray();
        run.Jobs.Available=available;
        if(!chest.Any(n=>n>0)){StopChest("FC chest checked · no additional permanent upgrades.");return;}
        int room=new uint[]{0,1,2,3}.SelectMany(ReadChestContainer).Count(s=>s.Item==0);
        if(room==0){run.Jobs.ConfirmedAt=now;StopChest("No bag space for submarine upgrades.");return;}
        chestPageIndex=0;
        var stock=bags with{Chest=chest,Room=room,Spares=JobSpareOffers(available,bags),
            LocalSpares=bags.LocalSpares|run.Jobs.ChestSpares};
        work.Shopping=Task.Run(()=>A.Shopping(work.Requests,work.Home,stock,work.Demand));
        chestDeadline=now.AddSeconds(40);
        chestStatus=work.Label+" · Comparing accessible FC chest parts";
    }
    private void FinishJobShopping(FleetRun run,UpgradeVisit visit,JobChest work,DateTimeOffset now)
    {
        var task=work.Shopping!;
        if(now>chestDeadline){StopChest(work.Label+" · Part comparison timed out.");return;}
        if(!task.IsCompleted || !FleetBagsLoaded() || StorageOperationsPending())return;
        work.Shopping=null;
        if(!task.IsCompletedSuccessfully || !JobBagStock().SameBags(work.Requests[0].Items)){
            _=task.Exception;StopChest(work.Label+" · Check bag stock and retry the comparison.");return;
        }
        chestGoals=task.Result.GroupBy(id=>id).ToDictionary(g=>WeeklyItem(g.Key),g=>WeeklyHeld(g.Key)+g.Count());
        var bags=FrameBags();
        var required=work.Demand.Fitting.GroupBy(WeeklyItem).ToDictionary(g=>g.Key,g=>g.Count());
        SubmarinePartCopies.PreferBound(chestGoals,required,bags,run.Jobs.Available??[],
            bags.Count(s=>s.Item==0)-task.Result.Length-work.Demand.LoanSpace);
        if(chestGoals.Count==0){run.Jobs.ConfirmedAt=now;StopChest(work.Label+" · No chest parts needed.");return;}
        run.RestockGoals=new(chestGoals);
        BeginPartWithdrawal(run,run.Jobs.Available??[],bags,now);
        chestStatus=work.Label+" · Collecting parts for the selected builds";
    }
}
