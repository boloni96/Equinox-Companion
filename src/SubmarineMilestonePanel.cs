using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Colors;
using Lumina.Excel.Sheets;
using A=EquinoxCompanion.SubmarineJobOptimizer;
using B=EquinoxCompanion.SubmarineBuildSearch;
using D=EquinoxCompanion.SubmarineDelivery;
using F=EquinoxCompanion.SubmarineMilestones;
using L=EquinoxCompanion.SubmarineLevelKits;
using P=EquinoxCompanion.SubmarineProgression;
using V=EquinoxCompanion.SubmarineVoyagePolicy;
using W=EquinoxCompanion.WeeklySparePlan;
using X=EquinoxCompanion.SubmarineExchange;

namespace EquinoxCompanion;

public sealed partial class Plugin
{
    private sealed class RankPreview
    {
        internal string Company="",Stamp="",Source="";
        internal string Pairing="",Selected="";
        internal P.Choice? Strategy;
        internal D.Contact[] Operators=[];
        internal string StockSummary="";
        internal string Operator="",ChestCoverage="";
        internal string[] Locations=[];
        internal List<object>? RecordedStock; // structured copies only for a diagnostic export
        internal bool Custom;
        internal F.Holder[] Holders=[];
        internal bool Verified;
        internal long Check,Drawn;
        internal Task<F.Row[]>? Work;
        internal CancellationTokenSource? Cancel;
    }
    private readonly RankPreview rankPreview=new();

    // Only read an EXP observation for this departure. Idle cached rows have
    // no registration ID, so they cannot identify a replacement vessel.
    private long? StartingExp(string fc,P.Boat b,long returns,CachedSubmarine? saved,long required)
    {
        if(config.FleetRankReadings.GetValueOrDefault(fc+"/"+b.Slot) is {} live &&
            live.Registration==b.Registration && live.Return==returns && live.Rank==b.Rank &&
            live.Needed==required && live.Experience>=0 && live.Experience<required)return live.Experience;
        if(saved is {} cache && returns>0 && cache.ReturnTime==returns &&
            cache.Rank==b.Rank && cache.NextLevelExp==required && cache.CurrentExp<required)return cache.CurrentExp;
        return null;
    }

