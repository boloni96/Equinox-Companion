using System.Numerics;
using B=EquinoxCompanion.SubmarineBuildSearch;
using P=EquinoxCompanion.SubmarineProgression;
using X=EquinoxCompanion.SubmarineExchange;

namespace EquinoxCompanion;

// All inputs belong to one snapshot. Never read Lumina, inventory or the UI on the worker.
internal static partial class SubmarineJobOptimizer
{
    internal sealed record Site(uint Id,uint Map,Vector3 Position,int Distance,int Minutes,int Rank,long XP,int Goal=0);
    internal sealed record Route(P.Benchmark Pay,uint[] Points,int[] Limits);
    internal sealed record Chart(B.Part[] Parts,Site[] Sites,Route[] Routes);
    internal sealed record Vessel(int Slot,B.Level Rank,ushort[] Parts,bool Fixed=false);
    internal sealed record Stock(int[] Bags,int[] Chest,int Room,bool Loose)
    {
        // A loan can break a swap cycle, but it never expands the set of
        // permanent builds. Loose governs permanent fitting independently.
        internal int[]? Spares {get;init;}
        internal uint LocalSpares {get;init;}
        internal int[]? Owed {get;init;}
        // The active workshop queue protects its completed parts. A verified
        // local allocation can use its own share before other FCs' receipts.
        internal int[]? LocalDue {get;init;}
        internal int[]? HardDue {get;init;}
        internal int AvailableChest(int id,int count)
        {
            int free=Math.Max(0,count-(Owed?[id]??0));
            int local=Math.Min(LocalDue?[id]??0,Math.Max(0,count-(HardDue?[id]??0)));
            return Math.Max(free,local);
        }
        internal int Temporary(ushort id)=>Bags[id];
        internal bool SameBags(Stock other)=>LocalSpares==other.LocalSpares &&
            Bags.SequenceEqual(other.Bags) && (Owed??[]).SequenceEqual(other.Owed??[]) &&
            (LocalDue??[]).SequenceEqual(other.LocalDue??[]) && (HardDue??[]).SequenceEqual(other.HardDue??[]);
        internal int Free(ushort id)=>Loose?Bags[id]+Chest[id]:0;
    }
    internal sealed record Request(Chart Data,Vessel Gil,Vessel Level,Stock Items,bool Best,bool Unlock)
    {
        internal int Home {get;init;}=15;
        internal Vessel[] Fleet {get;init;}=[];
        internal string? SoloOrder {get;init;}
        internal LootStop[]? Custom {get;init;}
        internal bool SoloGil=>SoloOrder is P.Best or P.OJ;
    }
    internal sealed record Score(ushort[] Parts,string Route,double Daily,int Seconds,uint Goal=0);
    internal sealed record Change(Score BeforeGil,Score BeforeLevel,Score Gil,Score Level,
        VoyageFit[] Moves,ushort[] Withdraw,bool Linked)
    {
        internal Dictionary<ushort,ushort>? Replacements {get;init;}
        internal double Value=>Gil.Daily*Level.Daily;
    }
    internal sealed record Result(Score Gil,Score Level,Change? Pick,string Note)
    {
        internal ushort[] Missing {get;init;}=[];
        internal bool Blocked {get;init;}
    }
    private sealed record Kit(ushort[] Parts,int Speed,int Range,int Surv,int Retrieval,int Favor);
    private static Kit? Stats(Chart chart,B.Level rank,ushort[] parts)
    {
        if(!X.Valid(parts))return null;
        int room=rank.Capacity,s=rank.Speed,r=rank.Range,u=rank.Surveillance,t=rank.Retrieval,f=rank.Favor;
        foreach(ushort id in parts){
            var part=chart.Parts[id];
            if(part.Id!=id || part.Rank>rank.Rank || (room-=part.Cost)<0)return null;
            s+=part.Speed;r+=part.Range;u+=part.Surveillance;t+=part.Retrieval;f+=part.Favor;
        }
        return new(parts,Math.Max(1,s),r,u,t,f);
    }

    private static List<Kit> Kits(Request q,Vessel v,Vessel other)
    {
        var result=new List<Kit>();
        var set=new ushort[4];
        void Visit(int i){
            if(i==4){
                if(Stats(q.Data,v.Rank,set.ToArray()) is {} kit)result.Add(kit);
                return;
            }
            for(ushort id=(ushort)((i+2)%4+1);id<=40;id+=4){
                if(id!=v.Parts[i] && (v.Fixed || (q.Items.Free(id)==0 && (other.Fixed || id!=other.Parts[i]))))continue;
                set[i]=id;
                Visit(i+1);
            }
        }
        Visit(0);
        return result;
    }

