using System.Runtime.CompilerServices;
namespace EquinoxCompanion.Tests;
public static class Adventure155Tests
{
 [ModuleInitializer] public static void Run()
 {
  var automatic=new AdventureTask("f","Fashion Report","Test",true,true,"100/100",true);
  if(AdventurePolicy.CanEdit(automatic))throw new Exception("Automatic completion must be read-only");
  if(!AdventurePolicy.CanEdit(automatic with {ServerConfirmed=false}))throw new Exception("Manual checks remain editable");
  var board=new AdventureBoard("a","g","2026-10-17","garden","Garden",[new("House","Siren","h",1,[automatic])],0,1,Protocol:2);
  var config=new Configuration{CachedAdventures=[board],AdventurePairingHash="hash",SelectedAdventure="a"};
  if(!System.Text.Json.JsonSerializer.Deserialize<Configuration>("{}")!.RetainerAdventureApplyPrices)
    throw new Exception("Existing configurations must default to Seller updates.");
  config.RetainerAdventureApplyPrices=false;
  var snapshot=config.Snapshot();
  if(System.Text.Json.JsonSerializer.Deserialize<Configuration>(System.Text.Json.JsonSerializer.Serialize(snapshot))!.RetainerAdventureApplyPrices)
    throw new Exception("Manual check-only preference must survive reload.");
  var settled=TimeSpan.FromSeconds(4);
  if(!AdventurePolicy.MissingWorkshopOption(3,0,null,settled) || !AdventurePolicy.MissingWorkshopOption(3,1,false,settled) ||
     AdventurePolicy.MissingWorkshopOption(0,0,null,settled) || AdventurePolicy.MissingWorkshopOption(3,0,null,TimeSpan.Zero) ||
     AdventurePolicy.MissingWorkshopOption(3,1,true,settled) || AdventurePolicy.MissingWorkshopOption(3,1,null,settled))
    throw new Exception("Only settled missing or disabled workshop options should trigger fallback.");
  if(snapshot.CachedAdventures!=config.CachedAdventures||snapshot.SelectedAdventure!="a")throw new Exception("Immutable board cache must survive snapshot without per-frame serialization");
  Console.WriteLine("PASS 155 automatic check protection and saved adventure snapshot");
 }
}
