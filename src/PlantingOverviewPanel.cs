using System.Numerics;
using Dalamud.Bindings.ImGui;
namespace EquinoxCompanion;

public sealed partial class Plugin
{
    private string plantingOverviewSearch="";
    private readonly Dictionary<string,bool> plantingOverviewAccounts=[];
    private static Vector4 OverviewColour(IEnumerable<SharedGardenPlan> plans,DateTimeOffset now) => OverviewStateColour(GardenOverview.Attention(plans,now));
    private static Vector4 OverviewStateColour(string attention) => attention switch {"dead"=>Red,"risk" or "check"=>Orange,"tend"=>new(.4f,.75f,1,1),"harvest" or "cared"=>Green,_=>Grey};
    private float DrawGardenIndicators(IEnumerable<SharedGardenPlan> plans,DateTimeOffset now,Vector2 at,float size)
    {
        var icons=GardenOverview.Indicators(plans,now);var draw=ImGui.GetWindowDrawList();
        foreach(var icon in icons){var color=icon is "ready" or "matched"?Green:icon=="tend"?new Vector4(.25f,.65f,1,1):icon=="unknown"?Grey:Orange;
            draw.AddRectFilled(at,at+new Vector2(size),ImGui.ColorConvertFloat4ToU32(new Vector4(color.X,color.Y,color.Z,.2f)),3);
            GardenImage("assets/icons/"+icon+".png",at+new Vector2(1),new Vector2(size-2));
            draw.AddRect(at,at+new Vector2(size),ImGui.ColorConvertFloat4ToU32(color),3);at.X+=size+3;}
        return icons.Length*(size+3);
    }
    private void DrawOverviewIndicators(IEnumerable<SharedGardenPlan> plans,DateTimeOffset now)
    {
        var list=plans.ToArray();var icons=GardenOverview.Indicators(list,now);if(icons.Length==0)return;
        ImGui.SameLine();var at=ImGui.GetCursorScreenPos();var size=ImGui.GetTextLineHeight();
        ImGui.Dummy(new Vector2(icons.Length*(size+3),size));DrawGardenIndicators(list,now,at,size);
        if(ImGui.IsItemHovered())ImGui.SetTooltip(GardenOverview.Summary(list,now));
    }
    private static void PushGardenGroupColour(Vector4 colour)
    {
        ImGui.PushStyleColor(ImGuiCol.Header,colour*new Vector4(.55f,.55f,.55f,1));
        ImGui.PushStyleColor(ImGuiCol.HeaderHovered,colour*new Vector4(.8f,.8f,.8f,1));
        ImGui.PushStyleColor(ImGuiCol.HeaderActive,colour);
    }
    private readonly UiProjectionCache<(SharedPerson[] People,GardenOverviewHouse[] Houses)> gardenOverviewDisplayCache=new(1000);
    private readonly UiProjectionCache<(Dictionary<string,string> Attention,string Summary)> gardenOverviewStatusCache=new(0);
    private void DrawPlantingOverview()
    {
        if(config.SharedRoster is not {} roster){ImGui.TextWrapped("Connect your shared Journal in Settings to see everyone's houses and garden timers.");return;}
        if(ImGui.SmallButton("Refresh gardens"))nextRosterRead=default;
        SettingsHelp($"Journal updated {DisplayTime.Local(roster.Updated)}. Tend suggested every 12h. Harvest countdowns are estimates; Ready and Dead require game confirmation. T = next suggested tend; H = estimated harvest. Hover for every batch; click to expand. Blue: tend. Green: ready / cared for. Orange: check / risk. Mixed icons show together.");
        ImGui.SetNextItemWidth(-1);
        ImGui.InputTextWithHint("##GardenOverviewSearch","Find person / character / house",ref plantingOverviewSearch,120);
        var now=DateTimeOffset.UtcNow;
        var display=gardenOverviewDisplayCache.Get(roster,
            $"{Player.ContentId}:{config.HouseCharactersFirst}:{config.Planting.Count}:{config.Planting.LastOrDefault()?.EventId}:{config.Tending.Count}:{config.Tending.LastOrDefault()?.EventId}:{DiscoveryReads().GardenRevision}:{gardenBedSync?.Mappings.Count()}:{gardenBedSync?.Mappings.LastOrDefault()?.Id}",Environment.TickCount64,()=>{
                var ordered=roster.People.Select(p=>p with {Characters=OrderedSharedCharacters(p)}).ToArray();
                return (ordered,MeasureWork("Garden: overview houses",()=>GardenOverview.Houses(ordered,GardenPlanSources().Select(EffectiveGardenPlan))));
            });
        var people=display.People;var houses=display.Houses;
        var overviewStatus=gardenOverviewStatusCache.Get(houses,now.ToUnixTimeSeconds().ToString(),Environment.TickCount64,
            ()=>(houses.ToDictionary(h=>h.Batches[0].HouseId,h=>GardenOverview.Attention(h.Batches,now)),GardenOverview.Summary(houses.SelectMany(h=>h.Batches),now)));
        var houseAttention=overviewStatus.Attention;
        Vector4 GroupColour(IEnumerable<SharedCharacter> members)
        {
            var list=members.ToArray();var ids=list.Select(c=>c.Id).ToHashSet();
            var linked=list.SelectMany(c=>c.Houses).Select(h=>h.Id).ToHashSet();
            var states=houses.Where(h=>ids.Contains(h.Character?.Id??"")||linked.Contains(h.Batches[0].HouseId)).Select(h=>houseAttention[h.Batches[0].HouseId]);
            return OverviewStateColour(GardenOverview.CombineAttention(states));
        }
        ImGui.TextWrapped($"{houses.Length} houses · "+overviewStatus.Summary);
        ImGui.Separator();
        var searching=!string.IsNullOrWhiteSpace(plantingOverviewSearch);
        bool Match(string text)=>!searching||text.Contains(plantingOverviewSearch,StringComparison.OrdinalIgnoreCase);
        int PersonRank(SharedPerson p){var i=config.TabOrder.IndexOf("person:"+p.Id);return i<0?int.MaxValue:i;}
        if(!ImGui.BeginTabBar("planting-persons"))return;
        foreach(var person in people.OrderBy(PersonRank))
        {
            if(!ImGui.BeginTabItem(person.Name.Replace("##","")+"###planting-person-"+person.Id))continue;
            ImGui.PushID(person.Id);
            if(ImGui.BeginChild("planting-person-scroll",Vector2.Zero))
            {
                var chars=person.Characters.Where(c=>Match(person.Name+" "+c.Name+" "+c.World+" "+c.Dc+" "+c.Account+" "+string.Join(" ",c.Houses.Select(h=>$"{h.Name} {h.OwnerName} {h.FcName} {h.District} W{h.Ward} P{h.Plot}")))).ToArray();
                var owned=houses.Where(h=>h.Person?.Id==person.Id).ToArray();
                ImGui.TextWrapped($"{chars.Length} characters · {owned.Length} houses · "+GardenOverview.Summary(owned.SelectMany(h=>h.Batches),now));
                foreach(var account in chars.GroupBy(SharedCharacterGrouping.AccountKey))
                {
                    ImGui.PushID("account-"+account.Key);
                    var key=person.Id+":"+account.Key;
                    var expanded=searching||plantingOverviewAccounts.GetValueOrDefault(key);
                    ImGui.SetNextItemOpen(expanded,ImGuiCond.Always);
                    var name=string.IsNullOrWhiteSpace(account.First().Account)?"Account":account.First().Account.Replace("##","");
                    var colour=GroupColour(account);
                    PushGardenGroupColour(colour);
                    var open=ImGui.CollapsingHeader($"{name} · {account.Count()} characters###account");
                    ImGui.PopStyleColor(3);
                    if(!searching&&open!=expanded)plantingOverviewAccounts[key]=open;
                    if(open)
                    {
                        ImGui.Indent();
                        foreach(var group in new[]{"Regulars","Floaters","Empty","Pending sync"})
                        {
                            var grouped=account.Where(c=>SharedCharacterGrouping.Group(c)==group).ToArray();
                            if(grouped.Length==0)continue;
                            ImGui.PushID(group);
                            ImGui.SetNextItemOpen(searching,searching?ImGuiCond.Always:ImGuiCond.Once);
                            PushGardenGroupColour(GroupColour(grouped));
                            var groupOpen=ImGui.TreeNodeEx($"{group} · {grouped.Length}###group",ImGuiTreeNodeFlags.Framed|ImGuiTreeNodeFlags.SpanAvailWidth);
                            ImGui.PopStyleColor(3);
                            if(groupOpen)
                            {
                                foreach(var character in grouped)DrawOverviewCharacter(character,houses,now,searching);
                                ImGui.TreePop();
                            }
                            ImGui.PopID();
                        }
                        ImGui.Unindent();
                    }
                    ImGui.PopID();
                }
                if(chars.Length==0)ImGui.TextDisabled(searching?"No characters match this search.":"No visible characters in this profile.");
            }
            ImGui.EndChild();ImGui.PopID();ImGui.EndTabItem();
        }
        var unassigned=houses.Where(h=>h.Character is null).ToArray();
        if(unassigned.Length>0&&ImGui.BeginTabItem("Other gardens###planting-unassigned"))
        {
            if(ImGui.BeginChild("planting-unassigned-scroll",Vector2.Zero))
                foreach(var house in unassigned)
                    if(Match(string.Join(" ",house.Batches.Select(p=>$"{p.HouseName} {p.World} {p.District} W{p.Ward} P{p.Plot}"))))DrawOverviewHouse(house,now);
            ImGui.EndChild();ImGui.EndTabItem();
        }
        ImGui.EndTabBar();
    }

