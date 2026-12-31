using Dalamud.Bindings.ImGui;
namespace EquinoxCompanion;
public sealed partial class Plugin
{
    private readonly RoutineStatusHistory routineStatusHistory=new();
    private readonly WorkflowRecovery workflowRecovery=new();
    private DateTimeOffset routineStatusNext;
    private void CaptureRoutineStatus(DateTimeOffset now)
    {
        if(now<routineStatusNext)return;routineStatusNext=now.AddMilliseconds(250);
        ObserveSafely("Activity timers",()=>TickWorkflowTimers(now));
        void Add(string name,bool active,string? detail)
        {
            routineStatusHistory.Observe(now,name,active,detail);
            workflowRecovery.Observe(now,name,active,active?WorkflowRecovery.Phase(detail):"",detail);
        }
        Add("Auto Submarines",fleetRun!=null || fleetTour!=null,fleetMessage);
        Add("World travel",nativeWorldTrip!=null,nativeTravelStatus);
        Add("Housing travel",nativeHousingTrip!=null,nativeHousingStatus);
        Add("Shopping travel",shoppingTravel!=null,marketTravelStatus);
        Add("Aethernet",nativeAethernetTrip!=null,nativeAethernetStatus);
        Add("House / friend travel",estateTrip!=null||estateHomeReturn!=null||goSeeHomeTrip!=null||goSeeFriendTrip!=null,estateTrip!=null||estateHomeReturn!=null?estateTravelStatus:bidTravelMessage);
        Add("Navigation",FlightActive||independentSearch!=null||independentPath!=null||independentEntranceForward!=null,independentWalkStatus);
        Add("Gardening adventure",gardenTendRoute!=null||gardenAutoPlantPlan!=null||gardenHousePlant!=null||gardenHouseHarvest!=null,gardenTendStatus);
        Add("Garden care",gardenCareRun?.Running==true,gardenCareRun?.Status);
        Add("Adventure",eventAccountActive,eventAccountStatus);
        Add("Quest routine",questChainActive,questChainStatus);
        Add("Quest",nativeEventActive||independentQuestId!=0,questToolsStatus);
        Add("Login / character switch",loginMenuReturn.Active||titleLoginProbe.Active||assignedLogin!=null||characterSwitchTarget!=null&&now<characterSwitchUntil,characterTravelStatus);
        Add("Bring character",bringTrip!=null,bringMessage);
        Add("Gear storage",gearRouting,gearStatus);
        Add("Armoire",armoireRunning,armoireStatus);
        Add("Organizer",organizeRunning,organizeStatus);
        Add("Preparing withdrawal",craftingWithdrawalPending,retrievalError);
        Add("Workshop",WorkshopInProgress,workshopStatus);
        Add("Auto Ventures",VentureBusy,VentureLiveStatus);
        Add("Retainer exit",bellExit.Active,bellExitStatus);
        Add("Transfer",retrievalRun.Running,retrievalRun.Status);
        Add(localStorageRunning?"Storage transfer":"Company chest",chestRunning,chestStatus);
        Add("Retainer gil",retainerGilRunning,retainerGilStatus);
        Add("Item trade",itemTrade.Running,itemTrade.Status);
        Add("Gil trade",gilTrade.Running,gilTrade.Status);
        Add("Market prices",sellerRun.Running,sellerRun.Status);
        Add("Rewards",keyboundBuying,keyboundBuyStatus);
        Add("Keybound",keyboundEnabled,keyboundStatus);
        Add("Following",nativeFollowRequested&&followSession.Armed,followStatus);
        Add("Delivery",menuDelivery!=null||roundAction.Length>0||deliveryRun.Length>0||deliveryReturning,deliveryNotice);
    }
    private object RoutineStatusExport()=>new{capacity=200,dropped=routineStatusHistory.Dropped,
        coverage="Routine status changes sampled every 250 ms, including terminal status. Very short transitions may not be captured.",
        records=routineStatusHistory.Entries,recovery=workflowRecovery.History,
        timers=workflowClocks.Select(p=>new{activity=p.Key,p.Value.Done,p.Value.Total,p.Value.Phase,p.Value.Pause,
            activeSeconds=(int)p.Value.Active,pausedSeconds=(int)p.Value.Breaks,estimatedSeconds=p.Value.Left}).ToArray(),
        visits=VisitHistory.Summary(config.VisitTimings??[],DateTimeOffset.UtcNow.ToUnixTimeSeconds())};
    private void DrawRoutineStatusHistory()
    {
        ImGui.TextDisabled("Recent activity  (?)");
        WorkshopInfoHover("The history stays here after the loading icon closes. Diagnostic exports include these entries and mark missing reasons.");
        var entries=routineStatusHistory.Entries;
        if(entries.Length==0){ImGui.TextDisabled("No activity recorded this session.");return;}
        if(ImGui.BeginChild("RoutineStatusHistory",new System.Numerics.Vector2(0,260),true)){
            foreach(var entry in entries.Reverse()){
                ImGui.TextUnformatted($"{entry.At.ToLocalTime():HH:mm:ss} · {entry.Routine} · {(entry.Active?"Active / waiting":"Ended")}");
                ImGui.TextWrapped(entry.Detail);ImGui.Separator();
            }
        }
        ImGui.EndChild();
    }
}
