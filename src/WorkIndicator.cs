using System.Numerics;
using Dalamud.Bindings.ImGui;
namespace EquinoxCompanion;
public sealed partial class Plugin
{
    private sealed record IndicatorWork(string Label,string Detail,string Count,Action Stop,RoutineEstimate? Timer=null,bool Waiting=false);
    private bool workIndicatorPreview,workIndicatorDragging;
    private Vector2 workIndicatorDragOffset;
    private const string IndicatorStopReason="Stopped by you from the Goddess indicator.";
    private void StopIndicatorGarden()
    {
        StopTendAdventure(IndicatorStopReason);
        gardenHouseHarvest=null;StopHousePlant(IndicatorStopReason);
        StopNativeGardenMove(IndicatorStopReason);StopEstateTravel(IndicatorStopReason);StopNativeHousing(IndicatorStopReason);StopIndependentWalk(IndicatorStopReason);
    }
    private void StopIndicatorDelivery()=>StopLocalItemDelivery(IndicatorStopReason);
    private void StopLocalItemDelivery(string reason)
    {
        gcCreating=null;gcConsent=null;gcAccepted=null;gcAfterTrade=null;
        ResetRoundApproach();roundAction="";
        if(nativeWorldTrip?.Owner=="delivery" ||
           (deliveryTrip.Length>0 && goSeeHomeTrip is {} home && nativeWorldTrip is { Owner:"estate" } trip &&
            trip.Character==home.Actor && trip.Destination==home.World))StopNativeWorldTravel(reason);
        CancelDeliveryLogin(reason);
        if(itemTrade.Running && itemTrade.DeliveryOwned)StopItemTrade(reason);
        if(deliveryTrip.Length>0||deliveryReturning){try{Pi.GetIpcSubscriber<object>("Lifestream.Abort").InvokeAction();}catch{}goSeeHomeTrip=null;StopNativeHousing(reason);}
        deliveryRun=deliveryTrip=deliveryTrade=deliveryResumeGarden="";deliveryReturning=false;
        deliveryNotice="Local delivery stopped. The partner will pause when this client stops reporting.";
        StopIndependentWalk(reason);
    }
    private void StopIndicatorTravel()
    {
        if(ArtisanReturnActive){StopArtisanReturn(IndicatorStopReason);return;}
        if(houseEntryRun!=null)StopHouseEntries(IndicatorStopReason);
        if(retainerAdventure!=null)StopRetainerAdventure(IndicatorStopReason);
        if(nativeHousingTrip!=null&&gardenTendRoute!=null)StopIndicatorGarden();
        if(nativeHousingTrip!=null&&deliveryRun.Length>0)StopIndicatorDelivery();
        var owner=nativeWorldTrip?.Owner;
        if(owner is "delivery" or "delivery-round")StopIndicatorDelivery();
        if(owner=="event")StopEventAccount(IndicatorStopReason);
        if(owner=="bring")bringTrip=null;
        if(owner=="estate")goSeeHomeTrip=null;
        if(followSession.Armed)StopFollowThem(IndicatorStopReason);
        StopNativeWorldTravel(IndicatorStopReason);
        if(nativeAethernetTrip!=null){
            if(eventAccountActive)StopEventAccount(IndicatorStopReason);
            if(independentQuestId!=0)StopIndependentQuest(IndicatorStopReason);
            StopNativeAethernet(IndicatorStopReason);
        }
        StopEstateTravel(IndicatorStopReason);
        StopNativeHousing(IndicatorStopReason);
        StopNativeGardenMove(IndicatorStopReason);
        if(shoppingTravel!=null||goSeeHomeTrip!=null||goSeeFriendTrip!=null){
            shoppingTravel=null;goSeeHomeTrip=null;goSeeFriendTrip=null;
            try{Pi.GetIpcSubscriber<object>("Lifestream.Abort").InvokeAction();}catch{}
        }
        StopIndependentWalk(IndicatorStopReason);
    }
    private void StopIndicatorLogin()
    {
        if(menuDelivery!=null)ClearMenuDelivery("Delivery join cancelled.");
        loginMenuReturn.Stop();
        if(titleLoginProbe.Active)StopTitleLoginCheck(IndicatorStopReason);
        CancelAssignedLogin(IndicatorStopReason);
        characterSwitchUntil=default;characterSwitchTarget=null;
        characterTravelStatus=IndicatorStopReason+" An already accepted login may still finish.";
    }
    private void StopIndicatorBring()
    {
        bringTrip=null;StopIndicatorLogin();StopIndicatorTravel();
        try{Pi.GetIpcSubscriber<object>("Lifestream.Abort").InvokeAction();}catch{}
        bringMessage=IndicatorStopReason;
    }
    // Use the active path, including direct and cached paths, rather than the
    // previous search's point count. This is route progress, not whole-trip progress.
    private string IndicatorWalkingCount()=>independentPath is {Length:>1}
        ?$"{Math.Clamp(independentWaypoint,0,independentPath.Length-1)}/{independentPath.Length-1}":"";
    private IndicatorWork? CurrentIndicatorWork(bool includeWaitingFleet=true,bool allowGatherHandoff=false)
    {
        if(includeWaitingFleet && routineConnection is {Step:not ReconnectStep.Live} reconnect)
            return new("Reconnect",reconnect.Status,reconnect.Network.Attempts>0?
                $"{reconnect.Network.Attempts}/{LoginNetworkRecovery.Limit}":"",
                ()=>StopRoutineReconnect(reconnect,IndicatorStopReason));
        if(houseEntryRun is {} houses)return new("House entries",houseEntryStatus,houses.Progress,()=>StopHouseEntries(IndicatorStopReason));
        if(ventureRun is {} vr && vr.Stage!=VStage.WaitFleet)return new(vr.Title,VentureLiveStatus,vr.Progress,()=>StopVentures(IndicatorStopReason,true),vr.Clock);
        if(recoveringBell)return new("Leaving summoning bell",bellExitStatus,"",EndBellExit);
        if(fleetRun != null || fleetTour != null)
        {
            var progress = fleetTour is {} tour ? $"{Math.Min(tour.Total, tour.Total - tour.Stops.Count + 1)}/{tour.Total}" : "";
            if(fleetRun is { Step: FleetStep.Route } voyage) progress = $"{voyage.Point}/{voyage.Points.Length}";
            return new("Submarines", fleetMessage, progress, StopAllFleets, fleetTour?.Clock??fleetRun?.Clock);
        }
        if(rewardRun is {} rewards)return new("Event rewards",rewardNotice,IndicatorWalkingCount(),()=>EndRewardRun(IndicatorStopReason));
        if(keyboundStartRequest?.Source=="event-rewards"||keyboundBuying&&keyboundAllEventRewards)
            return new("Event rewards",keyboundBuyStatus,"",()=>StopKeyboundBuying(IndicatorStopReason));
        if(retainerAdventure!=null)return new("Retainer adventure",retainerAdventureStatus,retainerAdventure.Step==RetainerStep.Seller?$"{sellerRun.RetainerIndex+1}/{sellerRun.RetainerCount}":"",()=>StopRetainerAdventure(IndicatorStopReason));
        if(ArtisanReturnActive)return new("Artisan return",estateTrip?.CraftReturn!=null?estateTravelStatus:
            nativeHousingTrip!=null?nativeHousingStatus:nativeAethernetTrip!=null?nativeAethernetStatus:
            ArtisanReturnBusy?independentWalkStatus:artisanStatus,IndicatorWalkingCount(),()=>StopArtisanReturn(IndicatorStopReason));
        if(nativeHousingTrip!=null)return new("Housing travel",nativeHousingStatus,$"{Math.Min(6,nativeHousingTrip.Stage/2+1)}/6",StopIndicatorTravel);
        if(shoppingTravel!=null)return new("Shopping travel",marketTravelStatus,$"{Math.Clamp(shoppingTravel.Stage+1,1,4)}/4",StopShoppingTrip);
        if(nativeAethernetTrip!=null)return new("Aethernet",nativeAethernetStatus,$"{Math.Min(3,nativeAethernetTrip.Stage)+1}/4",StopIndicatorTravel);
        if(nativeWorldTrip!=null)return new("World travel",nativeTravelStatus,NativeTravelPolicy.Progress(nativeWorldTrip.Stage),StopIndicatorTravel);
        if(gardenTendRoute!=null||gardenCareRun?.Running==true||gardenAutoPlantPlan!=null||gardenHousePlant!=null||gardenHouseHarvest!=null){
            var care=gardenCareRun?.Running==true?gardenCareRun:null;
            return new(care?.Action.ToString()??"Gardening",care?.Status??gardenTendStatus,care==null?"":$"{care.Completed}/{care.Total}",StopIndicatorGarden);
        }
        var delivery=deliverySessions.FirstOrDefault(s=>s.Id==deliveryRun);
        if(deliveryRun.Length>0&&(deliveryReturning||delivery is {Paused:false,Stopped:false}&&delivery.Status is not ("paused" or "complete" or "stopped")))
            return new("Delivery",itemTrade.DeliveryOwned?itemTrade.Status:deliveryNotice,"",StopIndicatorDelivery);
        if(eventAccountActive)return new("Adventure",eventAccountStatus,$"{eventAccountCompleted}/{eventAccountCharacters.Length}",()=>StopEventAccount(IndicatorStopReason));
        if(questChainActive)return new("Quest routine",questChainStatus,"",()=>StopQuestChain(IndicatorStopReason));
        if(nativeEventActive)return new("Event quest",questToolsStatus,"",()=>StopNativeEventQuest(IndicatorStopReason));
        if(independentQuestId!=0&&!independentUserPaused)return new("Quest",questToolsStatus,"",()=>StopIndependentQuest(IndicatorStopReason));
        if(bringTrip!=null)return new("Bring character",bringMessage,"",StopIndicatorBring);
        if(workshopSplit is {} split && Player.IsLoaded && split.Queue.Character==Player.ContentId &&
            !(allowGatherHandoff && (split.Gathering || workshopCycle is {Stage:BatchStage.Crafting}))){
            string detail=SplitProgress(split)+"\n"+workshopStatus;
            return new("Workshop",detail,$"{split.Queue.Completed}/{split.Total}",StopSplitRun);
        }
        if(workshopJourney!=null)return new("Workshop",workshopStatus,IndicatorWalkingCount(),()=>StopWorkshop(IndicatorStopReason));
        if(estateTrip!=null||estateHomeReturn!=null)return new("House travel",estateTravelStatus,IndicatorWalkingCount(),StopIndicatorTravel);
        if(loginMenuReturn.Active||titleLoginProbe.Active||assignedLogin!=null||characterSwitchTarget!=null&&DateTimeOffset.UtcNow<characterSwitchUntil)
            return new(loginMenuReturn.Active?"Returning to title":titleLoginProbe.Active?"Checking login":assignedLoginConfirmed?"Login queue":"Switching character",characterTravelStatus,"",StopIndicatorLogin);
        if(shoppingTravel!=null||goSeeHomeTrip!=null||goSeeFriendTrip!=null)return new("Travel",independentWalkStatus,IndicatorWalkingCount(),StopIndicatorTravel);
        if(gearRouting)return new("Gear storage",gearStatus,"",()=>StopGearStorage(IndicatorStopReason));
        if(armoireRunning)return new("Armoire",armoireStatus,"",()=>StopArmoireOrganizer(IndicatorStopReason));
        if(craftingWithdrawalPending)return new("Preparing withdrawal",retrievalError,"",()=>CancelCraftingWithdrawal(IndicatorStopReason));
        if(workshopReturn!=null)return new("Workshop",workshopStatus,IndicatorWalkingCount(),()=>StopWorkshop(IndicatorStopReason));
        if(organizeRunning)return new("Organizer",organizeStatus,"",()=>StopOrganize(IndicatorStopReason));
        if(WorkshopInProgress)return new("Workshop",workshopStatus,"",()=>StopWorkshop(IndicatorStopReason));
        if(retrievalRun.Running)return new("Transfer",retrievalRun.Status,"",()=>retrievalRun.Stop(IndicatorStopReason));
        if(chestRunning)return new("Company chest",chestStatus,"",()=>StopChest(IndicatorStopReason));
        if(retainerGilRunning)return new("Retainer gil",retainerGilStatus,$"{retainerGilIndex}/{retainerGilTargets.Length}",()=>StopRetainerGil(IndicatorStopReason));
        if(itemTrade.Running)return new("Item trade",itemTrade.Status,"",()=>StopItemTrade(IndicatorStopReason));
        if(gilTrade.Running)return new("Gil trade",gilTrade.Status,"",()=>StopGilTrade(IndicatorStopReason));
        if(sellerRun.Running)return new(sellerRun.Paused?"Prices paused":sellerRun.Apply?"Updating prices":"Checking prices",
            $"Retainer {sellerRun.RetainerIndex+1}/{sellerRun.RetainerCount} · {sellerRun.Status}",
            sellerRun.ItemCount>0?$"{sellerRun.ItemIndex}/{sellerRun.ItemCount}":$"{sellerRun.RetainerIndex}/{sellerRun.RetainerCount}",()=>sellerRun.Stop(IndicatorStopReason));
        if(keyboundBuying)return new("Rewards",keyboundBuyStatus,"",()=>StopKeyboundBuying(IndicatorStopReason));
        if(keyboundEnabled&&!keyboundStatus.StartsWith("Paused",StringComparison.OrdinalIgnoreCase))return new("Keybound",keyboundStatus,"",()=>StopKeybound(IndicatorStopReason));
        if((FlightActive||independentSearch!=null||independentPath!=null||independentEntranceForward!=null)&&!independentUserPaused)
            return new("Navigation",independentWalkStatus,IndicatorWalkingCount(),StopIndicatorTravel);
        if(nativeFollowRequested&&followSession.Armed)return new("Following",followStatus,"",()=>StopFollowThem(IndicatorStopReason));
        if(includeWaitingFleet && ventureRun is {Stage:VStage.WaitFleet} pausedBatch)
            return new(pausedBatch.Title,VentureLiveStatus,pausedBatch.Progress,()=>StopVentures(IndicatorStopReason,true),pausedBatch.Clock,Waiting:true);
        if(includeWaitingFleet && ventureWatcher.Length>0 && fleetWatch==null)
            return new("Always ON Ventures",ventureWaiting,"",()=>StopVentures(IndicatorStopReason,true),Waiting:true);
        if(includeWaitingFleet && fleetWatch is {} watch)
        {
            var seconds=watch.Warning.Remaining(DateTimeOffset.UtcNow);
            return new("Always ON Submarines",watch.Status,seconds>0 ? $"{seconds}s" : "",StopFleetWatch,Waiting:true);
        }
        return null;
    }
    private void DrawWorkIndicatorSettings()
    {
        var enabled=config.WorkIndicatorEnabled;if(ImGui.Checkbox("Show loading indicator during active work",ref enabled)){config.WorkIndicatorEnabled=enabled;SaveConfiguration();}
        var style=Math.Clamp(config.WorkIndicatorStyle,0,2);if(ImGui.Combo("Icon",ref style,new[]{"Goddess casting ring","Original Goddess","Simple blue ring"},3)){config.WorkIndicatorStyle=style;SaveConfiguration();}
        var size=config.WorkIndicatorSize;if(ImGui.SliderFloat("Size",ref size,80,220,"%.0f px")){config.WorkIndicatorSize=size;SaveConfiguration();}
        var locked=config.WorkIndicatorLocked;if(ImGui.Checkbox("Lock position",ref locked)){config.WorkIndicatorLocked=locked;SaveConfiguration();}
        if(ImGui.Button(workIndicatorPreview?"Close preview":"Preview / move indicator"))workIndicatorPreview=!workIndicatorPreview;
        ImGui.SameLine();if(ImGui.Button("Reset position")){config.WorkIndicatorX=config.WorkIndicatorY=-1;SaveConfiguration();}
        ImGui.TextWrapped("Drag to move. Right-click to stop the displayed routine. An accepted action may finish.  (?)");
        WorkshopInfoHover("Hover over the indicator for elapsed time, pauses and estimates. Venture and submarine estimates use up to nine matching visits from the past four weeks. Confirmed progress is kept.");
    }
    private void DrawWorkIndicator(IndicatorWork? work)
    {
        if(!workIndicatorPreview&&!config.WorkIndicatorEnabled){workIndicatorDragging=false;return;}
        var background=WorkshopIndicator();
        var workflow=IndicatorTimer(work);
        var delivery=workflow!=null && workflow==WorkflowTime("Delivery");
        bool showWorkshop=work?.Label=="Workshop" && background!=null;
        var foreground=work?.Timer?.Reading??(showWorkshop?null:workflow?.Reading);
        var timer=foreground??background;
        if(!workIndicatorPreview&&work==null&&timer==null){workIndicatorDragging=false;return;}
        var preview=work==null&&workIndicatorPreview&&!delivery;
        if(preview && timer==null)timer=("GBR · 124 left","~4d 10h active","Example gathering estimate","After stock · 56 left");
        var viewport=ImGui.GetMainViewport();var size=Math.Clamp(config.WorkIndicatorSize,80,220);
        float line=ImGui.GetTextLineHeight()+2;
        float activityHeight=size+line+5;
        int rows=timer==null?0:timer.Value.Extra.Length==0?2:3;
        var bounds=new Vector2(size,activityHeight+(rows>0?rows*line+3:0));
        var area=viewport.Size;var origin=viewport.Pos;
        var pos=new Vector2(config.WorkIndicatorX<0?(area.X-size)/2:config.WorkIndicatorX,config.WorkIndicatorY<0?35:config.WorkIndicatorY);
        pos=Vector2.Clamp(pos,Vector2.Zero,Vector2.Max(Vector2.Zero,area-bounds));
        ImGui.SetNextWindowPos(origin+pos,ImGuiCond.Always);ImGui.SetNextWindowSize(bounds,ImGuiCond.Always);
        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding,Vector2.Zero);
        var flags=ImGuiWindowFlags.NoDecoration|ImGuiWindowFlags.NoBackground|ImGuiWindowFlags.NoSavedSettings|ImGuiWindowFlags.NoMove|ImGuiWindowFlags.NoFocusOnAppearing|ImGuiWindowFlags.NoNav;
        if(ImGui.Begin("Goddess activity###EquinoxWorkIndicator",flags)){
            var top=ImGui.GetCursorScreenPos();ImGui.InvisibleButton("##activity",bounds);
            var hover=ImGui.IsItemHovered();
            bool onTimer=timer!=null && ImGui.GetMousePos().Y>=top.Y+activityHeight;
            if(hover&&!onTimer&&ImGui.IsMouseClicked(ImGuiMouseButton.Right)){
                if(preview)workIndicatorPreview=false;
                else {work?.Stop();workIndicatorPreview=false;}
                workIndicatorDragging=false;
            }
            if(hover&&ImGui.IsMouseClicked(ImGuiMouseButton.Left)&&!config.WorkIndicatorLocked){workIndicatorDragging=true;workIndicatorDragOffset=ImGui.GetMousePos()-origin-pos;}
            if(workIndicatorDragging){
                if(ImGui.IsMouseDown(ImGuiMouseButton.Left)){
                    var moved=Vector2.Clamp(ImGui.GetMousePos()-origin-workIndicatorDragOffset,Vector2.Zero,Vector2.Max(Vector2.Zero,area-bounds));
                    config.WorkIndicatorX=moved.X;config.WorkIndicatorY=moved.Y;
                }else{workIndicatorDragging=false;SaveConfiguration();}
            }
            var draw=ImGui.GetWindowDrawList();var style=Math.Clamp(config.WorkIndicatorStyle,0,2);
            // Measured centre and blue-track radii of the 50/50 artwork.
            // The counter and animated streak share this ring centre, not the canvas centre.
            var center=top+(style==0?new Vector2(.4947f,.7086f):new Vector2(.515f,.63f))*size;
            var radii=(style==0?new Vector2(.2445f,.2400f):new Vector2(.285f))*size;
            var radius=MathF.Min(radii.X,radii.Y);
            if(style<2){
                var file=style==0?"goddess-loading.png":"goddess-complete.png";
                var image=Textures.GetFromFile(Path.Combine(Pi.AssemblyLocation.DirectoryName!,file)).GetWrapOrDefault();
                if(image!=null){
                    if(style==0)draw.AddImage(image.Handle,top,top+new Vector2(size),Vector2.Zero,Vector2.One);
                    else {var h=size*.58f;var w=h*image.Width/image.Height;draw.AddImage(image.Handle,top+new Vector2((size-w)/2,0),top+new Vector2((size+w)/2,h));}
                }
            }
            var time=(float)ImGui.GetTime();
            uint C(float r,float g,float b,float a)=>ImGui.ColorConvertFloat4ToU32(new(r,g,b,a));
            var count=preview?"3/8":delivery && workflow!.Total>0?$"{workflow.Done}/{workflow.Total}":work?.Count??"";
            if(count.Length>0)draw.AddCircleFilled(center,radius*.72f,C(.02f,.05f,.12f,.8f),48);
            if(style!=0)draw.AddCircle(center,radius,C(.15f,.5f,1,.35f),64,2);
            var angle=time*2.7f;var pulse=.75f+.25f*MathF.Sin(time*3);
            for(var i=0;i<32;i++){
                var a=angle+i*.045f;var b=a+.05f;var alpha=(i+1)/32f;
                var p=center+new Vector2(MathF.Cos(a),MathF.Sin(a))*radii;var q=center+new Vector2(MathF.Cos(b),MathF.Sin(b))*radii;
                draw.AddLine(p,q,C(.15f,.65f,1,alpha*.35f),size*.045f);
                draw.AddLine(p,q,C(.2f,.85f,1,alpha*pulse),size*.024f);
                draw.AddLine(p,q,C(.8f,1,1,alpha*alpha*pulse),size*.009f);
            }
            if(count.Length>0){
                var font=ImGui.GetFont();var fontSize=Math.Clamp(size*.15f,15,28);
                var measured=ImGui.CalcTextSize(count)/ImGui.GetFontSize();
                // Keep longer counts inside the hole even at the smallest icon size.
                if(measured.X>0)fontSize=MathF.Min(fontSize,radius*1.3f/measured.X);
                var countSize=measured*fontSize;
                draw.AddText(font,fontSize,center-countSize/2,C(.9f,.98f,1,1),count);
            }
            // All activities share one compact caption; full status belongs in the tooltip.
            var label=preview?"Preview":delivery?"Delivery":work?.Label??(workshopClockKind=="GBR"?"Gathering":workshopClockKind);
            var caption=BoundedUiText.Fit(label,size-4,static value=>ImGui.CalcTextSize(value).X);
            var labelSize=ImGui.CalcTextSize(caption);
            var labelAt=top+new Vector2((size-labelSize.X)/2,size+3);
            draw.AddText(labelAt+Vector2.One,C(0,0,0,1),caption);draw.AddText(labelAt,C(.8f,.92f,1,1),caption);
            if(timer is {} reading){
                var originY=top.Y+activityHeight;
                draw.AddRectFilled(new Vector2(top.X,originY),top+bounds,C(.02f,.05f,.12f,.78f),5f);
                void CenterLine(string text,float y,uint color)
                {
                    var font=ImGui.GetFont();
                    float scale=Math.Min(1,(size-6)/Math.Max(1,ImGui.CalcTextSize(text).X));
                    var extent=ImGui.CalcTextSize(text)*scale;
                    draw.AddText(font,ImGui.GetFontSize()*scale,new Vector2(top.X+(size-extent.X)/2,y+(line-extent.Y)/2),color,text);
                }
                CenterLine(reading.Units,originY+1,C(.91f,.96f,1,1));
                var eta=reading.Time;
                // Preserve all time units on small icons. The tooltip always labels active work.
                if(eta.EndsWith(" active",StringComparison.Ordinal) && ImGui.CalcTextSize(eta).X>size-6)
                    eta=eta[..^7];
                CenterLine(eta,originY+1+line,C(.44f,.91f,1,1));
                if(reading.Extra.Length>0)CenterLine(reading.Extra,originY+1+2*line,C(.65f,1,.78f,1));
            }
            if(hover&&!workIndicatorDragging){
                ImGui.BeginTooltip();ImGui.PushTextWrapPos(ImGui.GetFontSize()*24);
                ImGui.TextUnformatted(preview?"Position preview":label);
                if(!preview&&!string.IsNullOrWhiteSpace(work?.Detail))ImGui.TextUnformatted(work!.Detail);
                if(timer is {} info)ImGui.TextUnformatted(info.Detail);
                if(foreground!=null && background is {} held)ImGui.TextUnformatted(held.Detail);
                if(showWorkshop && workflow?.Reading is {} whole)ImGui.TextUnformatted(whole.Detail);
                if(preview)ImGui.TextUnformatted("Right-click the icon to close preview");
                else if(work!=null)ImGui.TextUnformatted("Right-click the icon to stop "+work.Label);
                if(!config.WorkIndicatorLocked)ImGui.TextUnformatted("Left-drag: move");
                ImGui.PopTextWrapPos();ImGui.EndTooltip();
            }
        }
        ImGui.End();ImGui.PopStyleVar();
    }
}
