using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Text.Json;

namespace EquinoxCompanion;

public sealed record VenturePurchase(string Owner,uint Item,int Price,long Gil,int Before,long At,bool ChargeGear);
internal sealed record PriorGearPurchase(uint Item,string Prompt,long At,int Bag=-1,int Slot=-1,bool FromHistory=false);
internal sealed record PurchaseSearch(PriorGearPurchase? Purchase,string Reason);

internal static partial class VentureReceiptPolicy
{
    internal const string Timeout="Auto Ventures paused · Gear step unverified · Receipt · check the game window.";
    internal const string WarningHold="Auto Ventures paused · Vendor item or price differs. Check the prompt.";
    internal const string ReceiptHold="Auto Ventures paused · Purchase unverified · ";
    internal static bool WarningReview(string message,long elapsed)=>message==WarningHold && elapsed is >=0 and <=4 ||
        message.StartsWith(ReceiptHold,StringComparison.Ordinal) && elapsed is >=34 and <=60;
    // Older clients stopped at the checkbox before observing a later Cancel.
    // Unchanged balances alone are insufficient evidence of a cancellation.
    internal static bool CancelledWarning(JsonElement root,VenturePurchase pending,string name)
    {
        string? version=root.GetProperty("pluginVersion").GetString();
        if(!pending.ChargeGear || pending.At<=0 || pending.Owner.Length==0 || pending.Item==0 ||
            version is not ("0.5.1.860" or "0.5.1.862" or "0.5.1.863"))return false;
        var history=root.GetProperty("autoVentures").GetProperty("history").EnumerateArray();
        if(!history.Any(x=>x.GetProperty("character").GetString()==name &&
            WarningReview(x.GetProperty("message").GetString()??"",x.GetProperty("at").GetInt64()-pending.At)))
            return false;
        bool Warning(JsonElement detail)
        {
            var values=detail.GetProperty("menu").GetProperty("values").EnumerateArray()
                .Where(x=>x.TryGetProperty("text",out _)).ToDictionary(x=>x.GetProperty("index").GetInt32(),
                    x=>x.GetProperty("text").GetString()??"");
            return VentureVendorPrompt.Warning(values.GetValueOrDefault(0,""),values.GetValueOrDefault(8,""),
                values.GetValueOrDefault(1,""),values.GetValueOrDefault(2,""));
        }
        bool owner=false,opened=false,cancel=false,matched=version=="0.5.1.860";
        foreach(var record in root.GetProperty("travelPrompts").GetProperty("records").EnumerateArray())
        {
            var seconds=record.GetProperty("at").GetDateTimeOffset().ToUnixTimeSeconds()-pending.At;
            var kind=record.GetProperty("kind").GetString();
            var detail=record.GetProperty("detail");
            if(kind=="Travel identity changed")
            {
                if(opened)return false;
                owner=detail.GetProperty("loaded").GetBoolean() && detail.GetProperty("character").ToString()==pending.Owner;
                continue;
            }
            if(seconds<0 || seconds>1800 || detail.ValueKind!=JsonValueKind.Object)continue;
            if(kind=="Venture window" && detail.TryGetProperty("phase",out var phase) &&
                phase.GetString()=="Gear/Receipt" && seconds<=5)
            {
                if(!owner || !detail.TryGetProperty("item",out var id) || id.GetUInt32()!=pending.Item ||
                    !detail.TryGetProperty("price",out var cost) || cost.GetInt32()!=pending.Price)return false;
                matched=true;
            }
            if(!detail.TryGetProperty("addon",out var addon) || addon.GetString()!="SelectYesno")continue;
            if(kind=="Menu opened")
            {
                if(!owner || opened || seconds>4 || !Warning(detail))return false;
                opened=true;
            }
            if(kind=="Menu callback")
            {
                var values=detail.GetProperty("values");
                if(!opened || cancel || !Warning(detail) || detail.GetProperty("source").GetString()!="game or other input" ||
                    values.GetArrayLength()!=1 || values[0].GetProperty("type").GetString()!="Int" ||
                    values[0].GetProperty("value").GetInt32()!=1)return false;
                cancel=true;
            }
            if(kind=="Menu closed" && opened)return cancel && matched;
        }
        return false;
    }
    // Price-only prompts may outlive the run. Only a complete, uninterrupted
    // order -> matching dialog -> Cancel/Escape -> close is evidence.
    internal static bool CancelledPrice(JsonElement root,VenturePurchase p,string name,string itemName)
    {
        if(!p.ChargeGear || p.At<=0 || p.Owner.Length==0 || p.Item==0 || p.Price<=0 ||
            string.IsNullOrWhiteSpace(itemName) ||
            root.GetProperty("pluginVersion").GetString() is not ("0.5.1.868" or "0.5.1.869" or "0.5.1.870"))return false;
        if(!root.GetProperty("autoVentures").GetProperty("history").EnumerateArray().Any(x=>
            x.GetProperty("character").GetString()==name && x.GetProperty("at").GetInt64()-p.At is >=34 and <=60 &&
            x.GetProperty("message").GetString() is {} message && message.StartsWith(ReceiptHold,StringComparison.Ordinal) &&
            message.Contains("observed 0 item(s), 0 gil spent",StringComparison.Ordinal)))return false;
        bool SameItem(JsonElement data)=>data.GetProperty("item").GetUInt32()==p.Item &&
            data.GetProperty("price").GetInt32()==p.Price;
        bool Price(JsonElement data)
        {
            var menu=data.GetProperty("menu");
            if(menu.GetProperty("truncated").GetBoolean())return false;
            var fields=menu.GetProperty("values").EnumerateArray().Where(x=>x.TryGetProperty("text",out _))
                .ToDictionary(x=>x.GetProperty("index").GetInt32(),x=>x.GetProperty("text").GetString()??"");
            return fields.GetValueOrDefault(1)=="OK" && fields.GetValueOrDefault(2)=="Cancel" &&
                string.IsNullOrEmpty(fields.GetValueOrDefault(8)) &&
                VentureGearPolicy.Prompt(fields.GetValueOrDefault(0,""),itemName,p.Price);
        }
        bool owner=false,order=false,opened=false,setup=false,receipt=false,finalized=false;
        int? cancel=null;
        DateTimeOffset last=default,cancelAt=default;
        long sequence=0;
        foreach(var record in root.GetProperty("travelPrompts").GetProperty("records").EnumerateArray())
        {
            var at=record.GetProperty("at").GetDateTimeOffset();
            long seconds=at.ToUnixTimeSeconds()-p.At;
            var kind=record.GetProperty("kind").GetString();
            var data=record.GetProperty("detail");
            if(kind=="Travel identity changed")
            {
                if(order)return false;
                owner=data.GetProperty("loaded").GetBoolean() && data.GetProperty("character").ToString()==p.Owner;
                continue;
            }
            if(!order && (seconds<0 || seconds>2 || kind!="Retainer gil order"))continue;
            long current=record.GetProperty("sequence").GetInt64();
            if(order && (current!=sequence+1 || at<last || seconds>1800))return false;
            sequence=current;
            last=at;
            if(kind=="Retainer gil order")
            {
                if(order || !owner || !SameItem(data) || data.GetProperty("quantity").GetInt32()!=1 ||
                    data.GetProperty("row").GetInt32() is <0 or >=122 || data.GetProperty("vendor").GetUInt64()==0)return false;
                order=true;
                continue;
            }
            if(kind=="Verified vendor prompt" || kind=="Retainer shop callback" &&
                data.GetProperty("conflict").GetString()!="")return false;
            if(kind=="Venture window" && data.GetProperty("phase").GetString()=="Gear/Receipt")
            {
                if(!SameItem(data))return false;
                if(seconds<=6)receipt=true;
            }
            if(data.ValueKind!=JsonValueKind.Object || !data.TryGetProperty("addon",out var addon) ||
                addon.GetString()!="SelectYesno")continue;
            if(kind=="Menu closed")return opened && setup && receipt && cancel.HasValue && finalized;
            if(finalized)return false;
            if(kind=="UI lifecycle" && data.GetProperty("eventType").GetString()=="PreFinalize")
            {
                if(!cancel.HasValue)return false;
                finalized=true;
                continue;
            }
            if(!Price(data))return false;
            if(kind=="Menu opened")
            {
                if(opened || seconds>5)return false;
                opened=true;
            }
            else if(kind=="UI lifecycle")
            {
                if(setup || seconds>5 || data.GetProperty("eventType").GetString()!="PostSetup")return false;
                setup=true;
            }
            else if(kind=="Menu callback")
            {
                var values=data.GetProperty("values");
                if(!opened || !setup || !receipt || data.GetProperty("source").GetString()!="game or other input" ||
                    values.GetArrayLength()!=1 || values[0].GetProperty("type").GetString()!="Int")return false;
                int button=values[0].GetProperty("value").GetInt32();
                // FireCallbackInt can synchronously pass through FireCallback.
                if(button is not (1 or -1) || cancel.HasValue &&
                    (button!=cancel || at-cancelAt>TimeSpan.FromMilliseconds(10)))return false;
                if(!cancel.HasValue)cancelAt=at;
                cancel=button;
            }
            else if(kind is not ("Menu changed" or "UI input"))return false;
        }
        return false;
    }
    internal static bool FindCancellation(string directory,VenturePurchase pending,string name,string itemName="",
        bool immediateWarning=false)
    {
        if(!Directory.Exists(directory))return false;
        foreach(var path in Directory.EnumerateFiles(directory,"equinox-test-*-v0.5.1.*-*.zip"))
        {
            string file=Path.GetFileName(path);
            if(file.Length<29 || !DateTimeOffset.TryParseExact(file.Substring(13,16),"yyyyMMdd-HHmmss'Z'",
                CultureInfo.InvariantCulture,DateTimeStyles.AssumeUniversal,out var at) ||
                at.ToUnixTimeSeconds()-pending.At is <0 or >1800)continue;
            try
            {
                using var zip=ZipFile.OpenRead(path);
                if(zip.Entries.Count!=1 || zip.Entries[0].Length is <1 or >33554432 ||
                    !zip.Entries[0].Name.EndsWith(".json",StringComparison.OrdinalIgnoreCase))continue;
                using var stream=zip.Entries[0].Open();
                using var report=JsonDocument.Parse(stream);
                // 860 did not record an item ID. Its immediate warning cannot
                // establish cancellation for a later receipt timeout.
                var root=report.RootElement;
                if(root.GetProperty("pluginVersion").GetString()=="0.5.1.860" && !immediateWarning)continue;
                if(CancelledWarning(root,pending,name) || CancelledPrice(root,pending,name,itemName))return true;
            }
            catch(Exception){ /* Unreadable or incomplete reports provide no proof. */ }
        }
        return false;
    }
    internal static bool NoPurchase(VentureSupplies s,string cid,VenturePurchase p,string owner,long gil,int count,bool cancelled)=>
        cancelled && p.Owner==owner && p.Price>0 && gil==p.Gil && count>=0 && count==p.Before &&
        s.Review.Contains(cid) && s.VendorReviews.Contains(cid) && !s.PendingFits.ContainsKey(cid) &&
        s.PendingPurchases.GetValueOrDefault(cid)==p;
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