    private static B.Leg Leg(Site a,Site b,int speed)
    {
        var travel=SubmarineForecast.Leg(a.Position,b.Position,b.Distance,speed);
        return new(travel.Seconds+(int)(b.Minutes*4200.0/speed),travel.Distance);
    }
    private static List<Score> Farm(Request q,List<Kit> sets)
    {
        var result=new List<Score>();
        var sites=q.Data.Sites.ToDictionary(s=>s.Id);
        var routes=q.Data.Routes.Where(r=>(q.Best || r.Pay.Route=="OJ") && r.Limits.Length==5 &&
            r.Points.Length is >=1 and <=5 && r.Points.All(id=>sites.TryGetValue(id,out var s) && s.Rank<=q.Gil.Rank.Rank))
            .Select(r=>(Rule:r,Rows:r.Points.Select(id=>sites[id]).Prepend(
                q.Data.Sites.First(s=>s.Map==sites[r.Points[0]].Map && s.XP==0)).ToArray())).ToArray();
        var paths=new Dictionary<(string,int),B.Leg[]>();
        foreach(var k in sets){
            int daily=0,time=0;string name="";
            bool oj=false;
            foreach(var (rule,rows) in routes){
                if(!P.Fits(k.Surv,k.Retrieval,k.Favor,rule.Limits))continue;
                var key=(rule.Pay.Route,k.Speed);
                if(!paths.TryGetValue(key,out var options))
                    paths[key]=options=B.Routes(rows.Length-1,(i,j)=>Leg(rows[i],rows[j],k.Speed));
                foreach(var option in options){
                    if(option.Distance>k.Range)continue;
                    if(rule.Pay.Route=="OJ")oj=true;
                    int pay=rule.Pay.Estimate(option.Seconds);
                    if(pay>daily || pay==daily && time>option.Seconds){
                        daily=pay;time=option.Seconds;name=rule.Pay.Route;
                    }
                    break;
                }
            }
            // PlanFleet uses OJ qualification as the admission test, even for BEST.
            if(oj && daily>0)result.Add(new(k.Parts,name,daily,time));
        }
        return result;
    }

    private readonly record struct Rate(double Daily,int Time,string Route);
    // One search per distinct speed and unlock target. Propagate each shorter path to
    // every larger range. The upper bound only discards branches that cannot win.
    private static Rate[] Rates(Site[][] maps,int speed,int reach,uint goal)
    {
        var best=new Rate[reach+1];
        var path=new uint[5];
        foreach(var rows in maps){
            int n=rows.Length;
            if(n<2 || (goal!=0 && !rows.Any(s=>s.Id==goal)))continue;
            var used=new bool[n];var edges=new B.Leg[n,n];
            long most=rows.Max(s=>s.XP);
            int least=int.MaxValue;
            for(int i=0;i<n;i++)for(int j=1;j<n;j++)if(i!=j){
                edges[i,j]=Leg(rows[i],rows[j],speed);
                least=Math.Min(least,edges[i,j].Seconds);
            }
            void Visit(int from,int depth,int distance,int seconds,long xp,bool need){
                for(int j=1;j<n;j++){
                    if(used[j] || need && depth==4 && rows[j].Id!=goal)continue;
                    var leg=edges[from,j];int d=distance+leg.Distance;
                    if(d>reach)continue;
                    int t=seconds+leg.Seconds;long sum=xp+rows[j].XP;
                    bool missing=need && rows[j].Id!=goal;
                    path[depth]=rows[j].Id;
                    double rate=86400d*sum/t;
                    if(!missing && rate>best[d].Daily){
                        var trip=new Rate(rate,t,string.Join(",",path.Take(depth+1)));
                        for(int r=d;r<=reach && rate>best[r].Daily;r++)best[r]=trip;
                    }
                    if(depth==4 || 86400d*(sum+(4-depth)*most)/(t+least)<=best[d].Daily)continue;
                    used[j]=true;
                    Visit(j,depth+1,d,t,sum,missing);
                    used[j]=false;
                }
            }
            Visit(0,0,0,43200,0,goal!=0);
        }
        return best;
    }
    private static List<Score> Train(Request q,List<Kit> sets)
    {
        var maps=q.Data.Sites.Where(s=>s.Rank<=q.Level.Rank.Rank).GroupBy(s=>s.Map)
            .Select(g=>g.OrderBy(s=>s.XP==0?0:1).ThenByDescending(s=>s.XP).ToArray())
            .Where(m=>m.Length>1 && m[0].XP==0).OrderByDescending(m=>m[1].XP).ToArray();
        var result=new List<Score>();
        foreach(var group in sets.Where(k=>k.Range>0).GroupBy(k=>k.Speed)){
            var goals=maps.SelectMany(m=>m.Skip(1).Where(s=>q.Unlock && s.Goal>0)
                .Select(s=>(Stop:s,Trip:Leg(m[0],s,group.Key))))
                .OrderByDescending(g=>g.Stop.Goal).ThenByDescending(g=>g.Stop.XP)
                .ThenBy(g=>g.Trip.Seconds).ThenBy(g=>g.Stop.Id).ToArray();
            foreach(var batch in group.GroupBy(k=>goals.FirstOrDefault(g=>g.Trip.Distance<=k.Range).Stop?.Id??0u)){
                var rates=Rates(maps,group.Key,batch.Max(k=>k.Range),batch.Key);
                foreach(var k in batch){
                    var r=rates[k.Range];
                    if(r.Daily>0)result.Add(new(k.Parts,r.Route,r.Daily,r.Time,batch.Key));
                }
            }
        }
        return result;
    }


