using FFXIVClientStructs.FFXIV.Client.UI.Info;
using FFXIVClientStructs.FFXIV.Component.GUI;

namespace EquinoxCompanion;

public sealed partial class Plugin
{
    private int fcAccessRevision;
    private readonly Dictionary<string,FcAccessSnapshot> fcAccessCache = new();
    private readonly Dictionary<string,(DateTimeOffset At,int Total,Dictionary<string,string> Rows)> memberPageCache=new();
    private sealed record RankBadgeMap(string Signature, Dictionary<string,string> Badges,Dictionary<string,int> Positions);
    private readonly Dictionary<string,RankBadgeMap> fcBadges=new();
    private static readonly string[] BasicRights = "Company profile||Rank settings|Crest design||Invitations|Applications|Member dismissal|Promotion/demotion|Company board||Short message|Company credits|Executing actions|Discarding actions".Split('|');
    private static readonly string[] HousingRights = "Estate hall access|Estate renaming|Greeting customization|Purchase/relinquish land|Hall construction/removal|Hall remodeling|No furnishing privileges|Furnishing placement|Furnishing placement/removal|Paint fixtures/furnishings|Guest access|Message book management|Planting|Harvesting|Crop disposal|Stabling chocobos|Training chocobos|Orchestrion operation".Split('|');
    private static readonly string[] WorkshopRights = "Workshop construction/removal|Project commencement/discontinuation|Project material delivery|Project progression|Project item collection|Prototype creation|Registration & dismantling|Outfitting|Color customization||Renaming|Voyage deployment/recall|Voyage finalization".Split('|');

