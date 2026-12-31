using System.Numerics;
using Dalamud.Bindings.ImGui;
using Lumina.Excel.Sheets;
using Kits=EquinoxCompanion.SubmarineKits;

namespace EquinoxCompanion;

public sealed partial class Plugin
{
    private bool workshopUpgradeKit=true;
    private readonly HashSet<(string Fc,int Number)> workshopExcludedSlots=[];
    private readonly SubmarineKitSelection workshopKitSelection=new();
    private List<Kits.Slot>? workshopKitPreview;
    private SharedRoster? kitMemberRoster;
    private Dictionary<string,string> kitMembers=[];
    private SubmarineDisplayIndex? kitIndex;
    private DateTimeOffset kitRefresh;
    private ulong kitCharacter;
    private int kitAccessRevision;
    private bool kitMode,kitRestocking;
    private WeeklySparePlan.Pages? kitChestPages;
    private SharedRoster? kitChestRoster;
    private DiscoveryReadIndex? kitChestIndex;
    private long kitChestRevision;
    private ulong kitChestCharacter;
    private List<Kits.Slot> kitSlots=[];
    private List<Kits.Slot> plannedKitSlots=[];
    private readonly Dictionary<(string Fc,int Number),SubmarineDelivery.Recipient> kitRecipients=[];
    private string kitRecipientPairing="";
    // A manual first kit is a planning choice only. It cannot start a fleet run.
    private readonly HashSet<string> firstKitPlans=[];

    private bool BridgeFits(uint rank)
    {
        if(rank<15 || !DataManager.GetExcelSheet<SubmarineRank>().TryGetRow(rank,out var level))return false;
        var parts=DataManager.GetExcelSheet<SubmarinePart>();
        int capacity=0;
        foreach(uint id in new uint[]{3,4,1,6}){
            if(!parts.TryGetRow(id,out var part) || part.Rank>rank)return false;
            capacity+=part.Components;
        }
        return capacity<=level.Capacity;
    }

    private Kits.Bag ReadKitBag(SharedCharacter c)
    {
        var counts=new Dictionary<uint,int>();
        foreach(uint item in Kits.Items){
            if(RoundOnHand(c.Id,new(item,false)) is not int n)break;
            counts[item]=n;
        }
        var access=DisplayFleetAccess(c);
        int mask=config.RestockSubmarinesFromChest && WeeklySparePlan.Fresh(access.ChestAt,DateTimeOffset.UtcNow)
            ?access.ChestMask??0:0;
        return new(c.Id,c.Name+" @ "+c.World,FleetOperator(c).Registration,
            c.Id==roundLiveRecipient,counts.Count==Kits.Items.Length?counts:null){ChestMask=mask};
    }

