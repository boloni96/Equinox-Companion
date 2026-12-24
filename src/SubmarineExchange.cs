using P=EquinoxCompanion.SubmarineProgression;

namespace EquinoxCompanion;

// The fitted rows and the corresponding bag counts are both checked at each
// boundary. A cancelled run can resume only at an exact verified boundary.
public sealed record VoyageFit(int Slot,int Part,ushort From,ushort To);
public sealed record VoyageExchange(ulong Operator,int Receiver,int Donor,uint ReceiverId,uint DonorId,
    string ReceiverName,string DonorName,ushort[] ReceiverParts,ushort[] DonorParts,VoyageFit[] Moves,
    Dictionary<ushort,int> Stock);

internal static class SubmarineExchange
{
    internal readonly record struct Grade(bool Legal,bool Gil,int Speed);
    internal sealed record Option(int Mask,ushort[] Receiver,ushort[] Donor,bool Both,int Speed);
    internal static P.Choice Anchor(P.Choice settings,IReadOnlyList<P.Boat> fleet,int cap)
    {
        if(!settings.Weekly || !settings.ShareParts || settings.FirstPair!=0 || fleet.Count!=4 ||
            fleet.Any(b=>!P.Enabled(b) || b.Registration==0 || b.Slot is <0 or >3 || b.Rank<P.Start || b.Rank>=cap) ||
            fleet.Select(b=>b.Slot).Distinct().Count()!=4)return settings;
        var ready=fleet.Where(P.Eligible).OrderBy(b=>b.Slot).ToArray();
        return ready.Length is 2 or 3?settings with{FirstPair=(1<<ready[0].Slot)|(1<<ready[1].Slot)}:settings;
    }

    internal static IEnumerable<(int Receiver,int Donor)> Pairs(int target)
    {
        var a=Enumerable.Range(0,4).Where(i=>(target & (1<<i))!=0).ToArray();
        var b=Enumerable.Range(0,4).Except(a).ToArray();
        if(a.Length==2)for(int i=0;i<2;i++)yield return (a[i],b[i]);
    }

    internal static string Labels(int mask)=>string.Join(" + ",Pairs(mask).Select(p=>"#"+(p.Receiver+1)));
    internal static long WaitUntil(long first,long second,long now,bool possible)
        =>possible && first>=0 && second>=0 && first<=now && second>now?second:0;
    internal static IEnumerable<int> Indices(int mask)=>Enumerable.Range(0,4).Where(i=>(mask & (1<<i))!=0);
    internal static bool Valid(ushort[] parts)=>parts.Length==4 && parts.Select((id,i)=>id is >0 and <=40 && (id+1)%4==i).All(v=>v);

    // Prefer the fewest changed components, then a result which can earn on
    // either shift without another exchange. Never optimize an already fit sub.
    internal static Option[] Options(int receiver,int donor,ushort[] incoming,ushort[] outgoing,Func<int,ushort[],Grade> grade)
    {
        if(!Valid(incoming) || !Valid(outgoing) || receiver==donor || grade(receiver,incoming).Gil ||
            !grade(donor,outgoing).Gil)return [];
        var options=new List<Option>();
        for(int mask=1;mask<16;mask++){
            var slots=Indices(mask).ToArray();
            if(slots.Any(i=>incoming[i]==outgoing[i]))continue;
            var a=incoming.ToArray();var b=outgoing.ToArray();
            foreach(int i in slots)(a[i],b[i])=(b[i],a[i]);
            var next=grade(receiver,a);
            if(!next.Legal || !next.Gil)continue;
            var other=grade(donor,b);
            if(other.Legal)options.Add(new(mask,a,b,other.Gil,next.Speed));
        }
        return options.OrderBy(o=>Indices(o.Mask).Count()).ThenByDescending(o=>o.Both).ThenByDescending(o=>o.Speed).ToArray();
    }

    // Use a spare of the same component type as a temporary replacement.
    // Each exchange restores the starting item counts before the next begins.
    internal static VoyageFit[] Moves(Option option,int receiver,int donor,ushort[] incoming,ushort[] outgoing,
        Func<ushort,int> held,Func<int,ushort[],bool> legal)
    {
        var a=incoming.ToArray();var b=outgoing.ToArray();
        var moves=new List<VoyageFit>();
        bool Find(int mask){
            if(mask==0)return true;
            foreach(int i in Indices(mask)){
                ushort x=a[i],y=b[i];
                a[i]=y;b[i]=x;
                if(legal(receiver,a) && legal(donor,b)){
                    int start=moves.Count;
                    if(held(x)>0){
                        moves.Add(new(donor,i,y,x));moves.Add(new(receiver,i,x,y));
                    }else if(held(y)>0){
                        moves.Add(new(receiver,i,x,y));moves.Add(new(donor,i,y,x));
                    }else{
                        // Only use a plain spare as a third part. Do not take an
                        // unrelated modified component out of the crafter's stock.
                        for(ushort spare=(ushort)((i+2)%4+1);spare<=20;spare+=4){
                            if(spare==x || spare==y || held(spare)==0)continue;
                            b[i]=spare;
                            bool fits=legal(donor,b);
                            b[i]=x;
                            if(!fits)continue;
                            moves.Add(new(donor,i,y,spare));moves.Add(new(receiver,i,x,y));moves.Add(new(donor,i,spare,x));
                            break;
                        }
                    }
                    if(moves.Count>start && Find(mask^(1<<i)))return true;
                    moves.RemoveRange(start,moves.Count-start);
                }
                a[i]=x;b[i]=y;
            }
            return false;
        }
        return Find(option.Mask)?moves.ToArray():[];
    }

    internal static int Stage(VoyageExchange plan,ushort[] incoming,ushort[] outgoing,Func<ushort,int> held)
    {
        var a=plan.ReceiverParts.ToArray();var b=plan.DonorParts.ToArray();
        var counts=new Dictionary<ushort,int>(plan.Stock);
        if(!Valid(a) || !Valid(b) || plan.Moves.Length is <2 or >12)return -1;
        for(int index=0;index<=plan.Moves.Length;index++){
            if(a.SequenceEqual(incoming) && b.SequenceEqual(outgoing) && counts.All(x=>held(x.Key)==x.Value))return index;
            if(index==plan.Moves.Length)break;
            var move=plan.Moves[index];
            var vessel=move.Slot==plan.Receiver?a:b;
            if(move.Part is <0 or >3 || vessel[move.Part]!=move.From || !counts.ContainsKey(move.From) ||
                counts.GetValueOrDefault(move.To)<1)return -1;
            vessel[move.Part]=move.To;
            counts[move.To]--;counts[move.From]++;
        }
        return -1;
    }
}