    private unsafe FcAccessSnapshot? ReadFcAccess(string id, InfoProxyFreeCompany* fc, InfoProxyFreeCompanyMember* members, DateTimeOffset now)
    {
        var previous = fcAccessCache.GetValueOrDefault(id) ?? RecordedFcAccess(id);
        var main = (AtkUnitBase*)GardenGui.GetAddonByName("FreeCompany").Address;
        var memberPage=(AtkUnitBase*)GardenGui.GetAddonByName("FreeCompanyMember").Address;
        var rankPage=(AtkUnitBase*)GardenGui.GetAddonByName("FreeCompanyRank").Address;
        static bool Visible(AtkUnitBase* page)=>page!=null && page->IsReady && page->IsVisible;
        if ((!Visible(main) && !Visible(memberPage) && !Visible(rankPage)) || fc==null || members==null) return previous;
        var agent=FFXIVClientStructs.FFXIV.Client.UI.Agent.AgentFreeCompany.Instance();
        if(agent!=null && agent->IsAgentActive() && agent->InfoProxyFreeCompany!=null &&
            agent->InfoProxyFreeCompany->Id==fc->Id && agent->InfoProxyFreeCompany->HomeWorldId==fc->HomeWorldId)
            fc=agent->InfoProxyFreeCompany;
        var nativeTitles=new HashSet<string>();
        var ranks = new List<FcAccessRank>();
        foreach (var rank in fc->Ranks)
        {
            string name = rank.NameString.Trim();
            if (name.Length==0) continue;
            nativeTitles.Add(name);
            if(rank.Permissions.IndexOfAnyExcept((byte)0)<0) continue;
            var allowed = new List<string>();
            var denied = new List<string>();
            void Add(uint mask, string[] labels)
            {
                for (int i=0;i<labels.Length;i++)
                    if(labels[i].Length>0) ((mask & (1u<<i))!=0 ? allowed : denied).Add(labels[i]);
            }
            var b=rank.Permissions;
            Add((uint)(b[0]|((b[1]&127)<<8)),BasicRights);
            Add((uint)rank.Housing,HousingRights);
            Add((uint)rank.Workshop,WorkshopRights);
            for(int i=0;i<7;i++)
            {
                int offset=15+3*i;
                int mode=((b[offset/8]|b[offset/8+1]<<8)>>(offset%8))&7;
                bool deposit=(b[(36+i)/8] & (1<<((36+i)%8)))!=0;
                string access=deposit?"deposit only":mode switch {1=>"no access",2=>"view only",4=>"full access",_=>"unverified"};
                allowed.Add((i<5?$"Chest tab {i+1}":i==5?"Chest crystals":"Chest gil")+" · "+access);
            }
            ranks.Add(new(name,rank.MemberCount,[..allowed],[..denied]));
        }
        // Members can arrive before the authorization table. Publish identities independently.
        ranks.RemoveAll(r=>r.Members>512);
        ranks=ranks.GroupBy(r=>r.Name).Where(g=>g.Count()==1).Select(g=>g.First()).ToList();
        var titles=nativeTitles;
        string signature=string.Join("|",fc->Ranks.ToArray().Where(r=>r.NameString.Length>0).Select(r=>r.RankNumber+"/"+r.NameString));
        if(!fcBadges.TryGetValue(id,out var map) || map.Signature!=signature)
            fcBadges[id]=map=new(signature,new(),new());
        var assignments=new Dictionary<string,string>();
        if(fc->ActiveListItemNum==2 || Visible(rankPage))
        {
            ReadVisibleFcRows(rankPage,titles,assignments,map,true);
            if(fc->ActiveListItemNum==2) ReadVisibleFcRows(main,titles,assignments,map,true);
        }
        if(fc->ActiveListItemNum==1 || Visible(memberPage))
        {
            ReadVisibleFcRows(memberPage,titles,assignments,map,false);
            if(fc->ActiveListItemNum==1) ReadVisibleFcRows(main,titles,assignments,map,false);
        }
        string Display(string title)=>map.Positions.TryGetValue(title,out int position)?$"{position} · {title}":title;
        var visibleMembers=new Dictionary<string,string>();
        foreach(var addon in new[]{"FreeCompany","FreeCompanyMember"})
            ReadFcMemberColumns(addon,visibleMembers);
        if(visibleMembers.Count>0)
            memberPageCache[id]=(now,fc->TotalMembers,visibleMembers);
        else if(memberPageCache.TryGetValue(id,out var page) && page.Total==fc->TotalMembers &&
            now-page.At<TimeSpan.FromMinutes(2)) visibleMembers=page.Rows;
        foreach(var item in visibleMembers) assignments[item.Key]=item.Value;
        var known=(previous?.Members??[]).Where(m=>m.Id.Length>0).ToDictionary(m=>m.Id);
        var observed=new Dictionary<string,FcAccessMember>();
        foreach(var member in members->CharDataSpan)
        {
            string name=member.NameString.Trim();
            if(member.ContentId==0 || (member.HomeWorld!=0 && member.HomeWorld!=fc->HomeWorldId) || name.Length==0) continue;
            string memberId=member.ContentId.ToString();
            string oldRank=known.GetValueOrDefault(memberId)?.Rank??"";
            string rank=assignments.GetValueOrDefault(name)??titles.FirstOrDefault(t=>oldRank==t || Display(t)==oldRank)??oldRank;
            if(rank.Length==0 && name==fc->MasterString) rank=map.Positions.FirstOrDefault(kv=>kv.Value==1).Key??"";
            observed[memberId]=new(memberId,name,Display(rank));
        }
        var observedNames=observed.Values.Select(m=>m.Name).ToHashSet();
        foreach(var (name,title) in visibleMembers)
            if(observedNames.Add(name)) observed["name/"+name]=new("",name,Display(title));
        ranks=ranks.Select(r=>r with {Name=Display(r.Name)}).ToList();
        if(previous!=null)
            ranks.AddRange(previous.Ranks.Where(old=>(nativeTitles.Count==0 || nativeTitles.Contains(RawRankTitle(old.Name))) &&
                !ranks.Any(current=>RawRankTitle(current.Name)==RawRankTitle(old.Name))).ToArray());
        ObserveRankAuthorization(main,rankPage,previous,ranks);
        var next=new FcAccessSnapshot(id,now,[..ranks],[..observed.Values.OrderBy(m=>m.Id).ThenBy(m=>m.Name)]);
        if(previous!=null && previous.Members.SequenceEqual(next.Members) && previous.Ranks.Length==ranks.Count &&
            previous.Ranks.Zip(ranks).All(p=>p.First.Name==p.Second.Name && p.First.Members==p.Second.Members && p.First.Allowed.SequenceEqual(p.Second.Allowed) && p.First.Denied.SequenceEqual(p.Second.Denied))) return previous;
        fcAccessRevision++;
        return fcAccessCache[id]=next;
    }

