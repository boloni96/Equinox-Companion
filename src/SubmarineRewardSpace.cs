using FFXIVClientStructs.FFXIV.Client.Game;
using Lumina.Excel.Sheets;

namespace EquinoxCompanion;

public sealed partial class Plugin
{
    private const uint RewardHqOffset=1_000_000;
    private static uint RewardKey(uint id,bool hq)=>hq?id+RewardHqOffset:id;
    private int HeldReward(uint key)=>RetrievalHeld(key%RewardHqOffset,key>=RewardHqOffset?RetrievalQuality.HqOnly:RetrievalQuality.NqOnly);

    private unsafe Dictionary<uint,int> ReadVoyageRewards(int slot)
    {
        var sub=HousingManager.Instance()->WorkshopTerritory->Submersible.DataPointers[slot].Value;
        var items=new Dictionary<uint,int>();
        if(sub==null)return items;
        foreach(var stop in sub->GatheredData){
            if(stop.Point==0)continue;
            void Add(uint id,int count){
                if(id!=0 && count>0)items[id]=items.GetValueOrDefault(id)+count;
            }
            Add(stop.ItemIdPrimary,stop.ItemCountPrimary);
            Add(stop.ItemIdAdditional,stop.ItemCountAdditional);
        }
        return items;
    }

    private Dictionary<uint,VoyageBagReward> RewardBalance(FleetRun run)
    {
        string key=run.Owner+"/"+run.Fc;
        if(!config.VoyageBagRewards.TryGetValue(key,out var rewards))
            config.VoyageBagRewards[key]=rewards=[];
        return rewards;
    }

    private void ConfirmBagRewards(FleetRun run)
    {
        if(run.BeforeCollection.Count==0)return;
        var rewards=RewardBalance(run);
        var gains=new List<(uint Key,int Before,int Gain)>();
        foreach(var (id,quantity) in run.Incoming){
            int remaining=quantity;
            foreach(var key in new[]{id,RewardKey(id,true)}){
                if(!run.BeforeCollection.TryGetValue(key,out int before))continue;
                int held=HeldReward(key),gain=Math.Clamp(held-before,0,remaining);
                if(gain==0)continue;
                gains.Add((key,before,gain));
                var old=rewards.GetValueOrDefault(key);
                int retained=old?.Available(before)??0;
                rewards[key]=new(before-retained,retained+gain);
                remaining-=gain;
            }
        }
        run.BeforeCollection.Clear();
        if(SubmarineLedger.Collect(config,run.LootReceipt,run.Owner.ToString(),DateTimeOffset.UtcNow,gains))
            voyageStockRevision++;
        SaveConfiguration();
    }

    private void ConsumeBagReward(FleetRun run,uint id,bool hq,int quantity)
    {
        var rewards=RewardBalance(run);
        uint key=RewardKey(id,hq);
        if(!rewards.TryGetValue(key,out var old))return;
        if(old.Quantity<=quantity)rewards.Remove(key);
        else rewards[key]=old with {Quantity=old.Quantity-quantity};
        SaveConfiguration();
    }

