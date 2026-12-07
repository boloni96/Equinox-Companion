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
        foreach(var (id,quantity) in run.Incoming){
            int remaining=quantity;
            foreach(var key in new[]{id,RewardKey(id,true)}){
                if(!run.BeforeCollection.TryGetValue(key,out int before))continue;
                int held=HeldReward(key),gain=Math.Clamp(held-before,0,remaining);
                if(gain==0)continue;
                var old=rewards.GetValueOrDefault(key);
                int retained=old?.Available(before)??0;
                rewards[key]=new(before-retained,retained+gain);
                remaining-=gain;
            }
        }
        run.BeforeCollection.Clear();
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

    private bool PrepareRewardSpace(FleetRun run,Dictionary<uint,int> incoming,DateTimeOffset now,bool rejected=false,bool preview=false)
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
        if(free>=needed)return false;
        var balance=RewardBalance(run);
        foreach(bool hq in new[]{false,true}){
            var goals=new Dictionary<uint,int>();
            foreach(var g in bags.Where(s=>s.Item!=0 && s.Hq==hq && s.CanDeposit).GroupBy(s=>s.Item)){
                // Salvaged accessories are identifiable even in bags that predate tracking.
                int held=g.Sum(s=>s.Quantity);
                var reward=balance.GetValueOrDefault(RewardKey(g.Key,hq));
                int amount=g.Key is >=22500 and <=22507?held:(reward?.Available(held)??0);
                if(amount>0 && g.Key is not (10155 or 10373 or 22317) && !SharkRegistrationParts.Contains(g.Key))
                    goals[g.Key]=amount;
            }
            if(goals.Count==0 || !run.DepositAttempts.Add(run.Vessel+"/"+hq))continue;
            run.DepositQuality=hq?RetrievalQuality.HqOnly:RetrievalQuality.NqOnly;
            run.Depositing=true;run.RequiredSlots=needed;run.RestockGoals=goals;
            run.Step=FleetStep.Restock;run.Deadline=now.AddMinutes(5);
            fleetMessage="Entrusting submarine rewards to make room for "+run.Vessel;
            return true;
        }
        if(preview && incoming.Count==0)return false;
        SkipFleetVessel(run,$"Voyage needs {needed} free bag slots; {free} available · no more eligible rewards to entrust");
        return true;
    }
}