    private unsafe void ObserveRankAuthorization(AtkUnitBase* main,AtkUnitBase* rankPage,FcAccessSnapshot? previous,List<FcAccessRank> ranks)
    {
        // The rank in the player header can differ from the rank selected for inspection.
        var selected=new HashSet<(string Title,int Members)>();
        foreach(var pageAddress in new nint[]{(nint)main,(nint)rankPage}.Distinct())
        {
            var page=(AtkUnitBase*)pageAddress;
            if(page==null || !page->IsVisible || !page->IsReady) continue;
            var columns=Keybound.KeyboundUi.Texts(page->NameString);
            if(!columns.Any(c=>c.Text=="Title") || !columns.Any(c=>c.Text=="Members")) continue;
            foreach(var address in WorldVisitComponents(page))
            {
                var component=(AtkComponentBase*)address;
                if(component->GetComponentType() is not (ComponentType.List or ComponentType.TreeList)) continue;
                var list=(AtkComponentList*)component;
                int index=list->SelectedItemIndex;
                if(list->GetItemCount() is <1 or >15 || index<0 || index>=list->GetItemCount()) continue;
                var row=list->GetItemRenderer(index);
                if(row==null || row->ListItemIndex!=index) continue;
                var texts=TravelNodeText(&row->AtkComponentButton.AtkComponentBase.UldManager);
                if(texts.Count!=3 || texts[0]!=(index+1).ToString() || !int.TryParse(texts[2],out var count) || count is <0 or >512)
                {
                    // Node allocation order can differ from column order.
                    var items=new List<(float X,string Text)>();
                    var uld=&row->AtkComponentButton.AtkComponentBase.UldManager;
                    if(uld->NodeList==null || uld->NodeListCount>512) continue;
                    for(int i=0;i<uld->NodeListCount;i++){
                        var node=uld->NodeList[i];
                        if(node==null || node->Type!=NodeType.Text || !node->IsVisible()) continue;
                        var value=TravelMenuText(((AtkTextNode*)node)->NodeText.StringPtr.Value);
                        if(!string.IsNullOrWhiteSpace(value)) items.Add((node->ScreenX,value));
                    }
                    texts=items.OrderBy(v=>v.X).Select(v=>v.Text).ToList();
                    if(texts.Count!=3 || texts[0]!=(index+1).ToString() || !int.TryParse(texts[2],out count) || count is <0 or >512)
                    {
                        // Some layouts put the rank icon and ordinal in a nested component.
                        // Match the selected renderer to the Title and Members columns instead.
                        var origin=row->AtkComponentButton.AtkComponentBase.OwnerNode;
                        if(origin==null) continue;
                        var headers=(from titleHeader in columns where titleHeader.Text=="Title"
                                     from memberHeader in columns where memberHeader.Text=="Members" && memberHeader.X>titleHeader.X &&
                                         Math.Abs(titleHeader.Y-memberHeader.Y)<8 select (titleHeader,memberHeader)).ToArray();
                        if(headers.Length!=1) continue;
                        var (th,mh)=headers[0];
                        float top=origin->AtkResNode.ScreenY-2, bottom=top+origin->AtkResNode.Height*origin->AtkResNode.ScaleY;
                        var cells=columns.Where(c=>c.Y>th.Y && c.Y>=top && c.Y<bottom).ToArray();
                        var names=cells.Where(c=>Math.Abs(c.X-th.X)<20).Select(c=>c.Text).Distinct().ToArray();
                        var counts=cells.Where(c=>Math.Abs(c.X-mh.X)<65 && int.TryParse(c.Text,out _)).Select(c=>c.Text).Distinct().ToArray();
                        if(names.Length==1 && counts.Length==1 && int.TryParse(counts[0],out count) && count is >=0 and <=512)
                            selected.Add((names[0],count));
                        continue;
                    }
                }
                selected.Add((texts[1],count));
            }
        }
        if(selected.Count!=1) return;
        var (title,memberCount)=selected.Single();
        var observed=new Dictionary<string,bool>(StringComparer.OrdinalIgnoreCase);
        var displayedRights=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var labels=BasicRights.Concat(WorkshopRights).Concat(HousingRights).Where(label=>label.Length>0).Distinct(StringComparer.OrdinalIgnoreCase).ToDictionary(label=>label,StringComparer.OrdinalIgnoreCase);
        foreach(var addon in Keybound.KeyboundUi.VisibleAddons().Where(a=>a.StartsWith("FreeCompany",StringComparison.Ordinal)).Distinct())
        {
            var panel=(AtkUnitBase*)GardenGui.GetAddonByName(addon).Address;
            if(panel==null || !panel->IsReady || !panel->IsVisible) continue;
            // The read-only Authorization pane lists the granted actions as text. Its
            // chest page instead lists one access level beneath each compartment.
            var visible=Keybound.KeyboundUi.Texts(addon);
            var header=visible.Where(node=>node.Text=="Authorization").ToArray();
            var summary=header.Length==1?visible.Where(node=>node.X>=header[0].X-8 && node.Y>=header[0].Y-3):visible;
            var lines=summary.OrderBy(node=>node.Y).ThenBy(node=>node.X)
                .SelectMany(node=>node.Text.Split('\n')).Select(line=>line.Trim()).Where(line=>line.Length>0).ToArray();
            if(lines.Contains("Authorization") || addon.Contains("Right",StringComparison.OrdinalIgnoreCase))
                ReadGrantedFcActions(lines,observed,displayedRights);
            foreach(var address in WorldVisitComponents(panel))
            {
                var component=(AtkComponentBase*)address;
                if(component->GetComponentType()!=ComponentType.CheckBox) continue;
                var matching=TravelNodeText(&component->UldManager).Where(labels.ContainsKey).Distinct().ToArray();
                if(matching.Length==1) observed[labels[matching[0]]]=((AtkComponentCheckBox*)component)->IsChecked;
            }
        }
        if(observed.Count==0 && displayedRights.Count==0) return;
        var current=ranks.FirstOrDefault(r=>RawRankTitle(r.Name)==title);
        var prior=current??FindObservedRank(previous,title);
        var chest=observed.Keys.Where(x=>x.StartsWith("Chest ")).Select(x=>x.Split(" · ")[0]+" · ").ToArray();
        var allowed=(prior?.Allowed??[]).Where(x=>!observed.ContainsKey(x) && !displayedRights.Contains(x) && !chest.Any(prefix=>x.StartsWith(prefix,StringComparison.Ordinal))).Concat(observed.Where(x=>x.Value).Select(x=>x.Key)).Order().ToArray();
        var denied=(prior?.Denied??[]).Where(x=>!observed.ContainsKey(x)).Concat(observed.Where(x=>!x.Value).Select(x=>x.Key)).Order().ToArray();
        if(current!=null) ranks.Remove(current);
        ranks.Add(new(current?.Name??title,memberCount,allowed,denied));
    }

