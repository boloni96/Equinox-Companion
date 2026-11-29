using System.IO.Compression;
using Lumina.Data.Files;
using GameFramework=FFXIVClientStructs.FFXIV.Client.System.Framework.Framework;

namespace EquinoxCompanion;

public sealed partial class Plugin
{
    private readonly CancellationTokenSource roadAtlasStop=new();
    private Task? roadAtlasBuild;
    private string? atlasDirectory;
    private unsafe string? RoadAtlasDirectory()
    {
        if(atlasDirectory!=null)return atlasDirectory;
        var framework=GameFramework.Instance();
        if(framework==null || string.IsNullOrWhiteSpace(framework->GameVersionString))return null;
        var version=string.Concat(framework->GameVersionString.Where(c=>char.IsAsciiLetterOrDigit(c)||c=='.'));
        if(version.Length==0)return null;
        return atlasDirectory=Path.Combine(Pi.GetPluginConfigDirectory(),"road-atlas-v1",version);
    }

    private void StartRoadAtlas()
    {
        if(roadAtlasBuild!=null || RoadAtlasDirectory() is not {} directory)return;
        var current=Client.TerritoryType;
        var stop=roadAtlasStop.Token;
        roadAtlasBuild=Task.Run(async ()=>{
            try{
                Directory.CreateDirectory(directory);
                var maps=DataManager.GetExcelSheet<Lumina.Excel.Sheets.Map>()
                    .OrderByDescending(row=>row.TerritoryType.RowId==current);
                foreach(var row in maps){
                    stop.ThrowIfCancellationRequested();
                    var name=row.Id.ToString();
                    if(row.SizeFactor==0 || !name.Contains('/') || File.Exists(Path.Combine(directory,row.RowId+".gz")))continue;
                    var path="ui/map/"+name+"/"+name.Replace("/","")+"_m.tex";
                    try{ReadOrBuildRoadMap(directory,row.RowId,path,row.SizeFactor,row.OffsetX,row.OffsetY);}
                    catch(Exception e){Log.Debug(e,"Could not prepare road map {MapId}",row.RowId);}
                    await Task.Delay(200,stop).ConfigureAwait(false);
                }
            }catch(OperationCanceledException){}catch(Exception e){Log.Debug(e,"Road atlas preparation stopped");}
        },stop);
    }

    private static NavigationRoadMap? ReadOrBuildRoadMap(string? directory,uint id,string path,float size,float x,float z)
    {
        var file=directory==null?null:Path.Combine(directory,id+".gz");
        if(file!=null && File.Exists(file)){
            try{
                using var input=File.OpenRead(file);
                using var gzip=new GZipStream(input,CompressionMode.Decompress);
                using var reader=new BinaryReader(gzip);
                return NavigationRoadMap.Read(reader,size,x,z);
            }catch(IOException){}catch(InvalidDataException){}
        }
        var tex=DataManager.GetFile<TexFile>(path);
        if(tex==null)return null;
        var buffer=tex.TextureBuffer.Filter(0,0,TexFile.TextureFormat.B8G8R8A8);
        var map=NavigationRoadMap.FromRgba(buffer.RawData,buffer.Width,buffer.Height,size,x,z,bgra:true);
        if(file!=null){
            var temporary=file+"."+Guid.NewGuid().ToString("N")+".tmp";
            try{
                Directory.CreateDirectory(directory!);
                using(var output=File.Create(temporary))
                using(var gzip=new GZipStream(output,CompressionLevel.Fastest))
                using(var writer=new BinaryWriter(gzip)){
                    if(map==null)writer.Write(0);else map.Write(writer);
                }
                File.Move(temporary,file,true);
            }catch(IOException){}catch(UnauthorizedAccessException){}
            finally{try{File.Delete(temporary);}catch(IOException){}catch(UnauthorizedAccessException){}}
        }
        return map;
    }
}
