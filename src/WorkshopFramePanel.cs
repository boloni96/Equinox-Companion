using System.Numerics;
using Dalamud.Bindings.ImGui;
namespace EquinoxCompanion;

public sealed partial class Plugin
{
    private Dictionary<uint,FrameRecipe> WorkshopFrameRecipes()
    {
        if(retrievalCatalog==null)throw new InvalidOperationException("Wait for the workshop recipe list.");
        var recipes=new Dictionary<uint,FrameRecipe>();
        for(ushort id=21;id<=40;id++){
            var recipe=new FrameRecipe(WeeklyItem((ushort)(id-20)),(uint)(26508+id-21),WeeklyItem(id));
            if(!WorkshopFrames.Valid(recipe) || !RetrievalTradableItem(recipe.Normal) ||
                !retrievalCatalog.Projects.ContainsKey(recipe.Normal) ||
                !retrievalCatalog.Projects.TryGetValue(recipe.Modified,out var project) ||
                project.Phases.SelectMany(p=>p).Where(r=>r.ItemId==recipe.Frame).Sum(r=>r.RemainingQuantity)!=1)
                continue;
            recipes.Add(recipe.Modified,recipe);
        }
        return recipes;
    }

    private sealed record SpareRow(FrameRecipe Recipe,string Name,int Bags,int Bound,int Retainers,int Chest,int Frames);
    private SpareRow[] spareRows=[];
    private ulong spareOwner;
    private string spareError="";
    private bool spareBoundOnly=true,spareIncludeChest;
    private readonly Dictionary<uint,int> spareSelection=new();

    private void ReadSparePreview()
    {
        spareRows=[];spareSelection.Clear();spareOwner=Player.ContentId;spareError="";
        try{
            RefreshRetrievalStock();
            var bag=RetrievalBagTotals(new Dictionary<uint,int>());
            var chest=WorkshopRecordedChest(0,requireReady:true);
            int Chest(uint item)=>chest.Where(s=>s.Item==item).Sum(s=>s.Quantity);
            int Retainers(uint item)=>retrievalStock.Where(s=>s.Item==item).Sum(s=>s.Quantity);
            spareRows=WorkshopFrameRecipes().Values.Select(r=>new SpareRow(r,ExchangeItemName(r.Normal),
                bag.GetValueOrDefault(r.Normal),RetrievalHeld(r.Normal,RetrievalQuality.Any,3),
                Retainers(r.Normal),Chest(r.Normal),bag.GetValueOrDefault(r.Frame)+Chest(r.Frame)+Retainers(r.Frame))).ToArray();
            if(spareRows.Length==0)spareError="No matching frame recipes found. Refresh the crafting log.";
        }catch(Exception e){spareError=e.Message;}
    }

