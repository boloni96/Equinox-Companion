using System.Text.Json;

namespace EquinoxCompanion;

internal static partial class SubmarineJobOptimizer
{
    // Derived counts from Infiziert90/FFXIVGachaSpreadsheet, website/static/data/Submarines.json
    // Git blob 6fa62877d9e22a7979c58ce0ba6ca71381fbeddd. One row per sector.
    // Visits at low/mid/high surveillance, favor eligible, extra hauls. Then
    // groups of item, pool, hits, hits on T3-capable visits, and observed min
    // plus max stack size at poor/normal/optimal retrieval. Zero means unknown.
    private static readonly Lazy<Dictionary<uint,int[]>> YieldData=new(()=>{
        using var stream=typeof(SubmarineJobOptimizer).Assembly.GetManifestResourceStream("Equinox.submarine-yields.json");
        return stream==null?[]:JsonSerializer.Deserialize<Dictionary<uint,int[]>>(stream)??[];
    });

    internal sealed record RewardRate(uint Item,double PerDay);
    internal sealed record RewardModel(uint Item,int Tier,double[] Primary,double Extra)
    {
        internal double PerStop(int surveillance,int retrieval,bool favor)=>
            Primary[surveillance*3+retrieval]*(favor?1+Extra:1);
    }

    private static RewardModel? RewardSample(uint sector,uint item)
    {
        if(!YieldData.Value.TryGetValue(sector,out var d) || d.Length<12 || (d.Length-5)%7!=0)return null;
        // T1 rewards pool the lower two capabilities. We know the size of
        // the whole T1 pool in each, but only their combined item mix.
        long lower=0;
        for(int j=5;j<d.Length;j+=7)if(d[j+1]==1)lower+=d[j+2]-d[j+3];
        var means=new double[9];
        int minimum=4;
        for(int j=5;j<d.Length;j+=7){
            if(d[j]!=item)continue;
            int pool=d[j+1];
            if(pool is <1 or >3)return null;
            minimum=Math.Min(minimum,pool);
            for(int cap=pool-1;cap<3;cap++){
                double hits=cap==2?d[j+3]:d[j+2]-d[j+3];
                if(pool==1 && cap<2)
                    hits=lower>0?hits*(cap==0?d[0]:lower-d[0])/lower:0;
                for(int grade=0;grade<3;grade++){
                    int size=d[j+4+grade];
                    int k=cap*3+grade;
                    if(d[cap]<30 || size<=0 || hits<0 || hits>d[cap])means[k]=double.NaN;
                    else means[k]+=hits/d[cap]*size/2;
                }
            }
        }
        if(minimum>3)return null;
        // The exporter samples primary items only. Model the second roll
        // with the same marginal yield, weighted by the observed favor rate.
        double extra=d[3]>=30 && d[4]>=0 && d[4]<=d[3]?(double)d[4]/d[3]:double.NaN;
        return new(item,minimum,means,extra);
    }

    internal static LootStop RewardGoals(uint sector,int[] limits,uint[] targetItems)
    {
        var wanted=targetItems.Distinct().ToArray();
        var samples=wanted.Select(id=>RewardSample(sector,id)).OfType<RewardModel>().ToArray();
        return new(limits,wanted.Select(id=>samples.FirstOrDefault(m=>m.Item==id)?.Tier??0).ToArray()){
            Rewards=samples,Comparable=samples.Length==wanted.Length &&
                samples.All(m=>double.IsFinite(m.Extra) && m.Primary.All(double.IsFinite))};
    }

    // Untagged ABG is the shared clay route. Explicit selections always win.
    // Count the same item at every stop that awards it even if the saved
    // target picker records just one stop. Do not edit that saved selection.
    internal static uint[] RewardItems(uint[] points,IReadOnlyDictionary<uint,uint> targets)
    {
        if(targets.Count==0 && points.Length==3 && points.Contains(74u) && points.Contains(75u) && points.Contains(80u))
            return [29590,37083];
        return targets.Where(t=>points.Contains(t.Value)).Select(t=>t.Key).Distinct().ToArray();
    }

    private static double RewardUnits(LootStop g,RewardModel m,int surveillance,int retrieval,int favor)
    {
        var bp=g.Limits;
        if(bp.Length!=5)return double.NaN;
        int cap=surveillance>=bp[1]?2:surveillance>=bp[0]?1:0;
        if(m.Tier>cap+1)return 0;
        int grade=retrieval>=bp[3]?2:retrieval>=bp[2]?1:0;
        return m.PerStop(cap,grade,favor>=bp[4]);
    }

    // No per-kit collections in the exhaustive part search. If an outcome
    // lacks evidence, retain the prior eligibility and time ordering for
    // the whole comparison, rather than rating an unknown drop as zero.
    private static double RateForBuild(Kit kit,LootStop[] goals,int seconds)
    {
        if(seconds<=0)return 0;
        double total=0;
        foreach(var g in goals){
            if(!g.Comparable)return 0;
            foreach(var m in g.Rewards)total+=RewardUnits(g,m,kit.Surv,kit.Retrieval,kit.Favor);
        }
        return total*86400d/seconds;
    }

    internal static RewardRate[] DailyRewards(LootStop[] goals,int surveillance,int retrieval,int favor,int seconds)
    {
        if(seconds<=0)return [];
        var totals=new Dictionary<uint,double>();
        foreach(var g in goals){
            if(g.Tiers.Length!=g.Rewards.Length)return [];
            foreach(var m in g.Rewards){
                double units=RewardUnits(g,m,surveillance,retrieval,favor);
                if(!double.IsFinite(units))return [];
                totals[m.Item]=totals.GetValueOrDefault(m.Item)+units;
            }
        }
        return totals.OrderBy(p=>p.Key).Select(p=>new RewardRate(p.Key,p.Value*86400d/seconds)).ToArray();
    }

    internal static RewardRate[] LaunchRewards(Chart chart,Vessel vessel,LootStop[] goals,int seconds)=>
        Stats(chart,vessel.Rank,vessel.Parts) is {} k?
            DailyRewards(goals,k.Surv,k.Retrieval,k.Favor,seconds):[];
}