    // Normal-only baseline for the whole-FC reuse comparison.
    internal sealed record WorkshopPair(Score? Farmer,Score? Leveler)
    {
        internal Score? NormalLeveler {get;init;}
    }
    internal static WorkshopPair Workshop(Request request)
    {
        var q=request with{Best=true};
        var gil=P.GilKit();
        var fixedKit=Stats(q.Data,q.Gil.Rank,gil);
        var farmer=fixedKit==null?null:Farm(q,[fixedKit]).FirstOrDefault();
        var rank=q.Level.Rank;
        var slots=Enumerable.Range(0,4).Select(slot=>Enumerable.Range(0,5)
            .Select(type=>q.Data.Parts[4*type+X.Shark(slot)])
            .Where(p=>p.Id!=0 && p.Rank<=q.Gil.Rank.Rank)
            .Select(p=>new SubmarineLevelKits.Part(p.Id,p.Rank,p.Cost,p.Speed,p.Range,p.Repair)).ToArray()).ToArray();
        var candidates=SubmarineLevelKits.Candidates(rank.Rank,Math.Min(rank.Capacity,q.Gil.Rank.Capacity),rank.Speed,
            rank.Range,slots,q.Level.Parts);
        var kits=candidates.Select(c=>Stats(q.Data,rank,c.Parts)).OfType<Kit>().ToList();
        var goals=q.Data.Sites.Where(s=>s.Goal>0).ToDictionary(s=>s.Id,s=>s.Goal);
        var best=Train(q,kits).OrderByDescending(s=>goals.GetValueOrDefault(s.Goal)).ThenByDescending(s=>s.Daily)
            .ThenBy(s=>s.Seconds).ThenBy(s=>P.Upgrades(q.Level.Parts,s.Parts).Count()).FirstOrDefault();
        return new(farmer,best);
    }

