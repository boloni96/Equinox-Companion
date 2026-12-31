using Dalamud.Game.Text.SeStringHandling;
using Lumina.Excel.Sheets;
using Lumina.Text.ReadOnly;

namespace EquinoxCompanion;
public sealed partial class Plugin
{
    private const uint FlightCeilingMessage=846;
    private int flightCeilingSignal;
    private string? localizedCeilingText;
    private string lastWorkflowError="";
    private DateTimeOffset lastWorkflowErrorAt;

    private void OnWorkflowErrorToast(ref SeString message,ref bool isHandled)=>
        ObserveWorkflowError(message.TextValue,"error toast");

    private void ObserveWorkflowError(string message,string source)
    {
        itemTrade.ObserveRangeError(message,DateTimeOffset.UtcNow);
        if(nativeWorldTrip is {Owner:"delivery-round",CarrierRoute:not null} visit &&
           DeliveryDetour.Rejected(visit.Stage,visit.SelectingVisit,visit.TransferCommitted,message))
            visit.VisitRejected=true;
        if(itemTrade.DeliveryOwned && itemTrade.Owner is {} trade && CollectingDelivery &&
           itemTrade.Stage is (ItemTradeStage.Locking or ItemTradeStage.Confirming or ItemTradeStage.Settling) &&
           itemTrade.Offer.Length>0 && CollectionPolicy.SpaceMessage(message.Trim(),itemTrade.Sending))
            collectionSpaceFailure=new(trade,itemTrade.Trades,DateTimeOffset.UtcNow);
        ObserveBellMessage(message);
        if(ventureRun is {Stage:VStage.Posting,Posting:{Phase:PostPhase.Open,Piece:not null,Editor:0} post} run &&
            Player.IsLoaded && Player.ContentId==run.Owner)
            post.Opening.Reject(message,DateTimeOffset.UtcNow);
        if (workshopRunning && workshopQueueRun && workshopStage == WorkshopStage.MenuTransition)
        {
            workshopContributionRetry.Observe(message, DateTimeOffset.UtcNow);
            if(workshopSceneArmed && !workshopSceneReturn.Seen && workshopProductionScene is {} production &&
               workshopActive!=null && Player.IsLoaded && Player.ContentId==workshopActive.Character &&
               Player.CurrentWorld.RowId==workshopActive.World &&
               production.Matches(workshopActive,workshopBefore,Client.TerritoryType))
                production.ObserveJobError(message,DateTimeOffset.UtcNow);
        }
        if (fleetRun is { RepairWindowOwned: true, Step: FleetStep.Repair or FleetStep.RepairPrompt or FleetStep.RepairReceipt } repair
            && Player.IsLoaded && Player.ContentId == repair.Owner && SubmarineVoyagePolicy.RepairMaterialsRejected(message))
            repair.RepairRejected = true;
        assignedLogin?.LogoutGate?.Observe(DateTimeOffset.UtcNow,message.Trim());
        if(nativeWorldTrip is {Stage:NativeTravelStage.Logout} travel)
            travel.LogoutGate.Observe(DateTimeOffset.UtcNow,message.Trim());
        if(CurrentIndicatorWork(includeWaitingFleet:false) is not {} work)return;
        string text=message.Trim();
        if(text.Length==0)return;
        if(source=="error toast" && text.TrimEnd('.').Equals("Invalid target",StringComparison.OrdinalIgnoreCase) &&
            OwnedVentureQuest is {PendingStrike:{} request} &&
            DateTimeOffset.UtcNow-request.At<TimeSpan.FromSeconds(1.5))
            request.InvalidTarget=true;
        if(FlightActive){
            localizedCeilingText??=DataManager.GetExcelSheet<LogMessage>().GetRowOrDefault(FlightCeilingMessage)?.Text.ExtractText();
            if(text==localizedCeilingText || text=="Your mount can fly no higher.")
                Interlocked.Exchange(ref flightCeilingSignal,1);
        }
        if(text.Length>400)text=text[..400];
        var now=DateTimeOffset.UtcNow;
        var key=work.Label+"|"+text;
        if(key==lastWorkflowError && now-lastWorkflowErrorAt<TimeSpan.FromSeconds(2))return;
        lastWorkflowError=key;lastWorkflowErrorAt=now;
        RecordTravelPrompt("Game error during workflow",new{routine=work.Label,step=work.Detail,source,text});
    }
}