    // One operator per FC. Never pool the characters' bags or mix permissions.
    // Capture once on open, a new voyage or explicit refresh, never per frame.
    private A.Stock? RankPreviewStock(FleetView view,string fc,DateTimeOffset now,out string label,RankPreview? panel,RosterSub[] crew)
    {
        if(view.Roster is not {} roster){label="Fitted parts only · check FC operator";return null;}
        var contacts=D.Contacts(roster);
        var viewer=Player.IsLoaded?contacts.FirstOrDefault(c=>c.Character.ContentId==Player.ContentId.ToString()):null;
        var candidates=contacts.Where(c=>c.Character.FcId==fc && c.Character.FcMember!=false &&
                ulong.TryParse(c.Character.ContentId,out var id) && id!=0 && FleetOperator(c.Character).Voyages)
            .OrderByDescending(c=>FleetOperator(c.Character).VerifiedVoyages)
            .ThenByDescending(c=>c.Character.FcMaster || PairedMasterId(fc,c.Character.World)==c.Id)
            .ThenBy(c=>c.Floater).ThenBy(c=>c.Label).ThenBy(c=>c.Id).ToArray();
        if(panel!=null){
            panel.Operators=candidates;
            if(!candidates.Any(c=>c.Id==panel.Selected))panel.Selected="";
        }
        var saved=config.WorkshopQueues.FirstOrDefault(q=>q.Character==Player.ContentId)?.UpgradeBatches
            .Reverse().SelectMany(b=>b.Companies).FirstOrDefault(c=>c.Fc==fc)?.Recipient;
        var tour=fleetTour?.Pairing==config.PairingKey?fleetTour.Operators.GetValueOrDefault(fc)?.Id:null;
        var op=F.ForecastOperator(fc,candidates,viewer,tour,saved,panel?.Selected)?.Character;
        if(op==null || !ulong.TryParse(op.ContentId,out ulong owner) || owner==0){
            if(panel!=null)CapturePartLocations(panel,fc,contacts,null,[],false,now,roster,RecordedSparePages());
            label="Fitted parts only · check FC operator";return null;
        }
        bool live=Player.IsLoaded && Player.ContentId==owner && FrameCompany().ToString()==fc && FleetBagsLoaded();
        var held=new Dictionary<uint,int>();
        int room=0;
        label=op.Name;
        if(panel!=null)panel.Operator=op.Name+" @ "+op.World;
        bool verified=true;
        if(live){
            foreach(var s in FrameBags()){
                if(s.Item==0)room++;
                else if(!s.Hq)held[s.Item]=held.GetValueOrDefault(s.Item)+s.Quantity;
            }
            label+=" · live bags";
        }else{
            var history=deliveryStockCache.Read(roster,DiscoveryReads(),false);
            var (oldest,known)=history.Bags.PartBags(op.Id);
            if(W.Fresh(oldest,now)){
                foreach(var s in known)held[s.ItemId]=held.GetValueOrDefault(s.ItemId)+s.Quantity;
                label+=" · saved bags";
            }else {label+=" · bags unverified";verified=false;}
            if(history.Supplies.TryGetValue(op.Id,out var supply) && supply.Data.FcId==fc && W.Fresh(supply.ObservedAt,now))
                room=Math.Max(0,supply.Data.InventorySpace);
            else if(config.RestockSubmarinesFromChest){label+=" · space unknown";verified=false;}
        }
        var pages=panel!=null || config.RestockSubmarinesFromChest?RecordedSparePages():null;
        if(panel!=null)CapturePartLocations(panel,fc,contacts,op,held,live,now,roster,pages!);
        var bags=JobInventory(fc,owner,id=>held.GetValueOrDefault(WeeklyItem(id)),0,
            crew.Select(s=>new ShiftSub(s.Row.Name,s.Boat,s.Parts,s.Row.Return)).ToArray());
        if(!config.RestockSubmarinesFromChest){
            if(panel!=null)panel.Verified=verified;
            return bags with{Room=room};
        }
        var access=DisplayFleetAccess(op);
        if(access.ChestMask is not int mask || mask==0 || !W.Fresh(access.ChestAt,now)){
            label+=" · check FC chest access";
            return bags with{Room=room};
        }
        var lookup=Enumerable.Range(1,40).Select(i=>(Id:(ushort)i,Item:WeeklyItem((ushort)i)))
            .Where(p=>p.Item>0).ToDictionary(p=>p.Item,p=>p.Id);
        // Rank limits the number of visible tabs. Never infer withdrawal
        // rights from rank or discard a later observation of a new tab.
        var scope=pages!.Scope(fc,op.World,mask,now);
        mask=scope.Mask??mask;
        var chest=pages.Accessible(fc,mask,now);
        var scan=pages.Read(fc,true,mask,lookup,now,true);
        int recent=scan.Count-System.Numerics.BitOperations.PopCount((uint)scan.OldTabs);
        if(panel!=null){
            panel.Verified=verified && scan.Expected>0 && recent==scan.Expected;
            panel.ChestCoverage=scope.Coverage(recent,scan.Expected);
        }
        label+=$" · saved FC tabs {recent}/{scan.Expected}";
        var offers=scan.Offers;
        uint local=bags.LocalSpares;
        foreach(var (item,id) in lookup){
            int available=bags.AvailableChest(id,chest.GetValueOrDefault(item));
            bags.Chest[id]=available;
            if(available==0 || bags.Bags[id]==0 && held.ContainsKey(item))offers[id]=0;
            if(id<=4 && available>0 && !held.ContainsKey(item) && Handoff(fc)!=null)local|=SubmarineJobSpares.Flag(id);
        }
        return bags with{Room=room,Spares=offers,LocalSpares=local};
    }

