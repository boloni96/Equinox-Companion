using System.Runtime.CompilerServices;
using EquinoxCompanion;
using Equipment=EquinoxCompanion.VentureEquipmentPolicy;

internal static class VentureEquip1004Tests
{
    [ModuleInitializer] internal static void Run()
    {
        static void Check(bool value,string reason)
        {
            if(!value)throw new InvalidOperationException("Retainer gear · "+reason);
        }
        const string equip="Equip to Retainer";
        string[] menu=["Search for Item","Link","Search Recipes Using This Material","Return to Inventory","Sort"];
        bool missing=Equipment.MissingEquip(menu,equip);
        Check(missing && Equipment.EquipIndex(menu,equip,0,0)==-1,"do not select Return to Inventory");
        Check(Equipment.EmptyHandFallback(missing,true,true,0,0,0,0),"empty hand and missing command");
        Check(!Equipment.EmptyHandFallback(false,true,true,0,0,0,0) &&
            !Equipment.EmptyHandFallback(true,false,true,0,0,0,0) &&
            !Equipment.EmptyHandFallback(true,true,false,0,0,0,0) &&
            !Equipment.EmptyHandFallback(true,true,true,1,0,0,0) &&
            !Equipment.EmptyHandFallback(true,true,true,0,1889,0,0) &&
            !Equipment.EmptyHandFallback(true,true,true,0,0,1889,0) &&
            !Equipment.EmptyHandFallback(true,true,true,0,0,0,42),"reject changed slots, source or window");
        Check(Equipment.EquipIndex([equip,..menu],equip,0,0)==0 &&
            Equipment.EquipIndex([equip,..menu],equip,1,0)==-1 &&
            Equipment.EquipIndex([equip,..menu],equip,0,1)==-1 &&
            !Equipment.MissingEquip([equip,..menu],equip) &&
            !Equipment.MissingEquip([equip,equip],equip) &&
            !Equipment.MissingEquip(["",..menu],equip) &&
            !Equipment.MissingEquip(menu,""),"prefer native equip and never bypass disabled or ambiguous commands");
        Check(Equipment.Receipt(false,false,true,true,0,1889,0,1,1889,0,0)==EquipmentReceipt.Wait &&
            Equipment.Receipt(true,false,true,true,0,1889,0,1,1889,0,0)==EquipmentReceipt.Verified &&
            Equipment.Receipt(true,false,true,true,0,1889,0,1,1889,1889,1)==EquipmentReceipt.Conflict,
            "reselect and verify the exact bow and source");
        var bow=new GearOffer(1889,0,1,1,0,0,10,1,1,1,true);
        var coat=bow with{Item=101,Slot=3,TwoHand=false};
        var empty=new GearWorn(0,0,0,0,0);
        var left=Equipment.WithoutPurchases([bow,coat,coat],[new(empty,bow,false),new(empty,coat,true)]);
        Check(left.SequenceEqual([bow,coat]),"release only skipped purchases, preserve other retainers' copies");
    }
}
