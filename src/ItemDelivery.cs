using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Windowing;
namespace EquinoxCompanion;
public sealed partial class Plugin
{
    private sealed record DeliveryMeeting(string Id,string Name,string World,string District,int Ward,int Plot);
    private sealed record DeliveryLeg(string Id,string From,string To,string FromAccount,string ToAccount,DeliveryMeeting Meeting,DeliveryItem[] Items,Dictionary<string,JsonElement> Receipts,Dictionary<string,Dictionary<string,int>> Baseline,Dictionary<string,bool> Armed,bool Started=false,int Attempt=0,DeliveryItem[]? Requested=null,bool CheckEstate=false,bool TopUp=false,bool Checked=false,string Outcome="",
        string FromContentId="",string ToContentId="",DeliveryKitCheck? Kit=null,bool Overflow=false,DeliveryItem[]? Offered=null,DeliveryItem[]? Keep=null,bool Flushed=false,bool Estate=false,string Venue="",
        bool StockChecked=false,Dictionary<string,int>? Limits=null,DeliveryItem[]? Tail=null,bool SpaceRetry=false,
        Dictionary<string,Dictionary<string,int>>? Reconciliation=null);
    private sealed record DeliveryPlan(string Source,string Recipient,string Intermediary,string[] AccountKeys,DeliveryLeg[] Legs,bool Round=false,bool Supply=false,
        string SecondCarrier="",int HandoffIndex=-1,DeliveryItem[]? SourceReserve=null,DeliveryItem[]? SecondReserve=null,CollectionPlan? Collection=null,bool LiveStock=false)
    {
        internal bool Relay=>SecondCarrier.Length>0;
        internal int Protocol=>Collection!=null?3:Relay?2:1;
        internal string Carrier(int index)=>Relay && index>HandoffIndex?SecondCarrier:Source;
        internal DeliveryItem[]? Reserve(int index)=>Relay && index>HandoffIndex?SecondReserve:SourceReserve;
    }
    private sealed record CollectionLocation(string World,uint Zone,float X,float Y,float Z);
    private sealed record CollectionPreparing(string Leg,int Attempt,string Venue);
    private sealed record DeliveryMember(string AccountKey,string CharacterId,string ContentId,DateTimeOffset Seen,string Fingerprint="",bool FriendRequests=false,CollectionLocation? Location=null,int Recovery=0,CollectionPreparing? Preparing=null);
    private sealed record DeliverySession(string Id,DeliveryPlan Plan,int Index,Dictionary<string,DeliveryMember> Members,string Status,long Revision,bool Stopped=false,bool Paused=false,string Reason="",Dictionary<string,bool>? Resumed=null,
        DeliveryItem[]? MainCargo=null,DeliveryItem[]? AltCargo=null,int StoredSerial=0,DeliveryDetour? Detour=null);
    private sealed record DeliveryList(DeliverySession[] Sessions,int SupplyProtocol=1);
    private sealed record DeliveryReply(DeliverySession[]? Sessions,DeliverySession? Session,string Error,int SupplyProtocol=1);
    private int deliverySupplyProtocol;
    private sealed class DeliveryWindow(Plugin p):Window("Item delivery · Equinox###EquinoxDelivery")
    {
        public override void OnOpen()=>p.MeasureWindow(WindowName,OnOpenMeasured,"OnOpen");
        private void OnOpenMeasured(){RespectCloseHotkey=false;Size??=new(580,520);SizeCondition=ImGuiCond.FirstUseEver;SizeConstraints=new(){MinimumSize=new(420,330),MaximumSize=new(float.MaxValue)};}
        public override void Draw()=>p.MeasureWindow(WindowName,DrawMeasuredContent);
        private void DrawMeasuredContent()=>p.DrawWindowWithLauncher(p.DrawItemDelivery);
        public override void PostDraw()=>HandleNativeCollapse(this,()=>p.MinimizeLauncher("Item Delivery"));
    }
    private DeliveryWindow? deliveryWindow;
    private readonly HttpClient itemDeliveryClient=new(){Timeout=TimeSpan.FromSeconds(15)};
    private static readonly JsonSerializerOptions DeliveryJson=new(JsonSerializerDefaults.Web);
    private string deliveryClientId=Guid.NewGuid().ToString("N");
    private Task<DeliveryReply>? deliveryRequest;
    private Task<DeliveryReply>? chestRoutineRead;
    private DeliverySession[] deliverySessions=[];
    private string deliverySelected="",deliverySource="",deliveryRecipient="",deliveryIntermediary="",deliveryPreferred="",deliveryMateria="",deliveryItemsText="",deliveryNotice="",deliveryAccount="",deliveryRun="",deliveryPairing="",deliveryTrip="",deliveryTrade="",deliveryResumeGarden="";
    private DateTimeOffset deliveryPoll,deliveryHeartbeat,deliveryIdentityCheck,deliveryActionDeadline,deliveryLastContact,deliveryTick;
    private readonly DeliveryReadyPoll deliveryReadyPoll=new();
    private readonly DeliveryReadyPoll deliveryCapacityPoll=new(),deliveryReceiptPoll=new();
    private readonly DeliveryReceiptWait deliveryReceiptWait=new();
    private bool deliverySwitchRequested,deliveryMustReconcile,deliveryOpenCreate,deliveryReturning;
    private string deliveryRevisionRefresh="";
    private (string Session,string Leg,int Attempt,string Reason,bool Retry)? deliveryReconcile;
    private void OpenItemDelivery(){if(deliveryWindow==null){deliveryWindow=new(this);windows.AddWindow(deliveryWindow);}deliveryWindow.IsOpen=true;minimizedLaunchers.Remove("Item Delivery");deliveryPoll=default;}
    private readonly UiProjectionCache<(SharedPerson Person,SharedCharacter Character)[]> deliveryRosterView=new(0);
    private (SharedPerson Person,SharedCharacter Character)[] DeliveryCharacters()
    {
        var people=config.SharedRoster?.People;
        return deliveryRosterView.Get(people,fcAccessRevision.ToString(),Environment.TickCount64,()=>
            (people??[]).SelectMany(p=>p.Characters.Select(c=>{
                var unlocked=CharacterTeleport(c);
                return (p,unlocked==c.TeleportUnlocked?c:c with{TeleportUnlocked=unlocked});
            })).ToArray());
    }
    private SharedCharacter? DeliveryCharacter(string id)=>DeliveryCharacters().FirstOrDefault(x=>x.Character.Id==id).Character;
    private string CurrentDeliveryAccount(){var c=CurrentSharedCharacter();return c==null?"":DeliveryCharacters().Where(x=>x.Character.Id==c.Id).Select(x=>x.Person.Id+"/"+c.AccountId).FirstOrDefault()??"";}
    private void DeliveryCharacterPicker(string label,ref string id)
    {
        static string Note(SharedCharacter row)=>DeliveryTeleport.Note(row) is {Length:>0} why?" · "+why:"";
        ImGui.SetNextItemWidth(-1);if(ImGui.BeginCombo(label,DeliveryCharacter(id) is {} c?c.Name+" @ "+c.World+Note(c):"Choose character")){
            foreach(var x in DeliveryCharacters()){
                ImGui.BeginDisabled(DeliveryTeleport.Blocked(x.Character));
                if(ImGui.Selectable($"{x.Character.Name} @ {x.Character.World} · {x.Person.Name} / {x.Character.Account}{Note(x.Character)}##{x.Character.Id}",x.Character.Id==id))id=x.Character.Id;
                ImGui.EndDisabled();
            }
            ImGui.EndCombo();
        }
    }
    private void DeliveryHousePicker(string label,ref string id,bool materia)
    {
        var houses=DeliveryCharacters().SelectMany(x=>x.Character.Houses).DistinctBy(h=>h.Id).Where(h=>!materia||new[]{"Bismarck","Ravana","Sephirot","Sophia","Zurvan"}.Contains(h.World)).ToArray();
        var selectedId=id;ImGui.SetNextItemWidth(-1);if(ImGui.BeginCombo(label,houses.FirstOrDefault(h=>h.Id==selectedId)?.Name??"Choose fallback house")){
            if(ImGui.Selectable("None",id.Length==0))id="";
            foreach(var h in houses)if(ImGui.Selectable($"{h.Name} · {h.World} · {h.District} W{h.Ward} P{h.Plot}##{h.Id}",id==h.Id))id=h.Id;ImGui.EndCombo();}
    }
    private void DrawItemDelivery()
    {
        if(!config.SyncEnabled||config.PairingKey.Length!=64){ImGui.TextWrapped("Pair both clients with the same Journal first.");return;}
        DrawDeliveryFriendOption();
        if(WorkflowTime("Delivery")?.Reading is {} timing)ImGui.TextWrapped(timing.Detail);
        if(gcAfterTrade!=null && ImGui.SmallButton("Cancel pending GC turn-ins"))
            CancelGcAfterTrade("GC turn-ins cancelled.");
        if(itemTrade.DeliveryOwned)DrawDeliveryTradeStatus();
        if(deliveryRun.Length==0 && (menuDelivery!=null || spareDraft==null && kitDraft==null) &&
           !itemTrade.DeliveryOwned && deliveryNotice.Length>0)
            ImGui.TextWrapped(deliveryNotice);
        if(deliveryRun.Length==0 && menuDelivery==null && Player.IsLoaded){
            if(DrawGcRequestDelivery())return;
            if(spareDraft is {} spares){
                try{using(TimeStage("Delivery: spares"))DrawSpareDelivery(spares);}
                catch(InvalidOperationException e){deliveryNotice=e.Message;}
                if(deliveryNotice.Length>0)ImGui.TextWrapped(deliveryNotice);
                return;
            }
            if(kitDraft==null && !DeliveryWriting && ImGui.SmallButton("Deliver submarine kits…"))OpenKitDelivery(false);
            if(kitDraft is {} draft){
                ImGui.PushID("kitDelivery");
                try{using(TimeStage("Delivery: kits"))DrawKitDelivery(draft);}
                finally{ImGui.PopID();}
                if(deliveryNotice.Length>0)ImGui.TextWrapped(deliveryNotice);
                return;
            }
        }
        if(deliveryRun.Length==0 && menuDelivery==null && Player.IsLoaded)using(TimeStage("Delivery: collection"))DrawCollectionPlanner();
        using(TimeStage("Delivery: round"))DrawDeliveryRound();
        if(deliveryRun.Length>0 && !itemTrade.DeliveryOwned && deliveryNotice.Length>0)ImGui.TextWrapped(deliveryNotice);
        if(menuDelivery!=null || deliveryRun.Length>0 && roundBoard==deliveryRun)return;
        if(!deliveryOpenCreate && !ImGui.CollapsingHeader("Individual deliveries"))return;
        if(deliveryOpenCreate){ImGui.SetNextItemOpen(true);deliveryOpenCreate=false;}
        if(ImGui.CollapsingHeader("Create delivery") && DeliveryCatalogReady()){
            ImGui.BeginDisabled(DeliveryWriting||deliveryRun.Length>0);
            DrawSavedDeliveryPlans(false);
            DeliveryCharacterPicker("Supplier",ref deliverySource);DeliveryCharacterPicker("Recipient",ref deliveryRecipient);DeliveryCharacterPicker("Intermediary (same-account deliveries)",ref deliveryIntermediary);
            DeliveryHousePicker("Fallback meeting house",ref deliveryPreferred,false);DeliveryHousePicker("Materia fallback house",ref deliveryMateria,true);
            ImGui.TextWrapped("Cross-region handoffs use Materia houses.");
            SameLineIfFits(32);
            WorkshopInfoHint("Houses are checked in order from supplier to intermediary to recipient, then fallback. Both clients receive the same address.");
            DrawRoundItemPicker("Items",ref deliveryItemsText);
            ImGui.TextDisabled("Put the selected items in the supplier’s bags before departure.");
            DrawManualHandoff();
            ImGui.EndDisabled();
        }
        ImGui.SetNextItemWidth(-1);
        if(ImGui.BeginCombo("Saved delivery",deliverySessions.FirstOrDefault(s=>!s.Plan.Round&&s.Id==deliverySelected) is {} selected?$"{DeliveryCharacter(selected.Plan.Source)?.Name} → {DeliveryCharacter(selected.Plan.Recipient)?.Name} · {selected.Status}":"Choose session")){
            foreach(var s in deliverySessions.Where(s=>!s.Plan.Round))if(ImGui.Selectable($"{DeliveryCharacter(s.Plan.Source)?.Name} → {DeliveryCharacter(s.Plan.Recipient)?.Name} · {s.Status}##{s.Id}",s.Id==deliverySelected))deliverySelected=s.Id;ImGui.EndCombo();}
        var session=deliverySessions.FirstOrDefault(s=>!s.Plan.Round&&s.Id==deliverySelected);
        if(session!=null){
            ImGui.TextWrapped("Status: "+session.Status+(session.Reason.Length>0?" · "+session.Reason:""));
            foreach(var m in session.Members.Values)ImGui.TextDisabled($"{DeliveryCharacter(m.CharacterId)?.Name??"Switching character"} · {m.AccountKey} · {(DateTimeOffset.UtcNow-m.Seen).TotalSeconds:0}s ago");
            ImGui.BeginDisabled(deliveryRun.Length!=0);ImGui.SetNextItemWidth(-1);if(ImGui.BeginCombo("This client's account",deliveryAccount.Length>0?deliveryAccount:"Select the account used by this client")){
                foreach(var account in session.Plan.AccountKeys){var name=DeliveryCharacters().Where(x=>x.Person.Id+"/"+x.Character.AccountId==account).Select(x=>x.Person.Name+" / "+x.Character.Account).FirstOrDefault()??account;if(ImGui.Selectable(name+"##"+account,deliveryAccount==account))deliveryAccount=account;}ImGui.EndCombo();}
            ImGui.EndDisabled();
            ImGui.BeginDisabled(DeliveryWriting||!Player.IsLoaded||session.Stopped||session.Index>=session.Plan.Legs.Length);
            ImGui.BeginDisabled(deliveryRun.Length!=0);
            if(ImGui.Button(session.Members.ContainsKey(deliveryClientId)?"Activate this client":"Join & activate this client")){
                var c=CurrentSharedCharacter();if(c==null||CurrentDeliveryAccount()!=deliveryAccount)deliveryNotice="Log in on the selected account first; no account number is guessed.";
                else if(!config.EnableGilTrader)deliveryNotice="Enable Gil & Item Trader before starting delivery.";
                else if(TraderRunning||retrievalRun.Running||organizeRunning||chestRunning||followSession.Armed)deliveryNotice="Finish or stop other trading, storage and follow actions first.";
                else try{
                    CheckRoundClient();
                    roundObservedFingerprint=roundFingerprint;
                    deliveryRun=session.Id;deliveryTrip=deliveryTrade="";deliverySwitchRequested=false;
                    deliveryMustReconcile=deliveryReturning=false;deliveryRecovery=null;
                    deliveryActionDeadline=DateTimeOffset.UtcNow.AddMinutes(15);
                    if(gardenTendRoute!=null){deliveryResumeGarden=gardenTendBoard;StopTendAdventure("Paused for item delivery.");}
                    DeliveryPost(new{type="join",liveStock=true,id=session.Id,revision=session.Revision,clientId=deliveryClientId,accountKey=deliveryAccount,fingerprint=roundFingerprint,characterId=c.Id,contentId=c.ContentId});
                }catch(InvalidOperationException e){deliveryNotice=e.Message;}
            }
            ImGui.EndDisabled();
            ImGui.SameLine();if(ImGui.Button("Stop both clients"))DeliveryPost(new{type="stop",id=session.Id,revision=session.Revision,clientId=deliveryClientId});
            ImGui.EndDisabled();
            DrawDeliveryRecovery(session);
            if(session.Index<session.Plan.Legs.Length){var leg=session.Plan.Legs[session.Index];ImGui.Separator();ImGui.TextWrapped($"Handoff {session.Index+1}/{session.Plan.Legs.Length}: {DeliveryCharacter(leg.From)?.Name} → {DeliveryCharacter(leg.To)?.Name}\nMeet: {leg.Meeting.Name} · {leg.Meeting.World} · {leg.Meeting.District} W{leg.Meeting.Ward} P{leg.Meeting.Plot}");
                foreach(var item in leg.Items)DrawItemLine(item.ItemId,$"{item.Quantity} × {DeliveryItemLabel(item)}",item.Hq);}
        }
        if(deliveryRun.Length>0&&ImGui.Button("Stop local delivery / return journey")){
            StopLocalItemDelivery("Stopped by you.");
        }
        if(deliveryNotice.Length>0)ImGui.TextWrapped(deliveryNotice);
        ImGui.TextWrapped("Activate both clients. Lost contact pauses the handoff.");
        SameLineIfFits(32);
        WorkshopInfoHint("Both inventories are checked before any resend. Housing travel uses existing GO SEE routes and stops for review if movement is blocked.");
    }
    private async Task<DeliveryReply> DeliveryRequest(object? body,string pairing)
    {
        try{using var request=new HttpRequestMessage(body==null?HttpMethod.Get:HttpMethod.Post,"https://equinoxjournal.pages.dev/api/companion/item-deliveries");request.Headers.Authorization=new AuthenticationHeaderValue("Bearer",pairing);if(body!=null)request.Content=JsonContent.Create(body,options:DeliveryJson);
            using var response=await itemDeliveryClient.SendAsync(request);await response.Content.LoadIntoBufferAsync(8000000);var text=await response.Content.ReadAsStringAsync();
            if(!response.IsSuccessStatusCode){using var error=JsonDocument.Parse(text);return new(null,null,error.RootElement.TryGetProperty("error",out var message)?message.GetString()??"Delivery request refused.":"Delivery request refused.");}
            if(body!=null)return new(null,JsonSerializer.Deserialize<DeliverySession>(text,DeliveryJson),"");
            var list=JsonSerializer.Deserialize<DeliveryList>(text,DeliveryJson);
            return new(list?.Sessions,null,"",list?.SupplyProtocol??1);
        }catch(Exception e){return new(null,null,"Delivery connection: "+e.Message);}
    }
    private void DeliveryPost(object body){if(DeliveryWriting)return;deliveryReading=false;deliveryRequest=DeliveryRequest(body,config.PairingKey);deliveryPoll=DateTimeOffset.UtcNow.AddSeconds(1);}
    private Dictionary<string,int> DeliveryCounts(DeliverySession s,DeliveryLeg leg)
    {
        bool forwarding=leg.TopUp && s.Plan.Relay && s.Index==s.Plan.HandoffIndex && CurrentSharedCharacter()?.Id==leg.To;
        var counts=DeliveryHoldings.Counts(ReadItemTradeBags(),forwarding);
        return (leg.TopUp ? leg.Requested??leg.Items : leg.Items).ToDictionary(
            i=>i.ItemId+":"+i.Hq.ToString().ToLowerInvariant(),i=>counts.GetValueOrDefault(new(i.ItemId,i.Hq)));
    }
    private void PauseItemDelivery(DeliverySession s,string reason)
    {
        if(reason!=CollectionPolicy.SpacePause)collectionSpaceFailure=null;
        HoldDeliveryWork(reason);
        deliveryMustReconcile=true;deliveryNotice=reason;
        DeliveryPost(new{type="pause",id=s.Id,revision=s.Revision,clientId=deliveryClientId,reason});
    }
    private void UpdateItemDelivery(DateTimeOffset now)
    {
        if(deliveryRequest?.IsCompleted==true){var reply=deliveryRequest.IsCompletedSuccessfully?deliveryRequest.Result:new DeliveryReply(null,null,"Delivery request failed.");bool wasReading=deliveryReading;
            // React to a changed handoff on this frame. The regular session,
            // identity, inventory and receiver checks below still run first.
            if(reply.Error.Length==0 && deliveryRun.Length>0 && !itemTrade.Running){
                var previous=deliverySessions.FirstOrDefault(s=>s.Id==deliveryRun);
                var updated=reply.Session??reply.Sessions?.FirstOrDefault(s=>s.Id==deliveryRun);
                if(previous!=null && updated!=null && updated.Id==previous.Id && previous.Index!=updated.Index)
                    deliveryTick=now;
                else if(previous!=null && updated!=null && updated.Id==previous.Id && previous.Index==updated.Index &&
                   previous.Plan.Legs.ElementAtOrDefault(previous.Index) is {} before &&
                   updated.Plan.Legs.ElementAtOrDefault(updated.Index) is {} after &&
                   before.Id==after.Id && before.Attempt==after.Attempt &&
                   (after.Started && !before.Started || after.Armed.Count>before.Armed.Count ||
                    after.Offered!=null && before.Offered==null || after.Receipts.Count>before.Receipts.Count ||
                    after.Checked && !before.Checked || after.StockChecked && !before.StockChecked))
                    deliveryTick=now;
            }
            if(deliveryRequest==chestRoutineRead)
            {
                chestRoutineRead=null;
                var refreshed=reply.Session??reply.Sessions?.FirstOrDefault(s=>s.Id==deliveryRun);
                if(reply.Error.Length==0 && refreshed is {Status:"ready",Stopped:false,Paused:false} &&
                   refreshed.Id==deliveryRun && refreshed.Plan.Collection!=null && CollectingChestPage &&
                   deliveryRevisionRefresh.Length==0 && !deliveryMustReconcile && deliveryReconcile==null &&
                   refreshed.Plan.Legs.ElementAtOrDefault(refreshed.Index) is {Offered:null,Checked:false} current &&
                   current.Id==collectionWork?.Leg && current.FromAccount==deliveryAccount)
                {
                    deliveryPoll=CollectionStoragePolicy.NextChestRead(now,deliveryHeartbeat);
                    if(!chestRunning && collectionScan is {} scan)deliveryTick=scan.Next;
                }
            }
            if(deliveryRequest==deliveryReconnectRead)
            {
                deliveryReconnectRead=null;
                deliveryReconnectRefresh="";
            }
            RememberDeliveryPlans(deliveryRequest,reply);
            deliveryRequest=null;deliveryReading=false;
            if(reply.Sessions!=null)deliverySupplyProtocol=reply.SupplyProtocol;
            if(reply.Error.Length==0)deliveryLastContact=now;if(reply.Sessions!=null)deliverySessions=reply.Sessions;if(reply.Session!=null){deliverySessions=deliverySessions.Where(s=>s.Id!=reply.Session.Id).Append(reply.Session).ToArray();deliverySelected=reply.Session.Id;}if(reply.Error.Length>0)deliveryNotice=reply.Error;RoundReply(reply);
            if(!wasReading && reply.Error.Length>0 && deliveryRun.Length>0 && config.PairingKey==deliveryPairing){
                if(reply.Error is "Delivery changed; refresh before retrying" or "Another client updated the delivery. Refresh first."){
                    deliveryRevisionRefresh=deliveryRun;
                    deliveryNotice="Refreshing delivery after a partner update…";
                }else{
                    collectionSpaceFailure=null;
                    deliveryReconcile=null;
                }
                deliveryReading=true;deliveryRequest=DeliveryRequest(null,config.PairingKey);
            }
            if(!wasReading && reply.Session!=null && deliveryReconcile.HasValue){
                deliveryReconcile=null;
                deliveryNotice=reply.Session.Paused?"Bags submitted. Waiting for the other client to reconcile.":"Delivery reconciled.";
            }
            if(wasReading && reply.Sessions!=null && deliveryRevisionRefresh.Length>0){
                var fresh=reply.Sessions.FirstOrDefault(s=>s.Id==deliveryRevisionRefresh);
                var pending=deliveryReconcile;
                deliveryRevisionRefresh="";deliveryReconcile=null;
                if(fresh!=null && fresh.Id==deliveryRun && config.PairingKey==deliveryPairing){
                    deliveryNotice=fresh.Paused?"Delivery paused. Reconcile both clients to resume.":"Delivery refreshed.";
                    // Only repeat the user's pre-trade reconciliation, once, with a new bag read.
                    // Started trades must retain both original baselines and require explicit review.
                    if(pending is {} p && p.Retry && p.Session==fresh.Id && fresh.Paused && !fresh.Stopped &&
                       fresh.Reason==p.Reason && fresh.Resumed?.GetValueOrDefault(deliveryClientId)!=true &&
                       fresh.Plan.Legs.ElementAtOrDefault(fresh.Index) is {Started:false} leg &&
                       leg.Id==p.Leg && leg.Attempt==p.Attempt)ReconcileRound(fresh,false);
                }
            }
        }
        if(deliveryRun!=deliveryRevisionRefresh || config.PairingKey!=deliveryPairing)deliveryRevisionRefresh="";
        if(deliveryReconcile?.Session!=deliveryRun || config.PairingKey!=deliveryPairing)deliveryReconcile=null;
        if(deliveryRun.Length>0&&config.PairingKey!=deliveryPairing){HoldDeliveryWork("Pairing changed.");CancelDeliveryLogin("Pairing changed.");gcAccepted=null;deliveryRun="";deliveryNotice="Delivery stopped: pairing changed.";return;}
        // Drain an in-flight request normally. Require one post-login GET
        // before the next action, even if the old request returned a session.
        if(deliveryReconnectRefresh.Length>0)
        {
            if(!ReferenceEquals(deliveryRun,deliveryReconnectRefresh) || now>=deliveryReconnectBy)
                deliveryReconnectRefresh="";
            else
            {
                if(deliveryRequest==null)
                {
                    deliveryRevisionRefresh=deliveryRun;
                    deliveryReading=true;
                    deliveryRequest=DeliveryRequest(null,config.PairingKey);
                    deliveryReconnectRead=deliveryRequest;
                }
                return;
            }
        }
        if(DeliveryDisconnected(now)){
            collectionSpaceFailure=null;
            HoldDeliveryWork("Delivery connection lost.");
            deliveryMustReconcile=true;
            deliveryNotice="Connection lost · waiting for Journal. You can still log in.";
            // Read the current stop before posting a pause or using either bag snapshot.
            if(deliveryRequest==null && now>=deliveryPoll){
                deliveryReading=true;deliveryRequest=DeliveryRequest(null,config.PairingKey);deliveryPoll=now.AddSeconds(2);
            }
            return;
        }
        UpdateMenuDelivery(now);
        if(deliveryRequest!=null||config.PairingKey.Length!=64)return;
        if(deliveryRevisionRefresh.Length>0){
            if(now>=deliveryPoll){deliveryReading=true;deliveryRequest=DeliveryRequest(null,config.PairingKey);deliveryPoll=now.AddSeconds(2);}
            return;
        }

        var session=deliverySessions.FirstOrDefault(s=>s.Id==deliveryRun);
        if(session!=null&&!session.Members.ContainsKey(deliveryClientId)){
            StopCollectionWork();ResetRoundApproach();CancelDeliveryLogin("Delivery client reservation is no longer active.");if(itemTrade.Running && itemTrade.DeliveryOwned)StopItemTrade("Delivery client reservation is no longer active.");
            if(deliveryTrip.Length>0){if(session.Plan.Collection==null)try{Pi.GetIpcSubscriber<object>("Lifestream.Abort").InvokeAction();}catch{}goSeeHomeTrip=null;StopNativeHousing("Delivery travel stopped.");}
            gcAccepted=null;deliveryRun=deliveryTrip=deliveryTrade="";deliveryNotice="Join this delivery again to verify this client's account.";return;
        }
        if(session!=null&&session.Members.TryGetValue(deliveryClientId,out var member)){
            if(session.Status is "stopped" or "complete"){StopCollectionWork();ResetRoundApproach();CancelDeliveryLogin("Delivery ended.");
                if(itemTrade.Running && itemTrade.DeliveryOwned)StopItemTrade("Delivery ended.");
                if(session.Plan.Round && session.Stopped && deliveryTrip.Length>0)StopNativeHousing("Delivery stopped.");
                if(session.Plan.Round)deliveryNotice=session.Status=="complete"?"Delivery round finished. Check the stops for partial or skipped items.":"Delivery stopped.";

                if(!session.Plan.Round&&session.Status=="complete"&&(!Player.IsLoaded||Player.CurrentWorld.RowId!=Player.HomeWorld.RowId)){
                    if(!deliveryReturning){
                        if(!Player.IsLoaded||nativeWorldTrip!=null||LifestreamBusy())return;
                        try{if(!StartNativeWorldTravel(Player.HomeWorld.RowId,"delivery"))throw new InvalidOperationException("Home-world return was refused.");deliveryReturning=true;deliveryActionDeadline=now.AddMinutes(15);deliveryNotice="Delivery confirmed · returning to this character's home world.";}
                        catch(Exception e){deliveryNotice="Delivery confirmed. Return home manually: "+e.Message;deliveryRun=deliveryTrip=deliveryTrade=deliveryResumeGarden="";}return;
                    }
                    if(nativeWorldTrip is { Owner:"delivery", HomeRetry.Attempts:>0 })deliveryNotice=nativeTravelStatus;
                    if(now<deliveryActionDeadline)return;
                    try{Pi.GetIpcSubscriber<object>("Lifestream.Abort").InvokeAction();}catch{}StopNativeWorldTravel("Delivery return timed out");deliveryNotice="Delivery confirmed; return journey timed out. Return home manually.";deliveryRun=deliveryTrip=deliveryTrade=deliveryResumeGarden="";deliveryReturning=false;return;
                }
                if(deliveryReturning&&(nativeWorldTrip!=null||LifestreamBusy()))return;
                deliveryReturning=false;RequestStorageRefresh();deliveryRun=deliveryTrip=deliveryTrade="";
                if(QueueGcAfterTrade(session,member,now))return;
                if(session.Status=="complete"&&deliveryResumeGarden.Length>0){var board=adventureBoards.FirstOrDefault(b=>b.Id==deliveryResumeGarden);deliveryResumeGarden="";if(board!=null)StartTendAdventure(board);}return;
            }

            if(deliveryRecovery is {} recovery && recovery.Key!=RecoveryTarget(session)){
                if(recovery.Requested)CancelDeliveryLogin("The assigned delivery stop changed.");
                deliveryRecovery=null;
                deliveryNotice="The handoff changed. Check the current assignment.";
            }
            if(deliveryMustReconcile){
                if(session.Paused || session.Status=="paused")deliveryMustReconcile=false;
                else{
                    // A partner heartbeat can win the revision race with our pause.
                    var space=deliveryRecovery==null && session.Plan.Collection!=null &&
                        session.Plan.Legs.ElementAtOrDefault(session.Index) is {Started:true,Attempt:0} &&
                        collectionSpaceFailure?.Matches(session.Id,session.Index,0,itemTrade.Owner,itemTrade.Trades,now)==true;
                    PauseItemDelivery(session,space?CollectionPolicy.SpacePause:"Reconcile both inventories before resuming.");
                    return;
                }
            }
            if(now>=deliveryHeartbeat || session.Plan.Round && now>=deliveryIdentityCheck){
                var c=CurrentSharedCharacter();
                var characterId=c?.Id??"";
                var contentId=c?.ContentId??"";
                // A concurrent partner write can cause Journal to return the old identity
                // with a successful response. Retry the current character on the new revision.
                deliveryIdentityCheck=now.AddMilliseconds(750);
                if(now>=deliveryHeartbeat || DeliveryLoginProof.PendingIdentity(member.CharacterId,member.ContentId,characterId,contentId)){
                    var location=session.Plan.Collection!=null?CollectionPosition():null;
                    DeliveryPost(new{type="heartbeat",id=session.Id,revision=session.Revision,clientId=deliveryClientId,characterId,contentId,
                        recovery=1,friendRequests=config.DeliveryFriendRequests,location,preparing=PreparingCollection(session,location),
                        detour=DeliveryDetourHeartbeat(session,member,now)});
                    if(CollectingChestPage)chestRoutineRead=deliveryRequest;
                    deliveryHeartbeat=now.AddSeconds(4);
                    return;
                }
            }
            if(session.Paused || session.Status=="paused"){
                HoldDeliveryWork("Delivery partner paused or disconnected.");
                // Time spent waiting for the other client is not travel time.
                deliveryActionDeadline=now.AddMinutes(15);
                if(deliveryRecovery!=null)UpdateDeliveryRecovery(session,now);
                else if(session.Reason==CollectionPolicy.SpacePause)CheckCollectionSpace(session,now);
                else RecoverRoundLogin(session,now);
                if(deliveryRequest!=null)return;
            }else if(session.Status is "ready" or "trading"){
                deliveryRecovery=null;
                try{
                    if(now>=deliveryTick){
                        bool scanning=session.Plan.Collection!=null && !chestRunning &&
                            collectionScan is {FastPage:true} scan && scan.Session==session.Id &&
                            (scan.Trip==null || !ReferenceEquals(scan.Trip,estateTrip));
                        deliveryTick=now.AddMilliseconds(scanning?200:500);
                        TickItemDelivery(session,member,now);
                    }
                }catch(Exception e){PauseItemDelivery(session,e.Message);}
                if(deliveryRequest!=null)return;
            }
        }
        if(now>=deliveryPoll&&(deliveryWindow?.IsOpen==true||deliveryRun.Length>0||menuDelivery!=null)){
            // Overlap a regular read with the next native move if the confirmed
            // page is about to finish settling. Explicit refreshes still run.
            if(CollectingChestPage && deliveryPoll!=default && !chestRunning &&
               collectionScan is {Sampled:not null} warm && now<warm.Next && now<deliveryPoll.AddMilliseconds(250))return;
            deliveryReading=true;deliveryRequest=DeliveryRequest(null,config.PairingKey);
            if(CollectingChestPage)chestRoutineRead=deliveryRequest;
            deliveryPoll=now.AddSeconds(deliveryRun.Length>0?2:10);
        }
    }
    private DateTimeOffset deliveryAccountMismatchSince;
    private DeliveryCarrierRoute? roundCarrierArrival;
    private bool RoundServiceVerified(DeliverySession s,DeliveryLeg leg,SharedCharacter loaded,string fingerprint)
    {
        int slot=CurrentLoginServiceAccount();
        if(slot!=roundServiceSlot || slot<0 || fingerprint.Length==0)return false;
        if(rejectedDeliveryWorld is {Returned:{ } returned} rejection && rejection.Session==s.Id &&
           rejection.Leg==s.Index && rejection.Id==leg.Id && rejection.Attempt==leg.Attempt){
            // Consume only the login proof. Keep the blocked World for both clients to negotiate.
            rejectedDeliveryWorld=rejection with {Returned=null};
            if(fingerprint!=roundObservedFingerprint && s.Status=="ready" && !s.Paused && !deliveryMustReconcile &&
               nativeWorldTrip==null && deliveryTrade.Length==0 && !itemTrade.Running && activeRoundLeg==s.Index &&
               WorldName(returned.Destination)==rejection.World && RecoveryTarget(s) is {} key &&
               loaded.ContentId==Player.ContentId.ToString() &&
               returned.MatchesReturn(key,CurrentDeliveryAccount(),slot,loaded.Id,Player.ContentId,
                   Player.HomeWorld.RowId,Player.CurrentWorld.RowId,leg.Started,leg.Armed.Count,leg.Baseline.Count,leg.Receipts.Count)){
                roundObservedFingerprint=fingerprint;
                RecordTravelPrompt("Verified home return before delivery detour",new{leg=s.Index,slot,world=Player.CurrentWorld.RowId});
            }
        }
        if(fingerprint!=roundObservedFingerprint){
            bool sending=deliveryAccount==leg.FromAccount;
            if(s.Plan.Collection!=null){
                var expected=sending?leg.From:leg.To;
                if(loaded.Id!=expected || leg.Started || leg.Armed.Count!=0)return false;
                var verifiedSwitch=deliverySwitchRequested && assignedLogin==null && assignedLoginError.Length==0 &&
                    roundLoginProof?.Matches(s.Id,s.Index,slot,false,expected,loaded.Id,loaded.ContentId)==true;
                if(!verifiedSwitch && roundCarrierArrival?.Matches(s.Id,s.Index,slot,Player.ContentId,
                    Player.HomeWorld.RowId,Player.CurrentWorld.RowId)!=true)return false;
            }else if(sending){
                if(loaded.Id!=s.Plan.Carrier(s.Index) || loaded.Id!=leg.From || leg.Started || leg.Armed.Count!=0 ||
                   roundCarrierArrival?.Matches(s.Id,s.Index,slot,Player.ContentId,Player.HomeWorld.RowId,Player.CurrentWorld.RowId)!=true)
                    return false;
                RecordTravelPrompt("Verified carrier after delivery travel",new{leg=s.Index,slot,world=Player.CurrentWorld.RowId});
            }else{
                var verifiedSwitch=deliverySwitchRequested && assignedLogin==null && assignedLoginError.Length==0 &&
                    roundLoginProof?.Matches(s.Id,s.Index,slot,sending,leg.To,loaded.Id,loaded.ContentId)==true;
                var verifiedVisit=loaded.Id==leg.To && !leg.Started && leg.Armed.Count==0 &&
                    s.Detour?.Matches(leg.Id,leg.Attempt)==true &&
                    s.Detour.World==WorldName(Player.CurrentWorld.RowId) &&
                    roundCarrierArrival?.Matches(s.Id,s.Index,slot,Player.ContentId,Player.HomeWorld.RowId,Player.CurrentWorld.RowId)==true;
                if(!verifiedSwitch && !verifiedVisit)return false;
            }
            roundObservedFingerprint=fingerprint;
        }
        roundCarrierArrival=null;
        roundLoginProof=null;
        deliveryAccountMismatchSince=default;
        return true;
    }

