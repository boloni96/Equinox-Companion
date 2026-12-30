using System.IO.Compression;
using System.Runtime.CompilerServices;
using System.Text.Json;
using EquinoxCompanion;

internal static class HouseRouteReport1010Tests
{
    [ModuleInitializer] internal static void Run()
    {
        int checks=0;
        void Check(bool ok,string label)
        {
            if(!ok)throw new InvalidOperationException("Local house reports · "+label);
            checks++;
        }
        const long now=1_800_000_000;
        const string name="Willow Vale",other="Hazel Grove";
        const string outside="Entrance forward step stopped: OutsideCorridor";
        const string fc="inside the FC workshop · "+outside;
        const string home="inside the private house · No walkable ground beneath the character after 10s";
        var folder=Directory.CreateTempSubdirectory();
        string directory=folder.FullName;
        var options=new JsonSerializerOptions{PropertyNamingPolicy=JsonNamingPolicy.CamelCase,
            DefaultIgnoreCondition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull};
        string door=HouseRouteBook.Key(408,979,7,23,false);
        string key2=HouseRouteBook.Key(408,979,7,42,false);
        var house=new Address("id",408,979,7,23,0,false,false);
        HouseObservation Entry(long at,string actor="101",string who=name,Address? address=null)=>
            new("event",DateTimeOffset.FromUnixTimeSeconds(at),"house.entered",new(actor,who,408,408),address??house);
        object Stop(long at,string status=outside,ulong character=101,string kind="navigation-stopped")=>
            new{at=DateTimeOffset.FromUnixTimeSeconds(at),character,kind,status};
        void Write(long at,VentureLog?[]? logs=null,HouseObservation?[]? visits=null,object[]? stops=null,
            int schemaVersion=10,string mode="local-diagnostics",bool broken=false,bool plan=false,bool oversized=false)
        {
            var exportedAt=DateTimeOffset.FromUnixTimeSeconds(at);
            var reportId=Guid.NewGuid().ToString("N");
            const string pluginVersion="0.5.1.1005";
            var stem=$"equinox-test-{exportedAt:yyyyMMdd-HHmmss}Z-v{pluginVersion}-{reportId}";
            using var zip=ZipFile.Open(Path.Combine(directory,stem+".zip"),ZipArchiveMode.Create);
            if(plan)zip.CreateEntry("PLAN-CHECK.txt");
            using var stream=zip.CreateEntry(stem+".json",CompressionLevel.Fastest).Open();
            if(broken){stream.Write("{"u8);return;}
            JsonSerializer.Serialize(stream,new{schemaVersion,mode,exportedAt,reportId,pluginVersion,
                autoVentures=logs==null && schemaVersion==9?null:new{history=logs??[]},
                houseObservations=visits??[],keyboundRunHistory=new{history=stops??[]}},
                options);
            if(oversized)
            {
                // Valid JSON with highly compressible trailing whitespace.
                var spaces=new byte[65536];
                Array.Fill(spaces,(byte)' ');
                for(int i=0;i<512;i++)stream.Write(spaces);
            }
        }
        HouseRouteReports Read()=>HouseRouteReportReader.Read(directory,now);
        try
        {
            Check(HouseRouteReportReader.Read(Path.Combine(folder.FullName,"missing"),now).Files==0,"missing folder");
            Write(now-30*86400-1);
            Write(now+1);
            Write(now-9,schemaVersion:999);
            Write(now-8,mode:"local-performance");
            Write(now-7,broken:true);
            File.WriteAllText(Path.Combine(folder.FullName,"equinox-test-20270115-075959Z-vbad.zip"),"broken");
            Check(Read().Files==0,"ignore unrelated, corrupt, future and stale reports");
            Write(now-6,oversized:true);
            Check(Read().Files==0,"ignore oversized reports even when the ZIP is small");
            var problem=new VentureLog(now-200,name,fc);
            Write(now-60,[problem,new(now-201,name,home),new(now-301,name,"No Summoning Bell available"),
                new(now-30*86400-1,name,fc),new(now-10,name,home),new(now-195,name,"Skipped · "+fc),null],
                [Entry(now-190),Entry(now-100,"102",other),Entry(now-191,address:house with{Plot=42})],
                [Stop(now-200)],plan:true);
            Write(now-1,[problem with{Quantity=3},problem with{At=now-201},problem with{Character=other},
                new(now-300,name,"inside the FC workshop · Saved route stopped by your movement.")],
                [Entry(now-190),Entry(now-70),Entry(now-30,address:house with{Workshop=true}),
                Entry(now-30,address:house with{Apartment=true}),Entry(now-30,address:house with{Room=1}),
                Entry(now-30,address:house with{Plot=0}),Entry(now-30) with{Kind="house.observedInside"},null],
                [Stop(now-200),Stop(now-90,"Forward entry blocked · finding the estate entrance…"),
                Stop(now-89,"Door approach blocked · trying a different angle"),Stop(now-102,character:102)]);
            var read=Read();
            Check(read.Files==2 && read.History.Length==4 && read.History.Contains(problem) &&
                read.History.Count(l=>l.At==now-201)==2,"merge overlapping reports by character, second and message");
            Check(read.Entries.Count==3 && read.Entries[(name,door)]==now-70 &&
                read.Entries[(name,key2)]==now-191 && read.Entries[(other,door)]==now-100,
                "keep the latest actual estate entry for each character and plot");
            Check(read.Recovered.Length==2 && read.Recovered.Contains((name,door,now-70)) &&
                read.Recovered.Contains((other,door,now-100)),"unique character crossings within 20 seconds, once each");
            Write(now,visits:[Entry(now-500),Entry(now-600),Entry(now-700),Entry(now-800),Entry(now-900)],
                stops:[Stop(now-535),Stop(now-610,character:102),Stop(now-705,kind:"other"),
                    Stop(now-801,"Navigation stopped by your movement."),
                    Stop(now-920,"Door approach blocked · trying a different angle")]);
            read=Read();
            Check(read.Recovered.Length==3 && read.Recovered.Contains((name,door,now-900)),
                "ignore another actor, two possible plots, a later trip and unrelated stops");
            directory=folder.CreateSubdirectory("older").FullName;
            Write(now-20,visits:[Entry(now-70)],stops:[Stop(now-80)],schemaVersion:9);
            Write(now-10,[problem],schemaVersion:9);
            read=Read();
            Check(read.Files==2 && read.History.Single()==problem && read.Recovered.Single()==(name,door,now-70),
                "read older reports with and without Auto Ventures");
            directory=folder.CreateSubdirectory("limit").FullName;
            Write(now-2000,[new(now-2001,name,fc)]);
            for(int i=0;i<160;i++)Write(now-1000-i);
            read=Read();
            Check(read.Files==160 && read.History.Length==0,"inspect only the newest 160 candidate ZIP files");
        }
        finally{folder.Delete(recursive:true);}
        Console.WriteLine($"PASS Companion 1010 · {checks} local house report checks");
    }
}