    private void DrawOverviewCharacter(SharedCharacter character,GardenOverviewHouse[] houses,DateTimeOffset now,bool searching)
    {
        ImGui.PushID(character.Id);
        var assigned=houses.Where(h=>h.Character?.Id==character.Id).ToArray();
        var shared=houses.Where(h=>h.Character?.Id!=character.Id&&character.Houses.Any(x=>x.Id==h.Batches[0].HouseId)).ToArray();
        var linked=assigned.Concat(shared).ToArray();
        var plans=linked.SelectMany(h=>h.Batches).ToArray();
        var position=ImGui.GetCursorScreenPos();
        var width=Math.Max(1,ImGui.GetContentRegionAvail().X);
        var nameWidth=width*.42f;
        var iconSize=ImGui.GetTextLineHeight();
        var iconWidth=GardenOverview.Indicators(plans,now).Length*(iconSize+3);
        var timersWidth=Math.Max(1,width-nameWidth-iconWidth-ImGui.GetStyle().FramePadding.X*2);
        var timers=string.Join(" | ",linked.SelectMany(h=>h.Batches.Select(b=>
            $"{(linked.Length>1?(h.House?.Type=="Free Company house"?"FC ":"Private "):"")}B{b.Batch}: {GardenOverview.HeaderSummary([b],now)}")));
        if(plans.Length==0)timers="No gardens recorded";
        else if(ImGui.CalcTextSize(timers).X>timersWidth)
            timers=$"{plans.Length} batch{(plans.Length==1?"":"es")} · "+GardenOverview.HeaderSummary(plans,now);
        ImGui.SetNextItemOpen(searching,searching?ImGuiCond.Always:ImGuiCond.Once);
        var label=FitOverviewText($"{character.Name.Replace("##","")} · {character.World}",nameWidth-ImGui.GetFrameHeight());
        var colour=OverviewColour(plans,now);
        ImGui.PushStyleColor(ImGuiCol.Header,new Vector4(colour.X,colour.Y,colour.Z,.22f));
        var expanded=ImGui.CollapsingHeader(label+"###character");
        ImGui.PopStyleColor();
        var hovered=ImGui.IsItemHovered();
        var draw=ImGui.GetWindowDrawList();
        draw.PushClipRect(new Vector2(position.X+nameWidth,position.Y),new Vector2(position.X+width-iconWidth,position.Y+ImGui.GetFrameHeight()),true);
        draw.AddText(new Vector2(position.X+nameWidth,position.Y+ImGui.GetStyle().FramePadding.Y),ImGui.ColorConvertFloat4ToU32(colour),FitOverviewText(timers,timersWidth));
        draw.PopClipRect();
        DrawGardenIndicators(plans,now,new Vector2(position.X+width-iconWidth,position.Y+ImGui.GetStyle().FramePadding.Y),iconSize);
        if(hovered)
        {
            ImGui.BeginTooltip();ImGui.PushTextWrapPos(ImGui.GetFontSize()*40);
            ImGui.TextUnformatted($"{character.Name} · {character.World} · {character.Account}");
            if(plans.Length==0)ImGui.TextDisabled("No gardens recorded.");
            foreach(var house in linked)
            {
                ImGui.Separator();
                var first=house.Batches[0];
                ImGui.TextWrapped(OverviewOwner(house)+$" · {first.World} · {first.District} W{first.Ward} P{first.Plot}");
                foreach(var batch in house.Batches)
                {
                    ImGui.TextWrapped($"Batch {batch.Batch}: "+GardenOverview.Summary([batch],now));
                    var last=batch.Beds.Where(b=>b.Watered is not null&&!GardenTiming.FirstTendDue(b.Planted,b.Watered,now)).MaxBy(b=>b.Watered);
                    if(last?.Watered is {} at)ImGui.TextWrapped($"Last tended: {DisplayTime.Local(at)} · {(last.TendedBy.Length>0?last.TendedBy:"Unknown gardener")}");
                }
            }
            ImGui.TextDisabled("T: suggested every 12h · H: estimate; confirm maturity in game.");
            ImGui.PopTextWrapPos();ImGui.EndTooltip();
        }
        if(expanded)
        {
            ImGui.Indent();
            ImGui.TextDisabled(character.Account+" · "+SharedLocation(character));
            DrawCharacterTravel(character);
            foreach(var house in assigned)DrawOverviewHouse(house,now);
            foreach(var house in shared)
            {
                ImGui.TextDisabled($"Shared with {house.Person?.Name} / {house.Character?.Name}");
                DrawOverviewHouse(house,now);
            }
            if(assigned.Length==0&&shared.Length==0)ImGui.TextDisabled("No house garden linked to this character yet.");
            ImGui.Unindent();
        }
        ImGui.PopID();
    }

    private static string FitOverviewText(string text,float width)
    {
        return BoundedUiText.Fit(text,width,value=>ImGui.CalcTextSize(value).X);
    }

    private static string OverviewOwner(GardenOverviewHouse house) => house.House?.Type=="Free Company house"
        ? "FC: "+(string.IsNullOrWhiteSpace(house.House.FcName)?"Name not recorded":house.House.FcName)
        : "Owner: "+(string.IsNullOrWhiteSpace(house.House?.OwnerName)?"Not recorded":house.House.OwnerName);

    private string overviewTravelHouse="",overviewTravelStatus="";
    private void DrawOverviewHouse(GardenOverviewHouse house,DateTimeOffset now)
    {
        var first=house.Batches[0];var estate=house.House;
        var owner=OverviewOwner(house);
        ImGui.PushID(first.HouseId);
        ImGui.SetNextItemOpen(false,ImGuiCond.Once);
        ImGui.PushStyleColor(ImGuiCol.Text,OverviewColour(house.Batches,now));
        var houseOpen=ImGui.TreeNode($"{owner.Replace("##","")}###house");
        ImGui.PopStyleColor();
        DrawOverviewIndicators(house.Batches,now);
        SameLineIfFits(ButtonWidth("GO SEE"));
        var valid=NativeHousingPolicy.Address(first.Ward,first.Plot)&&NativeHousingPolicy.District(first.District)!=null&&!string.IsNullOrWhiteSpace(first.World);
        ImGui.BeginDisabled(!Player.IsLoaded||!valid);
        if(ImGui.SmallButton("GO SEE")){
            EnsureBidWorlds();var world=bidWorlds!.FirstOrDefault(w=>string.Equals(w.Name,first.World,StringComparison.OrdinalIgnoreCase)).Id;
            if(world==0)overviewTravelStatus="This garden's world could not be identified.";
            else{GoSeeBid(world,first.District,first.Ward,first.Plot);overviewTravelStatus=bidTravelMessage;}
            overviewTravelHouse=first.HouseId;
        }
        var goSeeHovered=ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled);ImGui.EndDisabled();
        if(goSeeHovered)ImGui.SetTooltip(!Player.IsLoaded?"Log in first, then GO SEE travels with your current character.":!valid?"Sync this house's world, district, ward and plot first.":$"Visit {first.World} · {first.District} W{first.Ward} P{first.Plot}. Stop at the plot entrance; no house entry or garden care.");
        if(overviewTravelHouse==first.HouseId&&overviewTravelStatus.Length>0)ImGui.TextWrapped(overviewTravelStatus);
        if(houseOpen)
        {
            ImGui.TextWrapped($"{first.World} · {first.District} · W{first.Ward} P{first.Plot}");
            if(!string.IsNullOrWhiteSpace(first.HouseName))ImGui.TextUnformatted(first.HouseName);
            if(house.LinkedCharacters.Length>1)ImGui.TextWrapped("Shared with: "+string.Join(", ",house.LinkedCharacters));
            foreach(var batch in house.Batches)
            {
                ImGui.PushID(batch.Batch);
                ImGui.SetNextItemOpen(false,ImGuiCond.Once);
                ImGui.PushStyleColor(ImGuiCol.Text,OverviewColour([batch],now));
                var expanded=ImGui.TreeNode($"Batch {batch.Batch}###batch");
                ImGui.PopStyleColor();
                DrawOverviewIndicators([batch],now);
                SameLineIfFits(ButtonWidth("Website plan"));
                if(ImGui.SmallButton("Website plan"))Dalamud.Utility.Util.OpenLink(GardenCareStatus.WebsiteUrl(batch.HouseId,batch.Batch));
                if(SharedGardenLocation.Match(currentAddress,[batch])==batch.HouseId)
                {
                    SameLineIfFits(ButtonWidth("Open Gardening guide"));if(ImGui.SmallButton("Open Gardening guide")){plantingBatch=batch.Batch;previousPlantingHouse=batch.HouseId;plantingHouseId=batch.HouseId;plantingWindow.IsOpen=true;}
                }
                ImGui.PushStyleColor(ImGuiCol.Text,OverviewColour([batch],now));
                ImGui.TextWrapped(GardenOverview.Summary([batch],now));
                ImGui.PopStyleColor();
                if(expanded)
                {
                    if(ImGui.BeginTable("beds", 4, ImGuiTableFlags.SizingFixedFit | ImGuiTableFlags.BordersInnerH | ImGuiTableFlags.RowBg))
                    {
                        ImGui.TableSetupColumn("Bed / crop");ImGui.TableSetupColumn("Status");ImGui.TableSetupColumn("Tending");ImGui.TableSetupColumn("Harvest estimate");ImGui.TableHeadersRow();
                        foreach(var bed in batch.Beds.OrderBy(b=>b.Bed))
                        {
                            var row=GardenOverview.Bed(batch,bed,now);
                            var color=row.State=="dead"?Red:row.State=="ready"?Green:row.State is "wilted" or "wilt-estimated" or "at-risk" or "dead-estimated"?Orange:row.TendDue?new Vector4(.4f,.75f,1,1):Grey;
                            ImGui.TableNextRow();ImGui.TableNextColumn();ImGui.TextWrapped($"{bed.Bed} · {row.Crop}");
                            if(ImGui.IsItemHovered())
                            {
                                ImGui.BeginTooltip();
                                if(bed.Crop.Length>0)ImGui.TextUnformatted("Plan: "+bed.Crop);
                                if(bed.ActualSoil.Length>0)ImGui.TextUnformatted("Soil: "+bed.ActualSoil);
                                if(bed.Planted is {} planted)ImGui.TextUnformatted($"Planted: {DisplayTime.Local(planted)}");
                                if(bed.Watered is {} watered&&!GardenTiming.FirstTendDue(bed.Planted,bed.Watered,now))ImGui.TextUnformatted($"Last tended: {DisplayTime.Local(watered)} · {(bed.TendedBy.Length>0?bed.TendedBy:"Unknown gardener")}");
                                if(bed.ObservedAt is {} seen)ImGui.TextUnformatted($"Last observed: {DisplayTime.Local(seen)}");
                                ImGui.EndTooltip();
                            }
                            ImGui.TableNextColumn();ImGui.PushStyleColor(ImGuiCol.Text,color);ImGui.TextWrapped(row.Status);ImGui.PopStyleColor();
                            ImGui.TableNextColumn();ImGui.TextWrapped(row.Care);
                            if(ImGui.IsItemHovered()&&row.NextTend is {} tend)ImGui.SetTooltip($"Suggested tend: {DisplayTime.Local(tend)}");
                            ImGui.TableNextColumn();ImGui.TextWrapped(row.Harvest);
                            if(ImGui.IsItemHovered()&&row.HarvestAt is {} harvest)ImGui.SetTooltip($"Estimated harvest: {DisplayTime.Local(harvest)}");
                        }
                        ImGui.EndTable();
                    }
                    ImGui.TreePop();
                }
                ImGui.PopID();
            }
            ImGui.TreePop();
        }
        ImGui.PopID();
    }
}
