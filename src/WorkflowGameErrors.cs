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
        ObserveBellMessage(message);
        assignedLogin?.LogoutGate?.Observe(DateTimeOffset.UtcNow,message.Trim());
        if(nativeWorldTrip is {Stage:NativeTravelStage.Logout} travel)
            travel.LogoutGate.Observe(DateTimeOffset.UtcNow,message.Trim());
        if(CurrentIndicatorWork(includeWaitingFleet:false) is not {} work)return;
        string text=message.Trim();
        if(text.Length==0)return;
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
