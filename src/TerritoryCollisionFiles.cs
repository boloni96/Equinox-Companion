using System.Numerics;

namespace EquinoxCompanion;

// PCB v1/v4 layout from FFXIVClientStructs MeshPCB.FileNode and Mesh.Primitive.
// Parse managed file bytes with bounds checks. Worker threads never read client pointers.
internal static class TerritoryCollisionFiles
{
    public static IEnumerable<int> TerrainIds(byte[] bytes)
    {
        if(bytes.Length<32) yield break;
        var count=BitConverter.ToInt32(bytes);
        if(count<0 || count>(bytes.Length-32)/32) yield break;
        for(int i=0;i<count;i++) yield return BitConverter.ToInt32(bytes,32+i*32);
    }

    public static void AddMesh(TerritorySurfaceMap map,byte[] bytes,IReadOnlyList<Matrix4x4> transforms,CancellationToken cancellation=default)
    {
        if(bytes.Length<64 || BitConverter.ToInt32(bytes,4) is not (1 or 4)) return;
        var pending=new Stack<int>();
        var visited=new HashSet<int>();
        pending.Push(16);
        while(pending.TryPop(out var n))
        {
            cancellation.ThrowIfCancellationRequested();
            if(n<16 || n>bytes.Length-48 || !visited.Add(n)) continue;
            foreach(var at in ChildOffsets)
            {
                int offset=BitConverter.ToInt32(bytes,n+at);
                if(offset>=48 && offset<=bytes.Length-n-48) pending.Push(n+offset);
            }
            int packed=BitConverter.ToUInt16(bytes,n+40), faces=BitConverter.ToUInt16(bytes,n+42), raw=BitConverter.ToUInt16(bytes,n+44);
            if(faces==0 || raw+packed>256 || bytes.Length-n-48<raw*12+packed*6+faces*12) continue;
            var min=Point(bytes,n+16);
            var scale=(Point(bytes,n+28)-min)/65535f;
            var verts=new Vector3[raw+packed];
            int cursor=n+48;
            for(int i=0;i<raw;i++,cursor+=12) verts[i]=Point(bytes,cursor);
            for(int i=raw;i<verts.Length;i++,cursor+=6)
                verts[i]=min+scale*new Vector3(BitConverter.ToUInt16(bytes,cursor),BitConverter.ToUInt16(bytes,cursor+2),BitConverter.ToUInt16(bytes,cursor+4));
            for(int i=0;i<faces;i++,cursor+=12)
            {
                int a=bytes[cursor], b=bytes[cursor+1], c=bytes[cursor+2];
                if(a>=verts.Length || b>=verts.Length || c>=verts.Length) continue;
                foreach(var transform in transforms)
                    map.AddTriangle(Vector3.Transform(verts[a],transform),Vector3.Transform(verts[b],transform),Vector3.Transform(verts[c],transform));
            }
        }
    }
    private static readonly int[] ChildOffsets=[8,12];
    private static Vector3 Point(byte[] bytes,int p)=>new(BitConverter.ToSingle(bytes,p),BitConverter.ToSingle(bytes,p+4),BitConverter.ToSingle(bytes,p+8));
}
