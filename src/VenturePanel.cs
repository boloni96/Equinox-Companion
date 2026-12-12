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
        ventureSelected.Clear();ventureDraft.Clear();venturePerson=ventureEditor=venturePlanName=ventureBulkPlan=ventureTablePerson="";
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
                venturePerson=person.Id;ventureStatus="Choose the retainers to enable on "+current.Name+".";
                OpenVentures();
            }
            else RequestVentures(person,[current],atBell:true);
        }
        ImGui.EndDisabled();
        MarketHelp("This character only. Uses this bell and leaves the list open. Enable retainers in Auto Ventures first.");
    }
    private void DrawVentureIcon(Vector2 position,Vector2 size)
    {
        GardenImage("assets/category-icons/retriever-goddess.png",position,size);
        if(DataManager.GetExcelSheet<Lumina.Excel.Sheets.Item>().GetRowOrDefault(21072) is {} item &&
            Textures.GetFromGameIcon((uint)item.Icon).GetWrapOrDefault() is {} icon)
            ImGui.GetWindowDrawList().AddImage(icon.Handle,position+size*.46f,position+size);
    }
    private void DrawVentureTab()
    {
        if(ImGui.SmallButton("Open Auto Ventures"))OpenVentures();
        DrawVenturePanel();
    }
    private void DrawVenturePanel()
    {
        var people=config.SharedRoster?.People??[];
        if(!VoyagesPaired||people.Length==0){ImGui.TextWrapped("Pair with your Journal to share venture plans and retainer timers.");return;}
        var current=CurrentSharedCharacter();
        var logged=people.FirstOrDefault(p=>p.Characters.Any(c=>c.Id==current?.Id));
        var person=people.FirstOrDefault(x=>x.Id==venturePerson)??logged??people[0];
        venturePerson=person.Id;
        if(DataManager.GetExcelSheet<Lumina.Excel.Sheets.Item>().GetRowOrDefault(21072) is {} token &&
            Textures.GetFromGameIcon((uint)token.Icon).GetWrapOrDefault() is {} icon)
        {
            ImGui.Image(icon.Handle,new Vector2(ImGui.GetTextLineHeight()+3));
            ImGui.SameLine();
        }
        ImGui.TextDisabled(ventureSyncStatus==""?"Checking Journal…":ventureSyncStatus);
        if(VentureBusy)
        {
            if(ImGui.Button("Stop Auto Ventures"))StopVentures("Stopped by you.",true);
        }
        else
        {
            ImGui.BeginDisabled(logged?.Id!=person.Id);
            if(ImGui.Button("Start Auto Ventures"))RequestVentures(person,person.Characters);
            ImGui.EndDisabled();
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
        if(ventureWatcher!="")ImGui.TextWrapped("Always ON · "+people.FirstOrDefault(p=>p.Id==ventureWatcher)?.Name+" · "+ventureWaiting);
        ImGui.TextWrapped(ventureStatus);
        if(!ImGui.BeginTabBar("VentureViews"))return;
        if(BeginFleetTab("Retainers"))
        {
            for(int i=0;i<people.Length;i++)
            {
                if(i>0)SameLineIfFits(ButtonWidth(people[i].Name));
                if(ImGui.RadioButton(people[i].Name,person.Id==people[i].Id))
                {venturePerson=people[i].Id;ventureSelected.Clear();ventureSelectedOnly=false;}
            }
            DrawVenturePeople(person,person.Id==logged?.Id);
            EndFleetTab();
        }
        if(ImGui.BeginTabItem("All Retainers")){DrawVentureTimers(people);ImGui.EndTabItem();}
        if(BeginFleetTab("Planner",flags:ventureFocus?ImGuiTabItemFlags.SetSelected:ImGuiTabItemFlags.None))
        {ventureFocus=false;DrawVenturePlanner(people);EndFleetTab();}
        if(BeginFleetTab("Inventory")){DrawVentureInventory(person);EndFleetTab();}
        if(BeginFleetTab("Activity"))
        {
            foreach(var entry in ventureBook.History)
                ImGui.TextWrapped($"{DateTimeOffset.FromUnixTimeSeconds(entry.At).ToLocalTime():dd MMM HH:mm} · {entry.Character} · {entry.Message}");
            EndFleetTab();
        }
        ImGui.EndTabBar();
    }
    private void DrawVenturePeople(SharedPerson person,bool own)
    {
        if(!own)ImGui.TextWrapped("Shared editing · Start runs on "+person.Name+"'s logged-in client.");
        if(ImGui.TreeNode("Bulk actions"))
        {
            VentureCombo("##job",ref ventureBulkJob,VentureJobs,130);
            SameLineIfFits(160);VentureCombo("##mode",ref ventureBulkMode,VentureModes);
            if(ventureBulkMode==2)PickVenturePlan("##bulkplan",ref ventureBulkPlan);
            ImGui.Checkbox($"Selected characters only ({ventureSelected.Count})",ref ventureSelectedOnly);
            var members=person.Characters.Where(c=>!ventureSelectedOnly || ventureSelected.Contains(c.Id)).ToArray();
            var eligible=members.SelectMany(c=>(VSnapshot(c.Id)?.Rows??[]).Where(r=>r.Job>0 && (ventureBulkJob==0||VJobGroup(r.Job)==ventureBulkJob))
                .Select(r=>(key:VK(c.Id,r),row:r))).ToArray();
            var compatible=eligible.Where(x=>ventureBulkMode!=2||VPlanFits(ventureBulkPlan,x.row.Job)).ToArray();
            ImGui.TextDisabled($"{compatible.Length} compatible · {eligible.Length-compatible.Length} skipped");
            string label=ventureSelectedOnly?"Apply to selected characters":"Set all "+(ventureBulkJob==0?"retainers":VentureJobs[ventureBulkJob]);
            ImGui.BeginDisabled(compatible.Length==0||VentureBusy);
            if(ImGui.Button(label))ImGui.OpenPopup("Apply venture settings");
            ImGui.EndDisabled();
            if(ImGui.BeginPopup("Apply venture settings"))
            {
                ImGui.TextWrapped($"{person.Name} · Enable {compatible.Length} retainers for "+(ventureBulkMode==2?ventureBulkPlan:VentureModes[ventureBulkMode])+"?");
                if(ImGui.Button("Apply"))
                {
                    foreach(var x in compatible)SetVentureOrder(x.key,true,(VentureMode)ventureBulkMode,ventureBulkMode==2?ventureBulkPlan:"");
                    ventureStatus=$"Updated {compatible.Length} retainers.";ImGui.CloseCurrentPopup();
                }
                ImGui.SameLine();if(ImGui.Button("Cancel"))ImGui.CloseCurrentPopup();
                ImGui.EndPopup();
            }
            ImGui.TreePop();
        }
        foreach(var account in person.Characters.GroupBy(c=>c.Account))
        {
            if(!ImGui.CollapsingHeader(account.Key+" · "+account.Count()+" characters"))continue;
            ImGui.PushID(account.Key);
            ImGui.BeginDisabled(!own||VentureBusy);
            if(ImGui.SmallButton("Start account run"))RequestVentures(person,account);
            ImGui.EndDisabled();
            foreach(var c in account)
            {
                ImGui.PushID(c.Id);
                var data=VSnapshot(c.Id);
                var rows=data?.Rows??[];
                bool selected=ventureSelected.Contains(c.Id);
                if(ImGui.Checkbox("##select",ref selected))
                {
                    if(selected)ventureSelected.Add(c.Id);else ventureSelected.Remove(c.Id);
                    ventureSelectedOnly=ventureSelected.Count!=0;
                }
                ImGui.SameLine();
                var summary=data==null?"Visit a bell":$"{rows.Count(r=>VOrder(VK(c.Id,r)).Enabled)}/{rows.Length} · {data.Tokens} Ventures · {data.Free} free";
                if(ImGui.TreeNode(c.Name+" · "+c.World+" · "+summary+"###character"))
                {
                    if(rows.Length==0)ImGui.TextDisabled("Open the retainer list once to record this character.");
                    else
                    {
                        ImGui.BeginDisabled(!own||VentureBusy);
                        if(ImGui.SmallButton("Start character run"))RequestVentures(person,[c]);
                        ImGui.EndDisabled();
                        if(ventureRetry.GetValueOrDefault(c.Id)>DateTimeOffset.UtcNow)
                        {ImGui.SameLine();ImGui.TextDisabled("Retry "+ventureRetry[c.Id].ToLocalTime().ToString("HH:mm"));}
                        foreach(var row in rows)DrawVentureOrder(c,row);
                    }
                    ImGui.TreePop();
                }
                ImGui.PopID();
            }
            ImGui.PopID();
        }
    }
    private bool VPlanFits(string name,int job)=>VPlan(name) is {} plan && plan.Steps.All(s=>VInfo(s.Id)?.Compatible(job)==true);
    private void SetVentureOrder(string key,bool enabled,VentureMode mode,string plan)
    {
        var old=VOrder(key);
        VentureSet("o/"+key,new VentureOrder(enabled,mode,plan,mode==old.Mode && old.Plan==plan?old.Reset:Guid.NewGuid().ToString("N")));
    }
    private string VTime(VentureRetainer row)=>row.Task==0?"Idle":row.Return==0?"Unknown":
        row.Return<=DateTimeOffset.UtcNow.ToUnixTimeSeconds()?"Complete":VoyageTimer(row.Return).Replace("Returns in ","");
    private void DrawVentureOrder(SharedCharacter c,VentureRetainer row)
    {
        string key=VK(c.Id,row);
        var order=VOrder(key);
        bool on=order.Enabled;
        ImGui.PushID(key);
        ImGui.BeginDisabled(VentureBusy||row.Job==0);
        if(ImGui.Checkbox("##on",ref on))VentureSet("o/"+key,order with{Enabled=on});
        ImGui.EndDisabled();
        ImGui.SameLine();
        if(ImGui.TreeNode($"{row.Name} · {VentureJob(row.Job)} {row.Level} · {VTime(row)}###retainer"))
        {
            if(row.Task>0)ImGui.TextDisabled(VInfo(row.Task)?.Name??"Unknown venture");
            int mode=(int)order.Mode;string plan=order.Plan;
            ImGui.BeginDisabled(VentureBusy);
            if(VentureCombo("##next",ref mode,VentureModes))SetVentureOrder(key,on,(VentureMode)mode,plan);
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
            if(ImGui.SmallButton("Edit in planner"))EditVenture(key);
            if(NextVenture(key,row,order) is {} next)
            {
                var block=next.Block(row);
                ImGui.TextWrapped(block!=""?block:next.Cost>VSnapshot(c.Id)?.Tokens?"Insufficient Ventures":$"Next · {next.Name} · {next.Cost} Venture(s)");
            }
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
        SameLineIfFits(129);VentureCombo("##state",ref ventureFilterState,["All statuses","Complete","Away","Idle","Enabled"],124);
        ImGui.SetNextItemWidth(-1);ImGui.InputTextWithHint("##search","Retainer, character, world, account or venture",ref ventureFilter,90);
        if(!ImGui.BeginTable("VentureTimers",5,ImGuiTableFlags.ScrollY|ImGuiTableFlags.ScrollX|ImGuiTableFlags.SizingFixedFit|ImGuiTableFlags.RowBg))return;
        ImGui.TableSetupScrollFreeze(0,1);
        foreach(string title in new[]{"Return","Retainer · Level","Venture","World · Character · Person · Account","Tokens · Free"})ImGui.TableSetupColumn(title);
        ImGui.TableHeadersRow();
        var all=from p in people where ventureTablePerson==""||ventureTablePerson==p.Id
                from c in p.Characters let data=VSnapshot(c.Id) from r in data?.Rows??[]
                where ventureFilterJob==0||VJobGroup(r.Job)==ventureFilterJob
                orderby r.Task==0?long.MaxValue:r.Return select (p,c,r,data);
        foreach(var (p,c,r,data) in all)
        {
            var key=VK(c.Id,r);var clock=VTime(r);
            if(ventureFilterState switch{1=>clock!="Complete",2=>r.Return<=DateTimeOffset.UtcNow.ToUnixTimeSeconds(),3=>r.Task>0,4=>!VOrder(key).Enabled,_=>false})continue;
            var identity=$"{c.World} · {c.Name} · {p.Name} · {c.Account}";
            string name=VInfo(r.Task)?.Name??"–";
            if(ventureFilter!="" && !(identity+" "+r.Name+" "+name).Contains(ventureFilter,StringComparison.OrdinalIgnoreCase))continue;
            ImGui.TableNextRow();ImGui.TableNextColumn();
            if(clock=="Complete")ImGui.TextColored(new Vector4(.4f,.9f,.55f,1),clock);else ImGui.TextUnformatted(clock);
            ImGui.TableNextColumn();
            if(ImGui.Selectable($"{r.Name} · {VentureJob(r.Job)} {r.Level}##{key}"))EditVenture(key);
            ImGui.TableNextColumn();ImGui.TextUnformatted(name);
            ImGui.TableNextColumn();ImGui.TextUnformatted(identity);
            ImGui.TableNextColumn();ImGui.TextUnformatted($"{data!.Tokens} · {data.Free}");
        }
        ImGui.EndTable();
    }
}
