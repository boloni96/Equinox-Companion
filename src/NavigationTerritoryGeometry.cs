using System.IO.Compression;
using System.Numerics;
using System.Security.Cryptography;
using FFXIVClientStructs.FFXIV.Client.LayoutEngine;
using FFXIVClientStructs.FFXIV.Client.LayoutEngine.Layer;
using GameFramework=FFXIVClientStructs.FFXIV.Client.System.Framework.Framework;

namespace EquinoxCompanion;

public sealed partial class Plugin
{
    private CancellationTokenSource? surfaceBuildCancellation;
    private Task<TerritorySurfaceMap?>? territorySurfaceLoad;
    private (uint Territory,nint Layout,uint Filter,int Layers,int Festivals) surfaceIdentity;
    private TerritorySurfaceMap? SurfaceMap => territorySurfaceLoad is {IsCompletedSuccessfully:true} task ? task.Result : null;

    private long nextSurfaceCheck;
    private void WarmTerritorySurface()
    {
        var now=Environment.TickCount64;
        if(now<nextSurfaceCheck) return;
        nextSurfaceCheck=now+3000;
        if(!Player.IsLoaded || !GameWalkingCollision.Available()) return;
        try { StartRoadAtlas(); PrepareTerritorySurface(); }
        catch(Exception e){ Log.Debug(e,"Waiting for a stable territory layout"); }
    }

    private unsafe void PrepareTerritorySurface()
    {
        var world=LayoutWorld.Instance();
        var layout=world==null?null:world->ActiveLayout;
        var framework=GameFramework.Instance();
        if(layout==null || framework==null || layout->InitState!=7 || layout->FestivalStatus is >0 and <5)
        { surfaceBuildCancellation?.Cancel(); surfaceIdentity=default; territorySurfaceLoad=null; return; }
        var festivals=new HashCode();
        foreach(var f in layout->ActiveFestivals){festivals.Add(f.Id);festivals.Add(f.Phase);}
        var identity=(Client.TerritoryType,(nint)layout,layout->LayerFilterKey,layout->Layers.Count,festivals.ToHashCode());
        if(identity==surfaceIdentity && territorySurfaceLoad!=null) return;
        var terrains=new List<string>();
        foreach(var (_,terrain) in layout->Terrains)
            if(terrain.Value!=null) terrains.Add(terrain.Value->PathString+"/collision");
        var meshes=new Dictionary<string,List<Matrix4x4>>(StringComparer.Ordinal);
        if(layout->InstancesByType.TryGetValuePointer(InstanceType.BgPart,out var parts) && parts!=null && parts->Value!=null)
            foreach(var (_,instance) in *parts->Value)
            {
                var part=(BgPartsLayoutInstance*)instance.Value;
                if(part==null || (part->Flags3&0x10)==0 || part->CollisionMeshPathCrc==0 ||
                    !layout->CrcToPath.TryGetValuePointer(part->CollisionMeshPathCrc,out var file) || file==null || file->Value==null) continue;
                var transform=instance.Value->GetTransformImpl();
                if(transform==null) continue;
                var path=file->Value->DataString;
                if(!meshes.TryGetValue(path,out var placements)) meshes.Add(path,placements=[]);
                placements.Add(transform->Compose());
            }
        if(layout->InstancesByType.TryGetValuePointer(InstanceType.CollisionBox,out var boxes) && boxes!=null && boxes->Value!=null)
            foreach(var (_,instance) in *boxes->Value)
            {
                var box=(CollisionBoxLayoutInstance*)instance.Value;
                if(box==null || (box->Flags3&0x10)==0 || box->PcbPathCrc==0 ||
                    !layout->CrcToPath.TryGetValuePointer(box->PcbPathCrc,out var file) || file==null || file->Value==null) continue;
                var path=file->Value->DataString;
                if(!meshes.TryGetValue(path,out var placements)) meshes.Add(path,placements=[]);
                placements.Add(box->Transform.Compose());
            }
        var version=framework->GameVersionString;
        var directory=Path.Combine(Pi.GetPluginConfigDirectory(),"territory-surfaces");
        var territory=Client.TerritoryType;
        var filter=layout->LayerFilterKey;
        surfaceBuildCancellation?.Cancel();
        surfaceBuildCancellation?.Dispose();
        surfaceBuildCancellation=new();
        var cancellation=surfaceBuildCancellation.Token;
        surfaceIdentity=identity;
        territorySurfaceLoad=Task.Run<TerritorySurfaceMap?>(()=>
        {
            try
            {
                using var stamp=new MemoryStream();
                using(var id=new BinaryWriter(stamp,System.Text.Encoding.UTF8,true))
                {
                    id.Write(2);id.Write(version);id.Write(territory);id.Write(filter);
                    foreach(var path in terrains) id.Write(path);
                    foreach(var (path,placements) in meshes)
                    {
                        id.Write(path);id.Write(placements.Count);
                        foreach(var matrix in placements)
                            id.Write(System.Runtime.InteropServices.MemoryMarshal.AsBytes(new ReadOnlySpan<Matrix4x4>(in matrix)));
                    }
                }
                var key=Convert.ToHexString(SHA256.HashData(stamp.ToArray()));
                var file=Path.Combine(directory,key+".bin");
                if(File.Exists(file))
                    try { using var input=File.OpenRead(file);using var gzip=new GZipStream(input,CompressionMode.Decompress);using var reader=new BinaryReader(gzip);return TerritorySurfaceMap.Read(reader); }
                    catch(IOException){ } catch(InvalidDataException){ }
                var map=new TerritorySurfaceMap();
                bool complete=true;
                foreach(var root in terrains)
                {
                    cancellation.ThrowIfCancellationRequested();
                    if(DataManager.GetFile(root+"/list.pcb")?.Data is {} list)
                        foreach(var index in TerritoryCollisionFiles.TerrainIds(list))
                        {
                            cancellation.ThrowIfCancellationRequested();
                            if(DataManager.GetFile($"{root}/tr{index:D4}.pcb")?.Data is {} data)
                                TerritoryCollisionFiles.AddMesh(map,data,[Matrix4x4.Identity],cancellation);
                            else complete=false;
                        }
                    else complete=false;
                }
                foreach(var (path,placements) in meshes)
                {
                    cancellation.ThrowIfCancellationRequested();
                    if(DataManager.GetFile(path)?.Data is {} bytes) TerritoryCollisionFiles.AddMesh(map,bytes,placements,cancellation);
                    else complete=false;
                }
                cancellation.ThrowIfCancellationRequested();
                if(!complete) return map;
                Directory.CreateDirectory(directory);
                var temporary=file+"."+Guid.NewGuid().ToString("N")+".tmp";
                try
                {
                    using(var output=File.Create(temporary))
                    using(var gzip=new GZipStream(output,CompressionLevel.Fastest))
                    using(var writer=new BinaryWriter(gzip)) map.Write(writer);
                    File.Move(temporary,file,true);
                }
                finally {File.Delete(temporary);}
                return map;
            }
            catch(OperationCanceledException){return null;}
            catch(Exception e){ Log.Debug(e,"Territory geometry index unavailable");return null; }
        });
    }
}
