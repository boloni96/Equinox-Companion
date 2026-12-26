using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Textures;

namespace EquinoxCompanion;

public sealed partial class Plugin
{
    private readonly ItemIconIndex itemRowIcons=new(static id=>
        DataManager.GetExcelSheet<Lumina.Excel.Sheets.Item>().GetRowOrDefault(id)?.Icon??0);

    // Reserve the same space during loading and clipping. The following name,
    // checkbox or selectable remains the interactive item for existing handlers.
    private void DrawItemRowIcon(uint raw,bool hq=false,bool compact=false,bool preview=true)
    {
        var size=new Vector2(ImGui.GetTextLineHeight()+(compact?0:4));
        ImGui.Dummy(size);
        if(ImGui.IsItemVisible())
        {
            uint item=ItemIconIndex.BaseItem(raw);
            uint icon=itemRowIcons.Resolve(item,retrievalCatalog?.Icons);
            if(icon!=0)
            {
                hq|=raw is >=1_000_000 and <1_500_000;
                Textures.TryGetFromGameIcon(new GameIconLookup(icon,hq),out var texture);
                var image=texture?.GetWrapOrDefault();
                if(image==null&&hq&&Textures.TryGetFromGameIcon(new GameIconLookup(icon),out var normal))
                    image=normal.GetWrapOrDefault();
                if(image!=null)
                {
                    var start=ImGui.GetItemRectMin();
                    ImGui.GetWindowDrawList().AddImage(image.Handle,start,start+size,Vector2.Zero,Vector2.One,ImGui.GetColorU32(Vector4.One));
                    if(preview && ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
                    {
                        ImGui.BeginTooltip();
                        ImGui.Image(image.Handle,new Vector2(ImGui.GetTextLineHeight()*3.5f));
                        ImGui.SameLine();
                        ImGui.TextUnformatted(SearchItemName(item)+(hq?" HQ":""));
                        ImGui.EndTooltip();
                    }
                }
            }
        }
        ImGui.SameLine(0,ImGui.GetStyle().ItemInnerSpacing.X);
    }

    private void DrawItemLine(uint item,string text,bool hq=false,bool preview=true)
    {
        DrawItemRowIcon(item,hq,compact:true,preview:preview);
        ImGui.TextWrapped(text);
    }
}
