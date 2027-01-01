using System.Numerics;
using Dalamud.Bindings.ImGui;
namespace EquinoxCompanion;
public sealed partial class Plugin
{
 private static string EquinoxWindowLabel(string name)=>name=="Gil Trader"?"Gil & Item Trader":name=="Planting"?"Gardening":name;
 private Action? windowFooter;
 private string windowStatus="";
 private readonly Dictionary<System.Reflection.MethodInfo,string> windowPerformanceLabels=[];
 // One shared footer: actions and status on the left, launcher on the right.
 private void DrawWindowWithLauncher(Action content, string? sectionId = null, ImGuiWindowFlags contentFlags = ImGuiWindowFlags.None)
 {
  RememberItemMenuWindow();windowFooter=null;windowStatus="";
  var height=Math.Max(32,ImGui.GetFrameHeight());
  var start=ImGui.GetCursorPos();var available=ImGui.GetContentRegionAvail();
  var contentHeight=Math.Max(1,available.Y-height-ImGui.GetStyle().ItemSpacing.Y);
  var visible=ImGui.BeginChild("EquinoxWindowContent",new Vector2(0,contentHeight),false,contentFlags);
  try
  {
   if(visible)
   {
    if(!windowPerformanceLabels.TryGetValue(content.Method,out var stage))windowPerformanceLabels[content.Method]=stage="Window: "+(content.Method.Name switch
    {
     "DrawAdventure"=>"Adventure","DrawGardenPlansWindow"=>"Gardening","DrawBidSearch"=>"Housing bids",
     "DrawMarketSearch"=>"Where is it cheapest?","DrawItemSearch"=>"Do I already have it?",
     "DrawContent"=>content.Target?.GetType().Name switch {"FashionReportWindow"=>"Fashion Report","WelcomeWindow"=>"Welcome","NewCharacterWindow"=>"New character",var type=>type??"Content"},var name=>name
    });
    var started=System.Diagnostics.Stopwatch.GetTimestamp();
    try{if(sectionId is null)content();else DrawCompanionSection(sectionId, content);}finally{RecordPerformanceElapsed(stage,started);}
   }
  }
  finally{ImGui.EndChild();}
  ImGui.SetCursorPos(new Vector2(start.X,start.Y+contentHeight+ImGui.GetStyle().ItemSpacing.Y));
  if(windowFooter is {} footer){footer();ImGui.SameLine();}
  if(windowStatus.Length>0){
   var remaining=WindowSizePolicy.StatusWidth(ImGui.GetContentRegionAvail().X,height,ImGui.GetStyle().ItemSpacing.X,ImGui.GetFontSize());
   if(remaining>12){var shown=BoundedUiText.Fit(windowStatus,remaining,text=>ImGui.CalcTextSize(text).X);ImGui.TextUnformatted(shown);if(ImGui.IsItemHovered())ImGui.SetTooltip(BoundedUiText.Prefix(windowStatus,4096));ImGui.SameLine();}
  }
  DrawWindowLauncher();
 }
 private void DrawWindowLauncher()
 {
  var width=Math.Max(32,ImGui.GetFrameHeight());
  var available=ImGui.GetContentRegionAvail().X;
  ImGui.SetCursorPosX(ImGui.GetCursorPosX()+WindowSizePolicy.LauncherOffset(available,width,ImGui.GetFontSize()));
  var launcherAt=ImGui.GetCursorScreenPos();
  if(ImGui.InvisibleButton("Open windows##GoddessOptions",new Vector2(width)))ImGui.OpenPopup("EquinoxWindows");
  if(ImGui.IsItemHovered())ImGui.SetTooltip("Open windows · Adventure, market, items, housing and more");
  GardenImage("assets/category-icons/options.png",launcherAt,new Vector2(width));
  if(!ImGui.BeginPopup("EquinoxWindows"))return;
  ImGui.TextDisabled("OPEN A WINDOW");ImGui.Separator();
  void Row(string name,string command,string icon,Action open,bool isOpen=false){
   if(isOpen || !OptionalToolAvailable(name))return;
   var compact=GoddessAppearance||welcomeWindow.IsOpen;
   var size=ImGui.GetTextLineHeight()*(compact?1.2f:1.65f);var at=ImGui.GetCursorScreenPos();ImGui.Dummy(new Vector2(size));
   if(name=="Auto Ventures")DrawVentureIcon(at,new Vector2(size));
   else GardenImage("assets/category-icons/"+icon+".png",at,new Vector2(size));
   ImGui.SameLine();if(ImGui.Selectable(EquinoxWindowLabel(name)+"###"+name,false,ImGuiSelectableFlags.None,new Vector2(compact?ImGui.GetFontSize()*12:250,size))){open();ImGui.CloseCurrentPopup();}if(ImGui.IsItemHovered())ImGui.SetTooltip(command);
  }
  Row("Companion","/equinox","characters",()=>{visible=true;mainWindow.IsOpen=true;},mainWindow.IsOpen);
  Row("Testing checklist","/eqtests · /equinox tests","adventure",OpenTesting,testingWindow.IsOpen);
  Row("Events","/eqevents · active and upcoming events","adventure",OpenQuestEvents,false);
  Row("Keybound Brawler","/eqkeybound · typing and rewards","adventure",OpenKeybound,keyboundWindow.IsOpen);
  Row("Helper","/eqhelper · /eqfollow · FollowThem and quest assistance","adventure",()=>companionHelperWindow.IsOpen=true,companionHelperWindow.IsOpen);
  Row("Emote bar","/emotebar","characters",OpenEmoteBar,config.EmoteBarVisible);
  Row("Auto Ventures","/venture · /ventures","retriever-goddess",OpenVentures,ventureWindow.IsOpen);
  Row("Submarines","/submarines · /submarine · /sub","submarines",OpenSubmarines,submarineWindow.IsOpen);
  Row("Adventure","/adventure","adventure",OpenAdventure,adventureWindow.IsOpen);
  Row("Where is it cheapest?","/whereischeap","market-search",()=>OpenMarketSearch(""),marketWindow.IsOpen);
  Row("Equinox Market","/eqmarket · paired listings, history and earnings","market",OpenEquinoxMarket,equinoxMarketWindow.IsOpen);
  Row("Equinox Organizer","/eqorganizer · inventory, plans, transfers and retainer organization",GoddessAppearance?"retriever-goddess":"retriever",OpenRetriever,retrieverWindow.IsOpen);
  Row("Item Delivery","/eqtrade delivery · shared account deliveries","sharing",OpenItemDelivery,deliveryWindow?.IsOpen==true);
  Row("Gil Trader","/eqtrade · send or receive gil and tradable bag items","gil-trader",OpenGilTrader,gilTraderWindow.IsOpen);
  if(config.Seller.Enabled)Row("Equinox Seller","/eqseller · check and update retainer prices","seller",OpenEquinoxSeller,sellerWindow.IsOpen);
  Row("Do I already have it?","/doihaveit","item-search",()=>OpenItemSearch(""),itemSearchWindow.IsOpen);
  Row("Housing bids","/bid","housing-bids",OpenBidSearch,bidWindow.IsOpen);
  ImGui.Separator();
  Row("Gardening guide","/gardening","gardening",()=>OnPlantingCommand("/gardening",""),plantingWindow.IsOpen);
  Row("Fashion Report","/fashionr","fashion-report",()=>OnFashionCommand("/fashionr",""),fashionWindow.IsOpen);
  Row("Journal","Open the paired Journal in your browser","characters",()=>Dalamud.Utility.Util.OpenLink("https://equinoxjournal.pages.dev/#adventure"));
  Row("Welcome & guide","Companion guide","characters",()=>welcomeWindow.IsOpen=true,welcomeWindow.IsOpen);
  Row("Settings","Open Companion settings","options",OpenSettings);
  if(registrationSnapshot is {} snapshot && Player.IsLoaded && snapshot.Actor.ContentId==Player.ContentId.ToString())
   Row("New character","/equinox register","characters",()=>registrationWindow.IsOpen=true,registrationWindow.IsOpen);
  ImGui.EndPopup();
 }
}