    private static void ReadGrantedFcActions(string[] lines,Dictionary<string,bool> observed,HashSet<string> displayedRights)
    {
        int start=Array.FindIndex(lines,line=>line=="Authorization");
        var body=lines.Skip(start+1).ToArray();
        var categories=body.Where(line=>line is "Company Workshop" or "Housing II" or "Housing" or "Basic Settings" or "Chest Access").ToHashSet();
        if(categories.Count!=1) return;
        string category=categories.Single();
        var rights=category switch {
            "Company Workshop"=>WorkshopRights,
            "Housing II" or "Housing"=>HousingRights,
            "Basic Settings"=>BasicRights,
            _=>Array.Empty<string>()
        };
        bool section=category switch {
            "Company Workshop"=>body.Contains("Airships & Submersibles") || body.Contains("Company Projects"),
            "Housing II"=>body.Contains("Garden") || body.Contains("Chocobos"),
            "Housing"=>body.Contains("Settings") || body.Contains("Customization"),
            "Basic Settings"=>body.Contains("Actions") || body.Contains("Community"),
            "Chest Access"=>body.Contains("Crystals") || body.Contains("Gil"),
            _=>false
        };
        if(!section) return;
        if(body.Contains("Airships & Submersibles")) displayedRights.UnionWith(["Voyage deployment/recall","Voyage finalization"]);
        if(body.Contains("Garden")) displayedRights.UnionWith(["Planting","Harvesting","Crop disposal"]);
        string compartment="";
        foreach(var line in body.SkipWhile(line=>line!=category).Skip(1))
        {
            if(category=="Chest Access")
            {
                if(line is "Crystals" or "Gil") compartment="Chest "+line.ToLowerInvariant();
                else if(line.EndsWith("Items",StringComparison.Ordinal) && line.Length>5)
                {
                    // FFXIV renders the compartment number with a boxed digit glyph.
                    int digit=line[0] switch { >= '1' and <= '5'=>line[0]-'0', >= '\uE0B1' and <= '\uE0B5'=>line[0]-'\uE0B0',_=>0 };
                    compartment=digit>0?"Chest tab "+digit:"";
                }
                else if(line is "Full Access" or "View Only" or "Deposit Only" or "No Access")
                {
                    if(compartment.Length>0) observed[compartment+" · "+line.ToLowerInvariant()]=true;
                    compartment="";
                }
                continue;
            }
            string? right=Array.Find(rights,r=>string.Equals(r,line,StringComparison.OrdinalIgnoreCase));
            if(!string.IsNullOrEmpty(right)) observed[right]=true;
        }
    }

    private unsafe object CaptureFcAuthorizationDiagnostic()
    {
        var panels=new List<object>();
        foreach(var name in Keybound.KeyboundUi.VisibleAddons().Where(n=>n.Contains("Company") || n.Contains("Permission")).Distinct().Take(12))
        {
            var panel=(AtkUnitBase*)GardenGui.GetAddonByName(name).Address;
            if(panel==null || !panel->IsReady || !panel->IsVisible) continue;
            panels.Add(new {name,labels=Keybound.KeyboundUi.Texts(name).Take(80).Select(v=>new {v.Text,v.X,v.Y}).ToArray(),controls=ReadWorldVisitControls(panel)});
        }
        return panels;
    }

