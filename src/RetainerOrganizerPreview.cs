using Dalamud.Bindings.ImGui;
namespace EquinoxCompanion;
public sealed partial class Plugin
{
    private sealed record OrganizePreviewResult(StoragePreviewRow[] Rows,int Remaining,Dictionary<ulong,string> Names,string Coverage);
    private Task<OrganizePreviewResult>? organizePreviewTask;
    private int organizePreviewVersion,organizePreviewTaskVersion;
    private ulong organizePreviewOwner;
    private OrganizerPreviewScope? organizePreviewScope;
    private bool organizePreviewDirty=true,organizePreviewBell;
    private DateTimeOffset organizePreviewAfter;
    private string organizePreviewMessage="Open the summoning bell to preview recorded retainer movements.";
    private string organizePreviewCoverage="";
    private Dictionary<ulong,string> organizePreviewNames=[];
    private void ClearOrganizePreview()
    {
        organizePreviewCoverage="";organizePreview=[];organizePreviewNames=[];
        organizePreviewScope=null;organizePreviewPage=0;
    }
    private void InvalidateOrganizePreview()
    {
        // Edits and owner changes invalidate the result immediately.
        ClearOrganizePreview();
        RefreshOrganizePreview();
    }
    private void RefreshOrganizePreview()
    {
        organizePreviewVersion++;organizePreviewDirty=true;
        organizePreviewAfter=DateTimeOffset.UtcNow.AddMilliseconds(250);
        organizePreviewMessage=organizePreview.Length>0?"Previous preview · refreshing…":"Preview needs updating…";
    }
    private string OrganizeScopeMessage()=>NoOrganizerPlan
        ?"No retainer items match the selected movement filters."
        :"No listed items match the plan categories, protection rules or selected movement. Adjust those filters.";
    private void CheckOrganize(){retrievalError="";RefreshOrganizePreview();organizePreviewAfter=default;}
    private void CheckAllOrganize(){if(organizeSelectionMode)ClearOrganizePreview();organizeSelectionMode=false;CheckOrganize();}
    private unsafe void BeginOrganizePreview()
    {
        var rules=VisibleOrganizeRules(); // Already scoped to the current plan and its protections.
        if(rules.Length==0){organizePreviewMessage=OrganizeScopeMessage();return;}
        var retainers=ReadSellerRetainers();
        if(!Player.IsLoaded||retainers.Length==0){organizePreviewMessage="Open the summoning bell to preview this character’s retainers.";return;}

        var owners=retainers.Select(x=>x.Id).Where(id=>rules.Any(r=>r.To==StorageAutoRouting.AllRetainers||r.To==id||r.From==StorageRouting.AllSources||r.From==id)).ToArray();
        var names=retainers.ToDictionary(x=>x.Id,x=>x.Name);
        if(config.UseRetainerAssignments.Contains(Player.ContentId)&&rules.Any(r=>r.To==StorageAutoRouting.AllRetainers)&&!StorageAssignments.HasSelections(config.RetainerAssignments.GetValueOrDefault(Player.ContentId)??[],config.RetrievalPresets)){organizePreviewMessage="Choose saved plans, items or categories in Retainer assignments, or turn off Use assignments.";return;}
        var cached=RecordedOrganizerInventories(owners,false);
        var coverage=cached.Count<owners.Length?$"Partial preview · {cached.Count}/{owners.Length} inventories recorded · excludes "+string.Join(", ",retainers.Where(x=>owners.Contains(x.Id)&&!cached.ContainsKey(x.Id)).Select(x=>x.Name)):"";
        if(cached.Count==0){organizePreviewMessage="Open a retainer inventory once to record its contents.";return;}
        rules=StoragePreview.KnownRules(rules,cached.Keys.ToHashSet());
        if(rules.Length==0){organizePreviewMessage="The selected movement needs an unrecorded inventory; open that retainer once.";return;}
        if(NoOrganizerPlan)rules=PlanItemScope.FromRetainers(rules,cached,OrganizeCategory);
        cached[StorageRouting.Bags]=OrganizerInventory(false,false).Concat(OrganizerInventory(false,true)).ToArray();
        if(config.UseRetainerAssignments.Contains(Player.ContentId))rules=StorageAssignments.Apply(rules,(config.RetainerAssignments.GetValueOrDefault(Player.ContentId)??[]).ToArray(),cached,OrganizeCategory,config.RetrievalPresets);
        RefreshGearSetProtection();rules=ProtectGearSetRoutes(rules,cached);
        var categories=cached.Values.SelectMany(x=>x).Where(x=>x.Item>0).Select(x=>x.Item).Distinct().ToDictionary(x=>x,OrganizeCategory);
        var plan=new StorageRoutingPlan("Preview",Player.ContentId,rules,organizeReserve);
        organizePreviewTaskVersion=organizePreviewVersion;
        organizePreviewScope=new(Player.ContentId,retrievalItems,retrievalQuality);
        if(organizePreview.Length==0)organizePreviewMessage="Calculating movements and available space…";
        organizePreviewTask=Task.Run(()=>{
            var result=StorageRouting.Build(plan,cached,id=>categories.GetValueOrDefault(id),includeExistingBags:false);
            return new OrganizePreviewResult(StoragePreview.Describe(result.Moves),result.Remaining,names,coverage);
        });
    }
    private void DrawOrganizePreview()
    {
        var owner=Player.IsLoaded?Player.ContentId:0;var bell=RetainerToolsContext();
        // Other tabs can change the plan or quality while a calculation runs.
        if(owner!=organizePreviewOwner||organizePreviewScope is {} previous&&!previous.Matches(owner,retrievalItems,retrievalQuality)){
            organizePreviewOwner=owner;InvalidateOrganizePreview();
        }
        else if(bell&&!organizePreviewBell)RefreshOrganizePreview();
        organizePreviewBell=bell;
        if(organizePreviewTask?.IsCompleted==true){
            var task=organizePreviewTask;organizePreviewTask=null;
            if(organizePreviewTaskVersion!=organizePreviewVersion)_=task.Exception;
            else try{
                var result=task.GetAwaiter().GetResult();
                organizePreview=result.Rows;organizePreviewNames=result.Names;organizePreviewCoverage=result.Coverage;
                organizePreviewMessage=organizePreview.Length==0?(result.Remaining>0?$"No safe movements available · {result.Remaining:N0} items blocked by space.":(organizePreviewCoverage.Length>0?"No movements found among recorded retainers.":"No movements needed for this selection.")):$"{organizePreview.Length} planned movements"+(result.Remaining>0?$" · {result.Remaining:N0} items blocked by space":"")+" · live slots checked before moving";
            }catch(Exception e){ClearOrganizePreview();organizePreviewMessage="Preview unavailable: "+e.Message;}
        }
        if(organizePreviewDirty&&organizePreviewTask==null&&!organizerResizeGate.Active&&!organizeRunning&&!retrievalRun.Running&&!chestRunning&&DateTimeOffset.UtcNow>=organizePreviewAfter){
            organizePreviewDirty=false;try{BeginOrganizePreview();}catch(Exception e){organizePreviewMessage="Preview unavailable: "+e.Message;}
            if(organizePreviewTask==null)ClearOrganizePreview();
        }
        if(organizePreviewCoverage.Length>0){ImGui.TextWrapped(organizePreviewCoverage);MarketHelp("Missing inventories are excluded, never assumed empty. Open the named retainer inventory once for a complete preview. Organise checks missing inventories and live slots before moving anything.");}
        if(organizePreview.Length==0){ImGui.TextWrapped(organizePreviewMessage);return;}
        // A wrapped progress message would move the page controls under the pointer.
        var shown=BoundedUiText.Fit(organizePreviewMessage,ImGui.GetContentRegionAvail().X,text=>ImGui.CalcTextSize(text).X);
        ImGui.TextUnformatted(shown);
        if(shown!=organizePreviewMessage&&ImGui.IsItemHovered())ImGui.SetTooltip(organizePreviewMessage);
        var pages=(organizePreview.Length+39)/40;organizePreviewPage=Math.Clamp(organizePreviewPage,0,pages-1);
        if(pages>1){ImGui.BeginDisabled(organizePreviewPage==0);if(ImGui.SmallButton("Previous page"))organizePreviewPage--;ImGui.EndDisabled();ImGui.SameLine();ImGui.TextUnformatted($"{organizePreviewPage+1}/{pages}");ImGui.SameLine();ImGui.BeginDisabled(organizePreviewPage+1>=pages);if(ImGui.SmallButton("Next page"))organizePreviewPage++;ImGui.EndDisabled();}
        if(ImGui.BeginChild("OrganizerPreview",new(0,Math.Max(80,ImGui.GetContentRegionAvail().Y-10)),true)){
            foreach(var row in organizePreview.Skip(organizePreviewPage*40).Take(40)){
                DrawItemRowIcon(row.Item,row.Hq);ImGui.TextUnformatted($"{retrievalCatalog?.Names.GetValueOrDefault(row.Item)??row.Item.ToString()}{(row.Hq?" HQ":"")} × {row.Quantity:N0}");
                ImGui.TextDisabled(row.Merge?$"Merge stacks · {organizePreviewNames.GetValueOrDefault(row.From,"Retainer")}":$"{organizePreviewNames.GetValueOrDefault(row.From,"Retainer")} → {organizePreviewNames.GetValueOrDefault(row.To,"Retainer")}");
            }
        }ImGui.EndChild();
    }
}