    // Physical observations are useful even if this operator cannot withdraw
    // them. These display counts never flow back into the fitting inventory.
    private void CapturePartLocations(RankPreview state,string fc,D.Contact[] contacts,SharedCharacter? op,
        Dictionary<uint,int> held,bool live,DateTimeOffset now,SharedRoster roster,W.Pages pages)
    {
        var records=deliveryStockCache.Read(roster,DiscoveryReads(),false).Bags;
        var parts=Enumerable.Range(1,40).Select(i=>WeeklyItem((ushort)i)).Where(id=>id>0).ToHashSet();
        var lines=new List<string>();
        state.RecordedStock?.Clear();
        int Add(string name,IEnumerable<StorageStack> stocks,string info,bool showEmpty=false,int? tab=null,
            DateTimeOffset? observedAt=null){
            var rows=stocks.Where(s=>!s.Hq && s.Quantity>0 && parts.Contains(s.ItemId))
                .GroupBy(s=>s.ItemId).Select(g=>new{itemId=g.Key,name=SearchItemName(g.Key),quantity=g.Sum(s=>s.Quantity)}).ToArray();
            int count=rows.Sum(p=>p.quantity);
            if(count!=0 || showEmpty){
                state.RecordedStock?.Add(new{location=name,tab,observedAt,info,parts=rows});
                lines.Add(name+" · "+info+(count>0?"\n"+string.Join(", ",
                    rows.Select(p=>$"{p.quantity} × {p.name}")):" · no parts recorded"));
            }
            return count;
        }
        string Age(DateTimeOffset? at)=>at==null?"incomplete":
            (state.RecordedStock==null?DisplayTime.Local(at.Value):AutomationReport.At(at.Value.ToUnixTimeSeconds()))+
            (W.Fresh(at,now)?"":" · stale");
        int bagCount=0,chestCount=0,others=0;
        if(op!=null){
            if(live)bagCount=Add(op.Name,held.Where(p=>parts.Contains(p.Key))
                .Select(p=>new StorageStack(p.Key,p.Value,false,"")),"live bags",true);
            else{
                var (oldest,known)=records.PartBags(op.Id);
                bagCount=Add(op.Name,known,"saved bags · "+Age(oldest),true,observedAt:oldest);
            }
        }
        var access=op==null?null:DisplayFleetAccess(op);
        var scope=pages.Scope(fc,op?.World??"",access?.ChestMask,now);
        int tabs=scope.Unlocked==0?5:scope.Unlocked;
        state.ChestCoverage=!config.RestockSubmarinesFromChest?"FC chest restock off":"Check FC chest access";
        for(int tab=0;tab<tabs;tab++){
            var (at,stacks)=pages.Latest($"fc:{fc}:{20000+tab}");
            string reason=!config.RestockSubmarinesFromChest?"restock off":
                access?.ChestMask is not int rights || !W.Fresh(access.ChestAt,now)?"check access":
                (rights&(1<<tab))==0?"no withdrawal access":"";
            string note=stacks==null?"scan needed":Age(at);
            chestCount+=Add($"FC tab {tab+1}",stacks??[],note+(reason==""?"":" · "+reason),true,tab+1,at==default?null:at);
        }
        var holders=new List<F.Holder>();
        var seen=new HashSet<ulong>();
        if(op!=null && ulong.TryParse(op.ContentId,out var operatorId))seen.Add(operatorId);
        foreach(var member in contacts.Where(c=>c.Character.FcId==fc && c.Character.FcMember!=false &&
            c.Character.Id!=op?.Id && (op==null || c.Character.ContentId!=op.ContentId))){
            var (oldest,known)=records.PartBags(member.Id);
            var name=member.Label+(member.Floater?" · floater":"");
            if(Add(name,known,Age(oldest)+" · separate bags",observedAt:oldest)==0)continue;
            others++;
            if(!state.Custom || op==null || !W.Fresh(oldest,now) ||
                !ulong.TryParse(member.Character.ContentId,out var owner) || owner==0 || !seen.Add(owner))continue;
            var counts=known.Where(s=>!s.Hq && s.Quantity>0 && parts.Contains(s.ItemId))
                .GroupBy(s=>s.ItemId).ToDictionary(g=>g.Key,g=>g.Sum(s=>s.Quantity));
            var inventory=JobInventory(fc,owner,id=>counts.GetValueOrDefault(WeeklyItem(id)),0);
            var available=inventory.Bags.ToArray();
            for(ushort id=1;id<=20;id++)
                if(available[id]>0 && (inventory.LocalSpares&SubmarineJobSpares.Flag(id))!=0)available[id]--;
            if(available.Any(n=>n>0))holders.Add(new(name,available));
        }
        state.Holders=holders.ToArray();
        state.StockSummary="Recorded parts · "+(op==null?"":$"{bagCount} in bags · ")+$"{chestCount} in FC chest"+
            (others>0?$" · {others} other holder"+(others==1?"":"s"):"");
        state.Locations=lines.ToArray();
    }

