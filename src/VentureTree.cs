using Dalamud.Bindings.ImGui;
using System.Numerics;

namespace EquinoxCompanion;

public sealed partial class Plugin
{
    private readonly UiProjectionCache<VentureDirectory> ventureDirectory = new(5000);
    private readonly UiProjectionCache<MarketIncome[]> ventureSales = new(0);
    private readonly UiProjectionCache<IGrouping<string,SharedCharacter>[]> ventureAccounts = new(1000);
    private readonly UiProjectionCache<Dictionary<string,VentureLine[]>> ventureLines = new(1000);
    private readonly Dictionary<string,bool> ventureOpen = [];
    private string ventureLogin = "";
    private int ventureTreeVersion;
    private readonly Dictionary<uint,int> ventureTreeScroll = [];
    private bool? ventureExpandAll;

    private VentureDirectory VentureProfiles()
    {
        var index=DiscoveryReads();
        var roster=config.SharedRoster!;
        var market=MarketRetainers;
        var income=MarketHistoryLedger.Income;
        var sales=ventureSales.Get(income,"",Environment.TickCount64,()=>VentureDirectory.LatestSales(income));
        var version=$"{ventureRevision}:{index.Revision}:{System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(market)}:{System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(sales)}";
        return ventureDirectory.Get(roster,version,Environment.TickCount64,()=>
            new(roster,VSnapshot,market,retrievalKnownRetainers,index,sales,config.OrganizerInventories,
                config.Seller.SyncToJournal?config.MarketJournal.Snapshots.Values:null,VProgress,VS.BellResults.ContainsKey));
    }

    private void SelectVenturePerson(string person,string current)
    {
        venturePerson=person;
        ventureLogin=current;
        ventureTreeVersion++;
        ventureSelected.Clear();
        ventureSelectedOnly=false;
        ventureExpandAll=null;
        ventureOpen.Clear();
    }

    private enum VentureIcon { Plan, Pending, Paused, Finished, Invalid, Quick, Repeat, Level, Collect, Off }
    private sealed record VentureLine(string Character,VentureProfile Profile,VentureOrder Order,
        VentureState State,VentureIcon Icon,string Warning,string Progress)
    {
        public int Level => Warning.Length>0 ? 3 : State switch {
            VentureState.Idle=>2,VentureState.Away or VentureState.Complete=>1,_=>0 };
        public string Mode => Order is {Mode:VentureMode.Level,QuickAtTen:true}?"Level → Quick at 10":Order.Mode==VentureMode.Plan ? (Order.Plan==""?"Choose a plan":Order.Plan) : VentureModes[(int)Order.Mode];
    }

    private VentureLine VentureLineFor(SharedCharacter c,VentureProfile profile,long now)
    {
        var row=profile.Row;
        string id=VK(c.Id,row),warning="",progress="";
        var order=VOrder(id);
        var state=profile.State(now);
        var data=VSnapshot(c.Id);
        VentureIcon icon=order.Mode switch {
            VentureMode.Plan=>VentureIcon.Plan,VentureMode.Quick=>VentureIcon.Quick,VentureMode.Level=>VentureIcon.Level,
            VentureMode.Collect=>VentureIcon.Collect,_=>VentureIcon.Repeat };
        if(!order.Enabled)icon=VentureIcon.Off;
        if(order.Mode==VentureMode.Plan)
        {
            if(VPlan(order.Plan) is {} plan)
            {
                int pos=VenturePolicy.Index(plan,order,VProgress(id));
                progress=$" · {pos}/{plan.Length} assigned";
                if(!order.Enabled)icon=VentureIcon.Paused;
                else if(!profile.Recorded)icon=VentureIcon.Pending;
                else if(plan.Next(pos)==0 && state==VentureState.Idle)icon=VentureIcon.Finished;
            }
            else if(order.Enabled){icon=VentureIcon.Invalid;warning="Choose a saved plan";}
        }
        if(order.Enabled && profile.Recorded && data!=null && warning=="")
        {
            if(row.Job==0)warning="Job unavailable";
            else if(data.Free<2 && state==VentureState.Complete)warning="Low inventory space";
            else if(order.Mode==VentureMode.Level)
            {
                if(AtOwnerCap(id,row))warning="At character level cap";
                else if(data.Tokens==0)warning="No Ventures";
            }
            else if(NextVenture(id,row,order) is {} next)
            {
                warning=next.Block(row);
                if(warning=="")warning=VenturePolicy.Funds(data.Tokens,next.Cost);
            }
            else if(order.Mode==VentureMode.Repeat && state==VentureState.Idle)warning="No previous venture";
        }
        return new(c.Name,profile,order,state,icon,warning,progress);
    }