    // Each component kind is independent. Prefer direct fittings, and only use a
    // temporary spare for a real two-way exchange. Return that spare to bags.
    internal static Change? Arrange(Request q,Score beforeGil,Score beforeLevel,Score gil,Score level)
    {
        var a=q.Gil;var b=q.Level;
        if(a.Slot==b.Slot || a.Fixed && !gil.Parts.SequenceEqual(a.Parts) ||
            b.Fixed && !level.Parts.SequenceEqual(b.Parts))return null;
        var stock=q.Items;
        int loans=0;
        var moves=new List<VoyageFit>();var withdraw=new List<ushort>();bool linked=false;
        for(int i=0;i<4;i++){
            ushort x=a.Parts[i],y=b.Parts[i],u=gil.Parts[i],v=level.Parts[i];
            if(x==u && y==v)continue;
            if(x==v && y==u){
                linked=true;
                if(stock.Temporary(x)>0){
                    moves.Add(new(b.Slot,i,y,x));moves.Add(new(a.Slot,i,x,y));
                }else if(stock.Temporary(y)>0){
                    moves.Add(new(a.Slot,i,x,y));moves.Add(new(b.Slot,i,y,x));
                }else{
                    ushort spare=(ushort)((i+2)%4+1);
                    for(;spare<=20;spare+=4){
                        if(stock.Temporary(spare)==0)continue;
                        var temp=b.Parts.ToArray();temp[i]=spare;
                        if(Stats(q.Data,b.Rank,temp)!=null)break;
                    }
                    if(spare>20){
                        spare=X.Spares(i,stock.Spares).FirstOrDefault(id=>{
                            if(id==x || id==y)return true;
                            var temp=b.Parts.ToArray();temp[i]=id;
                            return Stats(q.Data,b.Rank,temp)!=null;
                        });
                        if(spare==0)return null;
                        loans++;
                        if(spare==x){
                            moves.Add(new(b.Slot,i,y,x));moves.Add(new(a.Slot,i,x,y));continue;
                        }
                        if(spare==y){
                            moves.Add(new(a.Slot,i,x,y));moves.Add(new(b.Slot,i,y,x));continue;
                        }
                    }
                    moves.Add(new(b.Slot,i,y,spare));moves.Add(new(a.Slot,i,x,y));moves.Add(new(b.Slot,i,spare,x));
                }
                continue;
            }
            bool transferA=x!=u && y!=v && x==v;
            bool transferB=x!=u && y!=v && y==u;
            bool takeU=x!=u && !transferB,takeV=y!=v && !transferA;
            if(takeU && stock.Free(u)<1 || takeV && stock.Free(v)<(takeU && u==v?2:1))return null;
            if(takeU && stock.Bags[u]==0)withdraw.Add(u);
            if(takeV && stock.Bags[v]<(takeU && u==v?2:1))withdraw.Add(v);
            if(transferA || transferB)linked=true;
            if(transferB)moves.Add(new(b.Slot,i,y,v));
            if(x!=u)moves.Add(new(a.Slot,i,x,u));
            if(y!=v && !transferB)moves.Add(new(b.Slot,i,y,v));
        }
        if(moves.Count==0 || withdraw.Count+loans>stock.Room)return null;
        var first=a.Parts.ToArray();var second=b.Parts.ToArray();
        foreach(var m in moves){
            bool left=m.Slot==a.Slot;
            var parts=left?first:second;
            parts[m.Part]=m.To;
            if(Stats(q.Data,left?a.Rank:b.Rank,parts)==null)return null;
        }
        return SubmarineJobSpares.Protect(q,new(beforeGil,beforeLevel,gil,level,moves.ToArray(),withdraw.ToArray(),linked));
    }

    private static bool KeepsGoal(Request q,Score before,Score next)
    {
        if(before.Goal==0 || next.Goal==before.Goal)return true;
        if(next.Goal==0)return false;
        var a=q.Data.Sites.First(s=>s.Id==before.Goal);
        var b=q.Data.Sites.First(s=>s.Id==next.Goal);
        return b.Goal>a.Goal || b.Goal==a.Goal && b.XP>=a.XP;
    }

    private static Result Solo(Request q)
    {
        var v=q.Level;
        var sets=Kits(q,v,v);
        var scores=q.SoloGil?Farm(q,sets):Train(q,sets);
        var before=scores.Find(s=>s.Parts.SequenceEqual(v.Parts))??new Score(v.Parts,"",0,0);
        Change? best=null;
        bool space=false;
        foreach(var s in scores.OrderByDescending(s=>s.Daily)){
            if(s.Daily<(best?.Gil.Daily??before.Daily*1.01))break;
            if(!KeepsGoal(q,before,s))continue;
            var moves=X.RefitMoves(v.Slot,v.Parts,s.Parts,p=>Stats(q.Data,v.Rank,p)!=null);
            if(moves.Length==0)continue;
            var take=moves.Where(m=>q.Items.Bags[m.To]==0).Select(m=>m.To).ToArray();
            if(take.Length>q.Items.Room){space=true;continue;}
            if(SubmarineJobSpares.Protect(q,new(before,before,s,s,moves,take,false)) is not {} candidate)continue;
            if(best==null || moves.Length<best.Moves.Length ||
                moves.Length==best.Moves.Length && take.Length<best.Withdraw.Length)
                best=candidate;
        }
        return new(before,before,best,best!=null?"":space?"Free bag space for the upgrade.":
            scores.Count==0?"No reachable route recorded.":"Keep equipped · no safe gain of at least 1%.");
    }