    private sealed record RankTables(B.Level[] Levels,long[] Costs,A.Chart Chart);
    private RankTables CaptureRankTables()
    {
        int cap=CurrentSubCap();
        var levels=new B.Level[cap+1];
        var costs=new long[cap+1];
        foreach(var row in DataManager.GetExcelSheet<SubmarineRank>()){
            int i=(int)row.RowId;
            if(i<=0 || i>cap)continue;
            levels[i]=new(i,row.Capacity,row.SpeedBonus,row.RangeBonus,row.SurveillanceBonus,row.RetrievalBonus,row.FavorBonus);
            costs[i]=row.ExpToNext;
        }
        var (parts,routes)=JobDefinitions();
        var sites=DataManager.GetExcelSheet<SubmarineExploration>()
            .Where(s=>s.StartingPoint || s.RowId is >0 and <=255 && s.ExpReward>0)
            .Select(s=>new A.Site(s.RowId,s.Map.RowId,new(s.X,s.Y,s.Z),s.SurveyDistance,s.SurveyDurationmin,
                s.RankReq,s.StartingPoint?0:s.ExpReward)).ToArray();
        return new(levels,costs,new(parts,sites,routes));
    }

    // An old character cache can contain a different route for the same name.
    private static uint[] RecordedVoyagePath(RosterSub sub)
    {
        var live=sub.Observed;
        var path=live!=null && live.ReturnTime==sub.Row.Return && live.Rank==sub.Boat.Rank?
            live.Route.Where(id=>id>0).Select(id=>(uint)id).ToArray():Array.Empty<uint>();
        if(path.Length==0 && sub.Saved is {} cached && cached.ReturnTime==sub.Row.Return && cached.Rank==sub.Boat.Rank)
            path=cached.Route.Where(id=>id>0).Select(id=>(uint)id).ToArray();
        return path;
    }