    private static string VentureProfileSummary(VentureProfile profile)
    {
        var saved=profile.Saved;
        if(saved.Dispatch is {} dispatch)return "Expected back · "+DateTimeOffset.FromUnixTimeSeconds(dispatch.Timer).ToLocalTime().ToString("dd MMM HH:mm");
        if(saved.Market is {} market)return $"{market.Listings} selling · {market.Gil:N0} gil";
        if(saved.Inventory is {} inventory)return $"{inventory.Used}/175 slots";
        if(saved.MainHand!="")return saved.MainHand;
        if(saved.Pages>0)return $"Inventory · {saved.Pages}/7 pages";
        return profile.Source;
    }

    private IEnumerable<string> VentureSavedDetails(VentureProfile profile)
    {
        var saved=profile.Saved;
        if(!profile.Recorded)yield return $"Known from {profile.Source} · venture status unverified";
        if(saved.Dispatch is {} dispatch && !profile.Recorded)
        {
            var when=DateTimeOffset.FromUnixTimeSeconds(dispatch.Timer);
            yield return $"Last dispatched · {VInfo(dispatch.Last)?.Name??"Venture "+dispatch.Last} · expected back {DisplayTime.Local(when)}";
        }
        if(saved.Market is {} market)
        {
            yield return $"Market · {market.Gil:N0} gil · {market.Listings}/20 listings · {DisplayTime.Local(market.At)}";
            if(!profile.Recorded && profile.Row.Job>0 && market.ProfileAt is {} at)yield return "Job recorded "+DisplayTime.Local(at);
        }
        if(saved.Inventory is {} inventory)
            yield return $"Inventory · {inventory.Used}/175 slots used · {DisplayTime.Local(inventory.At)}";
        else if(saved.Pages>0)yield return $"Inventory · {saved.Pages}/7 pages recorded · slot count unavailable";
        if(saved.MainHand!="")yield return $"Main hand · {saved.MainHand} · {DisplayTime.Local(saved.EquipmentAt)}";
        if(saved.Sale is {} sale)yield return $"Market history · {sale.Item} ×{sale.Quantity} · {DisplayTime.Local(sale.At)}";
    }

    private static string VentureProfileLabel(VentureProfile profile,string name)
    {
        if(profile.Recorded || profile.Row.Job>0)return name;
        if(profile.Saved.Market?.Job is {Length:>0} job)name+=" · "+job;
        return profile.Row.Level>0?name+" · Lv "+profile.Row.Level:name;
    }

    private static string VentureCounts(VentureLine[] rows)
    {
        if(rows.Length==0)return "No records";
        var counts=new List<string>();
        foreach(var state in new[]{VentureState.Complete,VentureState.Away,VentureState.Idle,VentureState.Unrecorded})
        {
            int n=rows.Count(x=>x.State==state);
            if(n>0)counts.Add(n+" "+(state==VentureState.Unrecorded?"without timers":state.ToString().ToLowerInvariant()));
        }
        return string.Join(" · ",counts);
    }

