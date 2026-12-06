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
                if(ImGui.BeginCombo("##emote-category",config.EmoteBarSection)){
                    foreach(var name in EmoteSections){
                        if(ImGui.Selectable(name,name==config.EmoteBarSection)){
                            config.EmoteBarSection=name;emotePage=0;emoteBarStatus="";
                            if(name==ModdedSection)nextModdedRead=default;
                            SaveConfiguration();
                        }
                    }
                    ImGui.EndCombo();
                }
                ImGui.SameLine();
                if(ImGui.SmallButton("Options"))ImGui.OpenPopup("emote-options");
                if(ImGui.BeginPopup("emote-options")){
                    DrawCommittedInteger("Icon size",config.EmoteIconSize,18,80,v=>config.EmoteIconSize=v);
                    DrawCommittedInteger("Emotes per page",config.EmotesPerPage,1,32,v=>{config.EmotesPerPage=v;emotePage=0;});
                    if(ImGui.SmallButton("Hide bar")){config.EmoteBarVisible=false;SaveConfiguration();ImGui.CloseCurrentPopup();}
                    ImGui.EndPopup();
                }
                LoadEmoteCatalogue();
                var section=config.EmoteBarSection;
                var list=section==ModdedSection?GetModdedEmotes():emoteSections!.GetValueOrDefault(section)??emoteSections["RP"];
                var perPage=Math.Clamp(config.EmotesPerPage,1,32);
                var pages=Math.Max(1,(list.Length+perPage-1)/perPage);
                emotePage=Math.Clamp(emotePage,0,pages-1);
                for(var i=0;i<perPage && emotePage*perPage+i<list.Length;i++){
                    if(i%8!=0)ImGui.SameLine();
                    DrawEmoteShortcut(list[emotePage*perPage+i]);
                }
                if(pages>1){
                    ImGui.BeginDisabled(emotePage==0);
                    if(ImGui.ArrowButton("Previous emote page",ImGuiDir.Left))emotePage--;
                    ImGui.EndDisabled();ImGui.SameLine();
                    ImGui.TextUnformatted($"{emotePage+1} / {pages}");
                    ImGui.SameLine();ImGui.BeginDisabled(emotePage==pages-1);
                    if(ImGui.ArrowButton("Next emote page",ImGuiDir.Right))emotePage++;
                    ImGui.EndDisabled();
                }
                if(section==ModdedSection && list.Length==0)ImGui.TextDisabled(moddedEmoteStatus);
                if(emoteBarStatus.Length>0)ImGui.TextDisabled(emoteBarStatus);
            }
        }
        ImGui.End();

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
        if(icon!=null)ImGui.GetWindowDrawList().AddImage(icon.Handle,at,at+size,Vector2.Zero,Vector2.One,unlocked?0xffffffffu:0x66ffffffu);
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
