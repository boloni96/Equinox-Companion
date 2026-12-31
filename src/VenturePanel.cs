using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Windowing;
using System.Numerics;

namespace EquinoxCompanion;

public sealed partial class Plugin
{
    private VentureWindow ventureWindow=null!;
    private bool ventureCommandLong,ventureCommandShort,ventureFocus;
    private sealed class VentureWindow:Window
    {
        private readonly Plugin p;
        public VentureWindow(Plugin p):base("Auto Ventures · Equinox")
        {
            this.p=p;
            Size=new(760,555);SizeCondition=ImGuiCond.FirstUseEver;
            SizeConstraints=new(){MinimumSize=new(390,285),MaximumSize=new(float.MaxValue)};
            RespectCloseHotkey=false;
        }
        public override void Draw()=>p.MeasureWindow(WindowName,()=>p.DrawWindowWithLauncher(p.DrawVenturePanel));
        public override void PostDraw()=>HandleNativeCollapse(this,()=>p.MinimizeLauncher("Auto Ventures"));
    }
    private void OpenVentures(){ventureWindow.IsOpen=true;ventureWindow.BringToFront();}
    private static bool BeginVenturePopup(string name,float columns=28,bool modal=false)
    {
        if(!ImGui.IsPopupOpen(name))return false;
        var viewport=ImGui.GetMainViewport();
        var bounds=VenturePopupPolicy.Bounds(viewport.WorkPos,viewport.WorkSize,ImGui.GetFontSize(),columns);
        ImGui.SetNextWindowPos(bounds.Center,ImGuiCond.Appearing,new Vector2(.5f,.5f));
        ImGui.SetNextWindowSize(new Vector2(bounds.Width,0),ImGuiCond.Appearing);
        ImGui.SetNextWindowSizeConstraints(new Vector2(bounds.Width,0),new Vector2(bounds.Width,bounds.MaxHeight));
        ImGui.SetNextWindowBgAlpha(1f);
        bool open=modal?ImGui.BeginPopupModal(name,ImGuiWindowFlags.AlwaysAutoResize):ImGui.BeginPopup(name);
        if(open)ImGui.PushTextWrapPos(0);
        return open;
    }
    private static void EndVenturePopup()
    {
        ImGui.PopTextWrapPos();
        ImGui.EndPopup();
    }
    private static bool VenturePopupCheck(string id,string label,ref bool value)
    {
        // Native checkbox labels stay on a single line. Keep the whole label
        // clickable even when a long account or quest name needs to wrap.
        if(ImGui.CalcTextSize(label).X+ImGui.GetFrameHeight()+ImGui.GetStyle().ItemInnerSpacing.X<=ImGui.GetContentRegionAvail().X)
            return ImGui.Checkbox(label+"###"+id,ref value);
        bool changed=ImGui.Checkbox("###"+id,ref value);
        ImGui.SameLine();
        ImGui.TextWrapped(label);
        if(!ImGui.IsItemClicked(ImGuiMouseButton.Left))return changed;
        value=!value;
        return true;
    }
    private string venturePerson="",ventureFilter="",ventureEditor="",venturePlanName="",ventureSearch="",ventureTablePerson="";
    private readonly HashSet<string> ventureSelected=[];
    private int ventureFilterJob,ventureFilterState,ventureBulkMode,ventureBulkJob,ventureMin=1,ventureMax=100,ventureEnd;
    private bool ventureOnly=true,ventureSelectedOnly;
    private string ventureBulkPlan="",venturePlanNotice="";
    private readonly List<VentureStep> ventureDraft=[];
    private static readonly string[] VentureModes=["Repeat current","Quick Exploration","Saved plan","Level up","Collect only"];
    private static readonly string[] VentureJobs=["All jobs","Miners","Botanists","Fishers","Combat"];
    private static readonly string[] VentureEnds=["Restart plan","Quick Exploration","Stop after collection","Repeat last venture"];
    private static int VJobGroup(int job)=>job switch{16=>1,17=>2,18=>3,_=>4};
    private void ClearVentureSelection()
    {
        SelectVenturePerson("","");ventureDraft.Clear();venturePerson=ventureEditor=venturePlanName=ventureBulkPlan=ventureTablePerson="";
        ventureLoaded=ventureLoadedVersion=venturePriceStatus=venturePlanNotice=ventureImportMessage="";venturePrices.Clear();venturePriceTask=null;
    }
    private static bool VentureCombo(string label,ref int choice,string[] labels,float width=158)
    {
        ImGui.SetNextItemWidth(width);
        if(!ImGui.BeginCombo(label,labels[choice]))return false;
        bool changed=false;
        for(int i=0;i<labels.Length;i++)if(ImGui.Selectable(labels[i]+"##"+i,choice==i)){choice=i;changed=true;}
        ImGui.EndCombo();return changed;
    }
    private bool PickVenturePlan(string label,ref string plan)
    {
        ImGui.SetNextItemWidth(205);
        if(!ImGui.BeginCombo(label,plan==""?"Choose saved plan":plan))return false;
        bool changed=false;
        foreach(var name in VentureNames())if(ImGui.Selectable(name,name==plan)){plan=name;changed=true;}
        ImGui.EndCombo();return changed;
    }
    private void DrawVentureBellButton(bool busy)
    {
        var current=CurrentSharedCharacter();
        var person=config.SharedRoster?.People.FirstOrDefault(x=>x.Characters.Any(c=>c.Id==current?.Id));
        if(VentureBusy)
        {
            if(ImGui.SmallButton("Stop Auto Ventures"))StopVentures("Stopped at the bell.",true);
            return;
        }
        ImGui.BeginDisabled(busy || person==null || !VoyagesPaired);
        if(ImGui.SmallButton("Start Auto Ventures") && current!=null && person!=null)
        {
            var rows=CaptureVentures(current,DateTimeOffset.UtcNow)?.Rows??[];
            if(!rows.Any(r=>VOrder(VK(current.Id,r)).Enabled))
            {
                SelectVenturePerson(person.Id,current.Id);ventureStatus="Choose the retainers to enable on "+current.Name+".";
                OpenVentures();
            }
            else RequestVentures(person,[current],atBell:true);
        }
        ImGui.EndDisabled();
        if((busy || person==null || !VoyagesPaired) && ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
            ImGui.SetTooltip(!VoyagesPaired?"Pair with Journal first":person==null?"Verify the logged-in character in Journal":RetainerWorkBlocker()??"Finish the current inventory transfer first");
        MarketHelp("This character only. Uses this bell and leaves the list open. Enable retainers in Auto Ventures first.");
    }
    private void DrawVentureIcon(Vector2 position,Vector2 size,uint tint=uint.MaxValue)
    {
        GardenImage("assets/category-icons/retriever-goddess.png",position,size,tint);
        if(DataManager.GetExcelSheet<Lumina.Excel.Sheets.Item>().GetRowOrDefault(21072) is {} item &&
            Textures.GetFromGameIcon((uint)item.Icon).GetWrapOrDefault() is {} icon)
            ImGui.GetWindowDrawList().AddImage(icon.Handle,position+size*.46f,position+size,Vector2.Zero,Vector2.One,tint);
    }
    private void OpenVenturePlanner(string key)
    {
        EditVenture(key);
        OpenVentures();
    }
    private void DrawVentureTab()=>DrawVenturePanel(standalone:false);
    private void DrawVenturePanel()=>DrawVenturePanel(standalone:true);
    private void DrawVenturePanel(bool standalone)
    {
        var people=config.SharedRoster?.People??[];
        if(!VoyagesPaired||people.Length==0){ImGui.TextWrapped("Pair with your Journal to share venture plans and retainer timers.");return;}
        var current=CurrentSharedCharacter();
        var logged=people.FirstOrDefault(p=>p.Characters.Any(c=>c.Id==current?.Id));
        if(logged!=null && current!=null && current.Id!=ventureLogin)SelectVenturePerson(logged.Id,current.Id);
        var person=people.FirstOrDefault(x=>x.Id==venturePerson)??logged??people[0];
        venturePerson=person.Id;
        var size=new Vector2(ImGui.GetFrameHeightWithSpacing()*2f);
        if(!standalone && ImGui.BeginTable("##venture-header",2,ImGuiTableFlags.SizingStretchProp|ImGuiTableFlags.NoPadOuterX))
        {
            ImGui.TableSetupColumn("Controls",ImGuiTableColumnFlags.WidthStretch);
            ImGui.TableSetupColumn("Shortcut",ImGuiTableColumnFlags.WidthFixed,size.X);
            ImGui.TableNextColumn();
            DrawVentureHeader(person,logged,current);
            ImGui.TableNextColumn();
            var at=ImGui.GetCursorScreenPos();
            if(ImGui.InvisibleButton("Open standalone Auto Ventures",size))OpenVentures();
            if(ImGui.IsItemHovered())ImGui.SetTooltip("Open /ventures for Planner, Inventory, Preparation, Sustainability and Expert Delivery");
            DrawVentureIcon(at,size);
            ImGui.EndTable();
        }
        else DrawVentureHeader(person,logged,current);
        if(ventureWatcher!="")ImGui.TextWrapped("Always ON · "+people.FirstOrDefault(p=>p.Id==ventureWatcher)?.Name+
            (VentureWaitStatus==""?"":" · "+VentureWaitStatus));
        if(ventureRun is {} activeRun)
        {
            ImGui.TextWrapped((activeRun.Title+" "+activeRun.Progress).TrimEnd()+" · "+VentureLiveStatus);
            if(activeRun.UnlockVisit is {} visit)DrawVentureQuestControls(visit);
        }
        else if(ventureStatus!="")ImGui.TextWrapped(ventureStatus);
        if(!ImGui.BeginTabBar("VentureViews"))return;
        if(ImGui.BeginTabItem("Retainers"))
        {using var timing=TimeStage("Ventures: Retainers view");
            if(ImGui.BeginTabBar("venture-people"))
            {
                var tab=ImGui.GetID("venture-selection");
                bool changed=venturePersonTabs.GetValueOrDefault(tab)!=person.Id;
                foreach(var entry in people.OrderByDescending(p=>p.Id==logged?.Id))
                {
                    var flags=changed && entry.Id==person.Id ? ImGuiTabItemFlags.SetSelected : ImGuiTabItemFlags.None;
                    if(!ImGui.BeginTabItem(entry.Name.Replace("##","")+"###venture-person-"+entry.Id,flags))continue;
                    if(!changed && entry.Id!=person.Id)SelectVenturePerson(entry.Id,ventureLogin);
                    if(venturePerson==entry.Id)DrawVenturePeople(entry,entry.Id==logged?.Id,current?.Id??"");
                    ImGui.EndTabItem();
                }
                venturePersonTabs[tab]=venturePerson;
                ImGui.EndTabBar();
            }
            ImGui.EndTabItem();
        }
        if(ImGui.BeginTabItem("All Retainers")){using var timing=TimeStage("Ventures: All Retainers view");DrawVentureTimers(people);ImGui.EndTabItem();}
        if(standalone)
        {
            if(BeginFleetTab("Planner",flags:ventureFocus?ImGuiTabItemFlags.SetSelected:ImGuiTabItemFlags.None))
            {using var timing=TimeStage("Ventures: Planner view");ventureFocus=false;DrawVenturePlanner(people);EndFleetTab();}
            if(BeginFleetTab("Inventory")){using var timing=TimeStage("Ventures: Inventory view");DrawVentureInventory(person);EndFleetTab();}
            if(BeginFleetTab("Preparation")){using var timing=TimeStage("Ventures: Preparation view");DrawPreparation(person,person.Id==logged?.Id);EndFleetTab();}
            if(BeginFleetTab("Sustainability")){using var timing=TimeStage("Ventures: Sustainability view");DrawSustainability(person);EndFleetTab();}
            if(BeginFleetTab("Expert Delivery"))
            {using var timing=TimeStage("Ventures: Expert Delivery view");
                if(current!=null && logged?.Id==person.Id)DrawExpertDelivery(person,current);
                else ImGui.TextWrapped("Select your logged-in person to preview inventory.");
                EndFleetTab();
            }
        }
        if(BeginFleetTab("Activity"))
        {using var timing=TimeStage("Ventures: Activity view");
            foreach(var entry in ventureBook.History){
                if(entry.Item>0)DrawItemRowIcon(entry.Item,compact:true);
                ImGui.TextWrapped($"{DateTimeOffset.FromUnixTimeSeconds(entry.At).ToLocalTime():dd MMM HH:mm} · {entry.Character} · {entry.Message}");
            }
            EndFleetTab();
        }
        ImGui.EndTabBar();
    }
    private void DrawVentureHeader(SharedPerson person,SharedPerson? logged,SharedCharacter? current)
    {
        if(DataManager.GetExcelSheet<Lumina.Excel.Sheets.Item>().GetRowOrDefault(21072) is {} token &&
            Textures.GetFromGameIcon((uint)token.Icon).GetWrapOrDefault() is {} icon)
        {
            ImGui.Image(icon.Handle,new Vector2(ImGui.GetTextLineHeight()+3));
            ImGui.SameLine();
        }
        if(ventureSyncStatus.Length==0)ImGui.TextDisabled("Checking Journal…");
        else if(ventureSyncStatus=="Paired ventures synced")ImGui.TextDisabled(ventureSyncStatus);
        else ImGui.TextWrapped(ventureSyncStatus);
        if(current!=null && logged?.Id==person.Id && VSnapshot(current.Id) is {} data)
        {
            var balance=data.Tokens+" Ventures";
            SameLineIfFits(ImGui.CalcTextSize(balance).X);
            SupplyBadge(current.Id,data);
        }
        if(VentureBusy)
        {
            if(ImGui.Button(ventureRun?.Request.Unlock==true?"Stop unlock & prepare":"Stop Auto Ventures"))StopVentures("Stopped by you.",true);
        }
        else
        {
            if(logged?.Id==person.Id && current!=null)DrawVentureProgress(person,current);
            ImGui.BeginDisabled(logged?.Id!=person.Id);
            if(ImGui.Button("Start Auto Ventures"))RequestVentures(person,person.Characters);
            ImGui.EndDisabled();
            if(logged?.Id!=person.Id && ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
                ImGui.SetTooltip(logged==null?"Log in on a verified character first":"Select "+logged.Name+" to start a run on this login.");
            MarketHelp("One pass for enabled retainers in "+person.Name+".");
        }
        SameLineIfFits(ButtonWidth("Start Always ON Ventures"));
        ImGui.BeginDisabled(ventureWatcher=="" && logged?.Id!=person.Id);
        if(ImGui.Button(ventureWatcher==""?"Start Always ON Ventures":"Stop Always ON Ventures"))
        {
            if(ventureWatcher==""){ventureWatcher=person.Id;ventureCheck=default;ventureWaiting="Checking timers";}
            else if(ventureRequest?.Watch==true || ventureRun?.Request.Watch==true)StopVentures("Always ON Ventures stopped.",true);
            else ventureWatcher="";
        }
        ImGui.EndDisabled();
        if(ImGui.IsItemHovered())ImGui.SetTooltip("Finish the current Auto Ventures round before starting a submarine tour. During a tour, check each operator’s ready retainers at the workshop before leaving.");
    }
    private readonly Dictionary<uint,string> venturePersonTabs=[];
    private void DrawVenturePeople(SharedPerson person,bool own,string current)
    {
        var directory=VentureProfiles();
        if(!own)ImGui.TextWrapped("Shared editing · Start runs on "+person.Name+"'s logged-in client.");
        if(ImGui.TreeNode("Bulk actions"))
        {
            VentureCombo("##job",ref ventureBulkJob,VentureJobs,130);
            SameLineIfFits(160);VentureCombo("##mode",ref ventureBulkMode,VentureModes);
            if(ventureBulkMode==2)PickVenturePlan("##bulkplan",ref ventureBulkPlan);
            ImGui.Checkbox($"Selected characters only ({ventureSelected.Count})",ref ventureSelectedOnly);
            SameLineIfFits(150);
            if(ImGui.SmallButton("Choose characters"))ImGui.OpenPopup("Bulk selection");
            if(BeginVenturePopup("Bulk selection",30))
            {
                if(ImGui.SmallButton("Clear selection"))ventureSelected.Clear();
                if(ImGui.BeginChild("choices",new Vector2(0,ImGui.GetFrameHeightWithSpacing()*10)))
                {
                    foreach(var member in OrderedSharedCharacters(person))
                    {
                        bool selected=ventureSelected.Contains(member.Id);
                        if(!VenturePopupCheck(member.Id,$"{member.Name} · {member.World}",ref selected))continue;
                        if(selected)ventureSelected.Add(member.Id);else ventureSelected.Remove(member.Id);
                        ventureSelectedOnly=true;
                    }
                }
                ImGui.EndChild();
                EndVenturePopup();
            }
            var members=OrderedSharedCharacters(person).Where(c=>!ventureSelectedOnly || ventureSelected.Contains(c.Id)).ToArray();
            if(ventureBulkMode==(int)VentureMode.Quick)
                DrawQuickActions(person,members,directory);
            else
            {
                var eligible=members.SelectMany(c=>directory.For(c.Id).Where(x=>x.CanConfigure).Select(x=>x.Row).Where(r=>ventureBulkJob==0||VJobGroup(r.Job)==ventureBulkJob)
                    .Select(r=>(key:VK(c.Id,r),row:r))).ToArray();
                var compatible=eligible.Where(x=>ventureBulkMode!=2||VPlanFits(ventureBulkPlan,x.row.Job)).ToArray();
                ImGui.TextDisabled($"{compatible.Length} compatible · {eligible.Length-compatible.Length} skipped");
                string label=ventureSelectedOnly?"Apply to selected characters":"Set all "+(ventureBulkJob==0?"retainers":VentureJobs[ventureBulkJob]);
                ImGui.BeginDisabled(compatible.Length==0||VentureBusy);
                if(ImGui.Button(label))ImGui.OpenPopup("Apply venture settings");
                ImGui.EndDisabled();
                if(BeginVenturePopup("Apply venture settings"))
                {
                    ImGui.TextWrapped($"{person.Name} · Enable {compatible.Length} retainers for "+(ventureBulkMode==2?ventureBulkPlan:VentureModes[ventureBulkMode])+"?");
                    ImGui.BeginDisabled(compatible.Length==0 || VentureBusy);
                    if(ImGui.Button("Apply"))
                    {
                        foreach(var x in compatible)SetVentureOrder(x.key,true,(VentureMode)ventureBulkMode,ventureBulkMode==2?ventureBulkPlan:"");
                        ventureStatus=$"Updated {compatible.Length} retainers.";ImGui.CloseCurrentPopup();
                    }
                    ImGui.EndDisabled();
                    SameLineIfFits(ButtonWidth("Cancel"));if(ImGui.Button("Cancel"))ImGui.CloseCurrentPopup();
                    EndVenturePopup();
                }
            }
            ImGui.TreePop();
        }
        DrawVentureTree(person,own,current,directory);
    }
    private bool VPlanFits(string name,int job)=>VPlan(name) is {} plan && plan.Steps.All(s=>VInfo(s.Id)?.Compatible(job)==true);
    private void SetVentureOrder(string key,bool enabled,VentureMode mode,string plan)
    {
        var old=VOrder(key);
        VentureSet("o/"+key,new VentureOrder(enabled,mode,plan,mode==old.Mode && old.Plan==plan?old.Reset:Guid.NewGuid().ToString("N")));
    }
    private static string VTime(VentureRetainer row,VentureState state)=>state switch {
        VentureState.Away=>VoyageTimer(row.Return).Replace("Returns in ",""),
        VentureState.Unrecorded=>"No timer",_=>state.ToString() };
    private string VentureLabel(VentureRetainer row)=>row.Name+
        (row.Job>0?" · "+VentureJob(row.Job)+(row.Level>0?" "+row.Level:""):"");
    private void DrawVentureOrder(SharedCharacter c,VentureLine line)
    {
        var row=line.Profile.Row;
        string key=VK(c.Id,row);
        var order=VOrder(key);
        bool on=order.Enabled;
        ImGui.PushID(key);
        ImGui.BeginDisabled(VentureBusy||!line.Profile.CanConfigure);
        if(ImGui.Checkbox("##on",ref on))VentureSet("o/"+key,order with{Enabled=on});
        ImGui.EndDisabled();
        ImGui.SameLine();
        var label=VentureProfileLabel(line.Profile,VentureLabel(row));
        var status=line.Profile.Recorded?VTime(row,line.State):VentureProfileSummary(line.Profile);
        if(VentureBar("retainer-"+key,label+" · "+status,[line]))
        {
            foreach(var detail in VentureSavedDetails(line.Profile))ImGui.TextWrapped(detail);
            if(!line.Profile.CanConfigure)
            {
                ImGui.TextWrapped("A recorded retainer job is needed to choose a plan.");
                ImGui.TreePop();ImGui.PopID();return;
            }
            if(row.Task>0)ImGui.TextDisabled(VInfo(row.Task)?.Name??"Unknown venture");
            int mode=(int)order.Mode;string plan=order.Plan;
            ImGui.BeginDisabled(VentureBusy);
            SupplyLock(key,row,order);
            if(VentureCombo("##next",ref mode,VentureModes))
            {
                if(mode==(int)VentureMode.Quick)
                {
                    var choice=QuickFor(c,line.Profile);
                    if(choice is VentureQuickChoice.Ready or VentureQuickChoice.Train)
                    {
                        VentureSet("o/"+key,VentureLevelPreparation.AssignQuick(order,on,choice));
                        ventureStatus=row.Name+" · "+QuickLabel(choice,row.Job);
                    }
                    else ventureStatus=row.Name+" · "+QuickLabel(choice,row.Job)+" · assignment unchanged";
                }
                else SetVentureOrder(key,on,(VentureMode)mode,plan);
            }
            else if(order.Mode==VentureMode.Level)
            {
                bool quick=order.QuickAtTen;
                if(ImGui.Checkbox("Switch to Quick Exploration at level 10",ref quick))
                    VentureSet("o/"+key,order with{QuickAtTen=quick});
                MarketHelp("Requires the character to have level 10 in the matching class. After the first Quick dispatch this assignment becomes Quick Exploration.");
            }
            if(mode==2)
            {
                if(PickVenturePlan("##plan",ref plan))SetVentureOrder(key,on,VentureMode.Plan,plan);
                if(!VPlanFits(plan,row.Job))ImGui.TextWrapped("Choose a plan for this job.");
                else if(VPlan(plan) is {} p)
                {
                    ImGui.TextUnformatted($"{VenturePolicy.Index(p,order,VProgress(key))}/{p.Length} assigned · {VentureEnds[(int)p.End]}");
                    if(ImGui.SmallButton("Reset progress"))VentureSet("o/"+key,order with{Reset=Guid.NewGuid().ToString("N")});
                }
            }
            ImGui.EndDisabled();
            if(ImGui.SmallButton("Edit in planner"))OpenVenturePlanner(key);
            if(line.Warning!="")ImGui.TextWrapped(line.Warning);
            else if(NextVenture(key,row,order) is {} next)ImGui.TextWrapped($"Next · {next.Name} · {next.Cost} Venture(s)");
            ImGui.TreePop();
        }
        ImGui.PopID();
    }
    private void DrawVentureTimers(SharedPerson[] people)
    {
        ImGui.SetNextItemWidth(147);
        if(ImGui.BeginCombo("##person",people.FirstOrDefault(p=>p.Id==ventureTablePerson)?.Name??"All people"))
        {
            if(ImGui.Selectable("All people"))ventureTablePerson="";
            foreach(var p in people)if(ImGui.Selectable(p.Name))ventureTablePerson=p.Id;
            ImGui.EndCombo();
        }
        SameLineIfFits(129);VentureCombo("##jobfilter",ref ventureFilterJob,VentureJobs,124);
        SameLineIfFits(129);VentureCombo("##state",ref ventureFilterState,["All statuses","Complete","Away","Idle","Enabled","No timer"],124);
        ImGui.SetNextItemWidth(-1);ImGui.InputTextWithHint("##search","Retainer, character, world, account or venture",ref ventureFilter,90);
        if(!ImGui.BeginTable("VentureTimers",5,ImGuiTableFlags.ScrollY|ImGuiTableFlags.ScrollX|ImGuiTableFlags.SizingFixedFit|ImGuiTableFlags.RowBg))return;
        ImGui.TableSetupScrollFreeze(0,1);
        foreach(string title in new[]{"Return","Retainer · Level","Venture","World · Character · Person · Account","Tokens · Free"})ImGui.TableSetupColumn(title);
        ImGui.TableHeadersRow();
        var directory=VentureProfiles();
        long now=DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        var all=from p in people where ventureTablePerson==""||ventureTablePerson==p.Id
                from c in p.Characters let data=VSnapshot(c.Id) from profile in directory.For(c.Id)
                let r=profile.Row let state=profile.State(now)
                where ventureFilterJob==0 || (r.Job>0 && VJobGroup(r.Job)==ventureFilterJob)
                orderby state==VentureState.Unrecorded?long.MaxValue:state==VentureState.Idle?long.MaxValue-1:r.Return
                select (p,c,profile,data,state);
        foreach(var (p,c,profile,data,state) in all)
        {
            var r=profile.Row;
            var key=VK(c.Id,r);var clock=VTime(r,state);
            if(ventureFilterState switch{1=>state!=VentureState.Complete,2=>state!=VentureState.Away,3=>state!=VentureState.Idle,
                4=>!VOrder(key).Enabled,5=>state!=VentureState.Unrecorded,_=>false})continue;
            var identity=$"{c.World} · {c.Name} · {p.Name} · {c.Account}";
            string name=profile.Recorded?VInfo(r.Task)?.Name??"–":profile.Source;
            if(ventureFilter!="" && !(identity+" "+r.Name+" "+name).Contains(ventureFilter,StringComparison.OrdinalIgnoreCase))continue;
            ImGui.TableNextRow();ImGui.TableNextColumn();
            if(clock=="Complete")ImGui.TextColored(new Vector4(.4f,.9f,.55f,1),clock);else ImGui.TextUnformatted(clock);
            ImGui.TableNextColumn();
            var label=VentureProfileLabel(profile,VentureLabel(r));
            if(profile.CanConfigure)
            {
                if(ImGui.Selectable(label+"##"+key))OpenVenturePlanner(key);
            }
            else ImGui.TextDisabled(label);
            if(ImGui.IsItemHovered())
            {
                var details=string.Join("\n",VentureSavedDetails(profile));
                if(details.Length>0)ImGui.SetTooltip(details);
            }
            ImGui.TableNextColumn();ImGui.TextUnformatted(name);
            ImGui.TableNextColumn();ImGui.TextUnformatted(identity);
            ImGui.TableNextColumn();
            if(data!=null)ImGui.TextUnformatted($"{data.Tokens} · {data.Free}");
            else if(directory.FreeSpace(c.Id) is {} space)
            {
                ImGui.TextDisabled($"– · {space.Free}");
                if(ImGui.IsItemHovered())ImGui.SetTooltip(space.Source+" · "+DisplayTime.Local(space.At));
            }
            else ImGui.TextDisabled("–");
        }
        ImGui.EndTable();
    }
}
