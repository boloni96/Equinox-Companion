using Dalamud.Bindings.ImGui;
using FFXIVClientStructs.FFXIV.Client.UI.Misc;
namespace EquinoxCompanion;
public sealed partial class Plugin
{
    private Dictionary<uint,string> protectedGearSets=[];
    private bool protectedGearSetsReady;
    private ulong gearProtectionDisplayOwner;
    private bool gearProtectionDisplayEnabled;
    private long gearProtectionDisplayUntil;
    private List<SavedGearSet>? displayedGearSets;
    private ulong displayedGearOwner;
    private long refreshGearLabelsAt;
    // The display polls frequently. Compare every equipped ID (including quality)
    // without rebuilding names, groups and labels for unchanged sets. Only the
    // display takes this shortcut. Storage operations always read the full module.
    private unsafe bool GearDisplayCurrent(ulong owner,long now)
    {
        if(!protectedGearSetsReady || displayedGearSets==null || owner==0 ||
           owner!=displayedGearOwner || now>=refreshGearLabelsAt)return false;
        var module=RaptureGearsetModule.Instance();
        if(module==null)return false;
        int index=0;
        for(int i=0;i<module->Entries.Length;i++){
            ref var entry=ref module->Entries[i];
            if((entry.Flags&RaptureGearsetModule.GearsetFlag.Exists)==0)continue;
            if(index>=displayedGearSets.Count)return false;
            var items=displayedGearSets[index++].Items;
            if(items.Length!=entry.Items.Length)return false;
            for(int n=0;n<items.Length;n++)if(items[n]!=entry.Items[n].ItemId)return false;
        }
        return index==displayedGearSets.Count;
    }
    private void RefreshGearSetProtection()=>ReadOrganizerGearSets(false);
    private unsafe void ReadOrganizerGearSets(bool deliveryDraft)
    {
        displayedGearSets=null;
        protectedGearSetsReady=false;protectedGearSets.Clear();
        if(!deliveryDraft && !config.ProtectOrganizerGearSets && !CollectingDelivery)return;
        var module=RaptureGearsetModule.Instance();
        if(!Player.IsLoaded||module==null)return;
        var sets=new List<SavedGearSet>();
        for(int slot=0;slot<module->Entries.Length;slot++){
            ref var entry=ref module->Entries[slot];
            if((entry.Flags&RaptureGearsetModule.GearsetFlag.Exists)==0)continue;
            var name=entry.NameString;
            if(string.IsNullOrWhiteSpace(name))name="Gear set "+(entry.Id+1);
            var ids=new uint[entry.Items.Length];
            for(int i=0;i<ids.Length;i++)ids[i]=entry.Items[i].ItemId;
            sets.Add(new(name,true,ids));
        }
        protectedGearSets=GearSetProtectionPolicy.Build(sets);protectedGearSetsReady=true;
        displayedGearSets=sets;displayedGearOwner=Player.ContentId;refreshGearLabelsAt=Environment.TickCount64+10000;
    }
    private StorageRoute[] ProtectGearSetRoutes(StorageRoute[] rules,IReadOnlyDictionary<ulong,ChestStack[]> inventories)
    {
        if(!config.ProtectOrganizerGearSets && !CollectingDelivery)return rules;
        var allowed=inventories.Values.SelectMany(x=>x).Where(s=>s.Item>0&&!OrganizerGearProtected(s.Item)).Select(s=>s.Item).Distinct().ToArray();
        return rules.SelectMany(r=>r.Duplicates
            ?new[]{RetrievalQuality.NqOnly,RetrievalQuality.HqOnly}.Where(q=>RetainerRetrieval.AllowsQuality(q==RetrievalQuality.HqOnly,r.Quality)).Select(q=>r with{
                Items=allowed.Where(id=>r.AllItems||r.Items.Contains(id)||r.Categories.Contains(OrganizeCategory(id))||
                    inventories.GetValueOrDefault(r.To,[]).Any(s=>s.Item==id&&s.Quantity>0&&s.Hq==(q==RetrievalQuality.HqOnly))).ToArray(),
                Categories=[],AllItems=false,Duplicates=false,Quality=q})
            :new[]{r with{Items=allowed.Where(id=>r.AllItems||r.Items.Contains(id)||r.Categories.Contains(OrganizeCategory(id))).ToArray(),Categories=[],AllItems=false}})
            .Where(r=>r.Items.Length>0).ToArray();
    }
    private bool OrganizerGearProtected(uint item)=>GearSetProtectionPolicy.Protected(config.ProtectOrganizerGearSets || CollectingDelivery,protectedGearSetsReady,item,protectedGearSets);
    private string OrganizerGearProtectionLabel(uint item)=>protectedGearSetsReady
        ?"Used by gear set: "+protectedGearSets.GetValueOrDefault(item%1000000,"")
        :"Gear-set data unavailable";
    private void DrawGearSetProtectionOption()
    {
        var enabled=config.ProtectOrganizerGearSets;
        if(ImGui.Checkbox("Protect gear used in gear sets",ref enabled)){
            config.ProtectOrganizerGearSets=enabled;SaveConfiguration();InvalidateOrganizePreview();
        }
        MaintainGearSetProtectionSelection();
        MarketHelp("Protects items referenced by any saved Gear Set List entry, not only your current set. Protected items cannot be selected or Shift-hovered and are skipped before storage transfers. Matching item IDs are protected across NQ/HQ and duplicate copies. Glamour appearances alone do not count as gear-set equipment.");
    }
    private void MaintainGearSetProtectionSelection()
    {
        var enabled=config.ProtectOrganizerGearSets||CollectingDelivery;
        var owner=Player.IsLoaded?Player.ContentId:0;
        var now=Environment.TickCount64;
        if(owner!=gearProtectionDisplayOwner||enabled!=gearProtectionDisplayEnabled||now>=gearProtectionDisplayUntil){
            var started=System.Diagnostics.Stopwatch.GetTimestamp();
            try{if(!enabled || !GearDisplayCurrent(owner,now))RefreshGearSetProtection();}
            catch{protectedGearSetsReady=false;throw;}
            finally{RecordPerformanceElapsed("Organizer: gear-set display refresh",started);}
            gearProtectionDisplayOwner=owner;gearProtectionDisplayEnabled=enabled;gearProtectionDisplayUntil=now+250;
        }
        if(myInventorySelected.Count!=0)
            foreach(var id in myInventorySelected.Keys.Where(OrganizerGearProtected).ToArray())myInventorySelected.Remove(id);
        if(browseSelected.Count!=0)browseSelected.RemoveWhere(OrganizerGearProtected);
    }

}
