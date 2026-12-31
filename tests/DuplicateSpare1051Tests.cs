using System.Runtime.CompilerServices;
using EquinoxCompanion;
using A=EquinoxCompanion.SubmarineJobOptimizer;
using B=EquinoxCompanion.SubmarineBuildSearch;
using S=EquinoxCompanion.SubmarineJobSpares;
using V=EquinoxCompanion.SubmarinePartVisits;

internal static class DuplicateSpare1051Tests
{
    [ModuleInitializer] internal static void Run()
    {
        int checks=0;
        void Check(bool ok,string name)
        {
            if(!ok)throw new InvalidOperationException("Duplicate spare · "+name);
            checks++;
        }
        static int[] Sterns(int count)
        {
            var result=new int[41];
            result[4]=count;
            return result;
        }
        var parts=new B.Part[41];
        for(ushort id=1;id<=40;id++)parts[id]=new(id,1,5,10,10,10,10,10,1);
        var boat=new A.Vessel(1,new(90,80,100,100,100,100,100),[39,32,21,26]);
        var bags=S.Inventory(Sterns(0),Sterns(0),0,true);
        A.Stock Survey(int count,A.Stock items)=>V.Available(new(1,Sterns(count),DateTimeOffset.UtcNow),items,1,true,0);
        var stock=Survey(2,bags);
        var request=new A.Request(new(parts,[],[]),boat,boat,stock,true,false){Home=2};
        var before=new A.Score(boat.Parts,"",1,3600);
        var after=before with{Parts=[39,4,21,26]};
        var change=new A.Change(before,before,after,after,[new(1,1,32,4)],[4],false);
        Check(S.Protect(request,change) is {Replacements:null},"one installed, one kept in FC chest");
        Check(S.Protect(request with{Items=Survey(1,bags)},change)==null,"never use last Shark on a modified stern");
        Check(S.Protect(request with{Items=Survey(2,bags with{Owed=Sterns(1)})},change)==null,"pending order");
        Check(S.Protect(request with{Items=stock with{HeldForGil=Sterns(1)}},change)==null,"gil commitment");
        var both=request with{Gil=boat with{Slot=0},GilPriority=1};
        Check(S.Protect(both,change)==null && S.Protect(both with{Items=Survey(3,bags)},change)!=null,
            "other copy needed by an at-sea farmer");
        var swap=change with{Moves=[new(1,1,8,4)]};
        Check(S.Protect(request with{Items=Survey(1,bags)},swap)?.Replacements?[4]==8,
            "compatible removed normal stern can still cover the last spare");
        Check(SubmarineMilestones.Apply(stock,change,change.Moves,out var next,out var taken) &&
            next.Chest[4]==1 && next.Bags[4]==0 && taken.SequenceEqual(new ushort[]{4}) &&
            S.Protect(request with{Items=next},change)==null,"forecast debits one and protects the last copy");
        var plan=new VoyageExchange(42,1,-1,1,0,"Trust","",boat.Parts,[],change.Moves,new(){{4,1},{32,0}},true);
        var picked=S.Inventory(Sterns(1),Sterns(0),S.Flag(4),true);
        Check(!S.CanStart(picked with{Chest=Sterns(2)},plan),"a saved survey cannot authorize the fit");
        ChestStack remaining=new(20000,3,21795,1,false,1);
        var ids=new Dictionary<uint,ushort>{{21795,4}};
        var receipt=S.Remaining([remaining,remaining],ids,picked,_=>true);
        var live=picked with{ConfirmedSpareStock=receipt};
        Check(receipt[4]==1 && S.CanStart(live,plan) && S.Protect(request with{Items=live},change)!=null,
            "one retained, distinct physical slot after pickup");
        Check(!S.CanStart(live with{Bags=Sterns(0)},plan) &&
              !S.CanStart(live with{ConfirmedSpareStock=S.Remaining([],ids,picked,_=>true)},plan),
            "need both the received part and the remaining spare");
        Check(S.Remaining([remaining],ids,picked,_=>false)[4]==0 &&
              S.Remaining([remaining],ids,picked with{Owed=Sterns(1)},_=>true)[4]==0,
            "invalid tab or new commitment invalidates spare proof");
        Check(!picked.SameBags(live) && Survey(0,live).ConfirmedSpareStock==null,
            "receipt changes invalidate searches and cannot combine with saved counts");
        Console.WriteLine($"PASS 1051 · {checks} duplicate swap spare checks");
    }
}
