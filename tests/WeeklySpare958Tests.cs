using System.IO.Compression;
using System.Text.Json;
using EquinoxCompanion;
using W=EquinoxCompanion.WeeklySparePlan;

internal static class WeeklySpare958Tests
{
    internal static async Task Run(string folder)
    {
        int checks=0;
        void Check(bool ok,string why)
        {
            if(!ok)throw new InvalidOperationException("Swap spares · "+why);
            checks++;
        }
        var options=new JsonSerializerOptions{PropertyNamingPolicy=JsonNamingPolicy.CamelCase,WriteIndented=true};
        bool collision=false;
        try{JsonSerializer.SerializeToElement(new{Waiting="#4 R45",waiting=new uint[]{21795}},options);}
        catch(InvalidOperationException){collision=true;}
        Check(collision,"reproduce the old camel-case name collision");

        var audit=new AutomationReport(DateTimeOffset.UnixEpoch);
        var parts=Enumerable.Range(1,40).ToDictionary(i=>(ushort)i,i=>(uint)(1000+i));
        var names=parts.Values.ToDictionary(i=>i,i=>"Part "+i);
        names[1015]="Coelacanth hull";names[1004]="Shark stern";
        W.Summary empty=new([],[],[],false);
        W.Summary shortfall=new([],[],[1004],false);
        var complete=new WeeklySpareCheck(empty,empty,"","",true,[]);
        var missing=complete with{Current=shortfall,Next=shortfall};
        var inactive=complete with{Hold="Enable four submarines",StockVerified=false};
        var blocked=complete with{Next=new([],[],[],true)};
        var uncertain=missing with{StockVerified=false};
        var rank=missing with{RankWait="#4 R45"};
        Check(missing.Need.SequenceEqual(new uint[]{1004}) && missing.Verified,"same spare is shared between weeks");
        Check(!rank.Verified && !uncertain.Verified && uncertain.CheckStock && !blocked.Complete && !inactive.Complete,
            "rank, incomplete inventory, failed planning and holds are distinct");
        Check(complete.Status(false)=="No temporary parts needed" && missing.Status(false)=="Missing spares" &&
            rank.Status(false)=="Projected shortage" && blocked.Status(false).StartsWith("Unresolved") &&
            uncertain.Status(false).StartsWith("Possible shortage"),"zero, shortage, forecast and unknown outcomes");

        var kit=SubmarineProgression.GilKit();
        WorkshopFitSelection[] fits=[
            new("fleet","One",0,1,[23,24,5,34],kit),new("fleet","Two",1,2,[23,24,37,34],kit),
            new("fleet","Three",2,3,[23,24,37,34],[15,4,5,10]),new("fleet","Four",3,4,[15,4,1,2],[15,4,5,6])];
        var released=W.LooseAfterFit(fits);
        Check(released.SequenceEqual(new ushort[]{1,2}),"deduct the bow reused for leveling first");
        var refit=new WeeklySpareCheck(empty,new([1,2,4],[15],[],false),"","#4 R45",false,released);
        var reuse=refit with{Next=new([1,2],[],[],false)};
        Check(refit.CheckStock && !refit.RefitOnly && refit.BagParts.SequenceEqual(new ushort[]{4}) &&
            refit.ChestParts.SequenceEqual(new ushort[]{15}) && reuse.RefitOnly && !reuse.CheckStock,
            "separate the operator and chest from reusable parts");
        var stock=new WeeklySpareCheck.Details("fleet","Operator","Bags incomplete",3,12,[],[],false,false);
        var after=stock with{Refit=true,Fits=fits,ChestTabs=new(){{1015,[2,5]}}};
        void Add(string name,WeeklySpareCheck result,bool projected=false)
        {
            audit.Forecast("Submarines",name,()=>result.Describe(projected?after:stock,parts,names,
                [1001],projected?[]:[1004],[("Carrier",new uint[]{1002})]));
        }
        Add("Live shortage",missing);
        Add("Rank preview",rank);
        Add("Blocked shift",blocked);
        Add("Incomplete bags",uncertain);
        Add("No swaps",complete);
        for(int i=5;i<39;i++)Add("Waiting "+i,inactive);
        Add("Workshop selection",refit,true);
        for(int i=1;i<9;i++)Add("Refit "+i,reuse,true);

        var zip=Path.Combine(folder,"spares.zip");
        var result=await DiagnosticExportWriter.Start(zip,new{schemaVersion=10},options,()=>[],()=>[],audit);
        Check(result.Error==null && result.Path==zip,"publish diagnostic archive");
        using var archive=ZipFile.OpenRead(zip);
        using var input=archive.GetEntry("spares.json")!.Open();
        using var json=JsonDocument.Parse(input);
        var rows=json.RootElement.GetProperty("automationPlan").GetProperty("entries").EnumerateArray()
            .Select(e=>e.GetProperty("data")).ToArray();
        Check(rows.Length==48 && rows.All(r=>!r.TryGetProperty("unavailable",out _) &&
            r.TryGetProperty("current",out _) && r.TryGetProperty("next",out _)),"39 live and nine refit rows survive export");
        Check(rows[1].GetProperty("rankWait").GetString()=="#4 R45" &&
            rows[1].GetProperty("lastLiveRequest")[0].GetUInt32()==1004 &&
            rows[39].GetProperty("lastLiveRequest").GetArrayLength()==0,"separate the rank wait and last live request");
        Check(rows[0].GetProperty("missing").GetArrayLength()==1 && rows[0].GetProperty("verified").GetBoolean() &&
            !rows[2].GetProperty("complete").GetBoolean() && !rows[3].GetProperty("verified").GetBoolean() &&
            !rows[5].GetProperty("complete").GetBoolean(),"held and blocked jobs never report confirmed coverage");
        Check(rows[39].GetProperty("projected").GetBoolean() && rows[39].GetProperty("checkStock").GetBoolean() &&
            rows[39].GetProperty("chestParts")[0].GetString()=="Coelacanth hull · tab 2/5" &&
            rows[39].GetProperty("bagParts").GetString()=="Shark stern" &&
            rows[39].GetProperty("fittedChanges").GetArrayLength()==4 && rows[40].GetProperty("refitOnly").GetBoolean(),
            "preserve refits and specific source checks");
        using var reader=new StreamReader(archive.GetEntry("PLAN-CHECK.txt")!.Open());
        var text=await reader.ReadToEndAsync();
        Check(!text.Contains("Unavailable (") && text.Contains("Last live spare request · Shark stern") &&
            text.Contains("Verify bags · Shark stern / FC chest · Coelacanth hull · tab 2/5") &&
            text.Contains("Covered by parts released after fitting") && text.Contains("This week") && text.Contains("Next week"),
            "human-readable summary preserves evidence");
        Console.WriteLine($"PASS 958 Swap spares · {checks} checks · old collision reproduced · 39 current + 9 projected ZIP entries");
    }
}
