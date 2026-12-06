using System.Numerics;
using Dalamud.Bindings.ImGui;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.Game.Control;
using FFXIVClientStructs.FFXIV.Client.Game.UI;
using FFXIVClientStructs.FFXIV.Client.UI;
using Lumina.Excel.Sheets;

namespace EquinoxCompanion;

public sealed partial class Plugin
{
    private bool editEmoteBar;
    private string emoteFilter="", emoteGroupName="", emoteBarStatus="";
    private sealed record BarEmote(uint Id,string Name,uint Icon);
    private BarEmote[]? emoteCatalogue;
    private Dictionary<uint,BarEmote>? emotesById;

    private void OpenEmoteBar()
    {
        config.EmoteBarVisible=true;
        config.EmoteBarCollapsed=false;
        SaveConfiguration();
    }

    private void DrawEmoteBar()
    {
        if(!config.EmoteBarVisible || !Player.IsLoaded)return;
        if(config.EmoteBarGroups.Count==0)config.EmoteBarGroups.Add(new(){Name="RP"});
        config.EmoteBarCategory=Math.Clamp(config.EmoteBarCategory,0,config.EmoteBarGroups.Count-1);
        var group=config.EmoteBarGroups[config.EmoteBarCategory];
        var viewport=ImGui.GetMainViewport();
        if(config.EmoteBarX is {} x && config.EmoteBarY is {} y){
            var offset=Vector2.Clamp(new Vector2(x,y),Vector2.Zero,Vector2.Max(Vector2.Zero,viewport.WorkSize-new Vector2(60,36)));
            ImGui.SetNextWindowPos(viewport.WorkPos+offset,ImGuiCond.Appearing);
        }
        if(ImGui.Begin("Emote shortcuts###EquinoxEmoteBar",ImGuiWindowFlags.AlwaysAutoResize|ImGuiWindowFlags.NoTitleBar|ImGuiWindowFlags.NoCollapse)){
            ImGui.Button("::##move",new Vector2(ImGui.GetFrameHeight(),0));
            if(ImGui.IsItemActive() && ImGui.IsMouseDragging(ImGuiMouseButton.Left))
                ImGui.SetWindowPos(ImGui.GetWindowPos()+ImGui.GetIO().MouseDelta);
            if(ImGui.IsItemDeactivated()){
                var offset=ImGui.GetWindowPos()-viewport.WorkPos;
                config.EmoteBarX=offset.X;
                config.EmoteBarY=offset.Y;
                SaveConfiguration();
            }
            if(ImGui.IsItemHovered())ImGui.SetTooltip("Drag to move the emote bar");
            ImGui.SameLine();
            if(ImGui.ArrowButton("Expand or collapse",config.EmoteBarCollapsed?ImGuiDir.Right:ImGuiDir.Left)){
                config.EmoteBarCollapsed=!config.EmoteBarCollapsed;
                SaveConfiguration();
            }
            if(!config.EmoteBarCollapsed){
                ImGui.SameLine();
                ImGui.SetNextItemWidth(ImGui.GetFontSize()*8);
                if(ImGui.BeginCombo("##emote-category",group.Name)){
                    for(var i=0;i<config.EmoteBarGroups.Count;i++){
                        if(ImGui.Selectable(config.EmoteBarGroups[i].Name,i==config.EmoteBarCategory)){
                            config.EmoteBarCategory=i;
                            group=config.EmoteBarGroups[i];
                            SaveConfiguration();
                        }
                    }
                    ImGui.EndCombo();
                }
                ImGui.SameLine();
                if(ImGui.SmallButton("Edit"))editEmoteBar=true;
                if(group.Emotes.Count>0){
                    LoadEmoteCatalogue();
                    for(var i=0;i<group.Emotes.Count;i++){
                        if(i%8!=0)ImGui.SameLine();
                        if(emotesById!.TryGetValue(group.Emotes[i],out var emote))DrawEmoteShortcut(emote);
                        else ImGui.TextDisabled("?");
                    }
                }
                if(emoteBarStatus.Length>0)ImGui.TextDisabled(emoteBarStatus);
            }
        }
        ImGui.End();
        if(editEmoteBar)DrawEmoteEditor(group);
    }

