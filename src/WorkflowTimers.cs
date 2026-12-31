namespace EquinoxCompanion;

public sealed partial class Plugin
{
    // This is an observer. In particular, drawing a clock never starts,
    // reconciles or stops an operation and never reads inventory or addons.
    private readonly Dictionary<string,WorkflowClock> workflowClocks=[];
    private WorkflowClock? WorkflowTime(string name)=>workflowClocks.GetValueOrDefault(name);

    private void TickWorkflowTimers(DateTimeOffset now)
    {
        void Watch(string name,bool active,int done=0,int total=0,string unit="step",string pause="",
            object? owner=null,string phase="",bool skip=false)
        {
            if(!active){workflowClocks.Remove(name);return;}
            if(!workflowClocks.TryGetValue(name,out var clock) ||
                !(ReferenceEquals(clock.Identity,owner) || clock.Identity is string id && owner is string s && id==s))
                workflowClocks[name]=clock=new(now,owner);
            clock.Sample(now,name,pause,done,total,unit,phase,skip);
        }

        // Count the outer run even while its current subtask owns the icon.
        var h=houseEntryRun;
        Watch("House entries",h!=null,(h?.Total??0)-(h?.Queue.Count??0),h?.Total??0,"house",owner:h);
        var v=ventureRun;
        Watch("Venture task",v is {Clock:null},(v?.Count??0)-(v?.Stops.Count??0),v?.Count??0,"character",
            v?.Stage==VStage.WaitFleet?"Submarines":v?.TimingHold??"",v,v?.Returning==true?"Returning":"");
        Watch("Retainer exit",recoveringBell);
        Watch("Retainer adventure",retainerAdventure!=null,pause:sellerRun.Paused && sellerRun.Running?"Market paused":"",
            owner:retainerAdventure);
        Watch("Event rewards",rewardRun!=null || keyboundStartRequest?.Source=="event-rewards" ||
            keyboundBuying && keyboundAllEventRewards);
        Watch("Artisan return",ArtisanReturnActive);
        Watch("Housing travel",nativeHousingTrip!=null);
        Watch("World travel",nativeWorldTrip!=null);
        Watch("Shopping travel",shoppingTravel!=null);
        Watch("Aethernet",nativeAethernetTrip!=null);
        Watch("House travel",estateTrip!=null || estateHomeReturn!=null);
        Watch("Travel",goSeeHomeTrip!=null || goSeeFriendTrip!=null);
        Watch("Login",loginMenuReturn.Active || titleLoginProbe.Active || assignedLogin!=null ||
            characterSwitchTarget!=null && now<characterSwitchUntil);
        Watch("Navigation",FlightActive || independentSearch!=null || independentPath!=null ||
            independentEntranceForward!=null,pause:independentUserPaused?"Manual pause":"");
        Watch("Following",nativeFollowRequested && followSession.Armed);
        Watch("Bring character",bringTrip!=null);
        Watch("Gardening",gardenTendRoute!=null || gardenAutoPlantPlan!=null ||
            gardenHousePlant!=null || gardenHouseHarvest!=null);
        var beds=gardenCareRun;
        Watch("Garden care",beds?.Running==true,beds?.Completed??0,beds?.Total??0,"bed");
        Watch("Adventure",eventAccountActive,eventAccountCompleted,eventAccountCharacters.Length,"character");
        Watch("Quest routine",questChainActive,pause:independentUserPaused?"Manual pause":"");
        Watch("Quest",nativeEventActive || independentQuestId!=0,pause:independentUserPaused?"Manual pause":"");
        Watch("Gear storage",gearRouting);
        Watch("Armoire",armoireRunning);
        Watch("Preparing withdrawal",craftingWithdrawalPending);
        Watch("Workshop",WorkshopInProgress || workshopReturn!=null || workshopJourney!=null || workshopCycle!=null);
        Watch("Organizer",organizeRunning,organizeMoveIndex,organizeMoves.Length,"transfer");
        Watch("Transfer",retrievalRun.Running,retrievalRun.Visited,retrievalRun.HolderCount,"retainer");
        Watch("Company chest",chestRunning,chestPageIndex,chestPages.Length,"page");
        Watch("Retainer gil",retainerGilRunning,retainerGilIndex,retainerGilTargets.Length,"retainer");
        Watch("Item trade",itemTrade.Running);
        Watch("Gil trade",gilTrade.Running,gilTrade.Trades,
            gilTrade.Sending?(int)Math.Ceiling(gilTrade.Total/(double)GilTradeRun.TradeLimit):0,"trade");
        Watch("Market prices",sellerRun.Running,sellerRun.RetainerIndex,sellerRun.RetainerCount,"retainer",
            sellerRun.Paused?"User pause":"");
        Watch("Rewards",keyboundBuying);
        Watch("Keybound",keyboundEnabled,pause:keyboundStatus.StartsWith("Paused",StringComparison.OrdinalIgnoreCase)?
            keyboundStatus:"");

        // A selected or historical session is not a run. Both clients use the
        // same count, but measure their own time since joining the session.
        string sessionId=deliveryRun.Length>0?deliveryRun:menuDelivery?.Session??"";
        if(sessionId.Length==0 && roundAction.Length==0 && !deliveryReturning){
            workflowClocks.Remove("Delivery");return;
        }
        var session=deliverySessions.FirstOrDefault(s=>s.Id==sessionId);
        if(!deliveryReturning && (session is {Stopped:true} or {Status:"stopped" or "complete"})){
            workflowClocks.Remove("Delivery");return;
        }
        string hold=deliveryReturning?"":DeliveryDisconnected(now)?"Journal disconnected":
            deliveryMustReconcile?"Checking both inventories":
            session is {Paused:true} or {Status:"paused"}?session.Reason.Length>0?session.Reason:"Delivery paused":
            menuDelivery!=null || deliveryRun.Length==0?"":session==null?"Waiting for session":
            session.Members.Count<2?"Waiting for second client":
            session.Status=="ready" && session.Plan.Legs.ElementAtOrDefault(session.Index) is {Started:false} currentLeg &&
                currentLeg.Armed.Count==0 && (PendingRejection(session,currentLeg)!=null || session.Detour is {World:""})?
                "Finding a shared meeting point":
            session.Status is "ready" or "trading"?"":"Waiting for partner";
        string stage=deliveryReturning?"Returning home":menuDelivery!=null?"Joining":
            session==null?"Preparing":session.Plan.Collection!=null?"Collection":
            !session.Plan.Relay?"Delivery":session.Index<session.Plan.HandoffIndex?"Outbound":
            session.Index==session.Plan.HandoffIndex?"Handoff":"Return";
        var previous=WorkflowTime("Delivery");
        if(session==null && previous?.Identity is string prior && prior==sessionId){
            Watch("Delivery",true,previous.Done,previous.Total,"leg",hold,sessionId,stage);return;
        }
        var completed=session?.Index??0;
        var leg=session?.Plan.Legs.ElementAtOrDefault(completed-1);
        bool skipped=leg!=null && (leg.Items.Length==0 || leg.Outcome?.Contains("skip",StringComparison.OrdinalIgnoreCase)==true);
        Watch("Delivery",true,completed,session?.Plan.Legs.Length??0,"leg",hold,sessionId,stage,skipped);
    }

    private WorkflowClock? IndicatorTimer(IndicatorWork? work)
    {
        if(work?.Timer!=null)return null;
        string label=work?.Label??"";
        if(WorkflowTime("Delivery") is {} delivery && (label is "" or "Delivery" or "Item trade" or
            "Switching character" or "Login queue" or "Returning to title" or "Checking login" or
            "Navigation" or "World travel" or "Housing travel" or "House travel" or "Aethernet" or
            "Travel" or "Leaving summoning bell" or "Transfer" or "Organizer" or "Company chest" ||
            label.StartsWith("Always ON",StringComparison.Ordinal)))return delivery;
        if(ventureRun is {Clock:null} run && label==run.Title)return WorkflowTime("Venture task");
        if(gardenCareRun?.Running==true && label==gardenCareRun.Action.ToString())return WorkflowTime("Garden care");
        if(label=="")return null;
        return WorkflowTime(label switch{
            "Checking prices" or "Updating prices" or "Prices paused"=>"Market prices",
            "Switching character" or "Returning to title" or "Checking login" or "Login queue"=>"Login",
            "Leaving summoning bell"=>"Retainer exit",
            "Event quest"=>"Quest",
            _=>label
        });
    }
}