    // Some FC layouts nest the text in child components. Read the rendered columns even
    // when the native rank table or home-world field for an offline member is still empty.
    private static void ReadFcMemberColumns(string addon,Dictionary<string,string> members)
    {
        var text=Keybound.KeyboundUi.Texts(addon);
        var headers=(from n in text where n.Text=="Name"
                     from r in text where r.Text=="Rank" && r.X>n.X && Math.Abs(r.Y-n.Y)<=Math.Max(4,n.FontSize/2)
                     select (Name:n,Rank:r)).ToArray();
        if(headers.Length!=1) return;
        var (name,rank)=headers[0];
        float tolerance=Math.Max(6,(rank.X-name.X)*0.08f);
        foreach(var cell in text.Where(t=>t.Y>name.Y && Math.Abs(t.X-name.X)<=tolerance))
        {
            string player=cell.Text.Trim();
            if(player.Split(' ').Length!=2 || !player.All(c=>char.IsLetter(c)||c is ' ' or '-' or '\'')) continue;
            if(cell.X>=rank.X-tolerance) continue;
            var titles=text.Where(t=>Math.Abs(t.Y-cell.Y)<=Math.Max(4,cell.FontSize/2) &&
                Math.Abs(t.X-rank.X)<=tolerance).Select(t=>t.Text.Trim()).Where(t=>t.Length is >0 and <=32).Distinct().ToArray();
            if(titles.Length==1) members[player]=titles[0];
        }
    }

    private unsafe void ReadVisibleFcRows(AtkUnitBase* addon, HashSet<string> titles, Dictionary<string,string> assignments, RankBadgeMap map,bool hierarchy)
    {
        if(addon==null || !addon->IsReady || !addon->IsVisible || addon->UldManager.NodeList==null || addon->UldManager.NodeListCount>512) return;
        for(int i=0;i<addon->UldManager.NodeListCount;i++)
        {
            var node=addon->UldManager.NodeList[i];
            if(node==null || (int)node->Type<1000 || !node->IsVisible()) continue;
            var component=((AtkComponentNode*)node)->Component;
            if(component==null || component->GetComponentType()!=ComponentType.List) continue;
            var list=(AtkComponentList*)component;
            var count=list->GetItemCount();
            if(count is <1 or >512) continue;
            for(int row=0;row<count;row++)
            {
                var renderer=list->GetItemRenderer(row);
                if(renderer==null || renderer->ListItemIndex!=row) continue;
                var texts=TravelNodeText(&renderer->AtkComponentButton.AtkComponentBase.UldManager);
                var matching=texts.Where(titles.Contains).Distinct().ToArray();
                var manager=&renderer->AtkComponentButton.AtkComponentBase.UldManager;
                var badges=new HashSet<string>();
                if(manager->NodeList==null || manager->NodeListCount>512) continue;
                for(int j=0;j<manager->NodeListCount;j++)
                {
                    var image=(AtkImageNode*)manager->NodeList[j];
                    if(image==null || image->AtkResNode.Type!=NodeType.Image || !image->AtkResNode.IsVisible()) continue;
                    var parts=image->PartsList;
                    if(parts==null || parts->Parts==null || image->PartId>=parts->PartCount) continue;
                    var part=parts->Parts[image->PartId];
                    if(part.UldAsset==null) continue;
                    var texture=part.UldAsset->AtkTexture.GetKernelTexture();
                    if(texture!=null) badges.Add($"{(nuint)texture:X}/{part.U}/{part.V}/{part.Width}/{part.Height}");
                }
                if(hierarchy)
                {
                    if(matching.Length!=1 || !texts.Contains((row+1).ToString()) || row>=15) continue;
                    string title=matching[0];
                    map.Positions[title]=row+1;
                    foreach(var badge in badges)
                        map.Badges[badge]=map.Badges.TryGetValue(badge,out var old)&&old!=title?"":title;
                    continue;
                }
                var icons=badges.Select(b=>map.Badges.GetValueOrDefault(b)).Where(t=>!string.IsNullOrEmpty(t)).Distinct().ToArray();
                string? rank=matching.Length==1?matching[0]:matching.Length==0 && icons.Length==1 && map.Positions.Count==titles.Count?icons[0]:null;
                if(rank!=null) foreach(var field in texts.Where(t=>t!=rank)) assignments[field]=rank;
            }
        }
    }
}
