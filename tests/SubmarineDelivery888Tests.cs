using EquinoxCompanion;
using System.Runtime.CompilerServices;
using System.Text.Json;
using K=EquinoxCompanion.SubmarineKits;
using D=EquinoxCompanion.SubmarineDelivery;

internal static class SubmarineDelivery888Tests
{
    private static void Check(bool ok,string why){if(!ok)throw new Exception("Kit delivery · "+why);}
    private static void Refuses(Action action)
    {
        try{action();}catch(InvalidOperationException){return;}
        throw new Exception("Invalid submarine delivery accepted");
    }
    private static int Qty(DeliveryItem[] rows,uint item)=>rows.SingleOrDefault(r=>r.ItemId==item)?.Quantity??0;
    private static SharedCharacter Character(string id,string account="alt")=>
        new(id,"Matching Name","World"+id,"DC","Region",account,[],AccountId:account,FcMember:true,FcId:"fc"+id,
            GameAccountKey:account,ContentId:id);
    private static K.Company Company(string id,Dictionary<uint,int>? bag,int slots=2)=>
        new("fc"+id,"Company"+id,1,slots,[new("Old",true,true)],[new(id,"Character"+id,true,false,bag)]);

    [ModuleInitializer] internal static void Run()
    {
        var roster=new SharedRoster(1,default,[new("p","Person",
            [Character("100","main"),Character("101","main"),Character("102","other"),
                ..Enumerable.Range(1,13).Select(n=>Character(n.ToString()))])]);
        var people=D.Contacts(roster);
        D.Contact Who(string id)=>people.Single(c=>c.Id==id);
        var carrier=Who("100");
        var fcs=Enumerable.Range(1,13).Select(n=>Company(n.ToString(),n<=4?
            new(){[K.Hull]=1,[K.Stern]=1,[K.Bow]=1,[K.Unkiu]=1,[K.Credit]=3}:new())).ToArray();
        var slots=K.Plan([..fcs,fcs[0]],true);
        var rows=D.Targets(slots,people,[]);
        var recipients=rows.Where(x=>x.NeedsVisit).ToArray();
        var stops=D.Plan(carrier,recipients,null,rows,true,(_,_)=>0);
        Check(rows.Length==13 && stops.Length==9 && stops.All(s=>s.CheckEstate && int.Parse(s.Recipient)>4 &&
            s.Items.Length==5 && Qty(s.Items,K.Credit)==3 && Qty(s.Items,K.Unkiu)==1 && Qty(s.Items,K.Shark)==0),
            "Skip four supplied FCs, preserve the other nine exact character IDs and their SSSU sets.");
        var totals=D.Sum(stops.SelectMany(s=>s.Items));
        Check(Qty(totals,K.Credit)==27 && totals.Where(i=>i.ItemId!=K.Credit).Sum(i=>i.Quantity)==36,
            "Nine kits and 27 credits.");
        using var json=JsonSerializer.SerializeToDocument(new{source=carrier.Id,stops,topUp=true},JsonSerializerOptions.Web);
        var first=json.RootElement.GetProperty("stops")[0];
        Check(first.GetProperty("checkEstate").GetBoolean() && first.GetProperty("recipient").GetString()=="5" &&
            first.GetProperty("items")[0].GetProperty("itemId").GetUInt32()==K.Bow,"Supply round schema.");

        Dictionary<uint,int> partialBag=new(){[K.Hull]=1,[K.Bow]=1,[K.Shark]=1,[K.Credit]=2};
        var changed=K.Plan([Company("5",partialBag),Company("6",null),Company("7",new(){
            [K.Hull]=1,[K.Bow]=1,[K.Stern]=1,[K.Unkiu]=1,[K.Credit]=1})],true);
        var partial=D.Targets(changed,people,[]);
        int? Held(string id,TradeItemKey key)=>changed.Single(c=>c.Holder!.Owner==id).Holder!.Counts?.GetValueOrDefault(key.Item);
        var visits=D.Plan(carrier,partial,null,partial,false,Held);
        Check(visits.Length==3 && !visits[0].CheckEstate && Qty(visits[0].Items,K.Credit)==3 &&
            Qty(visits[0].Items,K.Shark)==1 && Qty(visits[0].Items,K.Unkiu)==0 &&
            partial[0].Missing.Length==2 && Qty(partial[0].Missing,K.Stern)==1 && Qty(partial[0].Missing,K.Credit)==1,
            "Use held Shark, show one missing credit, send the full target to Journal for subtraction.");
        Check(!partial[1].Verified && partial[2].Missing.Length==1 && Qty(partial[2].Missing,K.Credit)==2,
            "Unverified and credits-only operators remain eligible.");
        var available=new Dictionary<TradeItemKey,int>{[new(K.Credit,false)]=3,[new(K.Stern,false)]=1};
        Check(D.Shortages(visits,Held,available,[]).Length==0 &&
            Qty(D.Shortages(visits,Held,available,[new(K.Credit,false,1)]),K.Credit)==1,
            "Respect carrier reserves. Use known shortages for preflight and live checks for unknown bags.");
        partialBag[K.Stern]=1;partialBag[K.Credit]=3;
        var nowStocked=D.Plan(carrier,partial,null,partial,false,Held);
        Check(nowStocked.Length==2 && nowStocked.All(v=>v.Recipient!="5") && !D.Matches(visits,nowStocked),
            "Freshly stocked character dropped before creating a delivery.");

        var multi=K.Plan([Company("8",new(){[K.Hull]=1,[K.Stern]=1,[K.Bow]=1,[K.Unkiu]=1,[K.Credit]=4},3)],true);
        var combined=D.Targets(multi,people,[]).Single();
        Check(combined.Slots.SequenceEqual(new[]{3}) && Qty(combined.Goal,K.Credit)==8 && Qty(combined.Missing,K.Credit)==4 &&
            Qty(combined.Goal,K.Hull)==2 && Qty(combined.Missing,K.Hull)==1 && Qty(combined.Missing,K.Shark)==1 &&
            Qty(combined.Missing,K.Unkiu)==0,"One stop with cumulative slot targets. A supplied slot keeps its parts.");
        Check(!D.Targets(multi,people,[("fc8",3)]).Single().NeedsVisit,"Respect the workshop exclusions.");
        var own=D.Targets(K.Plan([Company("101",new(){[K.Credit]=1})],false),people,[]);
        Refuses(()=>D.Plan(carrier,own,null,own,true,(_,_)=>0));
        Refuses(()=>D.Plan(carrier,own,Who("101"),own,true,(_,_)=>0));
        Refuses(()=>D.Plan(carrier,[own[0],partial[1]],null,own,true,(_,_)=>0));
        Refuses(()=>D.Plan(carrier,[partial[1],partial[1]],null,partial,true,(_,_)=>0));
        Refuses(()=>D.Plan(carrier,[own[0] with{Receiver=carrier}],null,own,true,(_,_)=>0));
        var relay=D.Plan(carrier,own,Who("102"),own,true,(_,_)=>0).Single();
        Check(relay.Recipient=="102" && Qty(relay.Items,K.Credit)==2 && Qty(relay.Items,K.Shark)==1 &&
            Qty(relay.Items,K.Unkiu)==0,"Second carrier takes only the combined shortfall.");
        Check(D.Plan(Who("102"),own,null,own,true,(_,_)=>0).Single().Recipient=="101",
            "The second carrier can deliver directly on the original account.");
        var inactive=D.Targets(K.Plan([Company("404",new())],true),people,[]).Single();
        Check(!inactive.Available,"Unpaired FC members cannot be targeted.");
        Console.WriteLine("888 delivery passed · 9 kits, partial bags, live top-ups, credits only, reserves, same-account relay.");
    }
}
