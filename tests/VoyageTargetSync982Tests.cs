using System.Runtime.CompilerServices;
using System.Text.Json;
using Config=EquinoxCompanion.Configuration;
using S=EquinoxCompanion.VoyageTargetSync;

internal static class VoyageTargetSync982Tests
{
    private const string Name="unlock houses !",Plan="plan/"+Name,Meta="order/@loot/74,75,80/"+Name;
    private const string Ship="12345/Rapid Fire Turtle",Scope="paired",Key=Scope+"/"+Name;

    // Same insert-if-absent and update-if-unchanged semantics as Journal's
    // voyage-settings endpoint. The response contains all rows, ordered by ID.
    private static Dictionary<string,string> Exchange(S.Batch batch,Dictionary<string,string> db)
    {
        if(batch.Changes.Length>200 || JsonSerializer.SerializeToUtf8Bytes(batch.Changes,JsonSerializerOptions.Web).Length>131072)
            throw new InvalidOperationException("Voyage settings exceed the Journal request budget");
        foreach(var change in batch.Changes)
            if(db.GetValueOrDefault(change.Id)==change.Previous)db[change.Id]=change.Value;
        return db.OrderBy(p=>p.Key,StringComparer.Ordinal).ToDictionary(p=>p.Key,p=>p.Value);
    }

