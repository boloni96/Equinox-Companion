namespace EquinoxCompanion;

// Preserve the item ID and quality alongside each amount for the UI. Unknown
// stock must remain an upper bound, even when another item is fully stocked.
internal sealed record DeliveryDisplayLine(string Heading,(DeliveryItem Item,string Text)[] Entries)
{
    internal static DeliveryDisplayLine Create(string heading,DeliveryItem[] items,Func<DeliveryItem,string> name,
        Func<DeliveryItem,int?>? count=null,bool live=false)
    {
        var entries=new List<(DeliveryItem,string)>(items.Length);
        foreach(var item in items){
            int? need=count==null?item.Quantity:DeliverySupplyTotal.Missing(item.Quantity,count(item));
            if(count!=null&&need==0)continue;
            var amount=need.HasValue?$"{need.Value:N0}":$"? (up to {item.Quantity:N0})";
            entries.Add((item,$"{amount} × {name(item)}"));
        }
        if(count!=null){
            if(heading.Length>0)heading+=" · ";
            heading+=(live?"Live":"Saved")+(entries.Count==0?" · stocked":" · need");
        }
        return new(heading,entries.ToArray());
    }
}