    private static void DrawVentureBadge(VentureIcon icon,Vector2 at,float size)
    {
        var color=icon switch {
            VentureIcon.Plan=>new Vector4(.5f,1,.68f,1),
            VentureIcon.Pending=>new Vector4(1,.84f,.38f,1),
            VentureIcon.Invalid=>new Vector4(1,.56f,.3f,1),
            VentureIcon.Off or VentureIcon.Paused or VentureIcon.Finished=>new Vector4(.62f,.66f,.74f,1),
            _=>ImGui.GetStyle().Colors[(int)ImGuiCol.Text] };
        ImGui.PushStyleColor(ImGuiCol.Text,color);
        if(icon==VentureIcon.Collect)
        {
            var draw=ImGui.GetWindowDrawList();
            var ink=ImGui.GetColorU32(ImGuiCol.Text);
            void Line(float x,float y,float x2,float y2)=>draw.AddLine(at+new Vector2(x,y)*size,at+new Vector2(x2,y2)*size,ink,size*.12f);
            Line(.5f,.08f,.5f,.7f);Line(.2f,.4f,.5f,.7f);Line(.8f,.4f,.5f,.7f);Line(.08f,.9f,.92f,.9f);
        }
        else DrawVoyageModeIcon(icon switch {
            VentureIcon.Repeat=>"Redeploy",VentureIcon.Quick=>"Preset · Quick",VentureIcon.Level=>"Level up",
            VentureIcon.Off=>"",_=>"Plan · Ventures" },at,size);
        ImGui.PopStyleColor();
    }

    private static string VentureDetail(VentureLine line)
    {
        string detail=line.Icon switch {
            VentureIcon.Off=>"Disabled",VentureIcon.Paused=>"Plan disabled",VentureIcon.Finished=>"Plan finished",
            VentureIcon.Pending=>"Plan awaiting bell",VentureIcon.Invalid=>"Missing plan",VentureIcon.Plan=>"Plan enabled",
            _=>"Enabled" };
        return $"{line.Character} · {line.Profile.Row.Name} · {detail} · {line.Mode}{line.Progress}"+
            (line.Warning.Length==0?"":" · "+line.Warning);
    }

    private bool VentureBar(string id,string title,VentureLine[] rows,bool initial=false)
    {
        // Reserve the right edge for distinct modes, with saved plans first even in the narrow sidebar.
        var icons=rows.Select(x=>x.Icon).Where(x=>x!=VentureIcon.Off).Distinct().Order().ToArray();
        if(icons.Length==0)icons=[VentureIcon.Off];
        float size=ImGui.GetFontSize(),step=size*1.45f;
        float space=ImGui.GetContentRegionAvail().X-ImGui.GetTreeNodeToLabelSpacing()-2*ImGui.GetStyle().FramePadding.X;
        int count=Math.Min(icons.Length,Math.Clamp((int)(space/(step*2)),1,6));
        string label=BoundedUiText.Fit(title.Replace("##",""),space-step*count,s=>ImGui.CalcTextSize(s).X);
        bool previous=ventureOpen.GetValueOrDefault(id,ventureExpandAll??initial);
        ImGui.SetNextItemOpen(previous,ImGuiCond.Always);
        bool open=SubmarineBar(label+"###"+id,rows.Length==0?0:rows.Max(x=>x.Level),rows.Any(x=>x.State==VentureState.Complete));
        if(previous!=open)ventureOpen[id]=open;
        if(!ImGui.IsItemVisible())return open;

        var min=ImGui.GetItemRectMin();
        var max=ImGui.GetItemRectMax();
        bool hover=ImGui.IsItemHovered();
        float first=max.X-ImGui.GetStyle().FramePadding.X-step*count;
        VentureIcon? over=null;
        for(int i=0;i<count;i++)
        {
            float x=first+step*i;
            DrawVentureBadge(icons[i],new(x+(step-size)/2,(min.Y+max.Y-size)/2),size);
            if(hover && ImGui.IsMouseHoveringRect(new(x,min.Y),new(x+step,max.Y)))over=icons[i];
        }
        if(hover)
        {
            ImGui.BeginTooltip();
            ImGui.TextUnformatted(title);
            if(rows.Length>0)
            {
                ImGui.TextDisabled($"{rows.Count(x=>x.Order.Enabled)} enabled · {VentureCounts(rows)}");
                if(rows.Length==1)
                    foreach(var detail in VentureSavedDetails(rows[0].Profile))ImGui.TextUnformatted(detail);
                var details=rows.Where(x=>over!=null?x.Icon==over:rows.Length==1||x.Order.Enabled||x.Icon!=VentureIcon.Off)
                    .OrderBy(x=>x.Icon).ToArray();
                foreach(var line in details.Take(10))ImGui.TextUnformatted(VentureDetail(line));
                if(details.Length>10)ImGui.TextDisabled($"+{details.Length-10} more · expand for details");
            }
            ImGui.EndTooltip();
        }
        return open;
    }