    internal static Result Find(Request q)
    {
        if(q.Custom is {} stops)return CustomVoyage(q,stops);
        if(q.SoloOrder!=null)return Solo(q);
        var farm=Farm(q,Kits(q,q.Gil,q.Level)).OrderByDescending(k=>k.Daily).ToArray();
        var train=Train(q,Kits(q,q.Level,q.Gil)).OrderByDescending(k=>k.Daily).ToArray();
        Score Current(Score[] scores,Vessel v)=>Array.Find(scores,k=>k.Parts.SequenceEqual(v.Parts))??new(v.Parts,"",0,0);
        var a=Current(farm,q.Gil);var b=Current(train,q.Level);
        if(farm.Length==0 || train.Length==0)return new(a,b,null,farm.Length==0?
            "No qualifying gil build for this pair. Check OJ, rank and available parts.":"No reachable leveling route recorded.");
        Change? best=null;
        bool blocked=false;
        double minimum=a.Daily*b.Daily*1.01;
        foreach(var g in farm){
            if(g.Daily<a.Daily || g.Daily*train[0].Daily<(best?.Value??minimum))break;
            foreach(var l in train){
                if(a.Daily>0 && l.Daily<b.Daily || l.Daily*g.Daily<(best?.Value??minimum))break;
                // Preserve the current unlock objective or open a higher-priority one.
                if(!KeepsGoal(q,b,l))continue;
                if(!Supply(q,g.Parts,l.Parts))continue;
                var candidate=Arrange(q,a,b,g,l);
                if(candidate==null){blocked=true;continue;}
                if(best==null || candidate.Value>best.Value ||
                    candidate.Value==best.Value && (candidate.Moves.Length<best.Moves.Length ||
                    candidate.Moves.Length==best.Moves.Length && candidate.Withdraw.Length<best.Withdraw.Length))best=candidate;
            }
        }
        return new(a,b,best,best!=null?"":blocked?"Check bag space and temporary spares for the changed slots.":
            a.Daily==0?"No complete handoff with these parts. Keep the eligible farmer.":
            "Keep equipped · no safe gain of at least 1% across the pair."){Blocked=blocked && best==null};
    }

    internal static Result Live(Request q)
    {
        var result=Find(q);
        if(!result.Blocked || q.Items.Spares==null)
            return result;
        // Retry on the worker with placeholders only, never as permanent stock.
        // A failed fit or a full bag is not a request to craft four parts.
        var possible=q.Items.Spares.Select(priority=>priority>0?2:0).ToArray();
        for(int i=1;i<=4;i++)if(possible[i]==0)possible[i]=1;
        var probe=Find(q with{Items=q.Items with{Spares=possible,Room=Math.Max(4,q.Items.Room)}});
        if(probe.Pick==null)return result;
        var needed=X.Temporary(probe.Pick.Moves).Where(id=>q.Items.Temporary(id)==0).ToArray();
        var missing=needed.Where(id=>q.Items.Spares[id]==0).ToArray();
        return result with{Missing=missing,Note=missing.Length>0?"Missing temporary parts.":
            $"Free {needed.Length} bag slots for temporary parts."};
    }

    internal sealed class PickupDemand
    {
        internal readonly List<ushort> Fitting=[];
        internal int LoanSpace;
    }
    internal static ushort[] Shopping(Request[] pairs,int home,Stock supply,PickupDemand? need=null)
    {
        if(!supply.Loose || supply.Room<=0)return [];
        var take=new List<ushort>();
        var stock=supply with{Bags=supply.Bags.ToArray(),Chest=supply.Chest.ToArray()};
        foreach(var current in pairs){
            bool first=(home&(1<<current.Gil.Slot))!=0,second=(home&(1<<current.Level.Slot))!=0;
            if(!first && !second)continue;
            var q=current with{Items=stock,Home=home};
            if(Find(q).Pick is not {} pick || pick.Linked && (!first || !second))continue;
            if(need!=null && pick.Linked)
                need.LoanSpace=Math.Max(need.LoanSpace,X.Temporary(pick.Moves).Count(id=>stock.Temporary(id)==0));
            var demand=new int[41];
            foreach(var move in pick.Moves){
                if((home&(1<<move.Slot))==0)continue;
                demand[move.To]++;demand[move.From]--;
            }
            for(ushort id=1;id<=40;id++){
                if(demand[id]<=0)continue;
                if(need!=null)for(int n=0;n<demand[id];n++)need.Fitting.Add(id);
                int reserved=q.Custom!=null && pick.Withdraw.Contains(id)?0:Math.Min(stock.Bags[id],demand[id]);
                stock.Bags[id]-=reserved;
                for(int n=reserved;n<demand[id];n++){
                    stock.Chest[id]--;take.Add(id);
                }
            }
            stock=stock with{Room=supply.Room-take.Count,
                Spares=supply.Spares?.Select((priority,id)=>stock.Chest[id]>0 || supply.Chest[id]==0 || priority==2 || id<=4?priority:0).ToArray()};
        }
        return take.ToArray();
    }

    private static bool Supply(Request q,ushort[] a,ushort[] b)
    {
        for(int i=0;i<4;i++){
            int Have(ushort id)=>q.Items.Free(id)+(q.Gil.Parts[i]==id?1:0)+(q.Level.Parts[i]==id?1:0);
            if(Have(a[i])<(a[i]==b[i]?2:1) || Have(b[i])<1)return false;
        }
        return true;
    }
}
