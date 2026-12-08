using System.Numerics;

namespace EquinoxCompanion;

// Intermediate guidance only. Record several heights in a column so bridges
// and stairs do not collapse onto the ground underneath them.
internal sealed class TerritorySurfaceMap : IFlightCollision
{
    private readonly record struct Cell(int X, int Y, int Z)
    {
        public Vector3 Position => new(X * 2, Y * .5f, Z * 2);
    }
    // Most columns have one floor. Allocate an extra array only for bridges,
    // buildings or a slope that crosses more than one height in a column.
    private readonly Dictionary<(int X, int Z), int> tops = new();
    private readonly Dictionary<(int X, int Z), List<int>> lower = new();
    private int count;
    private void Add(int x, int y, int z)
    {
        var key=(x,z);
        if(tops.TryGetValue(key,out var top))
        {
            if(y==top) return;
            if(!lower.TryGetValue(key,out var floors)) lower[key]=floors=[];
            if(y>top){ tops[key]=y; y=top; }
            if(floors.Contains(y)) return;
            floors.Add(y);
        }
        else tops.Add(key,y);
        if(++count>2_000_000) throw new InvalidDataException("Territory surface index is too large.");
    }
    private IEnumerable<int> Heights(int x,int z)
    {
        if(tops.TryGetValue((x,z),out var top)) yield return top;
        if(lower.TryGetValue((x,z),out var floors))
            foreach(var y in floors) yield return y;
    }

    private readonly record struct Wall(Vector3 A,Vector3 B,Vector3 C);
    private readonly List<Wall> walls=[];
    private readonly Dictionary<(int,int),List<int>> wallTiles=[];
    private static int Tile(float value)=>(int)MathF.Floor(value/16);
    private void AddWall(Vector3 a,Vector3 b,Vector3 c)
    {
        var min=Vector3.Min(a,Vector3.Min(b,c));
        var max=Vector3.Max(a,Vector3.Max(b,c));
        int x0=Tile(min.X), x1=Tile(max.X), z0=Tile(min.Z), z1=Tile(max.Z);
        if((long)(x1-x0+1)*(z1-z0+1)>1024) return;
        int index=walls.Count;
        if(index>=1_000_000) throw new InvalidDataException("Territory wall index is too large.");
        walls.Add(new(a,b,c));
        for(int x=x0;x<=x1;x++) for(int z=z0;z<=z1;z++)
        {
            if(!wallTiles.TryGetValue((x,z),out var indices)) wallTiles[(x,z)]=indices=[];
            indices.Add(index);
        }
    }

    public bool CrossesWall(Vector3 from,Vector3 to)
    {
        var delta=to-from;
        for(int x=Tile(MathF.Min(from.X,to.X));x<=Tile(MathF.Max(from.X,to.X));x++)
        for(int z=Tile(MathF.Min(from.Z,to.Z));z<=Tile(MathF.Max(from.Z,to.Z));z++)
        {
            if(!wallTiles.TryGetValue((x,z),out var indices)) continue;
            foreach(int index in indices)
            {
                var w=walls[index];var e=w.B-w.A;var f=w.C-w.A;
                var p=Vector3.Cross(delta,f);var determinant=Vector3.Dot(e,p);
                if(MathF.Abs(determinant)<.00001f) continue;
                var offset=from-w.A;
                var u=Vector3.Dot(offset,p)/determinant;
                if(u<0 || u>1) continue;
                var q=Vector3.Cross(offset,e);
                var v=Vector3.Dot(delta,q)/determinant;
                if(v<0 || u+v>1) continue;
                var t=Vector3.Dot(f,q)/determinant;
                if(t>=0 && t<=1) return true;
            }
        }
        return false;
    }

    public void AddTriangle(Vector3 a, Vector3 b, Vector3 c)
    {
        var normal = Vector3.Cross(b - a, c - a);
        if (!float.IsFinite(normal.LengthSquared()) || normal.LengthSquared() < .00001f) return;
        var min = Vector3.Min(a, Vector3.Min(b, c));
        var max = Vector3.Max(a, Vector3.Max(b, c));
        if (Vector3.Abs(min).LengthSquared() > 8192f * 8192 ||
            Vector3.Abs(max).LengthSquared() > 8192f * 8192) return;
        if(MathF.Abs(normal.Y)<normal.Length()*.67f){AddWall(a,b,c);return;}
        for (var x = (int)MathF.Ceiling(min.X / 2); x <= max.X / 2; x++)
        for (var z = (int)MathF.Ceiling(min.Z / 2); z <= max.Z / 2; z++)
        {
            float Side(Vector3 p, Vector3 q) => (q.X-p.X)*(2*z-p.Z)-(q.Z-p.Z)*(2*x-p.X);
            var s = Side(a,b); var t = Side(b,c); var u = Side(c,a);
            if (Math.Min(s, Math.Min(t,u)) < -.001f && Math.Max(s, Math.Max(t,u)) > .001f) continue;
            var y = a.Y - ((2*x-a.X)*normal.X + (2*z-a.Z)*normal.Z) / normal.Y;
            Add(x, (int)MathF.Round(y*2), z);
        }
    }

    public float? Top(Vector3 p) => tops.TryGetValue(((int)MathF.Round(p.X/2), (int)MathF.Round(p.Z/2)), out var height)
        ? height * .5f : null;

