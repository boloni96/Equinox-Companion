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
    private const string ModdedSection="ERP / modded";
    private static readonly string[] EmoteSections=["RP","Greetings & farewells","Affection","Reactions","Facial expressions","Dances & music","Fight poses","Sitting & resting","Food & drink","Cheers & celebrations","Props & activities","Movement & stunts","Fantasy & effects",ModdedSection];
    private int emotePage;
    private bool movingEmoteBar;
    private string emoteBarStatus="", moddedEmoteStatus="";
    private sealed record EmoteInfo(string Group,string Hint,uint Item);
    private sealed record BarEmote(uint Id,string Name,uint Icon,EmoteInfo Info);
    private Dictionary<string,BarEmote[]>? emoteSections;
    private BarEmote[] moddedEmotes=[];
    private ulong moddedCharacter;
    private DateTimeOffset nextModdedRead;

    private void OpenEmoteBar()
    {
        config.EmoteBarVisible=true;
        config.EmoteBarCollapsed=false;
        SaveConfiguration();
    }

    private void DrawEmoteBar()
    {
        if(!config.EmoteBarVisible || !Player.IsLoaded)return;
        var viewport=ImGui.GetMainViewport();
        var anchor=new Vector2(config.EmoteBarX??8,config.EmoteBarY??viewport.WorkSize.Y/2);
        BarEmote[] list=[];
        if(!config.EmoteBarCollapsed){
            LoadEmoteCatalogue();
            list=config.EmoteBarSection==ModdedSection?GetModdedEmotes():
                emoteSections!.GetValueOrDefault(config.EmoteBarSection)??emoteSections["RP"];
        }
        var layout=new EmoteBarLayout(viewport.WorkSize,anchor,ImGui.GetFontSize(),Math.Clamp(config.EmoteIconSize,18,80),
            Math.Clamp(config.EmotesPerPage,1,32),list.Length,emotePage);
        ImGui.SetNextWindowPos(viewport.WorkPos+layout.Origin,ImGuiCond.Always);
        ImGui.SetNextWindowSize(layout.Size,ImGuiCond.Always);
        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding,Vector2.Zero);
        ImGui.PushStyleVar(ImGuiStyleVar.WindowMinSize,Vector2.One);
        var visible=ImGui.Begin("Emote shortcuts###EquinoxEmoteBar",ImGuiWindowFlags.NoSavedSettings |
            ImGuiWindowFlags.NoDecoration | ImGuiWindowFlags.NoBackground | ImGuiWindowFlags.NoMove |
            ImGuiWindowFlags.NoDocking | ImGuiWindowFlags.NoFocusOnAppearing);
        ImGui.PopStyleVar(2);
        if(visible){
            ImGui.PushStyleVar(ImGuiStyleVar.ItemSpacing,new Vector2(2));
            ImGui.PushStyleVar(ImGuiStyleVar.FramePadding,Vector2.Zero);
            ImGui.PushStyleColor(ImGuiCol.Button,Vector4.Zero);
            ImGui.SetCursorScreenPos(viewport.WorkPos+layout.Anchor);
            var toggle=ImGui.ArrowButton("##emote-handle",EmoteArrow(config.EmoteBarCollapsed?layout.Direction:-layout.Direction));
            if(ImGui.IsItemActivated())movingEmoteBar=false;
            if(ImGui.IsItemActive() && ImGui.IsMouseDragging(ImGuiMouseButton.Left)){
                movingEmoteBar=true;
                var moved=Vector2.Clamp(layout.Anchor+ImGui.GetIO().MouseDelta,Vector2.Zero,
                    Vector2.Max(Vector2.Zero,viewport.WorkSize-new Vector2(ImGui.GetFontSize())));
                config.EmoteBarX=moved.X;config.EmoteBarY=moved.Y;
            }
            if(ImGui.IsItemDeactivated()){
                if(movingEmoteBar){
                    SaveConfiguration();
                }else if(toggle){
                    config.EmoteBarCollapsed=!config.EmoteBarCollapsed;SaveConfiguration();
                }
                movingEmoteBar=false;
            }
            if(ImGui.IsItemHovered()){
                ImGui.BeginTooltip();
                ImGui.TextUnformatted(config.EmoteBarSection+" · click to "+(config.EmoteBarCollapsed?"expand":"collapse"));
                ImGui.TextUnformatted("Drag to move · right-click for categories and options");
                if(config.EmoteBarSection==ModdedSection && moddedEmotes.Length==0 && moddedEmoteStatus.Length>0)
                    ImGui.TextDisabled(moddedEmoteStatus);
                if(emoteBarStatus.Length>0)ImGui.TextDisabled(emoteBarStatus);
                ImGui.EndTooltip();
            }
            if(list.Length>0)DrawEmotePage(layout,list,viewport.WorkPos);
            ImGui.PopStyleColor();
            ImGui.PopStyleVar(2);
            if(ImGui.IsWindowHovered() && ImGui.IsMouseClicked(ImGuiMouseButton.Right))ImGui.OpenPopup("emote-options");
            if(ImGui.BeginPopup("emote-options")){
                if(ImGui.BeginMenu("Category · "+config.EmoteBarSection)){
                    foreach(var name in EmoteSections){
                        if(ImGui.MenuItem(name,"",name==config.EmoteBarSection)){
                            config.EmoteBarSection=name;emotePage=0;emoteBarStatus="";
                            if(name==ModdedSection)nextModdedRead=default;
                            SaveConfiguration();
                        }
                    }
                    ImGui.EndMenu();
                }
                DrawCommittedInteger("Icon size",config.EmoteIconSize,18,80,v=>config.EmoteIconSize=v);
                DrawCommittedInteger("Emotes per page",config.EmotesPerPage,1,32,v=>{config.EmotesPerPage=v;emotePage=0;});
                if(ImGui.MenuItem("Hide bar")){config.EmoteBarVisible=false;SaveConfiguration();}
                ImGui.EndPopup();
            }
        }
        ImGui.End();
    }

    private static ImGuiDir EmoteArrow(Vector2 direction)=>direction.X>0?ImGuiDir.Right:
        direction.X<0?ImGuiDir.Left:direction.Y>0?ImGuiDir.Down:ImGuiDir.Up;

    private void DrawEmotePage(EmoteBarLayout layout,BarEmote[] list,Vector2 viewport)
    {
        emotePage=layout.Page;
        for(var i=0;i<layout.Count;i++){
            ImGui.SetCursorScreenPos(viewport+layout.IconAt(i));
            DrawEmoteShortcut(list[layout.Page*layout.PerPage+i]);
        }
        if(layout.Pages<=1)return;
        ImGui.SetCursorScreenPos(viewport+layout.Previous);
        ImGui.BeginDisabled(layout.Page==0);
        if(ImGui.ArrowButton("Previous emote page",EmoteArrow(-layout.Direction)))emotePage--;
        ImGui.EndDisabled();
        if(ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))ImGui.SetTooltip($"Previous · page {layout.Page+1} of {layout.Pages}");
        ImGui.SetCursorScreenPos(viewport+layout.Next);
        ImGui.BeginDisabled(layout.Page==layout.Pages-1);
        if(ImGui.ArrowButton("Next emote page",EmoteArrow(layout.Direction)))emotePage++;
        ImGui.EndDisabled();
        if(ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))ImGui.SetTooltip($"Next · page {layout.Page+1} of {layout.Pages}");
    }

    private void LoadEmoteCatalogue()
    {
        if(emoteSections!=null)return;
        using var stream=typeof(Plugin).Assembly.GetManifestResourceStream("Equinox.emote-bar-data.json")!;
        var info=System.Text.Json.JsonSerializer.Deserialize<Dictionary<uint,EmoteInfo>>(stream)!;
        var all=DataManager.GetExcelSheet<Emote>()
            .Where(e=>e.RowId is >0 and <=ushort.MaxValue && e.Icon!=0 && e.TextCommand.RowId!=0)
            .Select(e=>new BarEmote(e.RowId,e.Name.ExtractText(),(uint)e.Icon,
                info.GetValueOrDefault(e.RowId)??new EmoteInfo("RP","",0)))
            .Where(e=>e.Name.Length>0).OrderBy(e=>e.Name,StringComparer.CurrentCultureIgnoreCase);
        emoteSections=all.GroupBy(e=>e.Info.Group).ToDictionary(g=>g.Key,g=>g.ToArray());
    }

    private BarEmote[] GetModdedEmotes()
    {
        var now=DateTimeOffset.UtcNow;
        if(moddedCharacter==Player.ContentId && now<nextModdedRead)return moddedEmotes;
        moddedCharacter=Player.ContentId;
        nextModdedRead=now.AddMinutes(1);
        moddedEmotes=[];
        moddedEmoteStatus="Penumbra is unavailable.";
        if(!Pi.InstalledPlugins.Any(p=>p.InternalName=="Penumbra" && p.IsLoaded))return moddedEmotes;
        try{
            var (valid,_,collection)=Pi.GetIpcSubscriber<int,(bool,bool,(Guid,string))>("Penumbra.GetCollectionForObject.V5").InvokeFunc(0);
            if(!valid){moddedEmoteStatus="Waiting for the active character collection.";nextModdedRead=now.AddSeconds(5);return moddedEmotes;}
            var items=Pi.GetIpcSubscriber<Guid,Dictionary<string,object?>>("Penumbra.GetChangedItemsForCollection").InvokeFunc(collection.Item1);
            var ids=items.Values.OfType<Emote>().Select(e=>e.RowId).ToHashSet();
            moddedEmotes=emoteSections!.Values.SelectMany(group=>group).Where(e=>ids.Contains(e.Id))
                .OrderBy(e=>e.Name,StringComparer.CurrentCultureIgnoreCase).ToArray();
            moddedEmoteStatus="No emote replacements identified in this collection.";
        }catch(Exception){
            moddedEmoteStatus="Penumbra could not report this collection’s emotes.";
        }
        return moddedEmotes;
    }

    private unsafe void DrawEmoteShortcut(BarEmote emote)
    {
        var state=UIState.Instance();
        var ready=state!=null && state->PlayerState.IsLoaded;
        var unlocked=ready && state->IsEmoteUnlocked((ushort)emote.Id);
        var size=new Vector2(Math.Clamp(config.EmoteIconSize,18,80));
        var at=ImGui.GetCursorScreenPos();
        ImGui.PushID((int)emote.Id);
        ImGui.BeginDisabled(!unlocked);
        var clicked=ImGui.InvisibleButton("use",size);
        ImGui.EndDisabled();
        var icon=Textures.GetFromGameIcon(emote.Icon).GetWrapOrDefault();
        if(icon!=null)ImGui.GetWindowDrawList().AddImage(icon.Handle,at,at+size,Vector2.Zero,Vector2.One,unlocked?0xffffffffu:0x88999999u);
        else ImGui.GetWindowDrawList().AddText(at,0xffffffff,emote.Name[..1]);
        if(ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled)){
            ImGui.BeginTooltip();
            ImGui.TextUnformatted(emote.Name);
            if(!ready)ImGui.TextDisabled("Checking this character’s emotes…");
            else if(!unlocked){
                ImGui.TextDisabled("Locked on this character");
                if(emote.Info.Item!=0 && DataManager.GetExcelSheet<Item>().GetRowOrDefault(emote.Info.Item) is {} item)
                    ImGui.TextUnformatted("Use "+item.Name.ExtractText());
                ImGui.TextUnformatted(emote.Info.Hint.Length>0?emote.Info.Hint:"Unlock source not recorded.");
                if(emote.Info.Hint.Length>0)ImGui.TextDisabled(emote.Id is 55 or 56 or 57?"Source · The Lodestone":"Source · FFXIV Collect");
            }
            ImGui.EndTooltip();
        }
        if(clicked){
            var manager=EmoteManager.Instance();
            emoteBarStatus=unlocked && manager!=null && manager->CanExecuteEmote((ushort)emote.Id) && manager->ExecuteEmote((ushort)emote.Id)
                ? "" : emote.Name+" is unavailable right now.";
        }
        ImGui.PopID();
    }
}