    private List<Kits.Slot> KnownKits(SubmarineDisplayIndex index,bool force=false,bool planning=false)
    {
        var now=DateTimeOffset.UtcNow;
        if(kitRecipientPairing!=config.PairingKey){
            kitRecipients.Clear();firstKitPlans.Clear();kitRecipientPairing=config.PairingKey;force=true;
        }
        if(!force && kitIndex==index && kitCharacter==Player.ContentId && kitMode==workshopUpgradeKit &&
            kitAccessRevision==fcAccessRevision && kitRestocking==config.RestockSubmarinesFromChest && now<kitRefresh)return planning?plannedKitSlots:kitSlots;
        // Use the same owner-scoped, four-bag snapshots and live overrides as Item Delivery.
        RefreshRoundStock(force);
        kitRestocking=config.RestockSubmarinesFromChest;
        var reads=DiscoveryReads();
        if(kitRestocking && (force || kitChestPages==null || !ReferenceEquals(kitChestRoster,config.SharedRoster) ||
            !ReferenceEquals(kitChestIndex,reads) || kitChestCharacter!=Player.ContentId || kitChestRevision!=reads.GatherStorageRevision)){
            kitChestPages=RecordedSparePages();
            kitChestRoster=config.SharedRoster;kitChestIndex=reads;
            kitChestCharacter=Player.ContentId;kitChestRevision=reads.GatherStorageRevision;
        }
        var members=(config.SharedRoster?.People??[]).SelectMany(p=>p.Characters)
            .Where(c=>c.FcMember!=false).ToLookup(c=>c.FcId);
        var companies=new List<Kits.Company>();
        foreach(string fc in index.Direct.Keys.Concat(index.CompanyCaches.Keys).Distinct()){
            if(index.NextRegistrationCost(fc)==null)continue;
            var direct=index.Direct.GetValueOrDefault(fc);
            var cache=index.CompanyCaches.GetValueOrDefault(fc);
            var (count,unlocked)=index.RegistrationSlots(fc);
            var donors=new List<Kits.Boat>();
            if(direct!=null){
                foreach(var v in direct.Submarines)
                    if(v.RegisterTime>0 && v.Parts is [3,4,1,2])
                        donors.Add(new(v.Name,BridgeFits((uint)v.Rank),v.ReturnTime>now.ToUnixTimeSeconds()));
            }else if(cache!=null){
                foreach(var v in cache.Data.Submarines)
                    if(v.PartItems is [21794,21795,21792,21793])
                        donors.Add(new(v.Name,BridgeFits((uint)v.Rank),v.ReturnTime>now.ToUnixTimeSeconds()));
            }
            companies.Add(new(fc,direct?.FcName??cache?.FcName??fc,count,unlocked,donors.ToArray(),
                members[fc].Select(ReadKitBag).ToArray()){Tabs=kitRestocking?kitChestPages?.RegistrationTabs(fc,now):null});
        }
        kitSlots=Kits.Plan(companies,workshopUpgradeKit);
        firstKitPlans.IntersectWith(index.UnverifiedFirst.Keys);
        foreach(var fc in firstKitPlans){
            var option=index.UnverifiedFirst[fc];
            companies.Add(new(fc,option.Company,0,1,[],members[fc].Select(ReadKitBag).ToArray()){Tabs=kitRestocking?kitChestPages?.RegistrationTabs(fc,now):null});
        }
        // Keep fleet observations independent of delivery preferences. Crafting and
        // delivery use the same per-slot assignments until registration or reset.
        foreach(var key in kitRecipients.Keys.ToArray())
            if((index.Direct.GetValueOrDefault(key.Fc)?.Submarines.Length ??
                index.CompanyCaches.GetValueOrDefault(key.Fc)?.Data.Submarines.Length ?? 0)>=key.Number)
                kitRecipients.Remove(key);
        plannedKitSlots=kitRecipients.Count==0 && firstKitPlans.Count==0?kitSlots:Kits.Plan(companies,workshopUpgradeKit,
            SubmarineDelivery.ResolveRecipients(kitRecipients,config.SharedRoster is {} paired?SubmarineDelivery.Contacts(paired):[]));
        kitIndex=index;kitRefresh=now.AddSeconds(4);kitCharacter=Player.ContentId;
        kitMode=workshopUpgradeKit;kitAccessRevision=fcAccessRevision;
        return planning?plannedKitSlots:kitSlots;
    }

    private string KitNote(Kits.Slot s)
    {
        string source=s.Holder?.Live==true?"Live bags":s.Holder?.Counts!=null?"Saved bags":"Bags unverified";
        if(s.FromChest!=null)source+=" + saved FC chest · "+string.Join(", ",s.FromChest.Select(e=>
            e.Key==Kits.Credit?$"{e.Value} Dive Credit(s)":KitPart(e.Key)));
        if(!s.Supplied && s.FromChest==null)
            source+=!config.RestockSubmarinesFromChest?" · FC chest restocking off":
                s.Holder?.ChestMask is not >0?" · FC withdrawal access unverified":" · recheck FC tabs at registration";
        string parts=s.Number==1?"First sub · SSSS":s.Upgrade?"SSSU · swap on "+s.Donor!.Name+" → SSSS":"SSSS";
        string need=s.Missing.Length==0?"":" · "+(config.RestockSubmarinesFromChest?"unconfirmed ":"missing ")+string.Join(", ",s.Missing.Select(KitPart));
        string credits=(s.Known?(s.Cost-s.CreditsMissing).ToString():"?")+"/"+s.Cost+
            (s.Cost==1?" Dive Credit":" Dive Credits");
        return $"{s.Readiness} · {parts} · {credits}{need}\n{source} · {s.Holder?.Label??s.Company}";
    }
    private static string KitPart(uint id)=>id switch{
        Kits.Hull=>"Shark hull",Kits.Stern=>"Shark stern",Kits.Bow=>"Shark bow",
        Kits.Shark=>"Shark bridge",Kits.Unkiu=>"Unkiu bridge",_=>"Unknown component"};

