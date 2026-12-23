namespace EquinoxCompanion;

// Keep the calculator independent of Dalamud so the same exhaustive search can be tested.
internal static class SubmarineBuildSearch
{
    internal readonly record struct Part(ushort Id,int Rank,int Cost,int Speed,int Range,int Surveillance,int Retrieval,int Favor,int Repair);
    internal readonly record struct Level(int Rank,int Capacity,int Speed,int Range,int Surveillance,int Retrieval,int Favor);
    internal sealed record Build(ushort[] Parts,int Seconds,int Repair,int Surveillance,int Retrieval,int Favor,int Range,int Needed,int Changes,int Modified);
    internal readonly record struct Leg(int Seconds,int Distance);

    internal static Leg[] Routes(int stops,Func<int,int,Leg> leg)
    {
        if(stops is <1 or >5)return [];
        var legs=new Leg[stops+1,stops+1];
        for(int i=0;i<=stops;i++)
            for(int j=1;j<=stops;j++)if(i!=j)legs[i,j]=leg(i,j);
        var result=new List<Leg>();
        void Visit(int from,int visited,int seconds,int distance)
        {
            if(visited==(1<<stops)-1){result.Add(new(seconds,distance));return;}
            for(int n=0;n<stops;n++){
                if((visited & (1<<n))!=0)continue;
                var next=legs[from,n+1];
                Visit(n+1,visited|(1<<n),seconds+next.Seconds,distance+next.Distance);
            }
        }
        Visit(0,0,43200,0);
        return result.OrderBy(o=>o.Seconds).ThenBy(o=>o.Distance).ToArray();
    }

    internal static Build[] Find(Level level,Part[][] slots,ushort[] installed,bool standardOnly,
        int surveillance,int retrieval,int favor,Func<int,Leg[]> routes,bool bestOnly=false)
    {
        var valid=slots.Select(parts=>parts.Where(p=>p.Rank<=level.Rank && (!standardOnly || p.Id<=20)).ToArray()).ToArray();
        var times=new Dictionary<int,Leg[]>();
        var found=new List<Build>();
        foreach(var h in valid[0])
        foreach(var s in valid[1])
        foreach(var b in valid[2])
        foreach(var c in valid[3]){
            if(h.Cost+s.Cost+b.Cost+c.Cost>level.Capacity)continue;
            int surv=level.Surveillance+h.Surveillance+s.Surveillance+b.Surveillance+c.Surveillance;
            int retr=level.Retrieval+h.Retrieval+s.Retrieval+b.Retrieval+c.Retrieval;
            int fav=level.Favor+h.Favor+s.Favor+b.Favor+c.Favor;
            if(surv<surveillance || retr<retrieval || fav<favor)continue;
            int speed=Math.Max(1,level.Speed+h.Speed+s.Speed+b.Speed+c.Speed);
            int range=level.Range+h.Range+s.Range+b.Range+c.Range;
            if(!times.TryGetValue(speed,out var options))times[speed]=options=routes(speed);
            foreach(var route in options){
                if(route.Distance>range)continue;
                int repair=h.Repair+s.Repair+b.Repair+c.Repair;
                if(bestOnly && found.Count>0){
                    if(route.Seconds>found[0].Seconds || (route.Seconds==found[0].Seconds && repair>=found[0].Repair))break;
                    found.Clear();
                }
                ushort[] parts=[h.Id,s.Id,b.Id,c.Id];
                int changes=0,modified=0;
                for(int i=0;i<4;i++){
                    if(i>=installed.Length || parts[i]!=installed[i])changes++;
                    if(parts[i]>20)modified++;
                }
                found.Add(new(parts,route.Seconds,repair,surv,retr,fav,range,route.Distance,changes,modified));
                break;
            }
        }
        return found.ToArray();
    }
}