    private F.Input CaptureRanks(FleetView view,string fc,RosterSub[] crew,P.Choice? choice,long now,out string label,
        RankTables? shared=null,RankPreview? panel=null)
    {
        var tables=shared??CaptureRankTables();
        A.LootStop[]? SavedLoot(string mode,uint[] points){
            if(panel==null || choice!=null || !config.AutoFitSubmarineUpgrades ||
                !mode.StartsWith(CustomPlanPrefix,StringComparison.Ordinal) || points.Length is <1 or >5)return null;
            var targets=CustomTargets(mode);
            var stops=points.Select(id=>fleetLoot!.FirstOrDefault(row=>row.Sector==id)).ToArray();
            if(stops.Any(row=>row==null || row.Breakpoints.Length!=5))return null;
            return stops.Select(row=>new A.LootStop(row!.Breakpoints.ToArray(),
                targets.Where(t=>t.Value==row.Sector).Select(t=>row.Tier(t.Key)).ToArray())).ToArray();
        }
        var entries=crew.Select(sub=>{
            var b=sub.Boat;
            var path=RecordedVoyagePath(sub);
            var saved=ResolveVoyagePlan(b.Mode).ToArray();
            var pin=WorkshopTarget(fc,b);
            return new F.Entry(b,sub.Parts.ToArray(),sub.Row.Return,path,StartingExp(fc,b,sub.Row.Return,sub.Saved,tables.Costs.ElementAtOrDefault(b.Rank)),
                saved,pin?.Rank??0){Loot=pin==null?SavedLoot(b.Mode,saved):null};
        }).ToArray();
        var open=V.ForecastSectors([],crew[0].Sectors).Select(i=>(int)i).ToArray();
        int slots=view.Index.RegistrationSlots(fc).Slots;
        byte target=slots is >=1 and <=3?V.SlotSectors[slots-1]:(byte)0;
        label="Fitted parts";
        var preference=LevelPreference(fc);
        A.Stock? stock=null;
        bool custom=entries.Any(e=>e.Loot!=null);
        if(panel!=null)panel.Custom=custom;
        if(custom || choice is {Weekly:true,ShareParts:true} && L.Automatic(preference)){
            if(config.PendingVoyageExchanges.ContainsKey(fc) || Loans(fc).Count!=0 ||
                fleetRun?.Fc==fc && fleetRun.ProposedExchange!=null)label="Exchange pending · recheck after fitting";
            else if(entries.Any(e=>e.Boat.Registration==0 || e.Boat.Slot is <0 or >3))
                label="Check workshop slots for refits";
            else stock=RankPreviewStock(view,fc,DateTimeOffset.FromUnixTimeSeconds(now),out label,panel,crew);
        }
        if(crew[0].Sectors.Count==0)label+=" · starting sectors assumed";
        return new(now,tables.Levels,tables.Costs,tables.Chart,open,target,choice,preference?.ToArray(),entries,stock)
            {PrioritizeGil=PrioritizeGil(fc),Holders=panel?.Holders??[]};
    }

