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
        internal D.Contact[] Operators=[];
        internal string[] OtherBags=[];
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
            label="Fitted parts only · check FC operator";return null;
        }
        bool live=Player.IsLoaded && Player.ContentId==owner && FrameCompany().ToString()==fc && FleetBagsLoaded();
        if(panel!=null){
            var records=deliveryStockCache.Read(roster,DiscoveryReads(),false).Bags;
            var parts=Enumerable.Range(1,40).Select(i=>WeeklyItem((ushort)i)).Where(id=>id>0).ToHashSet();
            var lines=new List<string>();
            foreach(var other in contacts.Where(c=>c.Character.FcId==fc && c.Character.FcMember!=false &&
                c.Character.ContentId!=op.ContentId)){
                var (oldest,known)=records.PartBags(other.Id);
                var copies=known.Where(s=>parts.Contains(s.ItemId)).GroupBy(s=>s.ItemId)
                    .Select(g=>$"{g.Sum(s=>s.Quantity)} × {SearchItemName(g.Key)}").ToArray();
                if(copies.Length>0)lines.Add(other.Label+(other.Floater?" · floater":"")+
                    (W.Fresh(oldest,now)?"":" · check bags")+"\n"+string.Join(", ",copies));
            }
            panel.OtherBags=lines.ToArray();
        }
        var held=new Dictionary<uint,int>();
        int room=0;
        label=op.Name;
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
        var pages=RecordedSparePages();
        var lookup=Enumerable.Range(1,40).Select(i=>(Id:(ushort)i,Item:WeeklyItem((ushort)i)))
            .Where(p=>p.Item>0).ToDictionary(p=>p.Item,p=>p.Id);
        var chest=pages.Accessible(fc,mask,now);
        var scan=pages.Read(fc,true,mask,lookup,now,true);
        int recent=scan.Count-System.Numerics.BitOperations.PopCount((uint)scan.OldTabs);
        if(panel!=null)panel.Verified=verified && recent==scan.Expected;
        label+=$" · saved FC tabs {recent}/{scan.Expected}";
        var offers=scan.Offers;
        uint local=bags.LocalSpares;
        foreach(var (item,id) in lookup){
            int available=bags.AvailableChest(id,chest.GetValueOrDefault(item));
            bags.Chest[id]=available;
            if(available==0 || bags.Bags[id]==0 && held.ContainsKey(item))offers[id]=0;
            if(id<=4 && available>0 && !held.ContainsKey(item))local|=SubmarineJobSpares.Flag(id);
        }
        return bags with{Room=room,Spares=offers,LocalSpares=local};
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

    private F.Input CaptureRanks(FleetView view,string fc,RosterSub[] crew,P.Choice? choice,long now,out string label,
        RankTables? shared=null,RankPreview? panel=null)
    {
        var tables=shared??CaptureRankTables();
        var entries=crew.Select(sub=>{
            var b=sub.Boat;
            var live=sub.Observed;
            var path=live!=null && live.ReturnTime==sub.Row.Return && live.Rank==b.Rank?
                live.Route.Where(id=>id>0).Select(id=>(uint)id).ToArray():Array.Empty<uint>();
            if(path.Length==0 && sub.Saved is {} cached && cached.ReturnTime==sub.Row.Return && cached.Rank==b.Rank)
                path=cached.Route.Where(id=>id>0).Select(id=>(uint)id).ToArray();
            return new F.Entry(b,sub.Parts.ToArray(),sub.Row.Return,path,StartingExp(fc,b,sub.Row.Return,sub.Saved,tables.Costs.ElementAtOrDefault(b.Rank)),
                ResolveVoyagePlan(b.Mode).ToArray(),WorkshopTarget(fc,b)?.Rank??0);
        }).ToArray();
        var open=V.ForecastSectors([],crew[0].Sectors).Select(i=>(int)i).ToArray();
        int slots=view.Index.RegistrationSlots(fc).Slots;
        byte target=slots is >=1 and <=3?V.SlotSectors[slots-1]:(byte)0;
        label="Fitted parts";
        var preference=LevelPreference(fc);
        A.Stock? stock=null;
        if(choice is {Weekly:true,ShareParts:true} && L.Automatic(preference)){
            if(config.PendingVoyageExchanges.ContainsKey(fc) || Loans(fc).Count!=0 ||
                fleetRun?.Fc==fc && fleetRun.ProposedExchange!=null)label="Exchange pending · recheck after fitting";
            else if(entries.Any(e=>e.Boat.Registration==0 || e.Boat.Slot is <0 or >3))
                label="Check workshop slots for refits";
            else stock=RankPreviewStock(view,fc,DateTimeOffset.FromUnixTimeSeconds(now),out label,panel,crew);
        }
        if(crew[0].Sectors.Count==0)label+=" · starting sectors assumed";
        return new(now,tables.Levels,tables.Costs,tables.Chart,open,target,choice,preference?.ToArray(),entries,stock);
    }

    private F.Row[]? DrawRankSummary(FleetView view,string fc,RosterSub[] crew,P.Choice? choice,long now)
    {
        var state=rankPreview;
        long ticks=Environment.TickCount64;
        bool changed=fc!=state.Company || state.Pairing!=config.PairingKey;
        if(changed){state.Selected="";state.Operators=[];state.Pairing=config.PairingKey;}
        bool refresh=changed || ticks-state.Drawn>5000;
        if(state.Operators.Length>1){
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
        state.Drawn=ticks;
        var exchange=config.PendingVoyageExchanges.GetValueOrDefault(fc)??(fleetRun?.Fc==fc?fleetRun.ProposedExchange:null);
        if(refresh || ticks>=state.Check){
            state.Check=ticks+2000;
            var ships=crew.Select(s=>new ShiftSub(s.Row.Name,s.Boat,s.Parts,s.Row.Return)).ToArray();
            string stamp=string.Join("|",config.PairingKey,Player.ContentId,choice,choice?.WeekIndex(now),
                rosterRevision,DiscoveryReads().GatherStorageRevision,DiscoveryReads().DeliveryRevision,
                config.RestockSubmarinesFromChest,deliveryRun,state.Selected,fleetTour?.Operators.GetValueOrDefault(fc)?.Id,
                JobStamp(fc,ships,choice??default,0),fcAccessRevision,exchange!=null,Loans(fc).Count,
                string.Join(",",crew[0].Sectors.Order()),string.Join(";",crew.Select(s=>
                    $"{s.Row.Name}/{s.Row.Return}/{s.Row.Return<=now}/{s.Saved?.CurrentExp}/"+
                    config.FleetRankReadings.GetValueOrDefault(fc+"/"+s.Boat.Slot)+"/"+
                    string.Join(",",ResolveVoyagePlan(s.Boat.Mode)))));
            if(refresh || state.Stamp!=stamp){
                state.Cancel?.Cancel();
                state.Cancel?.Dispose();
                state.Cancel=new CancellationTokenSource();
                state.Company=fc;state.Stamp=stamp;state.Work=null;state.Verified=false;state.Operators=[];state.OtherBags=[];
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
        if(state.OtherBags.Length>0 && ImGui.TreeNode($"Parts on other characters ({state.OtherBags.Length})")){
            ImGui.TextWrapped("Only the selected operator’s bags and accessible FC chest tabs count.");
            foreach(var line in state.OtherBags)ImGui.TextWrapped(line);
            ImGui.TreePop();
        }
        if(state.Work is {IsFaulted:true})_=state.Work.Exception;
        if(exchange!=null){
            ImGui.TextColored(ImGuiColors.ParsedGold,config.PendingVoyageExchanges.ContainsKey(fc)?"Active fitting plan":"Preparing to fit");
            ImGui.TextWrapped(MoveList(exchange.Moves));
            if(exchange.SpareChanges!=null)ImGui.TextWrapped(SpareList(exchange.SpareChanges));
        }
        if(state.Work is not {IsCompletedSuccessfully:true} ready || ready.Result.Length!=crew.Length)return null;
        return ready.Result;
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

    private void DrawRankRow(F.Row? row,RosterSub sub,long now)
    {
        if(row==null || row.Initial.Boat!=sub.Boat || row.Initial.Return!=sub.Row.Return ||
            !row.Initial.Parts.SequenceEqual(sub.Parts))return;
        int cap=CurrentSubCap();
        int rank=sub.Boat.Rank;
        if(rank>=cap)ImGui.TextDisabled($"R{cap} reached");
        else DrawRankTimes(row,sub,now,rank,cap);
        if(sub.Rotation?.Settings.Weekly!=true)DrawRankFits(row,rankPreview.Verified);
    }

    private static void DrawRankTimes(F.Row row,RosterSub sub,long now,int rank,int cap)
    {
        string Timer(int target,long? due)=>due is {} end?
            end<=now?$"R{target} on collection":$"R{target} ~{RankDuration(end-now)}":$"R{target} —";
        string when=rank<P.Start && cap>P.Start?Timer(P.Start,row.To77)+" · ":"";
        when+=Timer(cap,row.ToCap);
        ImGui.TextWrapped(when);
        if(ImGui.IsItemHovered()){
            ImGui.BeginTooltip();
            ImGui.TextUnformatted(sub.Row.Name+" · estimated returns in local time");
            void Date(int target,long? at){
                if(rank>=target)ImGui.TextUnformatted($"R{target} reached");
                else if(at.HasValue)ImGui.TextUnformatted($"R{target} · "+DisplayTime.Local(DateTimeOffset.FromUnixTimeSeconds(at.Value)));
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
            ImGui.TextUnformatted("Estimates use shortlisted leveling routes and the last projected fit after next week.");
            ImGui.TextUnformatted("Delays, failed unlocks and bonus EXP can change these times.");
            if(row.Problem!="")ImGui.TextUnformatted(row.Problem);
            if(row.Reason!="")ImGui.TextUnformatted(row.Reason);
            ImGui.EndTooltip();
        }
        if(row.Problem!="")ImGui.TextWrapped(row.Problem);
    }

    private static void DrawRankFits(F.Row row,bool verified)
    {
        if(row.Fits.Count==0 && row.Reason.Length>0){
            ImGui.TextDisabled(F.ForecastNote(row.Reason,verified));
            if(ImGui.IsItemHovered())ImGui.SetTooltip((verified?"":"Stock or access is incomplete. ")+
                row.Reason+" Dispatch rechecks live stock.");
        }
        foreach(var fit in row.Fits){
            string name=fit.Next?"Next week":"On return";
            if(fit.Partner>=0)name+=$" · with #{fit.Partner+1}";
            ImGui.PushStyleColor(ImGuiCol.Text,ImGuiColors.ParsedGold);
            ImGui.TextWrapped($"{name} · {P.Code(fit.Before)} → {P.Code(fit.After)}");
            ImGui.PopStyleColor();
            if(ImGui.IsItemHovered()){
                ImGui.BeginTooltip();
                ImGui.TextUnformatted("Projected · "+DisplayTime.Local(DateTimeOffset.FromUnixTimeSeconds(fit.When)));
                ImGui.TextUnformatted(JobSummary(fit.Original,fit.Selected,fit.Gil));
                ImGui.TextUnformatted(MoveList(fit.Moves));
                if(fit.Taken.Length>0)ImGui.TextUnformatted("Take from FC chest · "+string.Join(", ",fit.Taken.Select(FitPart)));
                var borrowed=X.Temporary(fit.Moves);
                if(borrowed.Length>0)ImGui.TextUnformatted("Temporary · "+string.Join(", ",borrowed.Select(FitPart)));
                if(fit.Spares!=null)ImGui.TextUnformatted(SpareList(fit.Spares));
                ImGui.TextUnformatted("Rechecked against actual jobs, parts and stock at dispatch.");
                ImGui.EndTooltip();
            }
        }
    }
}