    private string FleetKitNote(SubmarineDisplayIndex index,SharedCharacter c)
    {
        if(index.NextRegistrationCost(c.FcId)==null)return "";
        var slot=KnownKits(index).FirstOrDefault(s=>s.Fc==c.FcId);
        return slot==null?"":"\nSlot "+slot.Number+" · "+KitNote(slot);
    }

    private static Dictionary<uint,int> KitDeficit(IEnumerable<Kits.Slot> slots,WorkshopQueueSave queue,out string reserved)
    {
        var plan=WorkshopPartPlan.Read(queue,WeeklyItem);
        var selection=slots.ToArray();
        var missing=selection.SelectMany(s=>s.Missing).Distinct().ToArray();
        var notes=new List<string>();
        void Note(WorkshopPurpose purpose,string label)
        {
            var held=missing.Where(id=>plan.Count(id,purpose)>0)
                .Select(id=>$"{plan.Count(id,purpose)} × {KitPart(id)}").ToArray();
            if(held.Length>0)notes.Add(label+" · "+string.Join(", ",held));
        }
        Note(WorkshopPurpose.FrameOriginal,"Reserved for frames");
        Note(WorkshopPurpose.WeeklySpare,"Weekly spares");
        Note(WorkshopPurpose.Upgrade,"Upgrades");
        reserved=string.Join("\n",notes);
        return plan.MissingKits(selection);
    }

    private bool DrawFirstKitOptions(SubmarineDisplayIndex index,HashSet<(string Fc,int Number)>? excluded=null,
        SubmarineKitSelection? filter=null)
    {
        if(index.UnverifiedFirst.Count==0 || filter is {Number:>1})return false;
        var options=index.UnverifiedFirst.Where(p=>filter==null || filter.Matches(p.Value.Company,
            p.Value.Character+" @ "+p.Value.World,kitMembers.GetValueOrDefault(p.Key))).ToArray();
        if(options.Length==0 ||
            !ImGui.CollapsingHeader($"First submarine · {options.Length} FCs to check###FirstKitChecks"))return false;
        ImGui.TextWrapped("Slot 1 unverified. Tick an empty FC to plan SSSS and 1 Dive Credit for this session. This does not authorize registration.");
        ImGui.TextWrapped("Entering your FC workshop confirms it automatically, even before you open the voyage panel.");
        bool changed=false;
        ImGui.BeginChild("FirstKitOptions",new Vector2(ImGui.GetFontSize()*36,ImGui.GetTextLineHeightWithSpacing()*
            Math.Min(6,options.Length+1)),true);
        foreach(var (id,row) in options.OrderBy(p=>p.Value.Company).ThenBy(p=>p.Value.World)){
            bool included=firstKitPlans.Contains(id);
            if(!ImGui.Checkbox($"{row.Company} · {row.Character} @ {row.World}###first-{id}",ref included))continue;
            if(included)firstKitPlans.Add(id);else firstKitPlans.Remove(id);
            if(included)filter?.Checked.Add((id,1));else filter?.Checked.Remove((id,1));
            workshopExcludedSlots.Remove((id,1));excluded?.Remove((id,1));changed=true;
        }
        ImGui.EndChild();
        if(changed)kitRefresh=default;
        return changed;
    }