    private void LoadEmoteCatalogue()
    {
        if(emoteCatalogue!=null)return;
        emoteCatalogue=DataManager.GetExcelSheet<Emote>()
            .Where(e=>e.RowId is >0 and <=ushort.MaxValue && e.Icon!=0 && e.TextCommand.RowId!=0)
            .Select(e=>new BarEmote(e.RowId,e.Name.ExtractText(),(uint)e.Icon))
            .Where(e=>e.Name.Length>0).OrderBy(e=>e.Name,StringComparer.CurrentCultureIgnoreCase).ToArray();
        emotesById=emoteCatalogue.ToDictionary(e=>e.Id);
    }

    private unsafe void DrawEmoteShortcut(BarEmote emote)
    {
        var state=UIState.Instance();
        var unlocked=state!=null && state->IsEmoteUnlocked((ushort)emote.Id);
        var size=new Vector2(ImGui.GetFrameHeight()*1.5f);
        var at=ImGui.GetCursorScreenPos();
        ImGui.PushID((int)emote.Id);
        var clicked=ImGui.InvisibleButton("use",size);
        var icon=Textures.GetFromGameIcon(emote.Icon).GetWrapOrDefault();
        if(icon!=null)ImGui.GetWindowDrawList().AddImage(icon.Handle,at,at+size,Vector2.Zero,Vector2.One,unlocked?0xffffffffu:0x66ffffffu);
        else ImGui.GetWindowDrawList().AddText(at,0xffffffff,emote.Name[..1]);
        if(ImGui.IsItemHovered())ImGui.SetTooltip(unlocked?emote.Name:emote.Name+" · locked on this character");
        if(clicked){
            var manager=EmoteManager.Instance();
            emoteBarStatus=unlocked && manager!=null && manager->CanExecuteEmote((ushort)emote.Id) && manager->ExecuteEmote((ushort)emote.Id)
                ? "" : emote.Name+" is unavailable right now.";
        }
        ImGui.PopID();
    }

    private void DrawEmoteEditor(EmoteBarGroup group)
    {
        ImGui.SetNextWindowSize(new Vector2(380,420),ImGuiCond.FirstUseEver);
        if(ImGui.Begin("Edit emote shortcuts###EquinoxEmoteEditor",ref editEmoteBar) && !PauseWindowDraw("Emote editor")){
            ImGui.TextUnformatted("Category · "+group.Name);
            ImGui.InputTextWithHint("##group-name","Category name",ref emoteGroupName,48);
            var name=emoteGroupName.Trim();
            ImGui.BeginDisabled(name.Length==0 || name.Contains('#') || config.EmoteBarGroups.Any(g=>string.Equals(g.Name,name,StringComparison.OrdinalIgnoreCase)));
            if(ImGui.Button("Add category")){
                group=new(){Name=name};config.EmoteBarGroups.Add(group);
                config.EmoteBarCategory=config.EmoteBarGroups.Count-1;emoteGroupName="";SaveConfiguration();
            }
            ImGui.SameLine();
            if(ImGui.Button("Rename")){group.Name=name;emoteGroupName="";SaveConfiguration();}
            ImGui.EndDisabled();
            if(config.EmoteBarGroups.Count>1){
                ImGui.SameLine();
                if(ImGui.Button("Remove…"))ImGui.OpenPopup("remove-emote-group");
                if(ImGui.BeginPopup("remove-emote-group")){
                    if(ImGui.Button("Remove "+group.Name)){
                        config.EmoteBarGroups.Remove(group);config.EmoteBarCategory=0;group=config.EmoteBarGroups[0];
                        SaveConfiguration();ImGui.CloseCurrentPopup();
                    }
                    ImGui.EndPopup();
                }
            }
            if(ImGui.SmallButton("Hide bar")){editEmoteBar=false;config.EmoteBarVisible=false;SaveConfiguration();}
            ImGui.InputTextWithHint("##emote-search","Find an emote",ref emoteFilter,80);
            LoadEmoteCatalogue();
            if(ImGui.BeginChild("emote-picker",Vector2.Zero,false)){
                foreach(var emote in emoteCatalogue!){
                    if(!emote.Name.Contains(emoteFilter,StringComparison.CurrentCultureIgnoreCase))continue;
                    var selected=group.Emotes.Contains(emote.Id);
                    if(ImGui.Checkbox(emote.Name+"###emote-"+emote.Id,ref selected)){
                        if(selected)group.Emotes.Add(emote.Id);else group.Emotes.Remove(emote.Id);
                        SaveConfiguration();
                    }
                }
            }
            ImGui.EndChild();
        }
        ImGui.End();
    }
}
