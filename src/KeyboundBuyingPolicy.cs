using System.Text.Json;
namespace EquinoxCompanion;

// A durable intent is written before touching the purchase UI. An uncertain
// purchase stays reserved across Stop, reload and character switches.
public sealed record KeyboundPurchaseReceipt(ulong Character,uint Item,int Cost,uint Balance,int Held,bool Confirmed=false,bool Submitted=false,bool EquipmentAccepted=false);
public sealed class KeyboundPurchaseBook
{
    private readonly string path;
    public List<KeyboundPurchaseReceipt> Entries { get; private set; }
    public KeyboundPurchaseBook(string path){
        this.path=path;
        Entries=ReadEntries();
    }
    public void Reload(){Entries=ReadEntries();}
    private List<KeyboundPurchaseReceipt> ReadEntries(){
        var rows=File.Exists(path)?JsonSerializer.Deserialize<List<KeyboundPurchaseReceipt>>(File.ReadAllText(path))??throw new IOException("Empty purchase history."):new List<KeyboundPurchaseReceipt>();
        if(rows.Any(e=>e.Character==0||e.Item==0||e.Cost<=0)||rows.GroupBy(e=>(e.Character,e.Item)).Any(g=>g.Count()>1))throw new IOException("Invalid purchase history.");
        return rows;
    }
    public KeyboundPurchaseReceipt? Find(ulong character,uint item)=>Entries.FirstOrDefault(e=>e.Character==character&&e.Item==item);
    public void Put(KeyboundPurchaseReceipt receipt){
        if(receipt.Character==0||receipt.Item==0||receipt.Cost<=0)throw new ArgumentException("Invalid receipt.");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        // Multiple game clients can share the same plugin configuration folder.
        using var gate=new FileStream(path+".lock",FileMode.OpenOrCreate,FileAccess.ReadWrite,FileShare.None);
        var current=ReadEntries();var old=current.FirstOrDefault(e=>e.Character==receipt.Character&&e.Item==receipt.Item);
        var submit=old!=null&&!old.Confirmed&&!old.Submitted&&receipt==(old with {Submitted=true});
        var equipment=old!=null&&!old.Confirmed&&!old.EquipmentAccepted&&receipt==(old with {EquipmentAccepted=true});
        var confirm=old!=null&&receipt==(old with {Confirmed=true});
        if(old==null?(receipt.Confirmed||receipt.Submitted||receipt.EquipmentAccepted):!(submit||confirm||equipment))throw new IOException("Purchase receipt does not match its reservation, or is already submitted.");
        var next=current.Where(e=>e.Character!=receipt.Character||e.Item!=receipt.Item).Append(receipt).ToList();
        var temp=path+".tmp";
        using(var stream=new FileStream(temp,FileMode.Create,FileAccess.Write,FileShare.None)){
            JsonSerializer.Serialize(stream,next);stream.Flush(true);
        }
        File.Move(temp,path,true);Entries=next;
    }
}
public static class KeyboundBuyingPolicy
{
    private static readonly string[] ShopTabs=["weapons","armor","accessories","others"];
    public static bool IsShopTab(string label)=>ShopTabs.Contains(MenuName(label));
    public static bool CompleteShopTabs(IEnumerable<string> labels)=>labels.Select(MenuName).Order().SequenceEqual(ShopTabs.Order());
    public static string ConfirmationName(string text)=>KeyboundShoppingPolicy.Normalize(string.Join(" ",text.Split((char[]?)null,StringSplitOptions.RemoveEmptyEntries)));
    public static bool TabRowsChanged(uint requested,uint selected,string previous,string current)=>requested==selected&&current.Length>0&&(previous.Length==0||previous!=current);
    public static bool ConfirmationText(IEnumerable<string> texts,string item,int cost,string currency="MGC"){
        var lines=texts.Select(ConfirmationName).ToArray();
        return cost>0&&lines.Any(line=>line.Replace(",","") == $"exchange {cost} {ConfirmationName(currency)} for the following item?")&&lines.Contains(ConfirmationName(item));
    }
    public static Dictionary<string,int> ReadyPlan(IReadOnlyDictionary<string,int> missing,ISet<string> held)=>missing.Where(p=>!held.Contains(p.Key)).ToDictionary(p=>p.Key,p=>p.Value);
    public static bool CanSelect(KeyboundPurchaseReceipt? receipt,uint balance,int held)=>receipt==null||!receipt.Confirmed&&!receipt.Submitted&&!receipt.EquipmentAccepted&&balance==receipt.Balance&&held==receipt.Held;
    public static bool Resumable(KeyboundPurchaseReceipt receipt,uint balance,int held,bool matchingDialog)=>!receipt.Confirmed&&!receipt.Submitted&&balance==receipt.Balance&&held==receipt.Held&&matchingDialog;
    public static bool EquipmentWarning(string prompt,string check,string accept,string cancel)=>
        KeyboundShoppingPolicy.Normalize(string.Join(" ",prompt.Split((char[]?)null,StringSplitOptions.RemoveEmptyEntries)))=="you will never be able to equip this item. proceed with the transaction?"&&MenuName(check)=="proceed"&&MenuName(accept)=="ok"&&MenuName(cancel)=="cancel";
    public static bool ResumeEquipment(KeyboundPurchaseReceipt receipt,uint balance,int held,bool exactWarning)=>!receipt.Confirmed&&!receipt.EquipmentAccepted&&balance==receipt.Balance&&held==receipt.Held&&exactWarning;
    public static bool Confirmed(KeyboundPurchaseReceipt intent,uint balance,int held)=>
        intent.Balance>=intent.Cost&&balance==intent.Balance-intent.Cost&&held>=intent.Held+1;
    public static bool ExactCost(uint currency,uint count,int expected,int received,int quantity)=>currency==52322&&count==expected&&expected>0&&received==1&&quantity==1;
    public static string MenuName(string text)=>KeyboundShoppingPolicy.Normalize(text).TrimEnd('.','…').Trim();
    public static bool CategoryMatches(string choice,string shop){
        var a=MenuName(choice);var b=MenuName(shop);
        if(a.Length==0||b.Length==0)return false;
        if(a==b)return true;
        var open=b.LastIndexOf('(');
        return open>=0&&b.EndsWith(')')&&a==b[(open+1)..^1].Trim();
    }
}
