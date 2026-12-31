using System.Numerics;
using Dalamud.Bindings.ImGui;

namespace EquinoxCompanion;

public sealed partial class Plugin
{
    private const string WorkshopHelpHint="Characters under the same Journal person on this PC can help.\n"+
        "Only their bags count. GC purchases follow each character’s settings.\nItems stay in bags until you transfer them.";
    private WorkshopHelpPlan? workshopHelpView;
    private (WorkshopHelpRow Row,long Helpers,int Left)[] workshopHelpLines=[];
    private int workshopHelpTypes;
    private long workshopHelpSeals;

    // Project each immutable snapshot once, including the collapsed count.
    private string WorkshopHelpSummary(WorkshopHelpPlan plan)
    {
        if(!ReferenceEquals(workshopHelpView,plan))
        {
            workshopHelpLines=plan.Rows.Select(r=>(r,
                plan.Helpers.Where(x=>x.Key!=plan.Owner).Sum(x=>(long)x.Value.Bags.GetValueOrDefault(r.Item)),
                plan.Remaining(r.Item))).ToArray();
            workshopHelpTypes=workshopHelpLines.Count(x=>x.Left>0);
            workshopHelpSeals=workshopHelpLines.Sum(x=>(long)x.Left*VentureMaterialPolicy.UnitSeals(x.Row.Item));
            workshopHelpView=plan;
        }
        var status=plan.Issue.Length>0?"Paused":!plan.Fresh(DateTimeOffset.UtcNow)?"Refresh needed":
            workshopHelpTypes==1?"1 type missing":$"{workshopHelpTypes} types missing";
        return $"{plan.OwnerName} · {plan.Queue} · {status}";
    }

