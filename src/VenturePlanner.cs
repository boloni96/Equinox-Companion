using Dalamud.Bindings.ImGui;
using System.Numerics;

namespace EquinoxCompanion;

public sealed partial class Plugin
{
    private readonly Dictionary<uint,MarketSearch.LootPrices> venturePrices=[];
    private Task<MarketSearch.LootBatch>? venturePriceTask;
    private DateTimeOffset venturePriceAfter;
    private string venturePriceStatus="",ventureLoaded="",ventureLoadedVersion="";
    private void EditVenture(string key)
    {
        ventureEditor=key;
        LoadVentureDraft(VOrder(key).Plan);
        ventureFocus=true;
    }
    private void LoadVentureDraft(string name)
    {
        ventureDraft.Clear();venturePlanNotice="";
        ventureLoaded=venturePlanName=name;
        var plan=VPlan(name);
        ventureLoadedVersion=plan?.Version??"";
        ventureEnd=(int)(plan?.End??VentureEnd.Restart);
        if(plan!=null)ventureDraft.AddRange(plan.Steps);
    }
    private void SaveVentureDraft()
    {
        string name=venturePlanName.Trim();
        if(name.Length is 0 or >60 || name.Any(char.IsControl)){venturePlanNotice="Choose a name up to 60 characters.";return;}
        var plan=new VenturePlan(ventureDraft.ToArray(),(VentureEnd)ventureEnd,Guid.NewGuid().ToString("N"));
        if(!VenturePolicy.Valid(plan)){venturePlanNotice="Use 1–100 steps with 1–9,999 runs each.";return;}
        if(VPlan(name) is {} previous)
        {
            if(name!=ventureLoaded || previous.Version!=ventureLoadedVersion){venturePlanNotice="Load the latest copy before replacing this plan.";return;}
            if(previous.Steps.SequenceEqual(plan.Steps)&&previous.End==plan.End){venturePlanNotice="Already saved.";return;}
        }
        VentureSet("p/"+name,plan);
        LoadVentureDraft(name);
        venturePlanNotice="Saved · "+name+". Shared edits start a new cycle on the next assignment.";
    }
    private void DrawVenturePlanner(SharedPerson[] people)
    {
        var directory=VentureProfiles();
        var rows=(from p in people from c in p.Characters from profile in directory.For(c.Id)
            where profile.CanConfigure let r=profile.Row
            select (Key:VK(c.Id,r),Row:r,profile.Recorded,Label:$"{VentureLabel(r)} · {c.Name} @ {c.World} · {p.Name} / {c.Account}")).ToArray();
        var selected=rows.FirstOrDefault(x=>x.Key==ventureEditor);
        if(selected.Row==null && rows.Length>0)
        {
            selected=rows[0];ventureEditor=selected.Key;
            LoadVentureDraft(VOrder(ventureEditor).Plan);
        }
        ImGui.SetNextItemWidth(-1);
        if(ImGui.BeginCombo("##retainer",selected.Label??"Open a bell to record retainers"))
        {
            foreach(var x in rows)if(ImGui.Selectable(x.Label+"##"+x.Key,ventureEditor==x.Key))EditVenture(x.Key);
            ImGui.EndCombo();
        }
        string choice=ventureLoaded;
        if(PickVenturePlan("##load",ref choice))LoadVentureDraft(choice);
        SameLineIfFits(80);if(ImGui.Button("New"))LoadVentureDraft("");
        SameLineIfFits(130);if(ImGui.SmallButton("Scan AutoRetainer") && ventureImport==null)ScanVenturePlans();
        MarketHelp("Copies named plans only. An existing Equinox plan always wins.");
        if(ventureImportMessage!="")ImGui.TextDisabled(ventureImportMessage);
        ImGui.SetNextItemWidth(210);ImGui.InputTextWithHint("##name","Plan name",ref venturePlanName,60);
        SameLineIfFits(75);
        ImGui.BeginDisabled(VentureBusy);
        if(ImGui.Button("Save plan"))SaveVentureDraft();
        ImGui.EndDisabled();
        MarketHelp("Save with the same name to update linked retainers. A new name saves a copy.");
        if(ventureLoaded!="")
        {
            SameLineIfFits(60);
            ImGui.BeginDisabled(VentureBusy);
            if(ImGui.SmallButton("Delete"))ImGui.OpenPopup("Delete saved plan");
            ImGui.EndDisabled();
            if(BeginVenturePopup("Delete saved plan"))
            {
                bool linked=ventureBook.Local.Keys.Where(x=>x.StartsWith("o/")).Any(x=>VOrder(x[2..]).Plan==ventureLoaded && VOrder(x[2..]).Mode==VentureMode.Plan);
                ImGui.TextWrapped(linked?"Unlink this plan from retainers first.":"Delete "+ventureLoaded+" for both people?");
                ImGui.BeginDisabled(VentureBusy);
                if(!linked && ImGui.Button("Delete for everyone"))
                {VentureSet<VenturePlan>("p/"+ventureLoaded,null);LoadVentureDraft("");ImGui.CloseCurrentPopup();}
                ImGui.EndDisabled();
                if(ImGui.Button("Close"))ImGui.CloseCurrentPopup();
                EndVenturePopup();
            }
        }
        VentureCombo("On completion",ref ventureEnd,VentureEnds,195);
        if(venturePlanNotice!="")ImGui.TextWrapped(venturePlanNotice);
        if(selected.Row==null)return;
        if(!selected.Recorded)ImGui.TextWrapped("Using the last known Market profile. Open the retainer list once before the plan can run.");
        var row=selected.Row;
        var saved=VPlan(ventureLoaded);
        var order=VOrder(ventureEditor);
        bool linkedHere=order.Mode==VentureMode.Plan && order.Plan==ventureLoaded && saved!=null;
        bool enabled=linkedHere && order.Enabled;
        ImGui.BeginDisabled(VentureBusy || saved==null || !VPlanFits(ventureLoaded,row.Job) ||
            !saved.Steps.SequenceEqual(ventureDraft) || saved.End!=(VentureEnd)ventureEnd || venturePlanName!=ventureLoaded);
        if(ImGui.Checkbox("Enable this plan",ref enabled))SetVentureOrder(ventureEditor,enabled,VentureMode.Plan,ventureLoaded);
        ImGui.EndDisabled();
        if(linkedHere)
        {
            var pos=VenturePolicy.Index(saved!,order,VProgress(ventureEditor));
            SameLineIfFits(120);
            if(ImGui.SmallButton("Reset progress"))VentureSet("o/"+ventureEditor,order with{Reset=Guid.NewGuid().ToString("N")});
            ImGui.ProgressBar((float)pos/saved!.Length,new Vector2(-1,16),$"{pos}/{saved.Length} assigned");
        }
        else if(order.Mode==VentureMode.Plan)ImGui.TextDisabled("Linked plan · "+order.Plan);
        int runs=0;long cost=0,minutes=0;
        for(int i=0;i<ventureDraft.Count;i++)
        {
            var step=ventureDraft[i];
            var info=VInfo(step.Id);
            ImGui.PushID(i);
            int move=0;
            if(ImGui.SmallButton("↑")&&i>0)move=-1;
            ImGui.SameLine();if(ImGui.SmallButton("↓")&&i+1<ventureDraft.Count)move=1;
            ImGui.SameLine();int repeat=step.Runs;ImGui.SetNextItemWidth(90);
            if(ImGui.InputInt("##runs",ref repeat))ventureDraft[i]=step=step with{Runs=Math.Clamp(repeat,1,9999)};
            MarketHelp("Number of assignments. The quantity beside the name is the estimated yield per assignment.");
            ImGui.SameLine();bool remove=ImGui.SmallButton("×");ImGui.SameLine();
            if(info!=null)
            {
                string block=info.Block(row);
                if(info.Item>0)DrawItemRowIcon(info.Item,compact:true);
                ImGui.TextWrapped($"Lv{info.Level} {info.Name}"+(info.Item>0?$" ×{info.Yield(row)}":"")+(block==""?"":" · "+block));
                cost+=(long)info.Cost*step.Runs;minutes+=(long)info.Duration(row.Level)*step.Runs;
            }
            else ImGui.TextDisabled("Unknown venture "+step.Id);
            ImGui.PopID();
            runs+=step.Runs;
            if(remove){ventureDraft.RemoveAt(i);break;}
            if(move!=0){(ventureDraft[i],ventureDraft[i+move])=(ventureDraft[i+move],ventureDraft[i]);break;}
        }
        ImGui.TextWrapped($"{runs} assignments · {cost} Ventures · about {minutes/60}h {minutes%60}m");
        if(row.Gear<0)ImGui.TextDisabled("Base yields until gear is recorded. The game checks unlocks at assignment.");
        else ImGui.TextDisabled(row.Job is 16 or 17 or 18?$"Gathering {row.Gathering} · Perception {row.Perception}":$"Item level {row.Gear}");
        if(ImGui.TreeNode("Add venture"))
        {
            ImGui.SetNextItemWidth(200);ImGui.InputTextWithHint("##search","Find item or exploration",ref ventureSearch,80);
            SameLineIfFits(158);ImGui.Checkbox("Hide unavailable",ref ventureOnly);
            ImGui.SetNextItemWidth(90);if(ImGui.InputInt("Min",ref ventureMin))ventureMin=Math.Clamp(ventureMin,1,100);
            SameLineIfFits(130);ImGui.SetNextItemWidth(90);if(ImGui.InputInt("Max",ref ventureMax))ventureMax=Math.Clamp(ventureMax,ventureMin,100);
            var choices=VentureChoices(row.Job).Where(t=>t.Level>=ventureMin && t.Level<=ventureMax &&
                t.Name.Contains(ventureSearch,StringComparison.OrdinalIgnoreCase) && (!ventureOnly||t.Block(row)=="")).ToArray();
            string normal=row.Job switch{16=>"Mining",17=>"Botany",18=>"Fishing",_=>"Hunting"};
            foreach(var group in choices.GroupBy(t=>t.Id==VenturePolicy.Quick?"Quick Exploration":t.Minutes==1080?"Exploration":normal))
            {
                if(!ImGui.TreeNode(group.Key+" · "+group.Count()))continue;
                foreach(var task in group.OrderByDescending(t=>t.Level).ThenBy(t=>t.Name))
                {
                    string block=task.Block(row);
                    string yield=task.Item==0?"":$" ×{task.Yield(row)}";
                    if(block!="")ImGui.PushStyleColor(ImGuiCol.Text,ImGui.GetStyle().Colors[(int)ImGuiCol.TextDisabled]);
                    if(task.Item>0)DrawItemRowIcon(task.Item,compact:true);
                    if(ImGui.Selectable($"Lv{task.Level} {task.Name}{yield} · {task.Cost} Venture(s) · {task.Duration(row.Level)}m {block}##{task.Id}") && ventureDraft.Count<100)
                        ventureDraft.Add(new(task.Id,1));
                    if(block!="")ImGui.PopStyleColor();
                }
                ImGui.TreePop();
            }
            ImGui.TreePop();
        }
        DrawVentureSuggestions(row);
        if(ImGui.TreeNode("Expected market value"))
        {
            var items=ventureDraft.Select(s=>(Task:VInfo(s.Id),s.Runs)).Where(x=>x.Task is {Item:>0}).ToArray();
            VenturePriceButton(items.Select(x=>x.Task!.Item));
            foreach(var (info,n) in items)
            {
                if(!venturePrices.TryGetValue(info!.Item,out var price))continue;
                long value=price.Median*info.Yield(row);
                DrawItemLine(info.Item,$"{info.Name} · {value*n:N0} gil for {n} runs · {value/Math.Max(1,info.Cost):N0} per Venture · {value*60/Math.Max(1,info.Duration(row.Level)):N0} per hour");
            }
            ImGui.TextDisabled("Gross estimates exclude fees, travel and random rewards.");
            ImGui.TreePop();
        }
    }
    private void DrawVentureSuggestions(VentureRetainer row)
    {
        if(!ImGui.TreeNode("Garden and crafting supplies"))return;
        var choices=VentureChoices(row.Job).Where(t=>t.Item>0 && t.Block(row)=="").ToLookup(t=>t.Item);
        var needs=gardenSupplyItems.Select(x=>(x.ItemId,Need:Math.Max(0,x.Quantity-gardenSupplyBags.GetValueOrDefault(x.ItemId)-gardenSupplyRetainers.GetValueOrDefault(x.ItemId)),Source:"Garden"))
            .Concat(retrievalPreview.Select(x=>(x.ItemId,Need:x.Missing??Math.Max(0,x.Need-x.RecordedAvailable),Source:"Organizer / Artisan")));
        int count=0;
        foreach(var x in needs.Where(x=>x.Need>0))
        {
            var task=choices[x.ItemId].FirstOrDefault();
            if(task==null)continue;
            int runs=Math.Clamp((int)Math.Ceiling(x.Need/(double)Math.Max(1,task.Yield(row))),1,9999);
            if(ImGui.SmallButton($"+ {runs} runs##{x.Source}{x.ItemId}") && ventureDraft.Count<100)ventureDraft.Add(new(task.Id,runs));
            ImGui.SameLine();DrawItemLine(x.ItemId,$"{x.Source} · {x.Need} × {task.Name}");
            count++;
        }
        if(count==0)ImGui.TextWrapped("No matching shortages. Load Garden supplies or preview a crafting list in Organizer.");
        ImGui.TreePop();
    }
    private void DrawVentureInventory(SharedPerson person)
    {
        ImGui.TextWrapped("Below 5 free slots, stack items and use the Saddlebag. Visit one assigned retainer if needed.");
        SameLineIfFits(32);
        WorkshopInfoHint("Only matching Saddlebag stacks are filled. Equipment and non-stackable items stay in bags. Keep in Bags, exclusions, the current crafting preview and loaded garden supplies protect reserved quantities.");
        DrawDuplicateExclusionsButton("Ventures");SameLineIfFits(145);
        if(ImGui.Button("Open Organizer"))OpenRetriever();
        ImGui.TextWrapped("Travel priority · FC workshop, private house, then a nearby bell");
        SameLineIfFits(32);
        WorkshopInfoHint("The bell shortcut uses a bell already within reach and stays on this character.");
        foreach(var c in person.Characters)
        {
            var data=VSnapshot(c.Id);
            if(data==null)continue;
            ImGui.TextWrapped($"{c.Name} · {c.World} · {data.Tokens} Ventures · {data.Free}/140 free · {DateTimeOffset.FromUnixTimeSeconds(data.Seen).ToLocalTime():dd MMM HH:mm}");
        }
        ImGui.Separator();
        ImGui.TextUnformatted("Collected rewards · last 400 activity entries");
        var rewards=ventureBook.History.Where(e=>e.Item>0).GroupBy(e=>e.Item).Select(g=>(Id:g.Key,Qty:g.Sum(x=>x.Quantity))).ToArray();
        VenturePriceButton(rewards.Select(r=>r.Id));
        foreach(var r in rewards.OrderByDescending(r=>(venturePrices.GetValueOrDefault(r.Id)?.Median??0)*r.Qty))
        {
            if(ImGui.SmallButton("Market##"+r.Id))OpenMarketSearch(SearchItemName(r.Id));
            ImGui.SameLine();
            var price=venturePrices.GetValueOrDefault(r.Id);
            DrawItemLine(r.Id,$"{r.Qty} × {SearchItemName(r.Id)}"+(price==null?"":$" · {price.Median*r.Qty:N0} gil · {price.Sales} sales"));
        }
    }
    private void VenturePriceButton(IEnumerable<uint> requested)
    {
        var ids=requested.Distinct().Take(40).ToArray();
        if(venturePriceTask is {IsCompleted:true} query)
        {
            venturePriceTask=null;
            if(query.IsCompletedSuccessfully)
            {
                foreach(var price in query.Result.Prices)venturePrices[price.Item]=price;
                venturePriceAfter=DateTimeOffset.UtcNow+query.Result.Delay;
                venturePriceStatus=$"{query.Result.Prices.Length} price records · {query.Result.Missing.Length} missing scopes";
            }
            else venturePriceStatus=query.Exception?.GetBaseException().Message??"Price lookup cancelled.";
        }
        ImGui.BeginDisabled(venturePriceTask!=null||DateTimeOffset.UtcNow<venturePriceAfter||ids.Length==0||!Player.IsLoaded);
        if(ImGui.Button("Check home-world prices"))
        {
            venturePriceStatus="Checking Universalis…";
            venturePriceTask=marketSearch.ReadLootPrices([Player.HomeWorld.RowId.ToString()],ids,CancellationToken.None);
        }
        ImGui.EndDisabled();
        MarketHelp("Up to 40 distinct items. Median sale price × quantity, before fees.");
        ImGui.TextDisabled(venturePriceStatus);
    }
}