    private SharedRoster? rewardOwnerRoster;
    private readonly Dictionary<(string Fc,string World),string?> rewardOwnerIds=[];
    private string? PairedMasterId(string fcId,string world)
    {
        if(config.SharedRoster is not {} roster)return null;
        if(!ReferenceEquals(rewardOwnerRoster,roster)){rewardOwnerRoster=roster;rewardOwnerIds.Clear();}
        var key=(fcId,world);
        if(!rewardOwnerIds.TryGetValue(key,out var owner)){
            var name=roster.Voyages?.FirstOrDefault(v=>v.FcId==fcId)?.FcName
                ??roster.CachedVoyages?.FirstOrDefault(v=>v.Data.FcId==fcId)?.FcName??"";
            owner=SharedHousePresentation.CompanyMaster(roster,fcId,world,name)?.Id;
            rewardOwnerIds[key]=owner;
        }
        return owner;
    }
    private unsafe (bool Allow,bool Always) RewardDepositPolicy(FleetRun run)
    {
        var roster=config.SharedRoster;
        var c=CurrentSharedCharacter();
        if(roster==null||c==null||Player.ContentId!=run.Owner||run.Fc!=c.FcId)return default;
        var fc=FFXIVClientStructs.FFXIV.Client.UI.Info.InfoProxyFreeCompany.Instance();
        if(fc==null || fc->Id.ToString()!=run.Fc)return default;
        var master=fc->MasterString.Trim();
        var owner=master.Length==0?PairedMasterId(run.Fc,c.World):null;
        if(master.Length>0){
            var matches=roster.People.SelectMany(p=>p.Characters).Where(x=>x.World==c.World &&
                x.Name.Trim().Equals(master,StringComparison.OrdinalIgnoreCase)).Take(2).ToArray();
            if(matches.Length==1)owner=matches[0].Id;
        }
        if(owner==null)return default;
        var always=owner!=c.Id && SharedCharacterGrouping.Group(c)=="Floaters";
        var enabled=always || config.DepositVoyageRewardsWhenFull;
        return (enabled,enabled);
    }

    private bool PrepareRewardSpace(FleetRun run,Dictionary<uint,int> incoming,DateTimeOffset now,bool rejected=false,bool preview=false,bool sweep=false)
    {
        var bags=new uint[]{0,1,2,3}.SelectMany(ReadChestContainer).ToArray();
        int free=bags.Count(s=>s.Item==0);
        int needed=0;
        foreach(var (id,count) in incoming){
            if(CrystalStorage.IsItem(id))continue;
            var room=bags.Where(s=>s.Item==id && !s.Hq).Sum(s=>Math.Max(0,s.Limit-s.Quantity));
            int limit=Math.Max(1,(int)(DataManager.GetExcelSheet<Item>().GetRowOrDefault(id)?.StackSize??1));
            needed+=(Math.Max(0,count-room)+limit-1)/limit;
        }
        if(incoming.Count==0)needed=1;
        if(rejected)needed=Math.Max(free+1,needed);
        if(!sweep && free>=needed)return false;
        var policy=RewardDepositPolicy(run);
        if(sweep && !policy.Always)return false;
        if(!policy.Allow){
            if(preview && incoming.Count==0)return false;
            SkipFleetVessel(run,"Bags need space · keeping loot in inventory because chest delivery is unavailable.");
            return true;
        }
        var balance=RewardBalance(run);
        foreach(bool hq in new[]{false,true}){
            var goals=new Dictionary<uint,int>();
            foreach(var g in bags.Where(s=>s.Item!=0 && s.Hq==hq && s.CanDeposit).GroupBy(s=>s.Item)){
                // Salvaged accessories are identifiable even in bags that predate tracking.
                int held=g.Sum(s=>s.Quantity);
                var reward=balance.GetValueOrDefault(RewardKey(g.Key,hq));
                int amount=SubmarineVoyagePolicy.EntrustableReward(g.Key,held,reward?.Available(held)??0,SharkRegistrationParts.Contains(g.Key) || g.Key==SubmarineKits.Unkiu);
                if(amount>0)goals[g.Key]=amount;
            }
            if(goals.Count==0 || !run.DepositAttempts.Add((run.FinalDeposit?"final/":"loot/")+run.Vessel+"/"+hq))continue;
            run.DepositQuality=hq?RetrievalQuality.HqOnly:RetrievalQuality.NqOnly;
            run.Depositing=true;run.ChestPhaseComplete=false;run.RestockGoals=goals;
            run.Step=FleetStep.Restock;run.Deadline=now.AddMinutes(5);
            fleetMessage=sweep?"Entrusting confirmed voyage loot to the paired FC chest":"Entrusting submarine rewards to make room for "+run.Vessel;
            return true;
        }
        if(sweep || preview && incoming.Count==0)return false;
        SkipFleetVessel(run,$"Voyage needs {needed} free bag slots; {free} available · no more eligible rewards to entrust");
        return true;
    }
}
