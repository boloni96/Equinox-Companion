namespace EquinoxCompanion;

// In-memory receipts belong to one operator and workshop run. Only the
// existing final loot deposit asks for a move. This class cannot open a chest.
internal sealed class SubmarinePartReturns
{
    private VoyageExchange? start;
    private ChestStack[] before=[];
    private readonly List<ChestStack> loose=[];
    private readonly Dictionary<uint,int> expected=[];
    internal int Left=>loose.Count;
    internal int Deposited {get;private set;}
    internal ChestMove? Pending {get;private set;}

    internal static IEnumerable<int> TabOrder(int first)
    {
        int start=Math.Clamp(first,1,5)-1;
        for(int i=0;i<5;i++)yield return 1+(start+i)%5;
    }

    // Restrict this pass to the deposit pages already approved by StartChest.
    // A missing tab skipped during the loot pass must stay skipped.
    internal static uint[] DepositPages(int first,uint[] permitted,int skipped)=>
        TabOrder(first).Where(tab=>(skipped & (1<<(tab-1)))==0)
            .Select(tab=>(uint)(19999+tab)).Where(page=>permitted.Contains(page)).ToArray();

    internal void Begin(VoyageExchange plan,ChestStack[] bags)
    {
        start=plan;
        before=bags.Where(s=>s.Container<4 && s.Item!=0).ToArray();
    }

    // Called after Stage verified every move and the final fitted builds.
    // Net zero includes temporary parts and exchanges between two ships.
    internal void Complete(VoyageExchange plan,ChestStack[] bags,Func<ushort,uint> item)
    {
        bool captured=ReferenceEquals(start,plan);
        start=null;
        foreach(var id in plan.Moves.SelectMany(m=>new[]{m.From,m.To}).Distinct()){
            if(id is 0 or >40)continue;
            uint key=item(id);
            if(key==0)continue;
            int removed=plan.Moves.Count(m=>m.From==id);
            int fitted=plan.Moves.Count(m=>m.To==id);
            var old=before.Where(s=>s.Item==key).ToArray();
            var after=bags.Where(s=>s.Container<4 && s.Item==key).ToArray();
            if(!captured || fitted>0 || !plan.Stock.TryGetValue(id,out int prior) || prior!=old.Length ||
                expected.TryGetValue(key,out int count) && count!=prior ||
                after.Length!=prior+removed || after.Any(s=>s.Quantity!=1 || s.Hq) || old.Except(after).Any()){
                Forget(key);
                continue;
            }
            var added=after.Except(old).ToArray();
            if(added.Length!=removed){Forget(key);continue;}
            loose.AddRange(added);
            expected[key]=after.Length;
        }
        before=[];
    }

    private void Forget(uint key)
    {
        loose.RemoveAll(s=>s.Item==key);
        expected.Remove(key);
    }

    internal ChestMove? Next(ChestStack[] bags,ChestStack[] chest,uint page,IReadOnlyDictionary<uint,int> reserved,
        Func<uint,bool> protect,out bool full)
    {
        full=false;
        if(Pending!=null || page is <20000 or >20004)return null;
        foreach(var key in expected.Keys.ToArray()){
            int held=bags.Where(s=>s.Container<4 && s.Item==key).Sum(s=>s.Quantity);
            if(held!=expected[key] || loose.Any(s=>s.Item==key && !bags.Contains(s)))Forget(key);
        }
        foreach(var s in loose){
            if(expected[s.Item]<=reserved.GetValueOrDefault(s.Item) || protect(s.Item))continue;
            var target=chest.FirstOrDefault(d=>d.Container==page && d.Item==0 && d.Quantity==0);
            if(target==null){full=true;return null;}
            // Like an FC swap loan, the previously fitted part may be bound.
            // This path never moves a general Organizer item or an older copy.
            return Pending=new(s,target,1);
        }
        return null;
    }

    internal bool Confirm(ChestMove move,ChestStack source,ChestStack destination)
    {
        if(!ReferenceEquals(move,Pending) || source.Container!=move.Source.Container || source.Slot!=move.Source.Slot ||
           destination.Container!=move.Destination.Container || destination.Slot!=move.Destination.Slot ||
           !ChestTransferPlanner.Confirmed(move,source,destination) ||
           !loose.Remove(move.Source))return false;
        expected[move.Source.Item]--;
        Deposited++;
        Pending=null;
        return true;
    }
}
