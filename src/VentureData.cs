using FFXIVClientStructs.FFXIV.Client.Game;
using Dalamud.Game.ClientState.Conditions;
using Lumina.Excel.Sheets;

namespace EquinoxCompanion;

public sealed partial class Plugin
{
    private sealed record VentureInfo(uint Id,string Name,int Category,int Level,int Cost,int Minutes,
        int Gear,int Gathering,uint Item,int[] Yields,int[] Thresholds)
    {
        public bool Compatible(int job)=>job>0 && (Id==VenturePolicy.Quick || Category==VenturePolicy.Category(job));
        public string Block(VentureRetainer row)
        {
            if(!Compatible(row.Job))return "Different job";
            if(Id==VenturePolicy.Quick && row.Level<10)return "Requires level 10";
            if(Level>row.Level)return "Requires level "+Level;
            if(row.Gear>=0 && Gear>row.Gear)return "Requires item level "+Gear;
            if(row.Gathering>=0 && Gathering>row.Gathering)return "Requires gathering "+Gathering;
            return "";
        }
        public int Yield(VentureRetainer row)
        {
            if(Yields.Length==0)return 0;
            int stat=Category==34?row.Gear:row.Perception;
            return Yields[Math.Min(Yields.Length-1,Thresholds.Count(t=>stat>=t))];
        }
        public int Duration(int level)=>VentureSupplyPolicy.Minutes(Minutes,level-Level,Item!=0);
    }
    private readonly Dictionary<uint,VentureInfo> ventureCatalog=[];
    private bool ventureCatalogReady;
    private VentureInfo? VInfo(uint id)
    {
        if(id==0)return null;
        if(ventureCatalog.TryGetValue(id,out var info))return info;
        if(DataManager.GetExcelSheet<RetainerTask>().GetRowOrDefault(id) is not {} task || task.VentureCost==0)return null;
        var category=(int)task.ClassJobCategory.RowId;
        string name;
        uint item=0;
        List<int> amounts=[],thresholds=[];
        if(task.IsRandom)
            name=DataManager.GetExcelSheet<RetainerTaskRandom>().GetRowOrDefault(task.Task.RowId)?.Name.ExtractText()??"";
        else
        {
            if(DataManager.GetExcelSheet<RetainerTaskNormal>().GetRowOrDefault(task.Task.RowId) is not {} normal)return null;
            item=normal.Item.RowId;
            if(item==0)return null;
            name=SearchItemName(item);
            for(int i=0;i<normal.Quantity.Count;i++)amounts.Add(normal.Quantity[i]);
            if(task.RetainerTaskParameter.ValueNullable is {} stats)
            {
                var values=category switch{19=>stats.PerceptionFSH,34=>stats.ItemLevelDoW,_=>stats.PerceptionDoL};
                for(int i=0;i<values.Count;i++)thresholds.Add(values[i]);
            }
        }
        if(id==VenturePolicy.Quick)name="Quick Exploration";
        if(string.IsNullOrWhiteSpace(name))return null;
        return ventureCatalog[id]=new(id,name,category,task.RetainerLevel,task.VentureCost,task.MaxTimemin,
            task.RequiredItemLevel,task.RequiredGathering,item,amounts.ToArray(),thresholds.ToArray());
    }
    private IEnumerable<VentureInfo> VentureChoices(int job)
    {
        if(!ventureCatalogReady)
        {
            foreach(var task in DataManager.GetExcelSheet<RetainerTask>())
                if(task.RowId!=0 && task.VentureCost>0)VInfo(task.RowId);
            ventureCatalogReady=true;
        }
        return ventureCatalog.Values.Where(x=>x.Compatible(job));
    }
    private string VentureJob(int job)=>DataManager.GetExcelSheet<ClassJob>().GetRowOrDefault((uint)job)?.Abbreviation.ExtractText()??"–";
    private static string VK(string cid,VentureRetainer row)=>cid+"/"+row.Id;
    private VentureInfo? NextVenture(string id,VentureRetainer row,VentureOrder order)
    {
        if(!order.Enabled)return null;
        switch(order.EffectiveMode(row.Level))
        {
            case VentureMode.Quick:return VInfo(VenturePolicy.Quick);
            case VentureMode.Level:
                if(AtOwnerCap(id,row))return null;
                return VentureChoices(row.Job).Where(x=>x.Minutes==1080 && x.Block(row)=="").MaxBy(x=>x.Level)
                    ?? VentureChoices(row.Job).FirstOrDefault(x=>x.Item>0 && x.Level==1 && x.Block(row)=="");
            case VentureMode.Plan:
                var plan=VPlan(order.Plan);
                return plan==null?null:VInfo(plan.Next(VenturePolicy.Index(plan,order,VProgress(id))));
            case VentureMode.Repeat:return VInfo(VentureSupplyPolicy.Repeat(row,order,VProgress(id),VS.Overrides.GetValueOrDefault(id)));
            default:return null;
        }
    }
    private static unsafe int VentureSpace()
    {
        var inv=InventoryManager.Instance();
        if(inv==null)return -1;
        int free=0;
        for(int i=0;i<4;i++)
        {
            var bag=inv->GetInventoryContainer((InventoryType)i);
            if(bag==null||!bag->IsLoaded||bag->Items==null||bag->Size!=35)return -1;
            for(int j=0;j<35;j++)if(bag->Items[j].ItemId==0)free++;
        }
        return free;
    }
    private static unsafe int VentureTokens()
    {
        var manager=InventoryManager.Instance();
        return manager==null?-1:manager->GetInventoryItemCount(21072);
    }
    private unsafe VentureRetainer ReadVentureGear(VentureRetainer row)
    {
        var inv=InventoryManager.Instance();
        if(inv==null)return row;
        var gear=inv->GetInventoryContainer(InventoryType.RetainerEquippedItems);
        if(gear==null || !gear->IsLoaded || gear->Size<13 || gear->Items==null || gear->Items[0].ItemId==0)return row;
        int levels=0,gather=0,perception=0;
        for(int i=0;i<13;i++)
        {
            if(i==5)continue;
            var slot=gear->GetInventorySlot(i);
            if(slot==null || slot->ItemId==0 || DataManager.GetExcelSheet<Item>().GetRowOrDefault(slot->ItemId) is not {} item)continue;
            levels+=(int)item.LevelItem.RowId*(i==0 && item.EquipSlotCategory.Value.OffHand<0?2:1);
            if(row.Job is 16 or 17 or 18)
            {
                gather+=(int)InventoryItem.GetParameterValue(72,slot,true,true,false,false);
                perception+=(int)InventoryItem.GetParameterValue(73,slot,true,true,false,false);
            }
        }
        return row with{Gear=levels/12,Gathering=gather,Perception=perception};
    }
    private unsafe VentureAccess ObserveVentureAccess(SharedCharacter target,DateTimeOffset now)
    {
        if(!Player.IsLoaded || Player.ContentId==0 || target.ContentId!=Player.ContentId.ToString() ||
            CurrentSharedCharacter()?.Id!=target.Id || Conditions[ConditionFlag.BetweenAreas] ||
            Conditions[ConditionFlag.BetweenAreas51] || Conditions[ConditionFlag.LoggingOut])return VentureAccess.Unknown;
        var access=VentureBellPolicy.Access(QuestManager.Instance()!=null,
            character==Player.ContentId && now>=characterReadyAt,QuestManager.IsQuestComplete);
        if(access==VentureAccess.Unknown)return access;
        bool changed=access==VentureAccess.Locked ? VS.VentureQuestNeeded.Add(target.Id) : VS.VentureQuestNeeded.Remove(target.Id);
        if(changed)
        {
            ventureDirty=true;
            gearCooldown.Remove(target.Id);
            ventureRetry.Remove(target.Id);
        }
        return access;
    }
    private unsafe VentureRoster? CaptureVentures(SharedCharacter character,DateTimeOffset now)
    {
        int free=VentureSpace(),tokens=VentureTokens();
        if(free<0 || tokens<0 || !Player.IsLoaded || Player.ContentId==0 || Player.CurrentWorld.RowId!=Player.HomeWorld.RowId ||
            CurrentSharedCharacter()?.Id!=character.Id || Conditions[ConditionFlag.BetweenAreas] || Conditions[ConditionFlag.LoggingOut])return null;
        ObserveVentureAccess(character,now);
        SupplyObserve(character.Id);
        var old=VSnapshot(character.Id);
        var rows=old?.Rows??[];
        int hired=old?.Hired??0;
        var manager=RetainerManager.Instance();
        bool bell=Conditions[ConditionFlag.OccupiedSummoningBell];
        if(VS.BellResults.ContainsKey(character.Id) && (!bell || !VisibleFollowAddon("RetainerList")))return null;
        if(manager!=null && manager->IsReady && bell && manager->GetRetainerCount() is >0 and <=10)
        {
            // Temporarily unavailable retainers still occupy a hired slot.
            hired=(int)manager->GetRetainerCount();
            List<VentureRetainer> fresh=[];
            for(uint index=0;index<hired;index++)
            {
                var ret=manager->GetRetainerBySortedIndex(index);
                if(ret==null||ret->RetainerId==0||string.IsNullOrWhiteSpace(ret->NameString))return null;
                if(!ret->Available)continue;
                var previous=rows.FirstOrDefault(x=>x.Id==ret->RetainerId.ToString() && x.Job==ret->ClassJob);
                var row=new VentureRetainer(ret->RetainerId.ToString(),ret->NameString,ret->ClassJob,ret->Level,ret->VentureId,ret->VentureComplete,
                    previous?.Gear??-1,previous?.Gathering??-1,previous?.Perception??-1);
                if(RetrieverActive(ret->RetainerId) && VisibleFollowAddon("SelectString"))row=ReadVentureGear(row);
                fresh.Add(VentureSyncPolicy.CleanGear(row));
            }
            if(fresh.Count==0)return null;
            rows=fresh.ToArray();
        }
        else if(bell)return null;
        var prior=VentureRead<VentureRoster>("c/"+character.Id);
        var data=new VentureRoster(tokens,free,now.ToUnixTimeSeconds(),rows,hired)
            {GcRequests=prior?.GcRequests is {} daily && daily.Reset>now.ToUnixTimeSeconds()?daily:null,
                GcAfterDelivery=prior?.GcAfterDelivery is {} offer && offer.Reset>now.ToUnixTimeSeconds()?offer:null};
        // Sorted slots can be incomplete while the bell refreshes. Retry the
        // reading before replacing the last good snapshot or acting on it.
        if(!VentureSyncPolicy.ValidRoster(data))return null;
        if(bell && VS.BellResults.Remove(character.Id)){ventureRevision++;ventureDirty=true;}
        if(old!=null && old.Free==free && old.Tokens==tokens && old.Hired==hired && old.Rows.SequenceEqual(rows))return old;
        VentureSet("c/"+character.Id,data);
        return data;
    }
}
