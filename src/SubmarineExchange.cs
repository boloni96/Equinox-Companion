using P=EquinoxCompanion.SubmarineProgression;

namespace EquinoxCompanion;

// The fitted rows and the corresponding bag counts are both checked at each
// boundary. A cancelled run can resume only at an exact verified boundary.
public sealed record VoyageFit(int Slot,int Part,ushort From,ushort To);
public sealed record VoyageExchange(ulong Operator,int Receiver,int Donor,uint ReceiverId,uint DonorId,
    string ReceiverName,string DonorName,ushort[] ReceiverParts,ushort[] DonorParts,VoyageFit[] Moves,
    Dictionary<ushort,int> Stock,bool Refit=false)
{
    public string? JobStamp {get;init;}
    public Dictionary<ushort,ushort>? SpareChanges {get;init;}
}

// Unbound copies already carried by this operator are never loan returns.
public sealed record VoyageLoan(ulong Operator,uint World,ushort Part,uint Item,uint Page,int Slot,bool Bound,string State)
{
    public int TradableBefore {get;init;}
}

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

    internal static string Labels(int mask)=>string.Join(" + ",Indices(mask).Select(i=>"#"+(i+1)));
    internal static long WaitUntil(long first,long second,long now,bool possible)
        =>possible && first>=0 && second>=0 && first<=now && second>now?second:0;
    internal static IEnumerable<int> Indices(int mask)=>Enumerable.Range(0,4).Where(i=>(mask & (1<<i))!=0);
    internal static bool Valid(ushort[] parts)=>parts.Length==4 && parts.Select((id,i)=>id is >0 and <=40 && (id+1)%4==i).All(v=>v);

    // An explicit workshop choice belongs to a registration, even across renames.
    // Keep these in the paired preset namespace, separate from saved voyages.
    internal sealed record Target(int Rank,ushort[] Parts,bool Once=false);
    internal static string TargetKey(string fc,P.Boat b)=>$"@refit/{fc}/{b.Slot}/{b.Registration}";
    private const string FitPrefix="Preset · Fit ";
    internal static string Encode(Target choice)=>FitPrefix+choice.Rank+"/"+string.Join("/",choice.Parts)+(choice.Once?"/once":"");
    internal static Target? Decode(string? value)
    {
        if(value==null || !value.StartsWith(FitPrefix,StringComparison.Ordinal))return null;
        var fields=value[FitPrefix.Length..].Split('/');
        bool once=fields.Length==6 && fields[5]=="once";
        if((fields.Length!=5 && !once) || !int.TryParse(fields[0],out var rank) || rank<P.Start)return null;
        var parts=new ushort[4];
        for(int i=0;i<4;i++)if(!ushort.TryParse(fields[i+1],out parts[i]))return null;
        return Valid(parts)?new(rank,parts,once):null;
    }

    internal static ushort[]? Upgrade(P.Boat boat,ushort[] fitted,Target? selected,bool strategy,
        Func<ushort[],P.BuildCheck> check)
    {
        if(!P.Enabled(boat) || boat.Slot is <0 or >3 || boat.Registration==0 || boat.Rank<P.Start || !Valid(fitted))return null;
        if(selected!=null)return boat.Rank>=selected.Rank && Valid(selected.Parts) && !fitted.SequenceEqual(selected.Parts)
            ?selected.Parts:null;
        var current=check(fitted);
        if(!current.NeedsParts)return null;
        var kit=P.GilKit();
        return P.RecommendGilKit(boat,current,check(kit),strategy)?kit:null;
    }

    // A full build can be legal while installing its hull first is over capacity.
    // Try at most 4! orders. No component is touched until every step fits.
    internal static VoyageFit[] RefitMoves(int slot,ushort[] fitted,ushort[] target,Func<ushort[],bool> legal)
    {
        if(slot is <0 or >3 || !Valid(fitted) || !Valid(target) || !legal(target))return [];
        var parts=fitted.ToArray();
        var moves=new List<VoyageFit>();
        bool Find(){
            if(parts.SequenceEqual(target))return true;
            for(int i=0;i<4;i++){
                if(parts[i]==target[i])continue;
                var old=parts[i];
                parts[i]=target[i];
                moves.Add(new(slot,i,old,target[i]));
                if(legal(parts) && Find())return true;
                moves.RemoveAt(moves.Count-1);
                parts[i]=old;
            }
            return false;
        }
        return Find()?moves.ToArray():[];
    }

    // Each set lists only the item's missing slots. Reserve whole sets once.
    // ChestTransferPlanner takes absolute bag totals, not withdrawal quantities.
    internal static Dictionary<uint,int> RefitGoals(IEnumerable<uint[]> sets,IReadOnlyList<ChestStack> bags,
        IReadOnlyList<ChestStack> pages)
    {
        var free=bags.Count(s=>s.Item==0);
        var goals=new Dictionary<uint,int>();
        var reserved=new Dictionary<uint,int>();
        var held=bags.Where(s=>s.Item>0).GroupBy(s=>s.Item).ToDictionary(g=>g.Key,g=>g.Sum(s=>s.Quantity));
        var stock=pages.Where(s=>s.Item>0).GroupBy(s=>s.Item).ToDictionary(g=>g.Key,g=>g.Sum(s=>s.Quantity));
        foreach(var set in sets){
            if(set.Length is <1 or >4 || set.Contains(0u) || set.Distinct().Count()!=set.Length)continue;
            var missing=set.Where(id=>reserved.GetValueOrDefault(id)>=held.GetValueOrDefault(id)).ToArray();
            if(missing.Length>free || missing.Any(id=>stock.GetValueOrDefault(id)<1))continue;
            foreach(var id in set)reserved[id]=reserved.GetValueOrDefault(id)+1;
            foreach(var id in missing){
                stock[id]--;
                goals[id]=reserved[id];
                free--;
            }
        }
        SubmarinePartCopies.PreferBound(goals,reserved,bags,pages,free);
        return goals;
    }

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

    internal static ChestMove? LoanMove(VoyageLoan loan,bool returning,uint page,ChestStack[] chest,ChestStack[] bags)
    {
        if(page!=loan.Page || page is <20000 or >20004 || loan.Part is 0 or >40 ||
            loan.Part>20 && loan.TradableBefore==0 || loan.Item==0 ||
            loan.State!=(returning?"held":"planned"))return null;
        var held=bags.Where(s=>s.Item==loan.Item && s.Quantity>0).ToArray();
        if(loan.TradableBefore is <0 or >=140 || loan.TradableBefore>0 && !loan.Bound ||
            held.Any(s=>s.Container>=4 || s.Hq || s.Quantity!=1))return null;
        ChestStack? src,dst;
        if(returning){
            if(held.Length!=1+loan.TradableBefore ||
                loan.Bound && held.Count(s=>!s.CanDeposit)!=1)return null;
            src=loan.Bound?held.Single(s=>!s.CanDeposit):held[0];
            dst=chest.Where(x=>x.Container==page && x.Item==0).OrderByDescending(x=>x.Slot==loan.Slot).FirstOrDefault();
        }else{
            if(held.Length!=loan.TradableBefore || held.Any(s=>!s.CanDeposit))return null;
            src=chest.FirstOrDefault(x=>x.Container==page && x.Slot==loan.Slot && x.Item==loan.Item && x.CanDeposit!=loan.Bound);
            dst=bags.FirstOrDefault(x=>x.Container<4 && x.Item==0);
        }
        return src is {Quantity:1,Hq:false} && dst!=null && (returning?src.Container<4:dst.Container<4)
            ?new(src,dst,1):null;
    }

    // Component ids run bow, bridge, hull, stern. A temporary part must
    // survive the whole exchange with zero net change to bag quantities.
    internal static ushort Shark(int slot)=>(ushort)((slot+2)%4+1);
    internal static IEnumerable<ushort> Spares(int slot,int[]? offers)
    {
        if(offers is not {Length:41})yield break;
        for(int priority=2;priority>=1;priority--)
            for(ushort id=Shark(slot);id<=20;id+=4)
                if(offers[id]==priority)yield return id;
    }
    internal static ushort[] Temporary(VoyageFit[] moves)=>moves.GroupBy(m=>m.Part)
        .Where(g=>g.Count()>1 && g.Select(m=>m.From).Order().SequenceEqual(g.Select(m=>m.To).Order()))
        .Select(g=>g.First().To).ToArray();

    // Use a spare of the same component type as a temporary replacement.
    // Each exchange restores the starting item counts before the next begins.
    internal static VoyageFit[] Moves(Option option,int receiver,int donor,ushort[] incoming,ushort[] outgoing,
        Func<ushort,int> held,Func<int,ushort[],bool> legal,int[]? offers=null)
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
                    if(moves.Count==start){
                        foreach(ushort loan in Spares(i,offers)){
                            if(loan==x){
                                moves.Add(new(donor,i,y,x));moves.Add(new(receiver,i,x,y));
                            }else if(loan==y){
                                moves.Add(new(receiver,i,x,y));moves.Add(new(donor,i,y,x));
                            }else{
                                b[i]=loan;bool fits=legal(donor,b);b[i]=x;
                                if(!fits)continue;
                                moves.Add(new(donor,i,y,loan));moves.Add(new(receiver,i,x,y));moves.Add(new(donor,i,loan,x));
                            }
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
        if(!Valid(a))return -1;
        if(plan.Refit){
            if(plan.Donor!=-1 || b.Length!=0 || outgoing.Length!=0 || plan.Moves.Length is <1 or >4 ||
                plan.Moves.Select(m=>m.Part).Distinct().Count()!=plan.Moves.Length ||
                plan.Moves.Any(m=>m.Slot!=plan.Receiver || m.Part is <0 or >3 || a[m.Part]!=m.From ||
                    m.To is 0 or >40 || (m.To+1)%4!=m.Part || m.To==m.From ||
                    !counts.ContainsKey(m.From) || counts.GetValueOrDefault(m.To)<1))return -1;
        }else if(!Valid(b) || plan.Moves.Length is <2 or >12)return -1;
        if(plan.JobStamp!=null && plan.Moves.Any(m=>
            (m.Slot!=plan.Receiver && (plan.Refit || m.Slot!=plan.Donor)) ||
            m.Part is <0 or >3 || m.To is 0 or >40 || (m.To+1)%4!=m.Part || m.From==m.To))return -1;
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