    private bool KitViewReady(FleetView view)=>view.Roster!=null && ReferenceEquals(view.Roster,config.SharedRoster) &&
        !submarineDisplayCache.Busy && submarineDisplayCache.Error.Length==0;

    private void DrawWorkshopKitFilters(float width,SharedRoster roster)
    {
        var filter=workshopKitSelection;
        if(!ReferenceEquals(kitMemberRoster,roster)){
            kitMembers=roster.People.SelectMany(p=>p.Characters)
                .Where(c=>c.FcMember!=false && !string.IsNullOrEmpty(c.FcId))
                .GroupBy(c=>c.FcId).ToDictionary(g=>g.Key,g=>string.Join("\n",g.Select(c=>c.Name+" @ "+c.World)));
            kitMemberRoster=roster;
        }
        ImGui.SetNextItemWidth(width);
        ImGui.InputTextWithHint("##kitSearch","Search FC, world or character…",ref filter.Search,96);
        ImGui.SetNextItemWidth(width*.23f);
        ImGui.Combo("##kitNumber",ref filter.Number,"All slots\0Slot 1\0Slot 2\0Slot 3\0Slot 4\0");
        ImGui.SameLine();
        ImGui.SetNextItemWidth(width*.42f);
        ImGui.Combo("##kitStatus",ref filter.Availability,
            "All statuses\0Needs supplies\0Missing parts\0Credits only\0Unverified bags\0Supplied\0Recipient unavailable\0");
        ImGui.SameLine();
        if(ImGui.SmallButton("Reset filters"))filter.ResetFilters();
    }

