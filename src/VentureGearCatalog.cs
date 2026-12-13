using System.Numerics;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.Game.UI;
using Lumina.Excel.Sheets;

namespace EquinoxCompanion;
public sealed partial class Plugin
{
    private sealed record GearMarket(uint Zone,uint City,uint Shard,Vector3 Point,uint[] Vendors);
    // Route anchors only. Product, class, level, gil price and menu labels come from the installed game.
    private static readonly GearMarket[] GearMarkets=[
        new(133,2,26,new(160,15,-65),[1000215,1000216,1000217,1000218]),
        new(419,70,84,new(-210,-16,-60),[1011200,1011203,1011204,1011206]),
        new(628,111,115,new(38,5,50),[1018987,1018988,1018989,1018990]),
        new(819,133,149,new(-122,-1,117),[1027241,1027242,1027243,1027991]),
        new(962,182,0,new(18,3,2),[1037049,1037050]),
        new(1185,216,221,new(0,0,0),[1048376,1048377,1048378])];
    private static GearMarket GearCity(uint npc)=>GearMarkets.Single(x=>x.Vendors.Contains(npc));
    private readonly Dictionary<int,GearOffer[]> gearCatalog=[];
    private static bool GearFits(ClassJobCategory c,int job)=>job switch{
        1=>c.GLA,2=>c.PGL,3=>c.MRD,4=>c.LNC,5=>c.ARC,6=>c.CNJ,7=>c.THM,
        16=>c.MIN,17=>c.BTN,18=>c.FSH,19=>c.PLD,20=>c.MNK,21=>c.WAR,22=>c.DRG,
        23=>c.BRD,24=>c.WHM,25=>c.BLM,26=>c.ACN,27=>c.SMN,28=>c.SCH,29=>c.ROG,
        30=>c.NIN,31=>c.MCH,32=>c.DRK,33=>c.AST,34=>c.SAM,35=>c.RDM,37=>c.GNB,
        38=>c.DNC,39=>c.RPR,40=>c.SGE,41=>c.VPR,42=>c.PCT,_=>false};
    private static int GearParam(Item item,uint param)
    {
        for(int i=0;i<6;i++)if(item.BaseParam[i].RowId==param)return item.BaseParamValue[i];
        return 0;
    }
    private static int GearSlot(uint category)=>category switch{
        1 or 13=>0,2=>1,3=>2,4=>3,5=>4,7=>6,8=>7,9=>8,10=>9,11=>10,12=>11,_=>-1};
    private GearOffer[] VendorPieces(int job)
    {
        if(gearCatalog.TryGetValue(job,out var known))return known;
        var list=new List<GearOffer>();
        var shops=DataManager.GetExcelSheet<GilShop>();
        var topics=DataManager.GetExcelSheet<TopicSelect>();
        var handlers=DataManager.GetExcelSheet<PreHandler>();
        var stock=DataManager.GetSubrowExcelSheet<GilShopItem>();
        var items=DataManager.GetExcelSheet<Item>();
        void Shop(uint npc,uint shop,uint topic)
        {
            if(shop==0)return;
            if(handlers.GetRowOrDefault(shop) is {} handler)shop=handler.Target.RowId;
            if(shops.GetRowOrDefault(shop) is not {} seller || seller.FestivalId!=0 ||
                !stock.TryGetRow(shop,out var rows))return;
            foreach(var line in rows)
            {
                if(line.IsHQ || line.Item.RowId==0 || items.GetRowOrDefault(line.Item.RowId) is not {} item ||
                   item.PriceMid==0 || item.PriceMid>999999999 || item.Rarity!=1 || item.IsUnique ||
                   item.IsUntradable || item.IsCollectable || item.EquipRestriction.RowId>1 ||
                   item.ClassJobCategory.RowId==0 || !GearFits(item.ClassJobCategory.Value,job))continue;
                int slot=GearSlot(item.EquipSlotCategory.RowId);
                if(slot<0)continue;
                bool two=item.EquipSlotCategory.RowId==13;
                var offer=new GearOffer(item.RowId,slot,item.LevelEquip,(int)item.LevelItem.RowId*(two?2:1),
                    GearParam(item,72),GearParam(item,73),(int)item.PriceMid,npc,shop,topic,two);
                list.Add(offer);
                if(slot==11)list.Add(offer with{Slot=12});
            }
        }
        foreach(var market in GearMarkets)
        foreach(uint id in market.Vendors)
        {
            if(DataManager.GetExcelSheet<ENpcBase>().GetRowOrDefault(id) is not {} npc)continue;
            foreach(var link in npc.ENpcData)
            {
                uint key=link.RowId;
                if(key==0)continue;
                if(topics.GetRowOrDefault(key) is {} topic)
                {
                    foreach(var entry in topic.Shop)Shop(id,entry.RowId,key);
                }
                else Shop(id,key,0);
            }
        }
        return gearCatalog[job]=list.ToArray();
    }
    private VentureGearRules GearRules(string cid)=>VS.GearRules.GetValueOrDefault(cid)??new();
    private int GearSpent(string cid)=>VS.GearBills.TryGetValue(cid,out var bill) && bill.Day==SupplyNow/86400?bill.Spent:0;
    private VentureInfo? GearGoal(string id,VentureRetainer row,VentureOrder order)
    {
        if(!order.Enabled || row.Job<=0 || order.Mode is VentureMode.Collect or VentureMode.Quick)return null;
        if(order.Mode==VentureMode.Level)
        {
            if(AtOwnerCap(id,row))return null;
            return VentureChoices(row.Job).Where(x=>x.Minutes==1080 && x.Level<=row.Level).MaxBy(x=>x.Level)
                ?? NextVenture(id,row,order);
        }
        return NextVenture(id,row,order) is {} task && task.Id!=VenturePolicy.Quick &&
            task.Compatible(row.Job) && task.Level<=row.Level ? task:null;
    }
    private static readonly InventoryType[] GearBags=[InventoryType.Inventory1,InventoryType.Inventory2,
        InventoryType.Inventory3,InventoryType.Inventory4,InventoryType.ArmoryMainHand,InventoryType.ArmoryOffHand,
        InventoryType.ArmoryHead,InventoryType.ArmoryBody,InventoryType.ArmoryHands,InventoryType.ArmoryLegs,
        InventoryType.ArmoryFeets,InventoryType.ArmoryEar,InventoryType.ArmoryNeck,InventoryType.ArmoryWrist,InventoryType.ArmoryRings];
    private static unsafe Dictionary<uint,List<(InventoryType Bag,ushort Slot)>>? GearStock()
    {
        var inv=InventoryManager.Instance();
        if(inv==null)return null;
        var stock=new Dictionary<uint,List<(InventoryType,ushort)>>();
        foreach(var type in GearBags)
        {
            var bag=inv->GetInventoryContainer(type);
            if(bag==null || !bag->IsLoaded || bag->Items==null || bag->Size is <1 or >100)return null;
            for(ushort i=0;i<bag->Size;i++)
            {
                var slot=bag->GetInventorySlot(i);
                if(slot==null || slot->ItemId==0 || slot->Condition==0 || !PlainPiece(slot))continue;
                if(!stock.TryGetValue(slot->ItemId,out var slots))stock[slot->ItemId]=slots=[];
                slots.Add((type,i));
            }
        }
        return stock;
    }
    private unsafe GearWorn[]? GearReading(int job,HashSet<uint> sets)
    {
        var inv=InventoryManager.Instance();
        var gear=inv==null?null:inv->GetInventoryContainer(InventoryType.RetainerEquippedItems);
        if(gear==null || !gear->IsLoaded || gear->Size<13 || gear->Items==null)return null;
        var result=new List<GearWorn>();
        bool two=false;
        for(int i=0;i<13;i++)
        {
            if(i==5)continue;
            var slot=gear->GetInventorySlot(i);
            if(slot==null)return null;
            uint id=slot->ItemId;
            if(id==0){result.Add(new(i,0,0,0,0,i==1 && two));continue;}
            if(DataManager.GetExcelSheet<Item>().GetRowOrDefault(id) is not {} item)return null;
            if(i==0)two=item.EquipSlotCategory.RowId==13;
            if(GearSlot(item.EquipSlotCategory.RowId)!=(i==12?11:i))return null;
            bool protect=sets.Contains(id)||SupplyReserved(id)||!PlainPiece(slot)||item.Rarity!=1||item.IsUnique;
            result.Add(new(i,id,(int)item.LevelItem.RowId*(i==0 && two?2:1),
                job is 16 or 17 or 18?(int)InventoryItem.GetParameterValue(72,slot,true,true,false,false):0,
                job is 16 or 17 or 18?(int)InventoryItem.GetParameterValue(73,slot,true,true,false,false):0,protect));
        }
        return result.ToArray();
    }
    private static unsafe Dictionary<uint,uint> GearFares()
    {
        Dictionary<uint,uint> fares=[];
        var tp=Telepo.Instance();
        if(tp==null || tp->ActiveTeleportRequest)return fares;
        tp->UpdateAetheryteList();
        foreach(var e in tp->TeleportList)
            if(e.SubIndex==0 && e.Ward==0 && e.Plot==0)fares[e.AetheryteId]=e.GilCost;
        return fares;
    }
}