    private void DrawVentureTree(SharedPerson person,bool own,string current,VentureDirectory directory)
    {
        var now=DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        var lines=ventureLines.Get(directory,$"{person.Id}:{now}",Environment.TickCount64,()=>
            person.Characters.ToDictionary(c=>c.Id,c=>directory.For(c.Id).Select(r=>VentureLineFor(c,r,now)).ToArray()));
        var accounts=ventureAccounts.Get(person,current,Environment.TickCount64,
            ()=>VentureDirectory.Accounts(OrderedSharedCharacters(person),current));
        var all=accounts.SelectMany(a=>a).SelectMany(c=>lines[c.Id]).ToArray();
        ImGui.TextWrapped(all.Length==0?"No retainers recorded":$"{all.Length} retainers · {VentureCounts(all)}");
        if(ImGui.SmallButton("Expand all")){ventureExpandAll=true;ventureOpen.Clear();}
        ImGui.SameLine();
        if(ImGui.SmallButton("Collapse all")){ventureExpandAll=false;ventureOpen.Clear();}
        ImGui.SameLine();
        ImGui.TextDisabled("Colors & icons");
        if(ImGui.IsItemHovered())ImGui.SetTooltip("Orange · needs attention\nGold · idle\nGreen · complete\nBlue · away\nGray · no recorded timer\n\nChecklist · saved plan (green enabled, gold awaiting bell, gray disabled or finished)\nStar · Quick Exploration\nDouble arrow · repeat\nRising arrow · level up\nDown arrow · collect only\nDash · no enabled mode\nHover an icon to see the retainers using it.");
        if(ImGui.BeginChild("venture-tree-"+person.Id,Vector2.Zero))
        {
            var window=ImGui.GetID("venture-tree-scroll");
            if(ventureTreeScroll.GetValueOrDefault(window)!=ventureTreeVersion)
            {
                ImGui.SetScrollY(0);ventureTreeScroll[window]=ventureTreeVersion;
            }
            foreach(var account in accounts)
            {
                var accountRows=account.SelectMany(c=>lines[c.Id]).ToArray();
                if(!VentureBar("account-"+account.Key,$"{account.First().Account} · {account.Count()} characters · {VentureCounts(accountRows)}",
                    accountRows,account.First().Id==current))continue;
                ImGui.BeginDisabled(!own||VentureBusy);
                if(ImGui.SmallButton("Start account run"))RequestVentures(person,account);
                ImGui.EndDisabled();
                foreach(var group in VentureDirectory.Groups(account,current))
                {
                    var groupRows=group.SelectMany(c=>lines[c.Id]).ToArray();
                    if(!VentureBar("role-"+account.Key+"-"+group.Key,$"{group.Key} · {group.Count()} · {VentureCounts(groupRows)}",groupRows,true))continue;
                    foreach(var c in group)DrawVentureCharacter(person,c,own,c.Id==current,directory.For(c.Id),lines[c.Id],directory.FreeSpace(c.Id));
                    ImGui.TreePop();
                }
                ImGui.TreePop();
            }
        }
        ImGui.EndChild();
    }