    private void DrawWorkshopKits(WorkshopQueueSave queue)
    {
        bool plan=false;
        if(ImGui.BeginTable("SubmarineKitActions",2,ImGuiTableFlags.SizingStretchSame)){
            ImGui.TableNextColumn();
            plan=ImGui.Button("Add missing submarines…",new Vector2(-1,0));
            ImGui.TableNextColumn();
            ImGui.BeginDisabled(!CanOpenKitDelivery || spareDraft!=null);
            if(ImGui.Button("Add to Item Delivery…",new Vector2(-1,0)))OpenKitDelivery(true);
            ImGui.EndDisabled();
            ImGui.EndTable();
        }
        DrawPreparedDeliveryButton(queue);
        if(plan){
            kitRefresh=default;workshopExcludedSlots.Clear();workshopKitOwner=Player.ContentId;workshopKitPairing=config.PairingKey;
            workshopKitPreview=null;
            workshopKitSelection.ResetFilters();
            workshopKitSelection.Checked.Clear();
            ImGui.OpenPopup("Missing submarines");
        }
        if(!ImGui.BeginPopup("Missing submarines"))return;
        try{
            if(workshopKitOwner!=Player.ContentId || workshopKitPairing!=config.PairingKey){
                ImGui.CloseCurrentPopup();return;
            }
            var view=GetFleetView();
            if(view?.Roster==null || !KitViewReady(view) && workshopKitPreview==null){
                ImGui.TextWrapped(submarineDisplayCache.Error.Length>0?submarineDisplayCache.Error:"Waiting for paired fleet records…");return;
            }
            bool stale=!KitViewReady(view);
            var width=ImGui.GetFontSize()*36;
            ImGui.PushTextWrapPos(ImGui.GetCursorPosX()+width);
            try{
                ImGui.BeginDisabled(stale);
                if(ImGui.RadioButton("SSSS · all Shark",!workshopUpgradeKit))workshopUpgradeKit=false;
                ImGui.SameLine();
                if(ImGui.RadioButton("SSSU · upgrade bridge",workshopUpgradeKit))workshopUpgradeKit=true;
                ImGui.EndDisabled();
                ImGui.TextWrapped(workshopUpgradeKit?
                    "Use an Unkiu bridge on a compatible rank 15+ Shark sub. Reuse its Shark bridge on the new sub. Other slots use SSSS.":
                    "Queue Shark parts for new vessels. Supplied upgrade kits still count.");
                var filter=workshopKitSelection;
                DrawWorkshopKitFilters(width,view.Roster);
                var slots=stale?workshopKitPreview!:KnownKits(view.Index,planning:true);
                ImGui.BeginDisabled(stale);
                if(DrawFirstKitOptions(view.Index,filter:filter))slots=KnownKits(view.Index,planning:true);
                ImGui.EndDisabled();
                bool Unavailable(Kits.Slot s)=>s.Holder==null && kitRecipients.ContainsKey((s.Fc,s.Number));
                bool CanPick(Kits.Slot s)=>!s.Supplied && !Unavailable(s);
                bool Visible(Kits.Slot s)=>filter.Shows(s,Unavailable(s),kitMembers.GetValueOrDefault(s.Fc));
                if(!ReferenceEquals(workshopKitPreview,slots)){
                    if(workshopKitPreview==null)filter.Only(slots.Where(CanPick));
                    else filter.Checked.IntersectWith(slots.Where(CanPick).Select(s=>(s.Fc,s.Number)));
                    workshopKitPreview=slots;
                }
                var shown=slots.Where(Visible).OrderByDescending(s=>s.Number==1).ToArray();
                if(kitRecipients.Count>0)ImGui.TextWrapped("Using your Item Delivery recipient choices. Change them under Choose recipients.");
                ImGui.TextWrapped($"{shown.Length}/{slots.Count} shown · {shown.Count(s=>s.Supplied)} supplied · {shown.Count(s=>s.Known && s.Missing.Length>0)} need parts · {shown.Count(s=>!s.Known)} unverified");
                if(shown.Any(s=>!s.Known && CanPick(s)))ImGui.TextWrapped("Unverified bags count as empty. Untick any slot you already supplied.");
                if(!config.AutoRegisterSubmarines)ImGui.TextWrapped("Automatic registration is off in Submarines options.");
                else if(workshopUpgradeKit && !config.AutoUpgradeSharkBridge)
                    ImGui.TextWrapped("Automatic bridge swaps are off in Submarines options.");
                ImGui.BeginDisabled(!shown.Any(CanPick));
                if(ImGui.SmallButton("Select shown"))filter.Checked.UnionWith(shown.Where(CanPick).Select(s=>(s.Fc,s.Number)));
                ImGui.SameLine();
                if(ImGui.SmallButton("Clear shown"))filter.Checked.ExceptWith(shown.Select(s=>(s.Fc,s.Number)));
                ImGui.SameLine();
                if(ImGui.SmallButton("Only shown"))filter.Only(shown.Where(CanPick));
                ImGui.EndDisabled();
                ImGui.SameLine();
                if(ImGui.SmallButton("Clear all"))filter.Checked.Clear();
                ImGui.BeginChild("KitSlots",new Vector2(width,ImGui.GetTextLineHeightWithSpacing()*11),true);
                if(shown.Length==0)ImGui.TextDisabled("No matching slots.");
                foreach(var slot in shown){
                    var key=(slot.Fc,slot.Number);
                    bool unavailable=Unavailable(slot);
                    bool include=CanPick(slot) && filter.Checked.Contains(key);
                    ImGui.PushID(slot.Fc+"/"+slot.Number);
                    ImGui.BeginDisabled(slot.Supplied || unavailable);
                    string suffix=slot.Number==1 && firstKitPlans.Contains(slot.Fc)?" · manual":"";
                    if(ImGui.Checkbox($"{slot.Company} · slot {slot.Number}{suffix}###include",ref include)){
                        if(include)filter.Checked.Add(key);else filter.Checked.Remove(key);
                    }
                    ImGui.EndDisabled();
                    ImGui.TextWrapped(unavailable?
                        "Recipient unavailable. Choose another member in Item Delivery.":KitNote(slot));
                    ImGui.Separator();ImGui.PopID();
                }
                ImGui.EndChild();
                var selected=filter.Selected(shown.Where(CanPick));
                var allowed=selected.Select(s=>(s.Fc,s.Number)).ToHashSet();
                SubmarineKitSelection.UpdateExclusions(workshopExcludedSlots,slots,allowed);
                int hidden=filter.Checked.Count-selected.Length;
                ImGui.TextWrapped($"{selected.Length} selected · {selected.Select(s=>s.Fc).Distinct().Count()} FCs"+
                    (hidden>0?$" · {hidden} hidden checks excluded":""));
                var items=KitDeficit(selected,queue,out var reserved);
                var credits=selected.Sum(x=>x.CreditsMissing);
                int projects=items.Values.Sum(),room=Math.Max(0,999-queue.Items.Sum(x=>x.Quantity));
                ImGui.TextWrapped(items.Count==0?"No additional projects needed.":
                    string.Join(" · ",items.Select(i=>$"{i.Value} × {KitPart(i.Key)}")));
                if(reserved.Length>0)ImGui.TextWrapped(reserved);
                ImGui.TextWrapped($"{credits} Dive Credits still needed separately · available queued parts already deducted.");
                if(projects>room)ImGui.TextWrapped($"Room for {room} projects. Select fewer slots or clear completed projects.");
                ImGui.TextDisabled(stale?(submarineDisplayCache.Error.Length>0?submarineDisplayCache.Error:"Refreshing paired fleets…"):
                    "Only checked slots shown above are included.");
                if(retrievalCatalog==null)LoadRetrievalCatalog();
                Kits.Slot[] Recheck()
                {
                    if(workshopKitOwner!=Player.ContentId || workshopKitPairing!=config.PairingKey ||
                        !ReferenceEquals(view,GetFleetView()) || !KitViewReady(view) || !ReferenceEquals(queue,WorkshopSaved()))
                        throw new InvalidOperationException("Fleet or workshop changed. Review the updated selection.");
                    var fresh=KnownKits(view.Index,true,planning:true);
                    var refreshed=filter.Selected(fresh.Where(Visible).Where(CanPick));
                    if(!SubmarineKitSelection.Same(selected,refreshed))
                        throw new InvalidOperationException("Slots, recipients or inventory changed. Review your selection.");
                    return refreshed;
                }
                ImGui.BeginDisabled(stale || WorkshopUiBusy || queue.BatchCheckpoint!=null ||
                    retrievalCatalog==null || projects==0 || projects>room);
                if(ImGui.Button($"Add {projects} missing parts###addKitProjects",new Vector2(width,0))){
                    bool added=false;
                    RetrievalTry(()=>{
                        var latest=KitDeficit(Recheck(),queue,out _);
                        if(latest.Count!=items.Count || latest.Any(p=>items.GetValueOrDefault(p.Key)!=p.Value))
                            throw new InvalidOperationException("Inventory changed. Review the updated parts first.");
                        var entries=latest.Select(i=>new RetrievalEntry(i.Key,retrievalCatalog!.Projects[i.Key].Name,i.Value){Purpose=WorkshopPurpose.Registration}).ToArray();
                        AddWorkshopProjects(entries);
                        workshopView=2;workshopMaterialsOwner=Player.ContentId;workshopRetryAt=default;
                        workshopArtisanPreview=null;workshopArtisanNotice="";added=true;
                    });
                    if(added)ImGui.CloseCurrentPopup();
                }
                ImGui.EndDisabled();
                ImGui.BeginDisabled(stale || !CanOpenKitDelivery || spareDraft!=null || selected.Length==0);
                if(ImGui.Button("Add selection to Item Delivery…",new Vector2(width,0))){
                    RetrievalTry(()=>{
                        Recheck();
                        OpenKitDelivery(true,allowed);
                        ImGui.CloseCurrentPopup();
                    });
                }
                ImGui.EndDisabled();
                if(ImGui.SmallButton("Close"))ImGui.CloseCurrentPopup();
            }finally{ImGui.PopTextWrapPos();}
        }finally{ImGui.EndPopup();}
    }
}