    private F.Row[]? DrawRankSummary(FleetView view,string fc,RosterSub[] crew,P.Choice? choice,long now)
    {
        var state=rankPreview;
        long ticks=Environment.TickCount64;
        bool changed=fc!=state.Company || state.Pairing!=config.PairingKey;
        if(changed){state.Selected="";state.Operators=[];state.Pairing=config.PairingKey;}
        bool refresh=changed || state.Strategy!=choice || ticks-state.Drawn>5000;
        if((choice is {Weekly:true,ShareParts:true} || choice==null && state.Custom) && state.Operators.Length>1){
            var selected=state.Operators.FirstOrDefault(c=>c.Id==state.Selected);
            ImGui.SetNextItemWidth(ImGui.GetFontSize()*15);
            if(ImGui.BeginCombo("Forecast operator",selected?.Label??"Automatic")){
                if(ImGui.Selectable("Automatic",selected==null)){state.Selected="";refresh=true;}
                foreach(var member in state.Operators)
                    if(ImGui.Selectable($"{member.Label} · {member.AccountLabel}##forecast-{member.Id}",member.Id==state.Selected)){
                        state.Selected=member.Id;refresh=true;
                    }
                ImGui.EndCombo();
            }
            if(ImGui.IsItemHovered())ImGui.SetTooltip("Forecast only. Uses one operator’s bags and FC chest access. Dispatch checks the character running the workshop.");
        }
        refresh|=ImGui.SmallButton("Refresh forecast");
        ImGui.SameLine();
        if(ImGui.SmallButton("Rank timers"))ImGui.OpenPopup("Fleet rank timers");
        if(ImGui.IsItemHovered())ImGui.SetTooltip("Show R77 and maximum rank countdowns for this fleet.");
        state.Drawn=ticks;
        var exchange=config.PendingVoyageExchanges.GetValueOrDefault(fc)??(fleetRun?.Fc==fc?fleetRun.ProposedExchange:null);
        if(refresh || ticks>=state.Check){
            state.Check=ticks+2000;
            var ships=crew.Select(s=>new ShiftSub(s.Row.Name,s.Boat,s.Parts,s.Row.Return)).ToArray();
            var queue=config.WorkshopQueues.FirstOrDefault(q=>q.Character==Player.ContentId);
            string stamp=string.Join("|",config.PairingKey,Player.ContentId,choice,choice?.WeekIndex(now),
                queue?.Name,queue?.Completed,queue?.Items.Length,queue?.UpgradeBatches.Length,
                rosterRevision,DiscoveryReads().GatherStorageRevision,DiscoveryReads().DeliveryRevision,
                config.RestockSubmarinesFromChest,deliveryRun,state.Selected,fleetTour?.Operators.GetValueOrDefault(fc)?.Id,
                JobStamp(fc,ships,choice??default,0),fcAccessRevision,exchange!=null,Loans(fc).Count,
                choice==null && ships.Any(s=>s.Boat.Mode.StartsWith(CustomPlanPrefix,StringComparison.Ordinal))?
                    CustomStamp(fc,ships):"",
                string.Join(",",crew[0].Sectors.Order()),string.Join(";",crew.Select(s=>
                    $"{s.Row.Name}/{s.Row.Return}/{s.Row.Return<=now}/{s.Saved?.CurrentExp}/"+
                    config.FleetRankReadings.GetValueOrDefault(fc+"/"+s.Boat.Slot)+"/"+
                    string.Join(",",ResolveVoyagePlan(s.Boat.Mode)))));
            if(refresh || state.Stamp!=stamp){
                state.Cancel?.Cancel();
                state.Cancel?.Dispose();
                state.Cancel=new CancellationTokenSource();
                state.Company=fc;state.Strategy=choice;state.Stamp=stamp;state.Work=null;state.Verified=false;state.Operators=[];
                state.Locations=[];state.StockSummary="";state.Custom=false;state.Holders=[];
                state.Operator="";state.ChestCoverage="";
                var token=state.Cancel.Token;
                try{
                    var snapshot=CaptureRanks(view,fc,crew,choice,now,out state.Source,panel:state);
                    state.Work=Task.Run(()=>F.Project(snapshot,token),token);
                }catch(Exception ex){state.Source="Check workshop records · "+ex.Message;}
            }
        }
        ImGui.SameLine();
        ImGui.TextWrapped(state.Work is {IsCompleted:false}?"Estimating returns and swaps…":
            state.Work is {IsFaulted:true}?"Forecast unavailable · refresh workshop records":state.Source);
        if(state.Locations.Length>0 && ImGui.CollapsingHeader(state.StockSummary+"###forecast-stock")){
            ImGui.TextWrapped("Counts include reserves and older records. Only the operator’s usable stock counts toward refits.");
            if(state.Holders.Length>0)ImGui.TextWrapped("A star marks a better build that needs a handoff. Hover to see who has the parts.");
            foreach(var line in state.Locations)ImGui.TextWrapped(line);
        }
        if(state.Work is {IsFaulted:true})_=state.Work.Exception;
        if(exchange!=null){
            ImGui.TextColored(ImGuiColors.ParsedGold,config.PendingVoyageExchanges.ContainsKey(fc)?"Active fitting plan":"Preparing to fit");
            ImGui.TextWrapped(MoveList(exchange.Moves));
            if(exchange.SpareChanges!=null)ImGui.TextWrapped(SpareList(exchange.SpareChanges));
        }
        var rows=state.Work is {IsCompletedSuccessfully:true} ready && ready.Result.Length==crew.Length?ready.Result:null;
        if(ImGui.BeginPopup("Fleet rank timers")){
            int cap=CurrentSubCap();
            if(ImGui.BeginTable("rank-times",3,ImGuiTableFlags.RowBg|ImGuiTableFlags.SizingFixedFit)){
                ImGui.TableSetupColumn("Submarine");
                ImGui.TableSetupColumn($"R{P.Start}");
                ImGui.TableSetupColumn($"R{cap}");
                ImGui.TableHeadersRow();
                for(int i=0;i<crew.Length;i++){
                    var sub=crew[i];
                    var row=rows?[i];
                    if(row!=null && (row.Initial.Boat!=sub.Boat || row.Initial.Return!=sub.Row.Return ||
                        !row.Initial.Parts.SequenceEqual(sub.Parts)))row=null;
                    ImGui.TableNextRow();
                    ImGui.TableNextColumn();
                    ImGui.TextUnformatted($"{sub.Row.Name} · R{sub.Boat.Rank}");
                    void Timer(int target,long? at){
                        ImGui.TableNextColumn();
                        ImGui.TextUnformatted(sub.Boat.Rank>=target?"Reached":at.HasValue?RankDuration(at.Value-now):
                            state.Work is {IsCompleted:false}?"Checking…":"—");
                        if(ImGui.IsItemHovered() && sub.Boat.Rank<target)
                            ImGui.SetTooltip(at.HasValue?DisplayTime.Local(DateTimeOffset.FromUnixTimeSeconds(at.Value)):
                                row?.Problem is {Length:>0} reason?reason:"No projection · "+state.Source);
                    }
                    Timer(P.Start,row?.To77);
                    Timer(cap,row?.ToCap);
                }
                ImGui.EndTable();
            }
            ImGui.EndPopup();
        }
        return rows;
    }

