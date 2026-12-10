using System.Numerics;
using FFXIVClientStructs.FFXIV.Client.Game;
using Dalamud.Bindings.ImGui;
using Dalamud.Game.Addon.Events;
using Dalamud.Game.Addon.Lifecycle;
using Dalamud.Game.Addon.Lifecycle.AddonArgTypes;
using FFXIVClientStructs.FFXIV.Client.UI;
using FFXIVClientStructs.FFXIV.Client.UI.Agent;
using FFXIVClientStructs.FFXIV.Component.GUI;
using Lumina.Excel.Sheets;
namespace EquinoxCompanion;
public sealed partial class Plugin
{
    private Vector2 mapTravelPress;
    private uint mapTravelPressMap;
    private string mapTravelPressWindow="";
    private HashSet<string> mapTravelPressLabels=new(StringComparer.Ordinal);
    private long mapTravelInputCount;
    private string mapTravelLastResult="No map click received";
    private bool mapTravelPressed,mapTravelDragged;
    private DateTimeOffset mapTravelNext;
    private void InitializeMapAethernetTravel(){
        Addons.RegisterListener(AddonEvent.PreReceiveEvent,"_NaviMap",OnMapAethernetInput);
        Addons.RegisterListener(AddonEvent.PreReceiveEvent,"AreaMap",OnMapAethernetInput);
        Addons.RegisterListener(AddonEvent.PreReceiveEvent,"TelepotTown",OnMapAethernetInput);
    }
    private void TraceMapClick(string reason,object? detail=null){mapTravelLastResult=reason;RecordTravelPrompt("Map click",new{reason,detail});}
    private unsafe HashSet<string> MapTravelLabels(){
        var tooltip=SellerAddon("Tooltip");
        return tooltip==null?new(StringComparer.Ordinal):TravelNodeText(&tooltip->UldManager).Select(MapTravelPolicy.TooltipName).Where(x=>x.Length>0).ToHashSet(StringComparer.Ordinal);
    }
    private unsafe void OnMapAethernetInput(AddonEvent type,AddonArgs args)
    {

        if(args is not AddonReceiveEventArgs input||input.AtkEventData==nint.Zero)return;
        if(input.AtkEventType!=AddonEventType.MouseDown&&input.AtkEventType!=AddonEventType.MouseMove&&input.AtkEventType!=AddonEventType.MouseUp)return;
        var data=(AtkEventData*)input.AtkEventData;var map=AgentMap.Instance();
        if(map==null)return;
        var clickedMap=args.AddonName=="_NaviMap" ? map->CurrentMapId : map->SelectedMapId;
        var mouse=new Vector2(data->MouseData.PosX,data->MouseData.PosY);
        if(input.AtkEventType==AddonEventType.MouseDown){
            mapTravelPressed=data->MouseData.ButtonId==0;mapTravelDragged=false;mapTravelPress=mouse;mapTravelPressMap=clickedMap;mapTravelPressWindow=args.AddonName;mapTravelPressLabels=config.MapAethernetTravel?MapTravelLabels():new(StringComparer.Ordinal);return;
        }
        if(input.AtkEventType==AddonEventType.MouseMove){
            if(mapTravelPressed&&Vector2.DistanceSquared(mouse,mapTravelPress)>25*MathF.Pow(AtkUnitBase.GetGlobalUIScale(),2))mapTravelDragged=true;
            return;
        }
        var click=mapTravelPressWindow==args.AddonName&&mapTravelPressed&&data->MouseData.ButtonId==0&&!mapTravelDragged&&Vector2.DistanceSquared(mouse,mapTravelPress)<=25*MathF.Pow(AtkUnitBase.GetGlobalUIScale(),2)&&mapTravelPressMap==clickedMap;
        mapTravelPressed=false;
        var io=ImGui.GetIO();
        if(!click)return;
        mapTravelInputCount++;
        if(!config.MapAethernetTravel){TraceMapClick("Disabled in Travel settings");return;}
        if(io.KeyCtrl||io.KeyAlt||io.KeyShift){TraceMapClick("Modifier held");return;}
        if(NearbyTravelBusy()||LifestreamBusy()){TraceMapClick("Another activity blocks travel");return;}
        if(DateTimeOffset.UtcNow<mapTravelNext)return;
        try{
            var labels=MapTravelLabels();
            if(labels.Count==0)labels=mapTravelPressLabels;
            if(args.AddonName=="TelepotTown"){TryMapTownClick((AtkUnitBase*)args.Addon.Address,data,labels);return;}
            if(args.AddonName=="_NaviMap"){
                var destinationName=MinimapShardName((AddonNaviMap*)args.Addon.Address,map,mouse);
                if(destinationName!=0 && TryResidentialMapShard(Client.TerritoryType,[destinationName],labels,data,clickedMap))return;
                var localShard=CityMinimapShard(destinationName);
                if(localShard is {} shard) StartMapShard(shard,data,clickedMap);
                else TraceMapClick("No unique local minimap shard",new{map=clickedMap});
                return;
            }
            var addon=(AddonAreaMap*)args.Addon.Address;
            if(addon==null)return;
            var cursorX=MapTravelPolicy.CursorCoordinate(addon->MouseXInteger,addon->MouseXDecimal);
            var cursorY=MapTravelPolicy.CursorCoordinate(addon->MouseYInteger,addon->MouseYDecimal);
            var selected=DataManager.GetExcelSheet<Map>().GetRowOrDefault(map->SelectedMapId);
            if(selected is not {} row||row.SizeFactor==0||!DataManager.GetSubrowExcelSheet<MapMarker>().TryGetRow(row.MapMarkerRange,out var markers)){TraceMapClick("Map marker data unavailable",new{map=map->SelectedMapId});return;}
            var hits=markers.Where(m=>m.Icon!=0 && MapTravelPolicy.Hit(m.X,m.Y,row.SizeFactor,cursorX,cursorY)).ToArray();
            // The marker is drawn in screen pixels. At low zoom its clickable icon can
            // extend past the coordinate tolerance, and adjacent map labels can overlap it.
            var component=addon->ComponentMap;
            if(component!=null && component->BaseMapImage!=null && component->OwnerNode!=null){
                FFXIVClientStructs.FFXIV.Common.Math.Bounds texture,clip;
                component->BaseMapImage->GetBounds(&texture);
                component->OwnerNode->GetBounds(&clip);
                if(texture.Width>0 && texture.Height>0 && mouse.X>=clip.Pos1.X && mouse.X<=clip.Pos2.X &&
                    mouse.Y>=clip.Pos1.Y && mouse.Y<=clip.Pos2.Y){
                    var origin=new Vector2(texture.Pos1.X,texture.Pos1.Y);
                    var size=new Vector2(texture.Width,texture.Height);
                    var radius=9f*addon->Scale;
                    var icons=markers.Where(m=>m.Icon!=0)
                        .Select(m=>(Marker:m,Distance:Vector2.Distance(mouse,origin+new Vector2(m.X,m.Y)/2048f*size)))
                        .Where(x=>x.Distance<=radius).OrderBy(x=>x.Distance).Take(2).ToArray();
                    if(icons.Length>0 && (icons.Length==1 || icons[1].Distance-icons[0].Distance>2f*addon->Scale))
                        hits=[icons[0].Marker];
                }
            }
            var shardNames=hits.Where(m=>m.DataType==4 && m.Icon==60430).Select(m=>m.DataKey.RowId).Distinct().ToArray();
            if(shardNames.Length==0 && labels.Count>0)
                shardNames=markers.Where(m=>m.DataType==4 && m.Icon==60430).Select(m=>m.DataKey.RowId).Distinct().ToArray();
            if(TryResidentialMapShard(row.TerritoryType.RowId,shardNames,labels,data,clickedMap))return;
            var matches=DataManager.GetExcelSheet<Aetheryte>().Where(a=>a.AethernetGroup!=0 && a.Territory.RowId==row.TerritoryType.RowId &&
                hits.Any(m=>MapTravelPolicy.MatchesDestination(m.DataType,m.DataKey.RowId,m.Icon,m.PlaceNameSubtext.RowId,a.IsAetheryte,a.RowId,a.AethernetName.RowId))).ToArray();
            labels.RemoveWhere(label=>label.Equals("Aethernet Shard",StringComparison.OrdinalIgnoreCase));
            if(labels.Count>0)
                matches=matches.Where(a=>labels.Any(label=>AethernetTravelPolicy.NameMatches(a.AethernetName.Value.Name.ToString(),label) ||
                    a.IsAetheryte && label.Equals(a.PlaceName.Value.Name.ToString().Trim(),StringComparison.OrdinalIgnoreCase))).ToArray();
            else if(hits.Length!=1)
                matches=[];
            // The label extends beyond its icon. A unique named shard on the displayed map
            // also identifies the destination when the cursor misses all marker icons.
            if(matches.Length==0 && labels.Count>0)
                matches=DataManager.GetExcelSheet<Aetheryte>().Where(a=>!a.IsAetheryte && a.AethernetGroup!=0 &&
                    a.Territory.RowId==row.TerritoryType.RowId && labels.Any(label=>AethernetTravelPolicy.NameMatches(a.AethernetName.Value.Name.ToString(),label)) &&
                    markers.Any(m=>MapTravelPolicy.MatchesDestination(m.DataType,m.DataKey.RowId,m.Icon,m.PlaceNameSubtext.RowId,false,a.RowId,a.AethernetName.RowId) &&
                        (hits.Length==0 || MapTravelPolicy.Hit(m.X,m.Y,row.SizeFactor,cursorX,cursorY)))).ToArray();
            if(matches.Length!=1){TraceMapClick("No unique destination marker",new{map=map->SelectedMapId,x=cursorX,y=cursorY,labels=labels.ToArray(),matches=matches.Length});return;}
            var target=matches[0];
            // Ordinary long-distance aetheryte clicks retain the game's teleport prompt.
            if(target.IsAetheryte&&!Objects.Any(o=>o.ObjectKind==Dalamud.Game.ClientState.Objects.Enums.ObjectKind.Aetheryte&&o.IsTargetable&&DataManager.GetExcelSheet<Aetheryte>().GetRowOrDefault(o.BaseId)?.AethernetGroup==target.AethernetGroup))return;
            StartMapShard(target,data,clickedMap);
        }catch(Exception ex){Log.Debug(ex,"Map aethernet click failed");RecordTravelPrompt("Map destination error",new{error=ex.GetType().Name});}
    }
    private unsafe bool TryResidentialMapShard(uint territory,uint[] placeNames,HashSet<string> labels,AtkEventData* input,uint mapId)
    {
        if(placeNames.Length==0 || territory!=Client.TerritoryType)return false;
        var housing=HousingManager.Instance();
        if(housing==null || housing->GetCurrentHousingTerritoryType()!=HousingTerritoryType.Outdoor)return false;
        var ward=BringWardDestination.Capture(territory,housing->GetCurrentWard()+1,true);
        if(ward==null)return false;
        var destinations=DataManager.GetExcelSheet<HousingAethernet>().Where(s=>s.TerritoryType.RowId==territory &&
            MapTravelPolicy.ResidentialDestination(placeNames,labels,s.PlaceName.RowId,s.PlaceName.Value.Name.ToString())).Take(2).ToArray();
        if(destinations.Length!=1)return false;
        var target=destinations[0];
        StartNativeHousing(Player.CurrentWorld.RowId,ward.District,ward.Ward,1,shardOnly:target.RowId);
        if(nativeHousingTrip==null){TraceMapClick(bidTravelMessage);return true;}
        input->MouseData.ButtonId=50;
        mapTravelNext=DateTimeOffset.UtcNow.AddSeconds(1);
        TraceMapClick("Residential shard selected",new{mapId,ward.Ward,shard=target.RowId});
        FollowChatNotice("TRAVEL — Heading to "+target.PlaceName.Value.Name.ToString()+".");
        return true;
    }
    private unsafe ushort MinimapShardName(AddonNaviMap* addon,AgentMap* map,Vector2 mouse)
    {
        if(addon==null || map->MiniMapMarkerCount>map->MiniMapMarkers.Length)return 0;
        ushort destinationName=0;
        foreach(var marker in addon->NaviMap.NaviMapMarkers){
            if(marker.IconId!=60430 || marker.ComponentNode==null)continue;
            var node=&marker.ComponentNode->AtkResNode;
            if(!MarkerVisible(node))continue;
            FFXIVClientStructs.FFXIV.Common.Math.Bounds bounds;
            node->GetBounds(&bounds);
            if(bounds.Width<=0 || bounds.Height<=0 || mouse.X<bounds.Pos1.X || mouse.X>bounds.Pos2.X ||
                mouse.Y<bounds.Pos1.Y || mouse.Y>bounds.Pos2.Y)continue;
            for(var i=0;i<map->MiniMapMarkerCount;i++){
                var live=map->MiniMapMarkers[i];
                if(live.DataType!=4 || live.MapMarker.IconId!=marker.IconId ||
                    live.MapMarker.X!=marker.X || live.MapMarker.Y!=marker.Y)continue;
                if(destinationName!=0 && destinationName!=live.DataKey)return 0;
                destinationName=live.DataKey;
            }
        }
        return destinationName;
    }
    private Aetheryte? CityMinimapShard(ushort destinationName)
    {
        if(destinationName==0)return null;
        var rows=DataManager.GetExcelSheet<Aetheryte>().Where(a=>!a.IsAetheryte && a.AethernetGroup!=0 &&
            a.Territory.RowId==Client.TerritoryType && a.AethernetName.RowId==destinationName).Take(2).ToArray();
        return rows.Length==1 ? rows[0] : null;
    }
    private unsafe void StartMapShard(Aetheryte target,AtkEventData* data,uint mapId)
    {
        mapTravelNext=DateTimeOffset.UtcNow.AddSeconds(1);
        if(!RequestUnlockedAethernet(target.RowId,out var reason)){TraceMapClick(reason,new{id=target.RowId,map=mapId});FollowChatNotice("TRAVEL — "+reason);return;}
        // Consume only a validated, accepted left click so the native paid-teleport prompt does not also open.
        data->MouseData.ButtonId=50;
        FollowChatNotice("TRAVEL — Heading to "+target.AethernetName.Value.Name.ToString()+" via aethernet.");
        mapTravelLastResult="Destination selected";RecordTravelPrompt("Map destination selected",new{id=target.RowId,name=target.AethernetName.Value.Name.ToString(),map=mapId});
    }
    private unsafe void TryMapTownClick(AtkUnitBase* town,AtkEventData* input,HashSet<string> labels)
    {
        var agent=AgentTelepotTown.Instance();
        if(town==null||agent==null||agent->Data==null||agent->Data->AetheryteCount>64){TraceMapClick("Aethernet list unavailable");return;}
        var choices=AethernetChoices(town).Where(x=>labels.Any(label=>AethernetTravelPolicy.NameMatches(MapTravelPolicy.TooltipName(x.Name),label))).ToArray();
        if(choices.Length!=1){TraceMapClick("No unique aethernet tooltip",new{labels=labels.ToArray(),matches=choices.Length});return;}
        var index=choices[0].Callback;
        if(index>=agent->Data->AetheryteCount){TraceMapClick("Aethernet index outside current list");return;}
        var entry=agent->Data->Entries[(int)index];
        var name=DataManager.GetExcelSheet<PlaceName>().GetRowOrDefault(entry.PlaceNameId)?.Name.ToString().Trim();
        if(!MapTravelPolicy.CanSelectTown(MapTravelPolicy.TooltipName(choices[0].Name),name,entry.IsLocked,entry.IsUnusable,entry.IsCurrent)){
            TraceMapClick("Aethernet destination unavailable or already current",new{index,entry.AetheryteId,entry.IsLocked,entry.IsUnusable,entry.IsCurrent});return;
        }
        mapTravelNext=DateTimeOffset.UtcNow.AddSeconds(1);
        input->MouseData.ButtonId=50;
        TraceMapClick("Selected from open aethernet map",new{index,id=entry.AetheryteId,name});
        NativeTravelCallback(town,11,(int)index);
    }

}
