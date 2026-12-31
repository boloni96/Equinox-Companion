using System.Text;
using System.IO.Compression;
using Newtonsoft.Json;
namespace EquinoxCompanion;
internal static class ConfigurationFile
{
    // One cache per single background writer. Snapshots already share the
    // published, immutable SyncEvent instances. Never reuse by event ID or date.
    internal sealed class HistoryCache
    {
        internal const int BlockSize=64;
        private const int MaxBytes=32*1024*1024;
        private sealed record Block(SyncEvent[] Rows,byte[] Bytes,int Length)
        {
            internal bool Matches(List<SyncEvent> rows,int start)
            {
                for(int i=0;i<Rows.Length;i++)
                    if(!ReferenceEquals(Rows[i],rows[start+i]))return false;
                return true;
            }
        }
        private readonly List<Block> blocks=[];
        internal int Hits {get;private set;}
        internal int Bytes {get;private set;}
        internal void Clear(){blocks.Clear();Bytes=Hits=0;}

        // Only complete blocks are cached. The tail and every other field
        // (including queue progress, inventory and settings) always read fresh.
        internal void Write(List<SyncEvent> rows,Stream output)
        {
            Hits=0;
            int index=0;
            using var scratch=new MemoryStream();
            using var packed=new MemoryStream();
            var encoder=Serializer();
            for(int start=0;start<rows.Count;start+=BlockSize)
            {
                if(start!=0)output.WriteByte((byte)',');
                int count=Math.Min(rows.Count-start,BlockSize);
                if(count==BlockSize && index<blocks.Count && blocks[index].Matches(rows,start))
                {
                    var block=blocks[index++];
                    using var source=new MemoryStream(block.Bytes,writable:false);
                    using var inflate=new ZLibStream(source,CompressionMode.Decompress);
                    long before=output.Position;
                    inflate.CopyTo(output,32768);
                    if(output.Position-before!=block.Length)throw new InvalidDataException("Incomplete history block");
                    Hits++;
                    continue;
                }
                if(index<blocks.Count)Trim(index);
                var slice=new SyncEvent[count];
                rows.CopyTo(start,slice,0,count);
                scratch.SetLength(0);
                using(var text=new StreamWriter(scratch,new UTF8Encoding(false),4096,leaveOpen:true))
                using(var json=new JsonTextWriter(text){CloseOutput=false})encoder.Serialize(json,slice);
                var data=scratch.GetBuffer().AsSpan(0,checked((int)scratch.Length));
                if(data.Length<3 || data[0]!='[' || data[^1]!=']')throw new InvalidDataException("Unexpected history format");
                data=data[1..^1];
                output.Write(data);
                if(count!=BlockSize || index!=start/BlockSize || Bytes>=MaxBytes)continue;
                packed.SetLength(0);
                using(var zip=new ZLibStream(packed,CompressionLevel.Fastest,leaveOpen:true))zip.Write(data);
                if(packed.Length>MaxBytes-Bytes)continue;
                blocks.Add(new(slice,packed.ToArray(),data.Length));
                Bytes+=(int)packed.Length;
                index++;
            }
            Trim(index);
        }
        private void Trim(int keep)
        {
            for(int i=keep;i<blocks.Count;i++)Bytes-=blocks[i].Bytes.Length;
            if(keep<blocks.Count)blocks.RemoveRange(keep,blocks.Count-keep);
        }
    }

    // Json.NET owns the enclosing document and array delimiters. Flush its
    // text buffer before streaming the UTF-8 array body into the same file.
    private sealed class HistoryWriter(HistoryCache cache,Stream output):JsonConverter<List<SyncEvent>>
    {
        public override bool CanRead=>false;
        public override List<SyncEvent>? ReadJson(JsonReader reader,Type type,List<SyncEvent>? value,bool exists,JsonSerializer serializer)
            =>throw new NotSupportedException();
        public override void WriteJson(JsonWriter writer,List<SyncEvent>? rows,JsonSerializer serializer)
        {
            if(rows==null){writer.WriteNull();return;}
            writer.WriteStartArray();
            writer.Flush();
            cache.Write(rows,output);
            writer.WriteEndArray();
        }
    }
    private static JsonSerializer Serializer()=>JsonSerializer.Create(new JsonSerializerSettings{
        TypeNameAssemblyFormatHandling=TypeNameAssemblyFormatHandling.Simple,
        TypeNameHandling=TypeNameHandling.Objects,
    });
    internal static void Save(string path,Configuration configuration,HistoryCache? cache=null)
    {
        if(cache!=null && configuration.Discoveries is { Count: >= HistoryCache.BlockSize })
        {
            try{SaveAtomic(path,configuration,cache);return;}
            catch(Exception e) when(e is InvalidDataException or JsonException or OverflowException or OutOfMemoryException)
            {
                // Failed optimizations must never replace the last good save.
                cache.Clear();
            }
        }
        else cache?.Clear();
        SaveAtomic(path,configuration,null);
    }
    private static void SaveAtomic(string path,Configuration configuration,HistoryCache? cache)
    {
        AtomicConfigurationFile.Write(path,stream=>{
            using var text=new StreamWriter(stream,new UTF8Encoding(false),65536,leaveOpen:true);
            using var writer=new JsonTextWriter(text){CloseOutput=false,Formatting=Formatting.None};
            // Match Dalamud's config format, but without SerializeObject/StringBuilder/WriteAllText.
            var serializer=Serializer();
            if(cache!=null)serializer.Converters.Add(new HistoryWriter(cache,stream));
            serializer.Serialize(writer,configuration);writer.Flush();text.Flush();
        });
    }
    internal static Configuration? Load(string path)
    {
        if(!File.Exists(path))return null;
        using var stream=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read,65536,FileOptions.SequentialScan);
        using var text=new StreamReader(stream,Encoding.UTF8,true,65536);
        using var reader=new JsonTextReader(text);
        // Concrete typed loading also reads existing Dalamud files and ignores obsolete
        // assembly-version metadata after a plugin update, without loading a giant string.
        return JsonSerializer.Create(new JsonSerializerSettings{TypeNameHandling=TypeNameHandling.None}).Deserialize<Configuration>(reader);
    }
}