    // Broad-phase flight planning. The steering code still sweeps the mounted
    // character against the current scene before taking each proposed segment.
    public bool Clear(Vector3 from,Vector3 to)
    {
        if(CrossesWall(from+Vector3.UnitY,to+Vector3.UnitY)) return false;
        var samples=Math.Max(1,(int)MathF.Ceiling(Vector3.Distance(from,to)));
        for(int i=0;i<=samples;i++)
        {
            var p=Vector3.Lerp(from,to,(float)i/samples);
            foreach(var height in Heights((int)MathF.Round(p.X/2),(int)MathF.Round(p.Z/2)))
                if(height*.5f>=p.Y-.25f && height*.5f<=p.Y+2.5f) return false;
        }
        return true;
    }

    internal bool CrossesStackedSurfaces(Vector3 start, Vector3 end, IReadOnlyList<Vector3>? guide)
    {
        bool Segment(Vector3 a,Vector3 b)
        {
            var length=CollisionRouteSearch.Horizontal(a,b);
            if(!float.IsFinite(length)||length>2048)return false;
            var steps=Math.Max(1,(int)MathF.Ceiling(length));
            for(var i=0;i<=steps;i++){
                var p=Vector3.Lerp(a,b,(float)i/steps);
                var key=((int)MathF.Round(p.X/2),(int)MathF.Round(p.Z/2));
                if(lower.TryGetValue(key,out var levels)){
                    var top=tops[key];
                    foreach(var y in levels)if(top-y>=4)return true;
                }
            }
            return false;
        }
        var previous=start;
        if(guide!=null)foreach(var point in guide){
            if(Segment(previous,point))return true;
            previous=point;
        }
        return Segment(previous,end);
    }

    private Cell? Snap(Vector3 p)
    {
        int x = (int)MathF.Round(p.X/2), z = (int)MathF.Round(p.Z/2);
        if (!tops.ContainsKey((x,z))) return null;
        var y = Heights(x,z).MinBy(h => MathF.Abs(h*.5f-p.Y));
        return MathF.Abs(y*.5f-p.Y) <= 1.25f ? new(x,y,z) : null;
    }

    public Vector3[]? FloorGuide(Vector3 start, Vector3 goal, Func<Vector3,float>? roadPenalty=null,Vector3[]? blocked=null)
    {
        if (Snap(start) is not {} from || Snap(goal) is not {} to || from == to) return null;
        var open = new PriorityQueue<Cell,float>();
        var visited = new HashSet<Cell>();
        var previous = new Dictionary<Cell,Cell>();
        var costs = new Dictionary<Cell,float> { [from] = 0 };
        open.Enqueue(from,0);
        while (visited.Count < 2048 && open.TryDequeue(out var cell,out _))
        {
            if (!visited.Add(cell)) continue;
            if (cell == to)
            {
                var path = new List<Vector3>{goal};
                while (cell != from) { path.Add(cell.Position); cell=previous[cell]; }
                path.Reverse();
                return path.ToArray();
            }
            foreach (var (dx,dz) in Neighbors)
            {
                foreach (var y in Heights(cell.X+dx,cell.Z+dz))
                {
                    if (Math.Abs(y-cell.Y)>3) continue;
                    var next = new Cell(cell.X+dx,y,cell.Z+dz);
                    // Both sides of a diagonal must belong to this deck. A lower
                    // street under a missing corner does not support the crossing.
                    if (dx != 0 && dz != 0 &&
                        (!SupportsTurn(cell.X+dx,cell.Z,cell.Y,y) ||
                         !SupportsTurn(cell.X,cell.Z+dz,cell.Y,y))) continue;
                    if (blocked is {Length:>0} && next!=to && blocked.Any(p =>
                        MathF.Abs(next.Position.Y-p.Y)<=1.25f && CollisionRouteSearch.Horizontal(next.Position,p)<2.25f)) continue;
                    var cost = costs[cell]+Vector3.Distance(cell.Position,next.Position)*(1+3*(roadPenalty?.Invoke(next.Position)??0));
                    if (costs.TryGetValue(next,out var best) && best<=cost) continue;
                    if(CrossesWall(cell.Position+Vector3.UnitY,next.Position+Vector3.UnitY)) continue;
                    previous[next]=cell; costs[next]=cost;
                    open.Enqueue(next,cost+Vector3.Distance(next.Position,to.Position));
                }
            }
        }
        return null;
    }
    private bool SupportsTurn(int x,int z,int fromHeight,int toHeight) =>
        Heights(x,z).Any(y => Math.Abs(y-fromHeight)<=3 && Math.Abs(y-toHeight)<=3);

    private static readonly (int,int)[] Neighbors =
        [(1,0),(-1,0),(0,1),(0,-1),(1,1),(1,-1),(-1,1),(-1,-1)];

    public void Write(BinaryWriter writer)
    {
        writer.Write(count);
        foreach (var column in tops.Keys)
            foreach (var y in Heights(column.X,column.Z)) { writer.Write(column.X); writer.Write(y); writer.Write(column.Z); }
        writer.Write(walls.Count);
        void Point(Vector3 point){writer.Write(point.X);writer.Write(point.Y);writer.Write(point.Z);}
        foreach(var w in walls){Point(w.A);Point(w.B);Point(w.C);}
    }

    public static TerritorySurfaceMap Read(BinaryReader reader)
    {
        var map=new TerritorySurfaceMap();
        var n=reader.ReadInt32();
        if(n is <0 or >2_000_000) throw new InvalidDataException();
        for(var i=0;i<n;i++) map.Add(reader.ReadInt32(),reader.ReadInt32(),reader.ReadInt32());
        var walls=reader.ReadInt32();
        if(walls is <0 or >1_000_000) throw new InvalidDataException();
        Vector3 Point()=>new(reader.ReadSingle(),reader.ReadSingle(),reader.ReadSingle());
        for(int i=0;i<walls;i++) map.AddTriangle(Point(),Point(),Point());
        return map;
    }
}