    internal static PriorGearPurchase? Find(string directory,string owner,string name,long failed)=>
        Search(directory,owner,name,failed,[]).Purchase;

    // The original report has an accepted vendor prompt. Later exports can retain the
    // same timeout and stock timeline after the prompt ring buffer has rolled over.
    internal static PurchaseSearch Search(string directory,string owner,string name,long failed,SyncEvent[] local)
    {
        string why="Original vendor report unavailable.";
        PriorGearPurchase? fallback=null;
        bool original=false;
        try
        {
            if(Directory.Exists(directory))
            foreach(var path in Directory.EnumerateFiles(directory,"equinox-test-*-v0.5.1.84?-*.zip")
                .OrderBy(p=>Path.GetFileName(p),StringComparer.Ordinal))
            {
                string stem=Path.GetFileNameWithoutExtension(path);
                if(stem.Length<29 || !DateTimeOffset.TryParseExact(stem.Substring(13,16),"yyyyMMdd-HHmmss'Z'",
                    CultureInfo.InvariantCulture,DateTimeStyles.AssumeUniversal,out var created) ||
                    created.ToUnixTimeSeconds()-failed is <0 or >14400)continue;
                try
                {
                    using var zip=ZipFile.OpenRead(path);
                    if(zip.Entries.Count!=1 || zip.Entries[0] is not {} entry || !entry.Name.EndsWith(".json",StringComparison.OrdinalIgnoreCase) ||
                        entry.Length is <1 or >33554432)continue;
                    using var input=entry.Open();
                    using var doc=JsonDocument.Parse(input);
                    var root=doc.RootElement;
                    if(root.GetProperty("pluginVersion").GetString()=="0.5.1.840" && created.ToUnixTimeSeconds()-failed<=600)
                    {
                        var first=root.GetProperty("autoVentures").GetProperty("history")[0];
                        if(first.GetProperty("at").GetInt64()!=failed || first.GetProperty("character").GetString()!=name)continue;
                        original=true;
                        if(Read(root,owner,name,failed) is {} receipt)return new(receipt,"");
                        why="Original report did not confirm the vendor action and inventory change.";
                    }
                    else if(!original && fallback==null)
                        fallback=LaterReport(root,owner,name,failed);
                }
                catch(Exception e){why="Could not read a matching vendor report ("+e.GetType().Name+").";}
            }
        }
        catch(Exception e){why="Vendor report folder unavailable ("+e.GetType().Name+").";}
        if(original)return new(null,why);
        fallback??=HistoricalPurchase(local.Where(x=>x.Kind=="storage.observed" && x.Actor.ContentId==owner &&
            x.Actor.Name==name && x.Storage!=null).Select(x=>(x.At.ToUnixTimeSeconds(),x.Storage!)),failed);
        return new(fallback,fallback==null?why+" No matching storage history.":"");
    }