    private static string RankDuration(long seconds)
    {
        if(seconds<=0)return "on collection";
        var t=TimeSpan.FromSeconds(seconds);
        return t.Days>0?$"{t.Days}d {t.Hours}h":t.Hours>0?$"{t.Hours}h {t.Minutes}m":$"{Math.Max(1,t.Minutes)}m";
    }
    private static string FitPart(ushort id)=>submarineArt.Value.Parts.FirstOrDefault(p=>p.Id==id)?.Name??P.Code([id]);
    private static string MoveList(VoyageFit[] moves)=>string.Join("\n",moves.Select((m,i)=>
        $"{i+1}. #{m.Slot+1} · {FitPart(m.From)} → {FitPart(m.To)}"));
    private static string SpareList(Dictionary<ushort,ushort> spares)=>string.Join("\n",spares.Select(p=>
        $"Keep as spare · {FitPart(p.Value)} replaces {FitPart(p.Key)}"));

    private static void RankTimingDetails(F.Row row,RosterSub sub,long now,int rank,int cap)
    {
        ImGui.TextUnformatted("Estimated returns in local time");
        if(sub.Row.Return>0)ImGui.TextUnformatted(sub.Row.Return<=now?"Returned · ready to collect":
            "Returns · "+DisplayTime.Local(DateTimeOffset.FromUnixTimeSeconds(sub.Row.Return)));
        void Date(int target,long? at){
            if(rank>=target)ImGui.TextUnformatted($"R{target} reached");
            else if(at.HasValue)ImGui.TextUnformatted($"R{target} · "+DisplayTime.Local(DateTimeOffset.FromUnixTimeSeconds(at.Value))+
                " · "+RankDuration(at.Value-now));
            else ImGui.TextUnformatted($"R{target} · no projection");
        }
        Date(P.Start,row.To77);
        if(cap!=P.Start)Date(cap,row.ToCap);
        ImGui.TextUnformatted(row.Initial.Experience is {} exp?$"Recorded EXP · {exp:N0} in R{rank}":"No matching EXP bar · assumes 0 EXP in this rank");
        if(row.Incoming>0)ImGui.TextUnformatted($"Returning voyage · {row.Incoming:N0} base EXP");
        if(row.UnknownReturn)ImGui.TextUnformatted("Returning route unknown · no EXP credited for it");
        if(row.First is {} trip)ImGui.TextUnformatted($"Next · {trip.Label} · {row.FirstXP:N0} EXP · {RankDuration(trip.Seconds)}");
        ImGui.TextUnformatted($"Projected departures · {row.Leveling} leveling · {row.Unlocking} unlock · {row.Farming} gil · {row.Other} saved");
        if(row.Waiting>0)ImGui.TextUnformatted("Waiting for a partner · "+RankDuration(row.Waiting));
        ImGui.TextUnformatted("Rechecks jobs, rank bonuses and reachable routes on each return.");
        ImGui.TextUnformatted("Base EXP, prompt launches, up to one discovery per targeted trip.");
        ImGui.TextUnformatted(sub.Rotation?.Settings.Weekly==true?
            "Estimates use shortlisted leveling routes and the last projected fit after next week.":
            row.SavedTraining?"EXP refit uses spare stock after saved rewards. Subsequent voyages use the launch build.":
            row.CustomFit?"Estimates use the projected launch build for subsequent saved voyages.":
            "Estimates use fitted parts and shortlisted leveling routes.");
        ImGui.TextUnformatted("Delays, failed unlocks and bonus EXP can change these times.");
        if(row.Problem!="")ImGui.TextUnformatted(row.Problem);
        if(row.Reason!="")ImGui.TextUnformatted(row.Reason);
    }

