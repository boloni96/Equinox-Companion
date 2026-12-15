using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Text.Json;

namespace EquinoxCompanion;

public sealed record VenturePurchase(string Owner,uint Item,int Price,long Gil,int Before,long At,bool ChargeGear);
internal sealed record PriorGearPurchase(uint Item,string Prompt,long At);

internal static class VentureReceiptPolicy
{
    internal const string Timeout="Auto Ventures paused · Gear step unverified · Receipt · check the game window.";
    internal static bool Legacy(VentureSupplies s,string cid)=>s.Review.Contains(cid) &&
        !s.PendingFits.ContainsKey(cid) && !s.ReviewDetails.ContainsKey(cid) &&
        !s.VendorReviews.Contains(cid) && !s.PendingPurchases.ContainsKey(cid);

    internal static bool Confirm(VentureSupplies s,string cid,string owner,long now,long gil,int count)
    {
        if(!s.Review.Contains(cid) || !s.VendorReviews.Contains(cid) || s.PendingFits.ContainsKey(cid) ||
           !s.PendingPurchases.TryGetValue(cid,out var p) || p.Owner!=owner || string.IsNullOrEmpty(owner) ||
           p.At<=0 || now<p.At || p.Item==0 || count<1 || !VentureGearPolicy.Receipt(p.Gil,gil,p.Price,p.Before,count))return false;
        long day=now/86400;
        if(p.ChargeGear && day==p.At/86400)
        {
            var bill=s.GearBills.GetValueOrDefault(cid);
            long spent=bill?.Day==day?bill.Spent:0;
            if(spent<0 || spent+p.Price>int.MaxValue)return false;
            s.GearBills[cid]=new(day,(int)(spent+p.Price));
        }
        s.EndReview(cid);
        return true;
    }

    // Older builds saved only a hold. Recover solely from this installation's export
    // of the same timeout, the accepted purchase prompt and an observed new item.
    internal static PriorGearPurchase? Find(string directory,string owner,string name,long failed)
    {
        try
        {
            foreach(var path in Directory.EnumerateFiles(directory,"equinox-test-*-v0.5.1.840-*.zip"))
            {
                string stem=Path.GetFileNameWithoutExtension(path);
                if(stem.Length<29 || !DateTimeOffset.TryParseExact(stem.Substring(13,16),"yyyyMMdd-HHmmss'Z'",
                    CultureInfo.InvariantCulture,DateTimeStyles.AssumeUniversal,out var created) ||
                    created.ToUnixTimeSeconds()-failed is <0 or >600)continue;
                using var zip=ZipFile.OpenRead(path);
                if(zip.Entries.Count!=1 || zip.GetEntry(stem+".json") is not {} entry ||
                    entry.Length is <1 or >33554432)continue;
                using var input=entry.Open();
                using var doc=JsonDocument.Parse(input);
                if(Read(doc.RootElement,owner,name,failed) is {} receipt)return receipt;
            }
        }
        catch(Exception){ /* Missing, locked or malformed evidence leaves the hold intact. */ }
        return null;
    }

    internal static PriorGearPurchase? Read(JsonElement root,string owner,string name,long failed)
    {
        if(root.GetProperty("pluginVersion").GetString()!="0.5.1.840" || string.IsNullOrEmpty(owner))return null;
        var log=root.GetProperty("autoVentures").GetProperty("history")[0];
        if(log.GetProperty("character").GetString()!=name || log.GetProperty("message").GetString()!=Timeout ||
           log.GetProperty("at").GetInt64()!=failed)return null;
        var callback=root.GetProperty("travelPrompts").GetProperty("records").EnumerateArray()
            .Last(x=>x.GetProperty("kind").GetString()=="Menu callback");
        var click=callback.GetProperty("at").GetDateTimeOffset();
        var detail=callback.GetProperty("detail");
        if(failed-click.ToUnixTimeSeconds() is <0 or >60 || detail.GetProperty("addon").GetString()!="SelectYesno" ||
           detail.GetProperty("values")[0].GetProperty("value").GetInt32()!=0)return null;
        string question=detail.GetProperty("menu").GetProperty("values")[0].GetProperty("text").GetString()??"";
        var views=root.GetProperty("observedDetails").EnumerateArray()
            .Where(x=>x.GetProperty("kind").GetString()=="storage.observed" &&
                x.GetProperty("actor").GetProperty("contentId").GetString()==owner &&
                x.GetProperty("actor").GetProperty("name").GetString()==name)
            .Select(x=>(At:x.GetProperty("at").GetDateTimeOffset(),Storage:x.GetProperty("storage")))
            .Where(x=>x.At>click.AddMinutes(-30) && x.At.ToUnixTimeSeconds()<=failed)
            .OrderBy(x=>x.At).GroupBy(x=>x.Storage.GetProperty("key").GetString());
        PriorGearPurchase? receipt=null;
        foreach(var group in views)
        {
            if(group.Key is not {} key || !key.StartsWith("bag:",StringComparison.Ordinal) ||
               !int.TryParse(key.AsSpan(4),out int bag) || !(bag is >=0 and <=3 or >=3200 and <=3500))continue;
            var before=group.LastOrDefault(x=>x.At<click);
            var after=group.FirstOrDefault(x=>x.At>click);
            if(before.At==default || after.At==default || after.At>click.AddSeconds(20))continue;
            var oldIds=before.Storage.GetProperty("items").EnumerateArray().Select(i=>i.GetUInt32()).ToHashSet();
            var ids=after.Storage.GetProperty("items").EnumerateArray().Select(i=>i.GetUInt32()).ToHashSet();
            if(ids.Count!=oldIds.Count+1 || !ids.IsSupersetOf(oldIds))continue;
            uint item=ids.Except(oldIds).Single();
            var stack=after.Storage.GetProperty("stacks").EnumerateArray().Single(x=>x.GetProperty("itemId").GetUInt32()==item);
            if(receipt!=null || item==0 || stack.GetProperty("quantity").GetInt32()!=1 ||
               stack.GetProperty("hq").GetBoolean() || stack.GetProperty("bound").GetBoolean())return null;
            receipt=new(item,question,failed);
        }
        return receipt;
    }

    internal static bool NewReward(Dictionary<(int Bag,int Slot),uint> before,
        Dictionary<(int Bag,int Slot),uint> after,uint item,out (int Bag,int Slot) location)
    {
        location=default;
        if(item==0 || before.ContainsValue(item))return false;
        bool found=false;
        foreach(var (key,id) in after)
        {
            if(id!=item)continue;
            if(found || !before.TryGetValue(key,out uint previous) || previous!=0)return false;
            found=true;
            location=key;
        }
        return found;
    }
    internal static bool EligibleSource(SupplySettings cfg,int bag,bool stamped)=>
        bag is >=0 and <=3 ? stamped || cfg.BagGear : bag>=3200 && bag<=3500 && stamped && cfg.ArmouryRewards;
    internal static int FilterIndex(IEnumerable<string> labels,string target)
    {
        if(string.IsNullOrWhiteSpace(target))return -1;
        int index=0,match=-1;
        foreach(string label in labels)
        {
            if(label.Trim()==target.Trim())
            {
                if(match>=0)return -1;
                match=index;
            }
            index++;
        }
        return match;
    }
}