    [ModuleInitializer]
    internal static void Run()
    {
        int checks=0;
        void Check(bool ok,string why){
            if(!ok)throw new InvalidOperationException("Voyage loot sync · "+why);
            checks++;
        }
        Config Client()=>new(){VoyageSyncScope=Scope};
        Dictionary<uint,uint> Clay()=>new(){[29590]=74,[37083]=80};
        Dictionary<uint,uint> Targets(Config c)=>c.VoyagePlanLootTargets.GetValueOrDefault(Key)??[];
        bool Both(Config c)=>Targets(c).Count==2 && Targets(c).GetValueOrDefault(29590u)==74 &&
            Targets(c).GetValueOrDefault(37083u)==80;
        var db=new Dictionary<string,string>();
        S.Result Sync(Config c){
            var sent=S.Begin(c);
            return S.Apply(c,sent,Exchange(sent,db));
        }

        var sir=Client();
        sir.VoyagePlans[Name]=[74,75,80];
        sir.VoyageOrders[Ship]="Plan · "+Name;
        sir.VoyagePlanLootTargets[Key]=Clay();
        var initial=S.Begin(sir);
        var response=Exchange(initial,db);
        Check(db[Plan]=="74,75,80" && db["order/"+Ship]=="Plan · "+Name && db[Meta]=="Preset · Loot1 C99857DD3873224B 1,0,8",
            "route and vessel stay readable by earlier releases");
        S.Apply(sir,initial,response);
        var goddess=Client();
        Check(Sync(goddess).Changed && goddess.VoyagePlans[Name] is [74,75,80] &&
            goddess.VoyageOrders[Ship]=="Plan · "+Name && goddess.VoyageOrders.Count==1 && Both(goddess),
            "new client receives the selected sectors, assignment and both clay targets");
        Check(S.Begin(goddess).Changes.Length==0 && S.Begin(sir).Changes.Length==0,"no sync echo");
        goddess.VoyagePlanLootTargets[Key]=new(){[37083]=80,[29590]=74};
        Check(S.Begin(goddess).Changes.Length==0,"dictionary order does not change target identity");
        Targets(goddess)[29590]=75;
        var edit=S.Begin(goddess);
        Check(edit.Changes.Length==1 && edit.Changes[0].Id==Meta && edit.Changes[0].Previous==db[Meta],
            "moving the Pelagic Clay target to B only updates the loot row");
        S.Apply(goddess,edit,Exchange(edit,db));
        Check(Sync(sir).Changed && Targets(sir)[29590]==75 && Targets(sir)[37083]==80,"reverse sync");
        Targets(sir).Clear();
        Sync(sir);Sync(goddess);
        Check(db[Meta]=="Off" && Targets(goddess).Count==0 && S.Begin(goddess).Changes.Length==0,
            "explicitly clearing the last target propagates and stays cleared");

        var publishing=Client();
        publishing.VoyagePlans[Name]=[74,75,80];
        publishing.VoyagePlanLootTargets[Key]=Clay();
        var outgoing=S.Begin(publishing);
        var firstReply=Exchange(outgoing,new());
        Targets(publishing).Clear();
        S.Apply(publishing,outgoing,firstReply);
        Check(Targets(publishing).Count==0 && S.Begin(publishing).Changes.Any(x=>
            x.Id==Meta && x.Previous==firstReply[Meta] && x.Value=="Off"),
            "clearing during the first upload queues the clear against the accepted row");

        // A legacy client can have empty local targets before the originating
        // client upgrades. It must not claim the remote row with an empty edit.
        db.Remove(Meta);
        var empty=Client();
        empty.VoyagePlans[Name]=[74,75,80];
        empty.VoyagePlanLootTargets[Key]=[];
        empty.VoyageSyncBase=new(db);
        Sync(empty);
        Check(!db.ContainsKey(Meta),"no empty marker on initial migration");
        var old=Client();
        old.VoyagePlans[Name]=[74,75,80];
        old.VoyagePlanLootTargets[Key]=Clay();
        old.VoyageSyncBase=new(db);
        Sync(old);Sync(empty);
        Check(Both(empty),"already saved targets migrate without reopening or saving the plan");
        var upgrade=Client();
        upgrade.VoyagePlans[Name]=[74,75,80];
        upgrade.VoyagePlanLootTargets[Key]=[];
        upgrade.VoyageOrders[Meta[6..]]=db[Meta];
        upgrade.VoyageSyncBase=new(db);
        S.Scope(upgrade,Scope);
        Sync(upgrade);
        Check(!upgrade.VoyageOrders.ContainsKey(Meta[6..]) && Both(upgrade) && db[Meta]!="Off",
            "metadata parked as an ordinary order by an older client survives an upgrade");
        var changedRoute=Client();
        changedRoute.VoyagePlans[Name]=[74,75,80];
        changedRoute.VoyagePlanLootTargets[Key]=new(){[29590]=74,[37083]=93};
        S.Scope(changedRoute,Scope);
        Check(Targets(changedRoute).Count==1 && Targets(changedRoute)[29590]==74 &&
            S.Begin(changedRoute).Changes.Any(x=>x.Id==Meta),"discard an old T target after switching to G");

        var pending=S.Begin(old);
        var delayed=Exchange(pending,db);
        Targets(old).Remove(37083);
        S.Apply(old,pending,delayed);
        Check(Targets(old).Count==1 && S.Begin(old).Changes.Any(x=>x.Id==Meta),
            "an edit during a pending poll is still queued");
        Targets(empty)[29590]=75;
        Sync(empty);
        Check(Sync(old).Conflict && Targets(old)[29590]==75 && Targets(old)[37083]==80 &&
            S.Begin(old).Changes.Length==0,"a competing write accepts the Journal winner without echo");

        // Simulate a legacy writer changing only the route. Never apply an
        // unrelated record even if it has the same plan name.
        db[Plan]="74,75,93";
        Sync(empty);
        Check(empty.VoyagePlans[Name] is [74,75,93] && Targets(empty).Count==0,
            "a different set of stops cannot inherit stale targets");
        db[Plan]="75,80,74";
        Sync(empty);
        Check(Targets(empty)[29590]==75 && Targets(empty)[37083]==80,
            "stop IDs, not route positions, associate each target with its sector");

        var unpaired=new Config();
        unpaired.VoyagePlans[Name]=[74,75,80];
        unpaired.VoyagePlanLootTargets["/"+Name]=Clay();
        S.Scope(unpaired,Scope);
        Check(Both(unpaired),"first pairing carries forward unpaired loot choices");
        var stale=S.Begin(unpaired);
        S.Scope(unpaired,"other");
        Check(!S.Apply(unpaired,stale,new(db)).Changed && unpaired.VoyagePlans.Count==0 &&
            unpaired.VoyageOrders.Count==0 && unpaired.VoyageSyncBase.Count==0,
            "a late reply cannot import orders or routes from the last pairing");
        unpaired.VoyagePlans[Name]=[74,75,80];
        Check(!S.Begin(unpaired).Changes.Any(x=>x.Id==Meta),"no cross-pair leak for a same-name plan");
        unpaired.VoyagePlanLootTargets["other/"+Name]=new(){[29590]=75};
        S.Scope(unpaired,Scope);
        Check(Both(unpaired) && unpaired.VoyagePlans[Name] is [74,75,80],"restore the original pairing");

        var bad=Client();
        var corrupt=new Dictionary<string,string>(db){[Meta]="Preset · Loot1 malformed"};
        bool rejected=false;
        try{S.Apply(bad,S.Begin(bad),corrupt);}
        catch(InvalidDataException){rejected=true;}
        Check(rejected && bad.VoyageSyncBase.Count==0 && bad.VoyageOrders.Count==0 &&
            bad.VoyagePlans.Count==0 && bad.VoyagePlanLootTargets.Count==0,"malformed target rejected before any changes");

        db.Clear();
        var many=Client();
        for(int i=0;i<199;i++)many.VoyagePlans[$"Route {i:D3}"]=[74];
        many.VoyagePlans[Name]=[74,75,80];
        many.VoyagePlanLootTargets[Key]=Clay();
        var batch=S.Begin(many);
        Check(batch.More && batch.Changes.Length is >0 and <=200 &&
            batch.Changes.Any(x=>x.Id==Plan)==batch.Changes.Any(x=>x.Id==Meta),
            "the 200-edit boundary cannot split route and targets");
        S.Apply(many,batch,Exchange(batch,db));
        Sync(many);
        Check(db.Count==201 && db.ContainsKey(Meta) && S.Begin(many).Changes.Length==0,
            "deferred targets arrive with the next batch");

        db.Clear();
        var full=Client();
        const string longName="Goddess / 五 · abcdefghijklmnopqrstuvwxyzABCDEFGHIJKLMNOPQRST";
        full.VoyagePlans[longName]=[10,13,15,19,25];
        // All 16 drops at sector 10, plus high-index items on the other four stops.
        uint[] all=[5069,5187,5188,5189,5192,9360,12544,12545,22500,22501,22502,22503,22504,22505,22506,22507];
        var picks=all.ToDictionary(id=>id,_=>10u);
        picks[12928]=13;picks[23222]=15;picks[23337]=19;picks[25008]=25;
        full.VoyagePlanLootTargets[Scope+"/"+longName]=picks;
        Sync(full);
        var other=Client();
        Sync(other);
        var copy=other.VoyagePlanLootTargets[Scope+"/"+longName];
        Check(copy.Count==picks.Count && picks.All(p=>copy.GetValueOrDefault(p.Key)==p.Value) &&
            db.Values.All(v=>v.Length<=100),"all sixteen item positions, five sectors and a long Unicode plan name");
        Console.WriteLine($"PASS 982 · {checks} paired voyage loot sync checks");
    }
}