    private void DrawSpareFrames(WorkshopQueueSave q)
    {
        ImGui.BeginDisabled(WorkshopUiBusy);
        DrawFrameProtection(q);
        var auto=q.AutoFrames;
        if(ImGui.Checkbox("Automatic frames · bound first",ref auto)){WorkshopPolicy.SetFramePreference(q,auto,false);SaveConfiguration();}
        if(ImGui.IsItemHovered())ImGui.SetTooltip("On Start / resume the queue withdraws existing frames, exchanges loose originals and makes missing originals. Protects weekly reservations and one bound copy of each normal part, preferably in the FC chest. Uses surplus bound copies before tradeable copies. Enables material withdrawals for this queue.");
        SameLineIfFits(ButtonWidth("Remember for new queues")+ImGui.GetFontSize());
        ImGui.BeginDisabled(!auto);
        var remember=auto && q.RememberAutoFrames;
        if(ImGui.Checkbox("Remember for new queues",ref remember)){WorkshopPolicy.SetFramePreference(q,auto,remember);SaveConfiguration();}
        if(ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))ImGui.SetTooltip("Keep Automatic frames on for this character after clearing the queue or removing the last completed project. Future queues can withdraw materials and exchange loose parts when started. Turning off Automatic frames also clears this preference.");
        ImGui.EndDisabled();
        SameLineIfFits(ButtonWidth("Spare parts → frames…"));
        if(ImGui.Button("Spare parts → frames…")){
            spareBoundOnly=true;spareIncludeChest=false;ReadSparePreview();ImGui.OpenPopup("Spare parts → frames");
        }
        ImGui.EndDisabled();
        ImGui.SetNextWindowSize(new Vector2(675,495),ImGuiCond.Appearing);
        if(!ImGui.BeginPopup("Spare parts → frames"))return;
        try{
            if(!Player.IsLoaded || spareOwner!=Player.ContentId){ImGui.CloseCurrentPopup();return;}
            ImGui.TextWrapped("Each exchange consumes one loose normal part. Mounted parts are excluded. The trip uses your FC estate teleport. Only confirmed exchanges can add a modified project.");
            ImGui.TextWrapped("Keeps reserved swap and delivery parts plus one bound copy per normal part across checked storage. Binding is checked live. Mixed copies are separated on a retainer and returned.");
            if(ImGui.Checkbox("Bound only",ref spareBoundOnly))spareSelection.Clear();
            ImGui.SameLine();
            if(ImGui.Checkbox("Include FC chest",ref spareIncludeChest))spareSelection.Clear();
            if(ImGui.IsItemHovered())ImGui.SetTooltip("Allows recycling shared parts on FC tabs you can withdraw from. The bound filter still applies.");
            ImGui.SameLine();
            if(ImGui.SmallButton("Select recorded spares")){
                foreach(var r in spareRows)spareSelection[r.Recipe.Normal]=Math.Min(999,(spareBoundOnly?r.Bound:r.Bags)+r.Retainers+(spareIncludeChest?r.Chest:0));
            }
            ImGui.SameLine();if(ImGui.SmallButton("Clear"))spareSelection.Clear();
            ImGui.SameLine();if(ImGui.SmallButton("Refresh"))ReadSparePreview();
            if(ImGui.BeginTable("SpareStock",7,ImGuiTableFlags.RowBg|ImGuiTableFlags.ScrollY|ImGuiTableFlags.Resizable|ImGuiTableFlags.SizingStretchProp,
                new Vector2(0,Math.Max(100,ImGui.GetContentRegionAvail().Y-120)))){
                ImGui.TableSetupColumn("Normal part",ImGuiTableColumnFlags.WidthStretch,235);
                foreach(var label in new[]{"Bags","Bound¹","Ret.","FC","Frames","Use ≤"})ImGui.TableSetupColumn(label,ImGuiTableColumnFlags.WidthStretch,label=="Use ≤"?85:55);
                ImGui.TableSetupScrollFreeze(0,1);ImGui.TableHeadersRow();
                foreach(var row in spareRows){
                    var key=row.Recipe.Normal;
                    ImGui.TableNextRow();ImGui.TableNextColumn();DrawItemRowIcon(key);ImGui.TextUnformatted(row.Name);
                    if(ImGui.IsItemHovered())ImGui.SetTooltip(ExchangeItemName(row.Recipe.Frame)+" → "+ExchangeItemName(row.Recipe.Modified));
                    foreach(var value in new[]{row.Bags,row.Bound,row.Retainers,row.Chest,row.Frames}){ImGui.TableNextColumn();ImGui.TextUnformatted(value.ToString());}
                    ImGui.TableNextColumn();ImGui.SetNextItemWidth(-1);int count=spareSelection.GetValueOrDefault(key);
                    if(ImGui.InputInt("##Spare"+key,ref count,1,10))spareSelection[key]=Math.Clamp(count,0,999);
                }
                ImGui.EndTable();
            }
            ImGui.TextWrapped("¹ Bound in bags before the reserve. Enter maximum quantities. This tool skips protected copies and never crafts extra originals.");
            if(!spareBoundOnly)ImGui.TextWrapped("Tradeable originals may also be consumed after bound copies.");
            var selected=spareRows.Select(row=>new FrameDemand(row.Recipe,spareSelection.GetValueOrDefault(row.Recipe.Normal))).Where(x=>x.Quantity>0).ToArray();
            bool empty=WorkshopPolicy.Next(q)==null && q.PendingCollection==0 && q.PendingDeposit==0 && q.ReadyToCollect==0;
            ImGui.BeginDisabled(WorkshopUiBusy || selected.Length==0);
            bool frames=ImGui.Button($"Exchange up to {selected.Sum(d=>d.Quantity)}");
            ImGui.SameLine();ImGui.BeginDisabled(!empty);
            bool craft=ImGui.Button("Exchange + craft modified");
            ImGui.EndDisabled();ImGui.EndDisabled();
            if(!empty)ImGui.TextDisabled("Finish the current queue before starting a separate modified batch.");
            if(frames || craft){
                try{
                    StartSpareFrames(q,selected,spareBoundOnly,spareIncludeChest,craft);
                    spareSelection.Clear();ImGui.CloseCurrentPopup();
                }catch(Exception e){spareError=e.Message;}
            }
            if(spareError.Length!=0)ImGui.TextWrapped(spareError);
        }finally{ImGui.EndPopup();}
    }
}
