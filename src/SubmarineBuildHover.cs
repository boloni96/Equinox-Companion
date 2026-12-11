using System.Numerics;
using System.Text.Json;
using Dalamud.Bindings.ImGui;

namespace EquinoxCompanion;

public sealed partial class Plugin
{
    private sealed record ArtPart(int Id,int Item,int Slot,string Name,int X,int Y,int W,int H,float Height);
    private sealed record ArtDye(string Name,int Rgb);
    private sealed record JournalSubmarineArt(ArtPart[] Parts,Dictionary<int,ArtDye> Dyes);
    private static readonly Lazy<JournalSubmarineArt> submarineArt=new(()=>{
        using var stream=typeof(Plugin).Assembly.GetManifestResourceStream("Equinox.submarine-art.json")!;
        return JsonSerializer.Deserialize<JournalSubmarineArt>(stream)!;
    });
    private static readonly string[] artSlots=["Hull","Stern","Bow","Bridge"];
    private static readonly float[] artWidths=[72,48,52,44],artLeft=[40,-5,109,40+(72-44)/2f];
    private static readonly int[] artLayerOrder=[1,2,0,3];

    private void DrawVesselBuildHover(SubmarineDetails? observed,CachedSubmarine? cached,bool newerCache,string? details=null)
    {
        if(!ImGui.IsItemHovered())return;
        var art=submarineArt.Value;
        var parts=new ArtPart?[4];
        var dyes=new ArtDye?[4];
        var labels=new string[4];
        for(int i=0;i<4;i++){
            var directId=observed?.Parts.ElementAtOrDefault(i)??0;
            var item=cached?.PartItems.ElementAtOrDefault(i)??0;
            bool useItem=item>0 && (directId==0 || newerCache);
            parts[i]=art.Parts.FirstOrDefault(p=>p.Slot==i && (useItem?p.Item==item:p.Id==directId));
            int? stain=observed?.Stains is {} stains && i<stains.Length && parts[i]?.Id==directId ? stains[i] : null;
            dyes[i]=stain is int id?art.Dyes.GetValueOrDefault(id):null;
            var color=stain==0?"Undyed":dyes[i]?.Name??(stain>0?$"Dye #{stain}":"Dye not recorded");
            string name=parts[i]?.Name??cached?.PartNames.ElementAtOrDefault(i)??"";
            labels[i]=$"{(name.Length>0?name:artSlots[i]+" not recorded")} · {color}";
        }
        ImGui.BeginTooltip();
        if(parts.Any(p=>p!=null)){
            var texture=Textures.GetFromFile(Path.Combine(Pi.AssemblyLocation.DirectoryName!,"garden-art","assets","submarines","journal-builds.png")).GetWrapOrDefault();
            float scale=ImGui.GetFontSize()/11f;
            var visibleSlots=artLayerOrder.Where(i=>parts[i]!=null).ToArray();
            float left=visibleSlots.Min(i=>artLeft[i])*scale;
            float right=visibleSlots.Max(i=>artLeft[i]+artWidths[i])*scale;
            float contentWidth=Math.Max(158*scale,labels.Max(label=>ImGui.CalcTextSize(label).X));
            if(!string.IsNullOrWhiteSpace(details))
                contentWidth=Math.Max(contentWidth,ImGui.CalcTextSize(details).X);
            var origin=ImGui.GetCursorScreenPos()+new Vector2((contentWidth-left-right)/2,12*scale);
            ImGui.Dummy(new Vector2(contentWidth,100*scale));
            if(texture!=null)foreach(int i in artLayerOrder){
                if(parts[i] is not {} p)continue;
                float top=i==3?56-(parts[0]?.Height??39)/2+8-p.Height:56-p.Height/2;
                var pos=origin+new Vector2(artLeft[i],top)*scale;
                var dye=dyes[i];
                int y=p.Y+(dye==null?0:960);
                var uv0=new Vector2(p.X/512f,y/1920f);
                var uv1=new Vector2((p.X+p.W)/512f,(y+p.H)/1920f);
                // The Journal applies the stain to luminance and retains each part's alpha.
                float Channel(int shift)=>.2f+.8f*((dye!.Rgb>>shift)&255)/255f;
                var tint=dye==null?Vector4.One:new Vector4(Channel(16),Channel(8),Channel(0),1);
                ImGui.GetWindowDrawList().AddImage(texture.Handle,pos,pos+new Vector2(artWidths[i],p.Height)*scale,
                    uv0,uv1,ImGui.ColorConvertFloat4ToU32(tint));
            }
        }
        foreach(var label in labels)ImGui.TextUnformatted(label);
        if(!string.IsNullOrWhiteSpace(details)){ImGui.Separator();ImGui.TextUnformatted(details);}
        ImGui.EndTooltip();
    }
}
