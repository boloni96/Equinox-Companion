using System.Text.Json;
using Lumina.Excel.Sheets;
namespace EquinoxCompanion;
public sealed partial class Plugin
{
    private sealed record RetrievalCatalog(Dictionary<uint,string> Names,Dictionary<uint,uint> Icons,Dictionary<uint,RetrievalRecipe[]> Recipes,RetrievalPreset[] Workshop,Dictionary<uint,RetrievalEntry[]> WorkshopByItem,Dictionary<uint,RetrievalEntry[]> Outfits,Dictionary<uint,RetrievalEntry[]> Categories,Dictionary<uint,WorkshopProject> Projects,Dictionary<RetrievalPreset,uint> WorkshopOutputs);
    private Task<RetrievalCatalog>? retrievalCatalogTask;private RetrievalCatalog? retrievalCatalog;
    private Task<RetainerRetrieval.ArtisanLists>? retrievalArtisanTask;private RetrievalPreset[] retrievalArtisan=[];private string retrievalArtisanNotice="";private bool retrievalArtisanRequested;private string[] retrievalArtisanLive=[];private string retrievalArtisanConnection="";
    private void LoadRetrievalCatalog(){if(retrievalCatalog!=null||retrievalCatalogTask!=null)return;retrievalCatalogTask=Task.Run(()=>{
        var names=DataManager.GetExcelSheet<Item>().Where(x=>x.RowId>0&&!string.IsNullOrWhiteSpace(x.Name.ToString())).ToDictionary(x=>x.RowId,x=>x.Name.ToString());
        var recipes=DataManager.GetExcelSheet<Recipe>().Where(r=>r.Number>0&&r.ItemResult.RowId>0&&r.AmountResult>0).Select(r=>new RetrievalRecipe(r.RowId,r.ItemResult.RowId,r.AmountResult,Enumerable.Range(0,r.Ingredient.Count).Where(i=>r.Ingredient[i].RowId>0&&r.AmountIngredient[i]>0).Select(i=>new RetrievalEntry(r.Ingredient[i].RowId,names.GetValueOrDefault(r.Ingredient[i].RowId,"Item"),r.AmountIngredient[i])).ToArray(),r.CraftType.Value.Name.ToString())).GroupBy(r=>r.ItemId).ToDictionary(g=>g.Key,g=>g.ToArray());
        var workshopOutputs=new Dictionary<RetrievalPreset,uint>(ReferenceEqualityComparer.Instance);
        var projects=new Dictionary<uint,WorkshopProject>();var workshop=new List<RetrievalPreset>();var workshopByItem=new Dictionary<uint,RetrievalEntry[]>();foreach(var project in DataManager.GetExcelSheet<CompanyCraftSequence>()){
            var result=project.ResultItem.RowId;
            if(result==0)continue;
            var rows=new List<RetrievalEntry>();
            var phases=new List<WorkshopSupply[]>();
            var components=new List<WorkshopComponent>();
            foreach(var part in project.CompanyCraftPart.Where(x=>x.RowId>0))
            {
                int first=phases.Count;
                foreach(var process in part.Value.CompanyCraftProcess.Where(x=>x.RowId>0))
                {
                    var phaseRows=new List<WorkshopSupply>();
                    var step=process.Value;
                    for(var i=0;i<step.SupplyItem.Count;i++)
                    {
                        var supply=step.SupplyItem[i];
                        if(supply.RowId==0)continue;
                        var id=supply.Value.Item.RowId;
                        var count=checked(step.SetQuantity[i]*step.SetsRequired[i]);
                        if(id==0||count<=0)continue;
                        var name=names.GetValueOrDefault(id,"Item");
                        rows.Add(new(id,name,count));
                        phaseRows.Add(new(id,name,step.SetQuantity[i],step.SetsRequired[i]));
                    }
                    if(phaseRows.Count>0)phases.Add(phaseRows.ToArray());
                }
                if(phases.Count>first)components.Add(new(part.Value.CompanyCraftType.Value.Name.ToString(),phases.Count-first));
            }
            if(rows.Count==0)continue;
            projects[result]=new(project.RowId,result,names.GetValueOrDefault(result,"Workshop project"),
                phases.ToArray(),project.CompanyCraftDraftCategory.RowId,project.CompanyCraftType.RowId)
            {
                Components=components.ToArray(),
                Singular=WorkshopPolicy.NormalizePrompt(project.ResultItem.Value.Singular.ToString())
            };
            var supplies=RetainerRetrieval.Combine(rows).Select(e=>e with{ReadyMaterial=true}).ToArray();
            workshopByItem[result]=supplies;
            workshop.Add(new(names.GetValueOrDefault(result,"Workshop "+project.RowId)+" · turn-ins",supplies));
            workshopOutputs[workshop[^1]]=result;
        }
        var shark=workshop.Where(p=>p.Name.StartsWith("Shark-class ",StringComparison.OrdinalIgnoreCase)).ToArray();if(shark.Length==4)workshop.Add(new("Shark-class submarine (all 4 parts) · turn-ins",RetainerRetrieval.Combine(shark.SelectMany(p=>p.Items))));
        var outfits=new Dictionary<uint,RetrievalEntry[]>();
        foreach(var set in DataManager.GetExcelSheet<MirageStoreSetItem>()){
            if(!names.ContainsKey(set.RowId))continue;
            var ids=new[]{set.MainHand.RowId,set.OffHand.RowId,set.Head.RowId,set.Body.RowId,set.Hands.RowId,set.Legs.RowId,set.Feet.RowId,set.Earrings.RowId,set.Necklace.RowId,set.Bracelets.RowId,set.Ring.RowId}.Where(id=>id>0&&id!=set.RowId&&names.ContainsKey(id)).Distinct().ToArray();
            if(ids.Length>0)outfits[set.RowId]=ids.Select(id=>new RetrievalEntry(id,names[id],1)).ToArray();}
        return new RetrievalCatalog(names,DataManager.GetExcelSheet<Item>().Where(x=>x.RowId>0).ToDictionary(x=>x.RowId,x=>(uint)x.Icon),recipes,workshop.OrderBy(x=>x.Name).ToArray(),workshopByItem,outfits,DataManager.GetExcelSheet<Item>().Where(x=>names.ContainsKey(x.RowId)).GroupBy(x=>GearCategorySelection.Category(x.ItemUICategory.RowId,x.LevelEquip,x.EquipSlotCategory.RowId>0)).ToDictionary(g=>g.Key,g=>g.Select(x=>new RetrievalEntry(x.RowId,names[x.RowId],1)).ToArray()),projects,workshopOutputs);});}
    private RetrievalEntry? ResolveRetrievalItem(string name){if(retrievalCatalog==null)return null;if(uint.TryParse(name,out var id)&&retrievalCatalog.Names.TryGetValue(id,out var text))return new(id,text,1);var matches=retrievalCatalog.Names.Where(x=>x.Value.Equals(name,StringComparison.OrdinalIgnoreCase)).Take(2).ToArray();return matches.Length==1?new(matches[0].Key,matches[0].Value,1):null;}
    private void LoadRetrievalArtisan(){if(retrievalCatalog==null||retrievalArtisanTask!=null)return;
        using var timing=TimeStage("Organizer: Artisan lists");
        var path=Path.Combine(Pi.ConfigFile.DirectoryName!,"Artisan.json");
        var catalog=retrievalCatalog;
        retrievalArtisanLive=[];
        try{retrievalArtisanLive=Pi.GetIpcSubscriber<Dictionary<int,string>>("Artisan.GetLists").InvokeFunc().Values.Distinct().Order().ToArray();retrievalArtisanConnection="Artisan reports "+retrievalArtisanLive.Length+" live lists";}
        catch{retrievalArtisanConnection="Live Artisan list connection unavailable; reading saved files";}
        var premadePath=Path.Combine(Pi.ConfigFile.DirectoryName!,"Artisan","PremadeCraftsV2.dat");
        retrievalArtisanRequested=true;retrievalArtisanNotice="Reading saved Artisan lists…";
        retrievalArtisanTask=Task.Run(()=>{
            // Index only the immutable recipe catalog. IPC and game data remain on the framework thread.
            var recipes=catalog.Recipes.Values.SelectMany(x=>x).ToDictionary(x=>x.Id);
            var names=catalog.Names;
            var presets=new List<RetrievalPreset>();var warnings=new List<string>();
            foreach(var file in new[]{path,premadePath})
            {
                if(!File.Exists(file)){if(file==path)warnings.Add("Artisan.json not found beside Companion configuration.");continue;}
                try{if(new FileInfo(file).Length>32*1024*1024)throw new IOException("File exceeds 32 MB.");
                    var read=RetainerRetrieval.ReadArtisan(File.ReadAllText(file),recipes,names);presets.AddRange(read.Lists.Select(p=>p with{ArtisanPreset=file==premadePath}));warnings.AddRange(read.Warnings);}
                catch(Exception e){warnings.Add(Path.GetFileName(file)+": "+e.Message);}
            }
            return new RetainerRetrieval.ArtisanLists(presets.ToArray(),warnings.ToArray());
        });
    }
}