    private void DrawVentureCharacter(SharedPerson person,SharedCharacter c,bool own,bool current,
        IReadOnlyList<VentureProfile> profiles,VentureLine[] rows,VentureSpaceReading? space)
    {
        ImGui.PushID(c.Id);
        var data=VSnapshot(c.Id);
        VentureOrder OrderFor(VentureRetainer r)=>VOrder(VK(c.Id,r));
        var selection=VentureSelection.Count(profiles,OrderFor);
        bool check=selection.All;
        ImGui.BeginDisabled(VentureBusy||selection.Eligible==0);
        if(selection.Partial)ImGuiP.PushItemFlag(ImGuiItemFlags.MixedValue,true);
        if(ImGui.Checkbox("##all-retainers",ref check))
            foreach(var (row,order) in VentureSelection.Toggle(profiles,OrderFor,check))
                VentureSet("o/"+VK(c.Id,row),order);
        if(selection.Partial)ImGuiP.PopItemFlag();
        ImGui.EndDisabled();
        if(ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))ImGui.SetTooltip(selection.Eligible==0?
            "Open the retainer list to record jobs.":$"{selection.Enabled}/{selection.Eligible} enabled · {(selection.All?"Disable":"Enable")} all eligible retainers on {c.Name}.\nKeeps each retainer's settings and progress.");
        ImGui.SameLine();
        string bellResult=VentureBellPolicy.Label(VS.BellResults.GetValueOrDefault(c.Id));
        string count=bellResult!=""?bellResult:rows.Length==0?"No retainers recorded":selection.Eligible==rows.Length?
            $"{selection.Enabled}/{rows.Length} enabled":$"{rows.Length} known · {selection.Enabled} enabled";
        string title=(current?"Logged in · ":"")+c.Name+" · "+c.World+" · "+count;
        bool needsQuest=bellResult=="" && VS.VentureQuestNeeded.Contains(c.Id);
        if(needsQuest)title+=" · Unlock Ventures";
        if(rows.Length>0)title+=" · "+VentureCounts(rows);
        if(VentureBar("character-"+c.Id,title,rows,current))
        {
            ImGui.BeginDisabled(VentureBusy);
            DrawCharacterTravel(c);
            ImGui.EndDisabled();
            if(data!=null){SupplyBadge(c.Id,data);SameLineIfFits(105);ImGui.TextDisabled($"{data.Free} free slots");}
            else if(space!=null)ImGui.TextWrapped($"{space.Free} free slots · {space.Source} · {DisplayTime.Local(space.At)}");
            if(needsQuest)DrawVentureUnlock(c);
            if(bellResult!="")ImGui.TextWrapped("Open the retainer list or scan again after hiring a retainer.");
            else if(rows.Length==0)ImGui.TextWrapped("Open the retainer list at a bell to record this character.");
            else
            {
                bool verify=rows.Any(x=>x.Profile.NeedsBell && x.Order.Enabled);
                if(verify)
                    ImGui.TextWrapped("Auto Ventures will verify enabled retainers at the bell before dispatch.");
                else if(rows.Any(x=>!x.Profile.Recorded))
                    ImGui.TextWrapped("Open the retainer list to verify missing jobs and timers.");
                if(verify || rows.Any(x=>x.Profile.Recorded))
                {
                    ImGui.BeginDisabled(!own||VentureBusy);
                    if(ImGui.SmallButton("Start character run"))RequestVentures(person,[c]);
                    ImGui.EndDisabled();
                    if(ventureRetry.GetValueOrDefault(c.Id)>DateTimeOffset.UtcNow)
                    {SameLineIfFits(100);ImGui.TextDisabled("Retry "+ventureRetry[c.Id].ToLocalTime().ToString("HH:mm"));}
                }
                foreach(var row in rows)DrawVentureOrder(c,row);
            }
            ImGui.TreePop();
        }
        ImGui.PopID();
    }
}
