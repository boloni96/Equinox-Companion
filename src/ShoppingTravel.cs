using Dalamud.Bindings.ImGui;
using Dalamud.Game.ClientState.Conditions;
namespace EquinoxCompanion;
public static class ShoppingDestination
{
 public static readonly string[] Cities=["Limsa Lominsa","Gridania","Ul'dah"];
 public static uint Aetheryte(int city)=>city switch{1=>2,2=>9,_=>8};
 public static string Shard(int city,int arrival)=>arrival==0?"":city switch{1=>"Leatherworkers' Guild",2=>"Sapphire Avenue Exchange",_=>"Hawkers' Alley"};
}
public sealed partial class Plugin
{
 private const int ShoppingPreparing = -1;
 private sealed record ShoppingTrip(ulong Character,uint World,int City,string Shard,DateTimeOffset Deadline,int Stage=0,DateTimeOffset NotBefore=default)
 {
  internal ShoppingBoardDeparture Departure { get; } = new();
 }
 private readonly ShoppingTravelGate shoppingTravelGate=new();
 private ShoppingTrip? shoppingTravel;private DateTimeOffset shoppingTravelTick;
 private void DrawShoppingDestination(){
  var city=Math.Clamp(config.ShoppingCity,0,2);var arrival=Math.Clamp(config.ShoppingArrival,0,1);
  ImGui.SetNextItemWidth(160);if(ImGui.Combo("Shopping city",ref city,"Limsa Lominsa\0Gridania\0Ul'dah\0")){config.ShoppingCity=city;config.ShoppingArrival=0;arrival=0;SaveConfiguration();}
  ImGui.SameLine();ImGui.SetNextItemWidth(180);if(ImGui.Combo("Arrival",ref arrival,"Main aetheryte\0"+ShoppingDestination.Shard(city,1)+"\0")){config.ShoppingArrival=arrival;SaveConfiguration();}
  if(shoppingTravel is not null){ImGui.SameLine();if(ImGui.SmallButton("Stop travel"))StopShoppingTrip();}
 }
 private void StopShoppingTrip(){
  if(shoppingTravel is not {} trip)return;
  const string reason="Shopping travel stopped.";
  if(trip.Stage!=ShoppingPreparing && nativeWorldTrip?.Owner=="shopping")StopNativeWorldTravel(reason);
  if(trip.Stage==3 && nativeAethernetTrip!=null)StopNativeAethernet(reason);
  EndShoppingTravel(reason);
 }
 private void BeginShoppingTravel(uint world){
  if(!Player.IsLoaded||Conditions[ConditionFlag.InCombat]||Conditions[ConditionFlag.BetweenAreas]||Conditions[ConditionFlag.BetweenAreas51]){marketTravelStatus="Wait until you are out of combat and loading, then click Travel.";return;}
  marketTravelNext=DateTimeOffset.UtcNow.AddSeconds(2);
  try{
   if(NativeGardenWalking||shoppingTravel is not null||WorkflowTravelActive()){marketTravelStatus="Travel is already in progress.";return;}
   if(Player.CurrentWorld.RowId!=world&&!CanRequestWorldTravel(world,out var rejection)){marketTravelStatus=rejection;return;}
   var city=Math.Clamp(config.ShoppingCity,0,2);var shard=ShoppingDestination.Shard(city,config.ShoppingArrival);
   shoppingTravelGate.Reset();
   shoppingTravel=new(Player.ContentId,world,city,shard,DateTimeOffset.UtcNow.AddMinutes(2),Stage:ShoppingPreparing);
   marketTravelStatus="Preparing shopping travel · checking open windows";
  }catch(Exception){marketTravelStatus="Shopping travel could not start. Check the current game prompt.";}
 }
 private void PrepareShoppingDeparture(ShoppingTrip trip,DateTimeOffset now){
  if(now>trip.Deadline){EndShoppingTravel("Shopping travel timed out before departure. "+marketTravelStatus);return;}
  if(!Player.IsLoaded||Player.ContentId!=trip.Character||Conditions[ConditionFlag.InCombat]||
     Conditions[ConditionFlag.BoundByDuty]||Conditions[ConditionFlag.LoggingOut]||
     Conditions[ConditionFlag.BetweenAreas]||Conditions[ConditionFlag.BetweenAreas51]||
     NativeGardenWalking||WorkflowTravelActive()){
   EndShoppingTravel("Shopping travel cancelled · character, activity or travel changed before departure.");return;
  }
  if(Conditions[ConditionFlag.Casting]||HelperInCutscene()){marketTravelStatus="Waiting for the current action to finish";return;}
  var board=trip.Departure.Check(now,VisibleFollowAddon,
   sellerRun.Running||VenturePostingActive||Conditions[ConditionFlag.OccupiedSummoningBell],
   StorageOperationsPending()||TraderRunning||VisibleFollowAddon("Trade"),Conditions[ConditionFlag.OccupiedInEvent]);
  switch(board.Step){
   case ShoppingBoardStep.Retainer:marketTravelStatus="Waiting for the retainer session to finish";return;
   case ShoppingBoardStep.Confirmation:marketTravelStatus="Resolve the open game prompt · travel will continue automatically";return;
   case ShoppingBoardStep.Busy:marketTravelStatus="Waiting for the inventory or trade to finish";return;
   case ShoppingBoardStep.Close:
    marketTravelStatus="Closing the Market Board before travel";
    RecordTravelPrompt("Shopping travel closing Market Board",new{board.Addon,trip.World});
    CloseSellerAddon(board.Addon!);return;
   case ShoppingBoardStep.Settle:marketTravelStatus="Waiting for the previous interaction to close";return;
   case ShoppingBoardStep.Blocked:EndShoppingTravel("The Market Board did not close. Close it and retry Travel.");return;
  }
  if(WorkflowWait(now) is {} wait){marketTravelStatus=wait;return;}
  var changeWorld=Player.CurrentWorld.RowId!=trip.World;
  if(changeWorld&&!StartNativeWorldTravel(trip.World,"shopping")){EndShoppingTravel(nativeTravelStatus);return;}
  shoppingTravel=trip with{Stage=0,Deadline=now.AddMinutes(10),NotBefore=now.AddSeconds(2)};
  marketTravelStatus=$"Travelling to {ShoppingDestination.Cities[trip.City]}{(trip.Shard.Length>0?" → "+trip.Shard:"")} on the listing's world.";
  if(changeWorld)ShareFollowWorldIntent(trip.World);
 }
 private void EndShoppingTravel(string message){
  shoppingTravel=null;marketTravelStatus=message;RecordTravelPrompt("Shopping journey ended",new{message});
 }
 private bool ShoppingCityArrived(uint id)=>DataManager.GetExcelSheet<Lumina.Excel.Sheets.Aetheryte>().GetRowOrDefault(id)?.Territory.RowId==Client.TerritoryType&&
  Objects.LocalPlayer is {} self&&IndependentCrystalPosition(id) is {} point&&System.Numerics.Vector3.Distance(self.Position,point)<35;
 private void UpdateShoppingTravel(DateTimeOffset now){
  if(shoppingTravel is not {} trip||now<shoppingTravelTick)return;shoppingTravelTick=now.AddMilliseconds(500);
  if(trip.Stage==ShoppingPreparing){
   try{PrepareShoppingDeparture(trip,now);}
   catch(Exception ex){EndShoppingTravel("Shopping departure stopped: "+ex.Message);}
   return;
  }
  if(now>trip.Deadline){StopNativeWorldTravel("Shopping trip timed out");StopNativeAethernet("Shopping trip timed out");EndShoppingTravel("Shopping travel timed out. Export diagnostics to review the last step.");return;}
  if(!Player.IsLoaded){shoppingTravelGate.Ready(now,false);if(nativeWorldTrip==null&&trip.Stage==0)EndShoppingTravel("World travel stopped before login. "+nativeTravelStatus);return;}
  if(Player.ContentId!=trip.Character){StopNativeWorldTravel("Shopping character changed");StopNativeAethernet("Shopping character changed");EndShoppingTravel("Shopping travel cancelled: character changed.");return;}
  if(nativeWorldTrip!=null){marketTravelStatus=nativeTravelStatus;shoppingTravelGate.Ready(now,false);return;}
  if(Player.CurrentWorld.RowId!=trip.World){EndShoppingTravel("World travel stopped before the shopping destination. "+nativeTravelStatus);return;}
  if(Conditions[ConditionFlag.InCombat]){StopNativeAethernet("Combat interrupted shopping");EndShoppingTravel("Shopping travel stopped during combat.");return;}
  if(nativeAethernetTrip!=null){marketTravelStatus=nativeAethernetStatus;return;}
  var ready=!Conditions[ConditionFlag.BetweenAreas]&&!Conditions[ConditionFlag.BetweenAreas51]&&!Conditions[ConditionFlag.Casting]&&!Conditions[ConditionFlag.OccupiedInEvent]&&!LifestreamBusy()&&now>=trip.NotBefore;
  if(!shoppingTravelGate.Ready(now,ready)){marketTravelStatus="Waiting for arrival to settle before continuing to "+ShoppingDestination.Cities[trip.City];return;}
  try{
   var city=ShoppingDestination.Aetheryte(trip.City);
   if(trip.Stage==0){
    if(trip.Shard.Length>0){
     var targetId=ResolveAethernetDestination(trip.Shard,city);
     if(targetId!=0 && Objects.Any(o=>o.ObjectKind==Dalamud.Game.ClientState.Objects.Enums.ObjectKind.Aetheryte &&
         o.BaseId==targetId && TargetWithinInteractionRange(o))){
      EndShoppingTravel("Already at "+trip.Shard+" on "+WorldName(trip.World)+".");return;
     }
    }
    if(ShoppingCityArrived(city)){shoppingTravel=trip with{Stage=2};RecordTravelPrompt("Shopping city confirmed",new{city});return;}
    marketTravelStatus="Teleporting to shopping city · "+ShoppingDestination.Cities[trip.City];
    if(!shoppingTravelGate.MayRequest(now))return;
    if(!RequestNativePublicTeleport(city)){marketTravelStatus="Waiting for the game to accept the shopping-city teleport; continuing automatically";return;}
    shoppingTravel=trip with{Stage=1,NotBefore=now.AddSeconds(3)};shoppingTravelGate.Reset();return;
   }
   if(trip.Stage==1){
    if(!ShoppingCityArrived(city)){marketTravelStatus="Waiting for confirmed arrival in "+ShoppingDestination.Cities[trip.City];return;}
    shoppingTravel=trip with{Stage=2};RecordTravelPrompt("Shopping city confirmed",new{city});return;
   }
   if(trip.Stage==2){
    if(trip.Shard.Length==0){EndShoppingTravel("Arrived at "+ShoppingDestination.Cities[trip.City]+" on "+WorldName(trip.World)+".");return;}
    if(!RequestUnlockedAethernet(ResolveAethernetDestination(trip.Shard,city),out var reason)){EndShoppingTravel("Arrived in the shopping city. "+reason);return;}
    shoppingTravel=trip with{Stage=3};marketTravelStatus="Continuing to "+trip.Shard;return;
   }
   EndShoppingTravel(nativeAethernetSucceeded?"Arrived at "+trip.Shard+" on "+WorldName(trip.World)+".":"Shopping shard travel stopped: "+nativeAethernetStatus);
  }catch(Exception ex){EndShoppingTravel("Shopping travel stopped: "+ex.Message);}
 }
}