    private void DrawDeliveryTradeStatus()
    {
        var direction=itemTrade.Sending?"Sending to":"Receiving from";
        ImGui.TextWrapped($"{direction} {gilPartnerName} @ {WorldName(gilPartnerWorld)} · {itemTrade.Done:N0} items confirmed · {itemTrade.Status}");
        DrawCurrentTradeItems();
    }
    private void StartDeliveryTrade(DeliveryLeg leg,bool sending,string attempt)
    {
        collectionSpaceFailure=null;
        if(TraderRunning)throw new InvalidOperationException("Another trade is active.");
        if(!config.EnableGilTrader)throw new InvalidOperationException("Enable Gil & Item Trader to continue delivery.");
        var items=leg.Items.Select(i=>new TradeItemAmount(i.ItemId,i.Hq,i.Quantity)).ToArray();
        StartItemTrade((new DeliveryTradeKey(deliveryRun,attempt),sending,items));
        if(!itemTrade.DeliveryOwned)throw new InvalidOperationException(gilTradeNotice.Length>0?gilTradeNotice:itemTrade.Status);
        deliveryTrade=attempt;
    }
    private void TickItemDelivery(DeliverySession s,DeliveryMember member,DateTimeOffset now)
    {
        if(s.Index>=s.Plan.Legs.Length)return;var leg=s.Plan.Legs[s.Index];var sending=member.AccountKey==leg.FromAccount;var cid=sending?leg.From:leg.To;var partner=DeliveryCharacter(sending?leg.To:leg.From)??throw new InvalidOperationException("Delivery partner is unavailable.");
        if(s.Plan.Collection is {} collection){
            var donor=DeliveryCharacter(leg.From);
            var carrier=DeliveryCharacter(leg.To);
            if(donor==null || carrier==null || donor.ContentId!=leg.FromContentId || carrier.ContentId!=leg.ToContentId ||
               donor.World!=leg.Meeting.World || RoundAccount(leg.From)!=leg.FromAccount || RoundAccount(leg.To)!=leg.ToAccount ||
               leg.FromAccount==leg.ToAccount || leg.From==s.Plan.Source || leg.To!=(leg.FromAccount==s.Plan.AccountKeys[0]?collection.Alt:s.Plan.Source))
                throw new InvalidOperationException("The selected accounts or collection characters changed.");
        }
        if(s.Plan.Relay){
            var sender=DeliveryCharacter(leg.From);
            var receiver=DeliveryCharacter(leg.To);
            if(s.Plan.HandoffIndex<0 || s.Plan.HandoffIndex>=s.Plan.Legs.Length-1 ||
                s.Plan.Legs[s.Plan.HandoffIndex].To!=s.Plan.SecondCarrier || s.Plan.Carrier(s.Index)!=leg.From ||
                sender==null || receiver==null || sender.ContentId!=leg.FromContentId || receiver.ContentId!=leg.ToContentId ||
                receiver.World!=leg.Meeting.World || RoundAccount(leg.From)!=leg.FromAccount || RoundAccount(leg.To)!=leg.ToAccount ||
                leg.FromAccount==leg.ToAccount)
                throw new InvalidOperationException("The carrier or recipient changed. Review the two-way delivery.");
        }
        if(s.Plan.Round && activeRoundLeg!=s.Index && nativeWorldTrip is {Owner:"delivery-round",TransferCommitted:true}){
            deliveryNotice="Finishing the accepted transfer before changing stops.";
            deliveryActionDeadline=now.AddMinutes(15);
            return;
        }
        if(s.Plan.Round && activeRoundLeg!=s.Index){
            roundLoginProof=null;roundCarrierArrival=null;deliveryAccountMismatchSince=default;
            activeRoundLeg=s.Index;deliverySwitchRequested=false;deliveryTrip=deliveryTrade="";deliveryActionDeadline=now.AddMinutes(15);ResetRoundApproach();
        }
        if(s.Plan.Round && nativeWorldTrip?.Owner=="delivery-round"){
            // Native travel owns its queue deadline. Allow the next step time to reach the estate.
            deliveryActionDeadline=now.AddMinutes(15);
            deliveryAccountMismatchSince=default;
            deliveryNotice=nativeTravelStatus;return;
        }
        if(Player.IsLoaded && deliveryTrade.Length==0 && !itemTrade.Running && ArtisanDepartureWait(now) is {} artisan){
            deliveryNotice=artisan;deliveryActionDeadline=now.AddMinutes(15);return;
        }
        if(now>=deliveryActionDeadline)throw new InvalidOperationException("Delivery step timed out. Review travel or bags.");
        if(!Player.IsLoaded || NavigationArrivalPending(now)){
            if(!Player.IsLoaded){
                roundCarrierArrival=null;
                if(rejectedDeliveryWorld is {Returned:not null} prior)rejectedDeliveryWorld=prior with {Returned=null};
            }
            deliveryAccountMismatchSince=default;
            deliveryNotice="Waiting for "+(DeliveryCharacter(cid)?.Name??cid)+" to finish loading.";return;
        }
        var loadedAccount=CurrentDeliveryAccount();
        if(s.Plan.Round){
            if(deliverySwitchRequested && assignedLogin!=null){
                deliveryAccountMismatchSince=default;deliveryNotice=characterTravelStatus;return;
            }
            if(deliverySwitchRequested && assignedLoginError.Length>0)throw new InvalidOperationException(assignedLoginError);
            var loaded=CurrentSharedCharacter();
            var fingerprint=RememberLoadedLoginAccount();
            if(fingerprint.Length==0 || loadedAccount.Length==0 || loaded==null || loaded.ContentId!=Player.ContentId.ToString()){
                deliveryAccountMismatchSince=default;
                deliveryNotice="Waiting for the logged-in character and service account to be verified.";return;
            }
            if(member.AccountKey!=deliveryAccount || member.Fingerprint!=roundFingerprint ||
               loadedAccount!=member.AccountKey || RoundAccount(cid)!=member.AccountKey || s.Plan.Collection==null && sending && loaded.Id!=cid)
                throw new InvalidOperationException("The assigned account or fixed carrier changed.");
            if(!RoundServiceVerified(s,leg,loaded,fingerprint)){
                if(deliveryAccountMismatchSince==default)deliveryAccountMismatchSince=now;
                if(now-deliveryAccountMismatchSince>=TimeSpan.FromSeconds(5))
                    throw new InvalidOperationException("This client changed service accounts.");
                deliveryNotice="Verifying the service account after travel.";return;
            }
        }
        if(loadedAccount!=member.AccountKey)throw new InvalidOperationException("This client is using a different account.");
        if(CurrentSharedCharacter()?.Id!=cid){
            if(deliverySwitchRequested){if(assignedLogin==null&&assignedLoginError.Length>0)throw new InvalidOperationException(assignedLoginError);return;}
            if(itemTrade.Running)throw new InvalidOperationException("Finish the active trade before switching characters.");
            if(s.Plan.Round && !HasRecentWorldStatus(now)){deliveryNotice=WorldStatusWait(now);return;}
            if(assignedLogin!=null || titleLoginProbe.Active){deliveryNotice=characterTravelStatus;return;}
            var target=DeliveryCharacter(cid)??throw new InvalidOperationException("Assigned character is missing.");
            if(!StartAssignedCharacterSwitch(target) || characterSwitchTarget?.Id!=cid || assignedLogin==null)
                throw new InvalidOperationException(characterTravelStatus);
            assignedLogin.DeliveryOwner=s.Id;
            deliverySwitchRequested=true;return;
        }
        deliverySwitchRequested=false;
        if(s.Plan.Round && !leg.Started && deliveryTrade.Length==0 && !itemTrade.Running)RetireOldRejection(s,leg);
        var trip=s.Id+":"+s.Index;var trade=trip+":"+leg.Attempt;
        if(sending && tradeItemLabelsTask==null)PrepareTradeItemShortcutLabels();
        if(deliveryTrade.Length>0&&deliveryTrade!=trade){deliveryTrade="";deliveryTrip="";deliveryActionDeadline=now.AddMinutes(15);}
        // The exit owns its two confirmation dialogs. The generic handoff
        // wait would otherwise block the very prompt that needs a response.
        if(collectionExit is {} exit){
            UpdateCollectionExit(exit,s,leg,now);
            return;
        }
        if(s.Plan.Collection!=null && !leg.Checked){
            if(member.CharacterId!=cid || member.ContentId!=Player.ContentId.ToString() ||
               !s.Members.Values.Any(m=>m.AccountKey==(sending?leg.ToAccount:leg.FromAccount) && m.CharacterId==partner.Id &&
                   m.ContentId==partner.ContentId && now-m.Seen<TimeSpan.FromSeconds(15))){
                deliveryNotice="Waiting for both collection characters to be verified.";return;
            }
            // Check an unknown unlock on the donor before opening storage.
            // Never skip a carrier, an offered leg or an active withdrawal.
            if(leg.Offered==null && !leg.Started && leg.Armed.Count==0 && leg.Baseline.Count==0 &&
               leg.Receipts.Count==0 && collectionScan==null && collectionBell==null &&
               collectionWork?.Preparing!=true && !WorkflowTravelActive() && !WorkflowTransitionBusy(now) &&
               DeliveryCharacter(cid) is {} actor && SharedCharacterGrouping.Group(actor)=="Floaters"){
                var canTeleport=ReadCurrentTeleport();
                if(!canTeleport.HasValue){deliveryNotice="Checking Teleport on "+actor.Name+".";return;}
                if(!canTeleport.Value){
                    if(!sending || cid==s.Plan.Collection.Alt || cid==s.Plan.Source ||
                       collectionWork is {} work && work.Leg==leg.Id && work.Withdrawn.Count>0)
                        throw new InvalidOperationException(actor.Name+" needs Teleport before continuing this collection.");
                    deliveryNotice="Skipping "+actor.Name+" · Teleport locked.";
                    Log.Information("Item collection · {Skip}",deliveryNotice);
                    DeliveryPost(new{type="collectOffer",id=s.Id,revision=s.Revision,clientId=deliveryClientId,
                        legId=leg.Id,items=Array.Empty<DeliveryItem>(),keep=Array.Empty<DeliveryItem>(),estate=false});
                    return;
                }
            }
            TickCollection(s,leg,sending,now);
            return;
        }
        if(deliveryTrade!=trade && !itemTrade.Running && !WorkflowTravelActive() &&
           !roundWalking && WorkflowWait(now) is {} handoffWait){
            deliveryNotice=handoffWait;return;
        }
        EnsureBidWorlds();
        var home=bidWorlds!.FirstOrDefault(w=>w.Name==partner.World);if(home.Id==0)throw new InvalidOperationException("Partner home world unavailable.");
        gilPartnerName=partner.Name;gilPartnerWorld=home.Id;gilPartnerContent=ulong.TryParse(partner.ContentId,out var content)?content:0;gilPartnerRequiresParty=false;
        // Both clients must make the local decision before the recipient's FC
        // lookup. Only the current leg's unique name + home-world match counts.
        var nearby=deliveryTrade!=trade?GilTradePartner():null;
        bool Present(string account,string id)=>s.Members.Values.Any(m=>m.AccountKey==account && m.CharacterId==id);
        var meeting=DeliveryTradePosition.Meeting(Objects.LocalPlayer?.Position,nearby?.Position,
            Present(leg.FromAccount,leg.From),Present(leg.ToAccount,leg.To));
        if(meeting==DeliveryMeetingRoute.VerifyPair){
            StopDeliveryWalk("Waiting for the assigned characters.");
            deliveryNotice="Nearby · verifying both assigned characters.";return;
        }
        if(s.Plan.Supply && !leg.Checked){
            deliveryNotice="Checking "+DeliveryCharacter(leg.To)?.Name+(meeting==DeliveryMeetingRoute.Nearby?"’s bags.":"’s bags and FC access.");
            if(sending || member.CharacterId!=cid)return;
            bool? fcTeleport=true;
            if(leg.CheckEstate && meeting!=DeliveryMeetingRoute.Nearby){
                fcTeleport=AtReceiverEstate(RecipientFcAddress());
                if(fcTeleport==false)fcTeleport=RoundFcTeleport(now);
            }
            if(!fcTeleport.HasValue){deliveryNotice="Waiting to verify FC estate teleport on the recipient’s home World.";return;}
            DeliveryPost(new{type="checkBags",id=s.Id,revision=s.Revision,clientId=deliveryClientId,legId=leg.Id,fcTeleport,counts=DeliveryCounts(s,leg)});
            return;
        }
        bool checkStock=s.Plan.LiveStock && s.Plan.Collection==null && !leg.StockChecked && !leg.Started && leg.Attempt==0;
        if(checkStock && (!sending || member.CharacterId!=cid)){
            deliveryNotice="Checking the sender's available stock.";
            return;
        }
        var bags=ReadItemTradeBags();
        if(!sending && leg.TopUp && !leg.Started && leg.Attempt==0 && deliveryTrade!=trade){
            var counts=DeliveryHoldings.Counts(bags,s.Plan.Relay && s.Index==s.Plan.HandoffIndex);
            foreach(var item in leg.Requested??[]){
                int missing=DeliveryAvailability.Gap(item,counts.GetValueOrDefault(new(item.ItemId,item.Hq)),leg.Limits);
                if(missing!=(leg.Items.FirstOrDefault(i=>i.ItemId==item.ItemId && i.Hq==item.Hq)?.Quantity??0))
                    throw new InvalidOperationException("Recipient bags changed. Reconcile to recalculate missing amounts.");
            }
        }
        if(sending&&deliveryTrade!=trade){
            var kits=kitShipment?.Session==s.Id && !s.Plan.Relay?kitShipment:null;
            if(s.Plan.Relay && leg.Kit is {} guard && !leg.Started && !RelayKitReady(leg,guard))return;
            if(kits!=null && !leg.Started && leg.Attempt==0 && !KitShipmentReady(kits,leg))return;
            if(s.Plan.Collection!=null && !leg.Started)CheckCollectionOffer(s,leg,bags);
            var organizer=DeliveryGuard(s.Id,cid);
            var protectedStock=s.Plan.Reserve(s.Index)??kits?.Reserve;
            if(organizer!=null)
            {
                int Garden(uint id)=>GardenDeliveryReserve(id);
                protectedStock=DeliveryOrganizerPolicy.LiveReserve(organizer.Keep,protectedStock,Garden);
            }
            if(checkStock){
                var items=DeliveryAvailability.Offer(leg.Items,bags,
                    item=>cid==s.Plan.Carrier(s.Index)?GardenDeliveryReserve(item):0,protectedStock);
                DeliveryPost(new{type="checkStock",id=s.Id,revision=s.Revision,clientId=deliveryClientId,legId=leg.Id,items});
                return;
            }
            // Once both sides have the offer, never change quantities locally.
            foreach(var i in leg.Items){
                var have=bags.Where(b=>b.Item==i.ItemId&&b.Hq==i.Hq&&b.Tradable).Sum(b=>b.Quantity);
                var reserve=cid==s.Plan.Carrier(s.Index)?GardenDeliveryReserve(i.ItemId):0;
                reserve+=protectedStock?.FirstOrDefault(x=>x.ItemId==i.ItemId && x.Hq==i.Hq)?.Quantity??0;
                if(have-reserve<i.Quantity)throw new InvalidOperationException($"Put {i.Quantity+reserve} × {SearchItemName(i.ItemId)} in bags first ({reserve} reserved on this character).");
            }
        }
        if(deliveryTrade!=trade && !leg.Started && s.Plan.Collection==null && !sending &&
            !ItemTradePlan.CanReceiveManifest(leg.Items.Select(i=>new TradeItemAmount(i.ItemId,i.Hq,i.Quantity)).ToArray(),bags,
                id=>CrystalStorage.IsItem(id)?9999:OrganizerStackLimit(id)))
        {
            CheckDeliverySpace(s,leg,bags,now);
            return;
        }
        if(s.Plan.Round && deliveryTrade!=trade && meeting!=DeliveryMeetingRoute.Nearby &&
           CheckDeliveryProgress(s,leg,nearby,now))return;
        bool detour=deliveryTrade!=trade && s.Plan.Round && !leg.Started && leg.Armed.Count==0 &&
            (s.Detour?.Matches(leg.Id,leg.Attempt)==true || PendingRejection(s,leg)!=null);
        if(!detour && deliveryTrade!=trade && !leg.Started && WaitForDeliveryFriend(s,leg,sending,now,nearby))return;
        var moving=s.Plan.Collection==null?sending:!sending;
        // Once armed, the item trader alone owns movement before a request.
        // Never chase a player or restart travel during an offer or receipt.
        if(meeting==DeliveryMeetingRoute.Nearby){
            if(!DeliveryPartnerReady(nearby,moving,now))return;
        }else if(detour){
            if(!DeliveryDetourReady(s,leg,nearby,moving,now))return;
        }else if(deliveryTrade!=trade && s.Plan.Round){
            var route=s.Plan.Collection==null?leg:leg with{From=leg.To,To=leg.From,FromAccount=leg.ToAccount,ToAccount=leg.FromAccount};
            if(!RoundPartnersReady(s,route,nearby,moving,now))return;
        }else if(deliveryTrade!=trade){
            var world=bidWorlds!.FirstOrDefault(w=>w.Name==leg.Meeting.World);if(world.Id==0)throw new InvalidOperationException("Meeting world is unavailable.");
            var atMeeting=AtDeliveryEstate(world.Id,leg.Meeting.District,leg.Meeting.Ward,leg.Meeting.Plot);
            if(!atMeeting.HasValue){deliveryNotice="Checking the meeting point.";return;}
            if(!atMeeting.Value){StopDeliveryWalk("Left the meeting point.");if(deliveryTrip!=trip){if(LifestreamBusy()||followSession.Armed)throw new InvalidOperationException("Another travel operation is active.");GoSeeBid(world.Id,leg.Meeting.District,leg.Meeting.Ward,leg.Meeting.Plot);deliveryTrip=trip;}return;}
            if(!DeliveryPartnerReady(nearby,moving,now))return;
        }
        if(!sending && deliveryTrade!=trade && s.Plan.Collection!=null &&
           !CollectionBatch(s,leg,leg.Items,bags).SequenceEqual(leg.Items))
            throw new InvalidOperationException("Collection needs fresh inventory space. Check both bags to resize the handoff with Journal 7.11.345 or later.");
        if(!sending&&deliveryTrade!=trade&&!ItemTradePlan.CanReceiveManifest(leg.Items.Select(i=>new TradeItemAmount(i.ItemId,i.Hq,i.Quantity)).ToArray(),bags,id=>CrystalStorage.IsItem(id)?9999:OrganizerStackLimit(id)))throw new InvalidOperationException("Free enough inventory space for the complete delivery.");
        if(sending&&deliveryTrade!=trade){PrepareTradeItemShortcutLabels();if(tradeItemLabelsTask?.IsFaulted==true)throw new InvalidOperationException("Item trade actions could not be loaded.");if(tradeItemLabelsTask?.IsCompletedSuccessfully!=true)return;}
        if(!leg.Started){
            if(sending && leg.Armed.Count==0){
                deliveryPoll=deliveryReadyPoll.WhileWaiting(new(s.Id,trade),now,deliveryPoll);
                deliveryNotice="In range · waiting for the receiver's bag check.";return;
            }
            // The receiver must be listening before its readiness allows a sender to request trade.
            if(!sending&&deliveryTrade!=trade)StartDeliveryTrade(leg,false,trade);
            if(!leg.Armed.ContainsKey(deliveryClientId))DeliveryPost(new{type="arm",id=s.Id,revision=s.Revision,clientId=deliveryClientId,legId=leg.Id,counts=DeliveryCounts(s,leg)});
            if(sending && (leg.Armed.Count==0 || leg.Armed.ContainsKey(deliveryClientId)))
                deliveryPoll=deliveryReadyPoll.WhileWaiting(new(s.Id,trade),now,deliveryPoll);
            return;
        }
        if(deliveryTrade!=trade){StartDeliveryTrade(leg,sending,trade);return;}
        if(itemTrade.Running)return;
        if(itemTrade.Stage!=ItemTradeStage.Complete){
            if(s.Plan.Collection!=null && leg.Started && leg.Attempt==0 &&
                collectionSpaceFailure?.Matches(s.Id,s.Index,leg.Attempt,itemTrade.Owner,itemTrade.Trades,now)==true)
                throw new InvalidOperationException(CollectionPolicy.SpacePause);
            throw new InvalidOperationException(itemTrade.Status);
        }
        var receiptKey=new DeliveryTradeKey(s.Id,trade);
        if(leg.Receipts.ContainsKey(deliveryClientId) || deliveryReceiptWait.Wait(receiptKey,sending,leg.Receipts.Count,now)){
            deliveryPoll=deliveryReceiptPoll.WhileWaiting(receiptKey,now,deliveryPoll);
            deliveryNotice="Trade complete · checking both bag receipts.";
            return;
        }
        DeliveryPost(new{type="receipt",id=s.Id,revision=s.Revision,clientId=deliveryClientId,legId=leg.Id,confirmed=true,counts=DeliveryCounts(s,leg)});
    }
    private int GardenDeliveryReserve(uint item)
    {
        var c=CurrentSharedCharacter();if(c==null)return 0;
        var name=DataManager.GetExcelSheet<Lumina.Excel.Sheets.Item>(Dalamud.Game.ClientLanguage.English).GetRowOrDefault(item)?.Name.ToString();if(string.IsNullOrEmpty(name))return 0;
        var total=0;void Add(string required){if(required==name)total++;}
        var owned=c.Houses.Where(h=>h.World==c.World&&h.OwnerName.Equals(c.Name,StringComparison.OrdinalIgnoreCase)).Select(h=>h.Id).ToHashSet();
        var tasks=adventureBoards.SelectMany(b=>b.Stops).SelectMany(s=>s.Tasks).Where(t=>!t.Done&&t.Rule!=null&&AdventurePolicy.IsGardenTask(t)).Select(t=>t.Rule!).ToArray();
        foreach(var source in GardenPlanSources().Where(p=>tasks.Any(t=>t.Cid==c.Id&&t.HouseId==p.HouseId&&t.Batch==p.Batch)||owned.Contains(p.HouseId)&&!tasks.Any(t=>t.Cid.Length>0&&t.Cid!=c.Id&&t.HouseId==p.HouseId&&t.Batch==p.Batch))){
            var plan=EffectiveGardenPlan(source);foreach(var b in plan.Beds.Where(b=>b.Crop.Length>0&&b.Status!="confirmed")){
                Add(GardenSeedItemName(b.Crop));Add(b.Soil);if(b.ReplantOrder>0&&b.Status is not ("starter" or "replant")){Add(GardenSeedItemName(b.Crop));Add(b.StarterSoil);}
            }
        }
        foreach(var task in tasks.Where(t=>t.Cid==c.Id&&t.Kind=="growingcycle"&&t.Phase=="waiting"&&t.PlanTemplate!=null))foreach(var bed in task.PlanTemplate!.Steps){
            Add(GardenSeedItemName(bed.Crop));Add(bed.Soil);if(bed.ReplantOrder>0){Add(GardenSeedItemName(bed.Crop));Add(bed.StarterSoil);}
        }
        return total;
    }
}
