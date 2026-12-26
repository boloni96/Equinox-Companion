namespace EquinoxCompanion;

public sealed record PerformanceReading(string Stage,double LastMs,double AverageMs,double RecentPeakMs,double LifetimePeakMs,long RecentSamples,double AgeSeconds)
{
    public long RecentOver8Ms {get;init;}
    public long RecentOver16Ms {get;init;}
    public long RecentOver33Ms {get;init;}
    public long RecentOver50Ms {get;init;}
    public long LifetimeOver16Ms {get;init;}
}
// One aggregate per second, not one allocation per frame. Stopwatch time is monotonic.
public sealed class RollingPerformance
{
    private sealed class Window
    {
        public readonly long[] Seconds=Enumerable.Repeat(long.MinValue,60).ToArray();
        public readonly long[] Counts=new long[60];
        public readonly double[] Sums=new double[60],Peaks=new double[60];
        public readonly long[] Over8=new long[60],Over16=new long[60],Over33=new long[60],Over50=new long[60];
        public long Slow;
        public double Last,LifetimePeak,Updated;
    }
    private readonly Dictionary<string,Window> windows=[];
    public void Record(string stage,double milliseconds,double seconds)
    {
        if(!double.IsFinite(milliseconds)||milliseconds<0||!double.IsFinite(seconds)||seconds<0)return;
        if(!windows.TryGetValue(stage,out var w))windows[stage]=w=new();
        var second=(long)seconds;var slot=(int)(second%60);
        if(w.Seconds[slot]!=second){w.Seconds[slot]=second;w.Counts[slot]=0;w.Sums[slot]=w.Peaks[slot]=0;
            w.Over8[slot]=w.Over16[slot]=w.Over33[slot]=w.Over50[slot]=0;
        }
        if(milliseconds>=8)w.Over8[slot]++;
        if(milliseconds>=16){w.Over16[slot]++;w.Slow++;}
        if(milliseconds>=33)w.Over33[slot]++;
        if(milliseconds>=50)w.Over50[slot]++;
        w.Counts[slot]++;w.Sums[slot]+=milliseconds;w.Peaks[slot]=Math.Max(w.Peaks[slot],milliseconds);
        w.Last=milliseconds;w.Updated=seconds;w.LifetimePeak=Math.Max(w.LifetimePeak,milliseconds);
    }
    public PerformanceReading[] Snapshot(double seconds)
    {
        var result=new List<PerformanceReading>();
        foreach(var (stage,w) in windows)
        {
            long count=0,eight=0,sixteen=0,thirtyThree=0,fifty=0;double sum=0,peak=0;
            for(var i=0;i<60;i++)if(seconds-w.Seconds[i]>=0&&seconds-w.Seconds[i]<60){count+=w.Counts[i];sum+=w.Sums[i];peak=Math.Max(peak,w.Peaks[i]);
                eight+=w.Over8[i];sixteen+=w.Over16[i];thirtyThree+=w.Over33[i];fifty+=w.Over50[i];
            }
            result.Add(new(stage,w.Last,count>0?sum/count:0,peak,w.LifetimePeak,count,Math.Max(0,seconds-w.Updated)){
                RecentOver8Ms=eight,RecentOver16Ms=sixteen,RecentOver33Ms=thirtyThree,RecentOver50Ms=fifty,LifetimeOver16Ms=w.Slow
            });
        }
        return result.OrderByDescending(r=>r.RecentPeakMs).ThenBy(r=>r.Stage,StringComparer.Ordinal).ToArray();
    }
    public void Clear()=>windows.Clear();
}