    private static PriorGearPurchase? LaterReport(JsonElement root,string owner,string name,long failed)
    {
        if(!root.GetProperty("autoVentures").GetProperty("history").EnumerateArray().Any(x=>
            x.GetProperty("character").GetString()==name && x.GetProperty("at").GetInt64()==failed &&
            x.GetProperty("message").GetString()==Timeout))return null;
        var views=root.GetProperty("observedDetails").EnumerateArray().Where(x=>
            x.GetProperty("kind").GetString()=="storage.observed" &&
            x.GetProperty("actor").GetProperty("contentId").GetString()==owner &&
            x.GetProperty("actor").GetProperty("name").GetString()==name)
            .Select(x=>(At:x.GetProperty("at").GetDateTimeOffset().ToUnixTimeSeconds(),Data:x.GetProperty("storage")))
            .Where(x=>x.At>=failed-2200 && x.At<=failed+14400)
            .Select(x=>(x.At,x.Data.Deserialize<StorageDetails>(JsonSerializerOptions.Web)!));
        return HistoricalPurchase(views,failed);
    }

    // The receipt stage times out after 35s. Require just one changed Armoury
    // container during the purchase window, a unique addition and later corroboration.
    internal static PriorGearPurchase? HistoricalPurchase(IEnumerable<(long At,StorageDetails Storage)> observed,long failed)
    {
        var views=observed.Where(x=>x.At>=failed-2200 && x.At<=failed+14400 &&
            x.Storage.Key.StartsWith("bag:",StringComparison.Ordinal)).OrderBy(x=>x.At).ToArray();
        var changes=views.Where(x=>x.At>=failed-36 && x.At<=failed).ToArray();
        if(changes.Length!=1 || changes[0].At>failed-15)return null;
        var stock=changes[0].Storage;
        if(!int.TryParse(stock.Key.AsSpan(4),out int bag) ||
            bag is not (>=3200 and <=3203 or >=3205 and <=3209 or 3300 or 3500))return null;
        var tab=views.Where(x=>x.Storage.Key==stock.Key).ToArray();
        var before=tab.LastOrDefault(x=>x.At<failed-36);
        if(before.Storage==null || !tab.Any(x=>x.At>failed+60))return null;
        var added=stock.Items.Except(before.Storage.Items).ToArray();
        if(added.Length!=1 || Slots(stock) is not {} slots)return null;
        var matches=slots.Where(x=>x.Value.Item==added[0]).ToArray();
        if(matches.Length!=1 || !StableAddition(tab,added[0],matches[0].Key,failed-36,failed-15) ||
            views.Any(x=>x.Storage.Key!=stock.Key && x.Storage.Items.Contains(added[0])))return null;
        return new(added[0],"",failed,bag,matches[0].Key,true);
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
            int slot=stack.TryGetProperty("positions",out var positions) && positions.GetArrayLength()==1?
                positions[0].GetProperty("slot").GetInt32()-1:-1;
            receipt=new(item,question,failed,bag,slot);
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
    // Only reconstruction from logs has a time limit. An observed reward keeps
    // its original identity across saves, even after the logs have rolled over.
    internal const long RecoverySeconds=24*60*60;
    internal static bool Matches(SupplyStamp stamp,uint id,int bag,int slot,long now)=>
        !stamp.Retired && stamp.At>0 && stamp.At<=now && id!=0 && stamp.Item==id &&
        stamp.Bag==bag && stamp.Slot==slot;

    internal static bool Retire(List<SupplyStamp> receipts,SupplyPiece piece)
    {
        if(!piece.Verified)return false;
        int index=receipts.IndexOf(piece.Receipt!);
        if(index<0)return false;
        receipts[index]=receipts[index] with{Retired=true,Ended="Processed"};
        return true;
    }


    // Older receipts did not include the retainer name. This lookup supplies a
    // display label only and can never grant or extend a receipt.
    internal static string RewardRetainer(SupplyStamp stamp,string character,IEnumerable<VentureLog> history)
    {
        if(!string.IsNullOrWhiteSpace(stamp.Retainer))return stamp.Retainer;
        string found="";
        foreach(var log in history)
        {
            if(log.Character!=character || log.Item!=stamp.Item || log.Quantity!=1 ||
                log.At<stamp.At-1 || log.At>stamp.At+1)continue;
            int split=log.Message.IndexOf(" · 1 × ",StringComparison.Ordinal);
            if(split<=0)continue;
            if(found!="" && found!=log.Message[..split])return "";
            found=log.Message[..split];
        }
        return found;
    }

    // Storage reports count slots from one. The live inventory counts from zero.
    private readonly record struct ObservedSlot(uint Item,int Quantity,bool Hq,bool? Bound,bool? Tradable);
    private static Dictionary<int,ObservedSlot>? Slots(StorageDetails storage)
    {
        if(storage.Stacks==null)return null;
        bool bag=storage.Key is "bag:0" or "bag:1" or "bag:2" or "bag:3";
        var slots=new Dictionary<int,ObservedSlot>();
        foreach(var stack in storage.Stacks)
        {
            if(stack.ItemId==0 || stack.Positions is not {Length:>0} positions)return null;
            long total=0;
            foreach(var p in positions)
            {
                if(p.Quantity<=0 || !bag && p.Quantity!=1 || p.Slot<1 || p.Slot>(bag?35:100) ||
                    !slots.TryAdd(p.Slot-1,new(stack.ItemId,p.Quantity,stack.Hq,p.Bound,p.Tradable)))return null;
                total+=p.Quantity;
            }
            if(total!=stack.Quantity)return null;
        }
        return storage.Items.ToHashSet().SetEquals(slots.Values.Select(x=>x.Item))?slots:null;
    }

    // A return log alone cannot authorize delivery. Prove a unique addition to an empty
    // slot and require every later observation of that slot to agree with live stock.
    internal static bool StableAddition(IEnumerable<(long At,StorageDetails Storage)> views,
        uint item,int slot,long earliest,long latest)
    {
        if(item==0 || slot<0 || latest<earliest)return false;
        var ordered=views.OrderBy(x=>x.At).ToArray();
        int index=Array.FindIndex(ordered,x=>x.At>=earliest && x.Storage.Items.Contains(item));
        if(index<=0 || ordered[index].At>latest)return false;
        var prior=ordered[index-1];
        if(prior.At>=ordered[index].At || earliest-prior.At>2100 || Slots(prior.Storage) is not {} before ||
            before.ContainsKey(slot) || before.Values.Any(p=>p.Item==item))return false;
        for(int i=index;i<ordered.Length;i++)
        {
            var storage=ordered[i].Storage;
            if(storage.Key!=prior.Storage.Key || storage.Stacks==null)return false;
            var matches=storage.Stacks.Where(s=>s.ItemId==item).ToArray();
            if(matches.Length!=1 || matches[0] is not {Quantity:1,Hq:false,Bound:false,Positions:[var position]} ||
                position.Slot!=slot+1 || position.Quantity!=1 || position.Bound!=false)return false;
            if(Slots(storage) is not {} after)return false;
            if(i==index && (after.Count!=before.Count+1 ||
                before.Any(kv=>after.GetValueOrDefault(kv.Key)!=kv.Value)))return false;
        }
        return true;
    }

    internal static SupplyStamp[] RecoverRewards(string owner,string name,VentureRetainer[] rows,
        VentureLog[] history,SyncEvent[] observations,Dictionary<(int Bag,int Slot),uint> live,
        long through,long now,string quickName,long? bagThrough=null)
    {
        if(string.IsNullOrEmpty(owner) || string.IsNullOrEmpty(name))return [];
        long earliest=Math.Min(through,bagThrough??through);
        var returns=history.Where(x=>x.Character==name && x.Quantity==1 && x.Item>0 &&
            x.At>earliest && x.At>=now-RecoverySeconds && x.At<=now-15).GroupBy(x=>x.Item).ToArray();
        var result=new List<SupplyStamp>();
        if(returns.Length==0)return [];
        var snapshots=observations.Where(e=>e.Kind=="storage.observed" && e.Actor.ContentId==owner &&
            e.Actor.Name==name && e.Storage!=null && e.At.ToUnixTimeSeconds()>=now-RecoverySeconds-2100 &&
            e.At.ToUnixTimeSeconds()<=now).ToLookup(e=>e.Storage!.Key);
        foreach(var group in returns)
        {
            if(group.Count()!=1)continue;
            var reward=group.First();
            var retainer=rows.Where(r=>r.Name.Length>0 &&
                reward.Message.StartsWith(r.Name+" · 1 × ",StringComparison.Ordinal)).ToArray();
            if(retainer.Length!=1)continue;
            var matches=live.Where(kv=>kv.Value==reward.Item).ToArray();
            if(matches.Length!=1)continue;
            var (bag,slot)=matches[0].Key;
            bool inventory=bag is >=0 and <=3;
            if(!inventory && bag is not (>=3200 and <=3203 or >=3205 and <=3209 or 3300 or 3500))continue;
            if(reward.At<=(inventory?(bagThrough??through):through))continue;
            var key="bag:"+bag;
            var views=snapshots[key].Select(x=>(At:x.At.ToUnixTimeSeconds(),Storage:x.Storage!));
            // A bag update may precede the recorded acknowledgement by a few seconds.
            if(!StableAddition(views,reward.Item,slot,reward.At-(inventory?5:2),reward.At+12))continue;
            // Any evidence of a competing or moved copy in bags, equipment or another
            // Armoury tab during this interval disqualifies the inferred receipt.
            if(snapshots.Any(g=>g.Key!=key && g.Key.StartsWith("bag:",StringComparison.Ordinal) &&
                g.Any(e=>e.At.ToUnixTimeSeconds()>=reward.At-2100 && e.Storage!.Items.Contains(reward.Item))))continue;
            var sent=history.Where(x=>x.Character==name && x.At<reward.At &&
                x.Message.StartsWith(retainer[0].Name+" · sent for ",StringComparison.Ordinal)).MaxBy(x=>x.At);
            bool quick=quickName.Length>0 && sent!=null &&
                sent.Message.StartsWith(retainer[0].Name+" · sent for "+quickName+" · ",StringComparison.Ordinal);
            result.Add(new(reward.Item,bag,slot,reward.At,quick,retainer[0].Name));
        }
        return result.ToArray();
    }

    internal static bool EligibleSource(SupplySettings cfg,int bag,bool stamped)=>
        bag is >=0 and <=3 ? stamped || cfg.BagGear : bag>=3200 && bag<=3500 && (stamped?cfg.ArmouryRewards:cfg.ManualArmoury);

    // The officer can hide the entire list behind the confirmation. The row and
    // filter were verified at selection. Recheck the approved drop against live
    // inventory, gear sets and exclusions without needing that row's renderer.
    internal static string? DeliveryBlock(SupplyPiece selected,bool filterVerified,SupplyPiece[]? approved,
        bool automatic,IReadOnlyList<SupplyPiece> current,int before,int balance,int cap)
    {
        if(selected.RelicProtected)return "Relics and purple gear are protected";
        if(!filterVerified || selected.Index<0 || selected.Seals is <=0 or >10000 ||
            approved?.Any(p=>p.Approves(selected))!=true || automatic && !selected.Automatic)
            return "No approved Expert Delivery selection";
        if(balance!=before || balance<0 || balance+VentureRewardPolicy.SealRoom(selected.Seals)>cap)
            return "Company Seal balance or available space changed";
        var matches=current.Where(p=>p.Id==selected.Id).ToArray();
        if(!matches.Any(p=>selected.Approves(p) && VentureRewardPolicy.SameCopies(selected,p)) ||
           !ApprovedCopies(matches,approved))
            return "Gear, venture receipt or protection changed";
        return null;
    }

    private static bool ApprovedCopies(SupplyPiece[] copies,SupplyPiece[]? approved)
    {
        if(copies.Length==1)return copies[0].VerifiedLocations==null;
        if(copies.Length==0 || approved==null)return false;
        var slots=copies.Select(p=>(p.Bag,p.Slot)).ToHashSet();
        return slots.Count==copies.Length && copies.All(p=>p.Automatic && p.Id==copies[0].Id &&
            p.VerifiedLocations is {} known && known.Length==slots.Count && slots.SetEquals(known) &&
            approved.Any(a=>a.Approves(p))) &&
            copies.Select(p=>p.Receipt!).Distinct(SameReward).Count()==copies.Length;
    }

    // Native entries identify slots, but the officer renders identical names.
    // For a group, all slots must have an equal, checked offer and approval.
    internal static bool OfficerCopies(SupplyPiece[] offers,IReadOnlyList<SupplyPiece> preview,SupplyPiece[]? approved)
    {
        if(offers.Length==0)return false;
        var first=offers[0];
        var copies=preview.Where(p=>p.Id==first.Id).ToArray();
        return offers.Length==copies.Length && ApprovedCopies(copies,approved) &&
            offers.All(p=>p.Seals==first.Seals && p.Index>=0 && p.Seals is >0 and <=10000) &&
            copies.All(c=>offers.Any(o=>o.Approves(c) && VentureRewardPolicy.SameCopies(o,c)));
    }

    // The officer may take either of two indistinguishable approved pieces.
    // Accept exactly one emptied slot and no other inventory change.
    internal static SupplyPiece? DeliveredCopy(SupplyPiece sent,SupplyPiece[] group,
        Dictionary<(int Bag,int Slot),uint>? before,Dictionary<(int Bag,int Slot),uint>? after,
        int seals,int balance,bool dialogOpen)
    {
        if(sent.VerifiedLocations==null)
            return DeliveryReceived(sent,seals,balance,dialogOpen,after)?sent:null;
        if(dialogOpen || balance<=seals || before==null || after==null || before.Count!=after.Count ||
            !ApprovedCopies(group,group) || !group.Any(p=>VentureRewardPolicy.SameCopies(sent,p)) ||
            group.Any(p=>before.GetValueOrDefault((p.Bag,p.Slot))!=p.Id))return null;
        foreach(var p in group)
            if(VentureRewardPolicy.SelectedGone(p,after) && before.All(kv=>after.TryGetValue(kv.Key,out var value) &&
               value==(kv.Key==(p.Bag,p.Slot)?0u:kv.Value)))return p;
        return null;
    }

    // The game lays a long name out on multiple lines in a single text node.
    // Accept only line wrapping at word boundaries. Never join separate nodes,
    // match substrings, or ignore punctuation, casing or ordinary interior spaces.
    internal static bool DeliveryName(string expected,IEnumerable<string> visible,string? dialogName=null)
    {
        if(string.IsNullOrWhiteSpace(expected))return false;
        // Some localized item rows have trailing spaces (Vanguard Rapier, 42389).
        // Trim the sheet name just like the officer row and confirmation dialog.
        expected=expected.Trim();
        if(dialogName!=null && dialogName.Trim()!=expected)return false;
        foreach(var node in visible){
            if(string.IsNullOrWhiteSpace(node))continue;
            var text=node.Trim();
            if(text==expected)return true;
            if(!text.Contains('\r') && !text.Contains('\n'))continue;
            var lines=text.ReplaceLineEndings("\n").Split('\n',StringSplitOptions.TrimEntries);
            if(lines.All(line=>line.Length>0) && string.Join(" ",lines)==expected)return true;
        }
        return false;
    }

    internal static bool DeliveryReceived(SupplyPiece sent,int before,int balance,bool dialogOpen,
        Dictionary<(int Bag,int Slot),uint>? live)=>
        !dialogOpen && balance>before && live!=null && live.ContainsKey((sent.Bag,sent.Slot)) &&
        !live.ContainsValue(sent.Id);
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