    private static string WeeklyRefitLabel(F.Row row)
    {
        var first=row.Fits[0];
        bool waiting=row.FirstWaitFor>=0 && first.When==row.FirstDeparture;
        return (first.Next?"Next week · ":"")+(waiting?$"#{row.FirstWaitFor+1} → ":"")+P.Code(first.After);
    }

    private static void DrawWeeklyRefit(F.Row row,string gap,Func<int,string> partnerName)
    {
        var first=row.Fits[0];
        bool waiting=row.FirstWaitFor>=0 && first.When==row.FirstDeparture;
        ImGui.PushStyleColor(ImGuiCol.Text,ImGuiColors.ParsedGold);
        ImGui.TextWrapped(WeeklyRefitLabel(row));
        ImGui.PopStyleColor();
        if(!ImGui.IsItemHovered())return;
        ImGui.BeginTooltip();
        if(waiting)ImGui.TextUnformatted($"Wait for #{row.FirstWaitFor+1} {partnerName(row.FirstWaitFor)} · {DisplayTime.Local(DateTimeOffset.FromUnixTimeSeconds(first.When))}");
        if(gap.Length>0)ImGui.TextUnformatted("Current build · "+gap);
        foreach(var fit in row.Fits){
            if(fit!=first)ImGui.Separator();
            string time=fit==first && waiting?"After waiting":fit.Next?"Next week":"On return";
            string source=fit.Partner>=0?$"swap with #{fit.Partner+1} {partnerName(fit.Partner)}":"no partner required";
            ImGui.TextUnformatted($"{time} · {DisplayTime.Local(DateTimeOffset.FromUnixTimeSeconds(fit.When))} · {source}");
            ImGui.TextUnformatted(JobSummary(fit.Original,fit.Selected,fit.Gil));
            var kept=fit.After.Where((id,i)=>id>20 && id==fit.Before[i]).Select(FitPart).ToArray();
            if(kept.Length>0)ImGui.TextUnformatted("Keep · "+string.Join(", ",kept));
            ImGui.TextUnformatted(MoveList(fit.Moves));
            if(fit.Taken.Length>0)ImGui.TextUnformatted("FC chest · "+string.Join(", ",fit.Taken.Select(FitPart)));
            var borrowed=X.Temporary(fit.Moves);
            if(borrowed.Length>0)ImGui.TextUnformatted("Temporary · "+string.Join(", ",borrowed.Select(FitPart)));
            if(fit.Spares!=null)ImGui.TextUnformatted(SpareList(fit.Spares));
        }
        ImGui.EndTooltip();
    }
}