    private void DrawWorkshopHelpStatus(SupplySettings settings)
    {
        if(workshopHelp is {Owner:>0} plan)
        {
            var enabled=settings.Enabled && settings.BuyMaterials && settings.WorkshopMaterials;
            ImGui.TextWrapped($"Shared materials · {WorkshopHelpSummary(plan)}"+(enabled?"":" · Purchases off"));
        }
        else ImGui.TextDisabled("Share a queue in FC workshop → Shared materials.");
        if(ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))ImGui.SetTooltip(WorkshopHelpHint);
    }

    private void DrawWorkshopHelp(WorkshopQueueSave q)
    {
        var plan=workshopHelp is {Owner:>0} active?active:null;
        var label=plan==null?"Shared materials":"Shared materials · "+WorkshopHelpSummary(plan);
        bool open=ImGui.CollapsingHeader(label+"###WorkshopHelp");
        if(ImGui.IsItemHovered())ImGui.SetTooltip(WorkshopHelpHint);
        if(!open)return;

        if(workshopHelpMessage.Length!=0)ImGui.TextWrapped(workshopHelpMessage);
        bool ready=CanShareWorkshopHelp();
        if(plan==null)
        {
            bool empty=q.Items.Sum(x=>x.Quantity)<=q.Completed;
            ImGui.BeginDisabled(!ready || empty || WorkshopUiBusy);
            if(ImGui.SmallButton("Share this queue"))RetrievalTry(()=>ShareWorkshopHelp(q));
            ImGui.EndDisabled();
            if(ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
                ImGui.SetTooltip(!ready?"Wait for your paired character to sync.":empty?"Add projects to this queue first.":
                    WorkshopUiBusy?"Finish the current workshop task first.":"Share remaining materials including the queue buffer.");
            ImGui.TextWrapped(WorkshopHelpHint);
            return;
        }

        bool fresh=plan.Fresh(DateTimeOffset.UtcNow);
        if(plan.Issue.Length>0)ImGui.TextWrapped(plan.Issue);
        else if(!fresh)ImGui.TextWrapped($"Refresh the queue on {plan.OwnerName} to resume.");
        if(plan.Owner==q.Character)
        {
            ImGui.BeginDisabled(!ready || WorkshopUiBusy || plan.Queue!=q.Name);
            if(ImGui.SmallButton("Refresh"))RetrievalTry(RefreshWorkshopHelp);
            ImGui.EndDisabled();
            if(ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
                ImGui.SetTooltip(plan.Queue!=q.Name?$"Select {plan.Queue} first.":"Recheck the remaining queue against your stock.");
            SameLineIfFits(ButtonWidth("Stop sharing"));
            ImGui.BeginDisabled(!ready);
            if(ImGui.SmallButton("Stop sharing"))RetrievalTry(StopWorkshopHelp);
            ImGui.EndDisabled();
            SameLineIfFits(ButtonWidth("Where Is Cheap"));
        }
        ImGui.BeginDisabled(!ready || !fresh || plan.Issue.Length!=0 || workshopHelpTypes==0);
        if(ImGui.SmallButton("Where Is Cheap"))RetrievalTry(()=>
        {
            var pages=GcMaterialSplit.ShoppingPages(workshopHelpLines.Where(x=>x.Left>0)
                .Select(x=>new RetrievalEntry(x.Row.Item,x.Row.Name,x.Left)));
            var title=$"{plan.OwnerName} · {plan.Queue}";
            if(pages.Length==1 && !shoppingBook.Lists.Any(x=>GcMaterialSplit.SamePage(x,title,pages[0])))
                OpenMarketShoppingRequirements(pages[0],title);
            else OpenGcShopping(pages,title);
        });
        ImGui.EndDisabled();
        if(ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
            ImGui.SetTooltip("Copy the remaining NQ quantities to a shopping list. Check again before buying.");
        SameLineIfFits(ButtonWidth("GC · 9,999,999 seals"));
        ImGui.TextUnformatted($"GC · {workshopHelpSeals:N0} seals");
        if(ImGui.IsItemHovered())ImGui.SetTooltip("Cost of all remaining GC materials before purchase limits.");
        ImGui.TextDisabled($"{plan.Projects} projects · {plan.At.ToLocalTime():dd MMM HH:mm} · Helper bags only · No auto-transfer");
        if(workshopHelpLines.Length==0 || !ImGui.BeginTable("WorkshopHelpItems",5,
            ImGuiTableFlags.RowBg|ImGuiTableFlags.ScrollY|ImGuiTableFlags.BordersInnerV,
            new Vector2(0,ImGui.GetTextLineHeightWithSpacing()*(Math.Min(6,workshopHelpLines.Length)+2))))return;
        ImGui.TableSetupColumn("Item",ImGuiTableColumnFlags.WidthStretch);
        foreach(var column in new[]{"Main bags","Stored","Helpers","Missing"})
            ImGui.TableSetupColumn(column,ImGuiTableColumnFlags.WidthFixed,ImGui.GetFontSize()*5);
        ImGui.TableSetupScrollFreeze(0,1);
        ImGui.TableHeadersRow();
        foreach(var (row,helpers,left) in workshopHelpLines)
        {
            ImGui.TableNextRow();
            ImGui.TableNextColumn();DrawOrganizerItemName(row.Item,row.Name);
            bool hover=ImGui.IsItemHovered();
            ImGui.TableNextColumn();ImGui.TextUnformatted(row.Bags.ToString("N0"));hover|=ImGui.IsItemHovered();
            ImGui.TableNextColumn();ImGui.TextUnformatted(row.Stored.ToString("N0"));hover|=ImGui.IsItemHovered();
            ImGui.TableNextColumn();ImGui.TextUnformatted(helpers.ToString("N0"));hover|=ImGui.IsItemHovered();
            ImGui.TableNextColumn();ImGui.TextUnformatted(left.ToString("N0"));
            if(!hover && !ImGui.IsItemHovered())continue;
            ImGui.BeginTooltip();
            ImGui.TextUnformatted($"{row.Name} · {plan.OwnerName} needs {row.Missing:N0} before help");
            foreach(var (id,helper) in plan.Helpers)
                if(id!=plan.Owner && helper.Bags.TryGetValue(row.Item,out int units) && units>0)
                    ImGui.TextUnformatted($"{helper.Name} · {units:N0} in bags · {helper.At.ToLocalTime():dd MMM HH:mm}");
            long held=plan.Pending.Values.Where(h=>h.Item==row.Item).Sum(h=>(long)h.Amount);
            if(held>0)ImGui.TextUnformatted($"{held:N0} pending verification");
            int price=VentureMaterialPolicy.UnitSeals(row.Item);
            if(price>0)ImGui.TextUnformatted($"{left:N0} × {price:N0} = {(long)left*price:N0} seals");
            ImGui.EndTooltip();
        }
        ImGui.EndTable();
    }
}
