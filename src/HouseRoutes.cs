using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Game.ClientState.Objects.Enums;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.Game.Control;
using FFXIVClientStructs.FFXIV.Client.Game.UI;

namespace EquinoxCompanion;

public sealed partial class Plugin
{
    private sealed record RouteCapture(HouseRouteBook Book,string Key,Address Plot,bool Workshop,ulong Actor,DateTimeOffset Start)
    {
        public List<HouseStep> Points=new();
        public DateTimeOffset Last,Press;
        public bool Air;
        public bool ContinueInside;
        public DateTimeOffset Waiting;
    }
    private RouteCapture? captureTrail;
    private string trailNotice="",removeTrail="";
    private readonly Dictionary<string,ushort> trailWorlds=new(StringComparer.OrdinalIgnoreCase);
    private static string TrailKey(Address a,bool indoor)=>HouseRouteBook.Key(a.WorldId,a.TerritoryTypeId,a.Ward,a.Plot,indoor);
    private bool HouseRouteTravelActive => goSeeHomeTrip!=null || goSeeFriendTrip!=null || nativeHousingTrip!=null || nativeWorldTrip!=null;
    private void DrawHouseRoutes()
    {
        var book=ActiveRoutes();
        if(book==null || config.SharedRoster is not {} roster){ImGui.TextWrapped("Pair with the Journal to manage house routes.");return;}
        DrawRouteWarningFilter(book,roster);
        ImGui.TextWrapped(!VoyagesPaired?"Sync paused · saves queued":routeReadTask!=null?"Checking paired routes…":routeSyncStatus);
        ImGui.TextWrapped("Record from the teleport landing to the interior. For an FC, continue to the workshop.");
        SameLineIfFits(32);
        WorkshopInfoHint("GO SEE takes your current character outside the house.");
        if(HouseRouteTravelActive){
            ImGui.TextWrapped(bidTravelMessage);
            DrawGoSeeHomeStop();
        }
        if(trailNotice.Length>0)ImGui.TextWrapped(trailNotice);
        if(captureTrail is {} live){
            ImGui.TextWrapped($"Recording {(live.Workshop?"inside":"outside")} · W{live.Plot.Ward} P{live.Plot.Plot} · {live.Points.Count} points");

            if(ImGui.Button("Cancel")){captureTrail=null;trailNotice="Current leg discarded.";}
        }
        if(!ImGui.BeginTabBar("route-people",ImGuiTabBarFlags.FittingPolicyScroll))return;
        var visitBusy=captureTrail!=null || NearbyTravelBusy() || LoginTravelBusy();
        foreach(var person in roster.People){
            if(!ImGui.BeginTabItem(person.Name+"###route-"+person.Id))continue;
            bool shown=false;
            foreach(var account in person.Characters.GroupBy(SharedCharacterGrouping.AccountKey)){
                if(routeWarningsOnly && !account.Any(c=>c.Houses.Any(h=>TrailAddress(h) is {} a && RouteFlag(book,a)!="")))continue;
                shown=true;
                if(!ImGui.TreeNode(account.First().Account+"###routes-"+account.Key))continue;
                foreach(var linked in account.SelectMany(c=>c.Houses.Select(h=>(c,h)))
                    .Where(x=>x.h.Plot is >=1 and <=60 && x.h.Ward is >=1 and <=60)
                    .GroupBy(x=>(x.h.World,Territory:NativeHousingPolicy.District(x.h.District)?.Territory,x.h.Ward,x.h.Plot))
                    .OrderBy(x=>x.Key.World).ThenBy(x=>x.Key.Ward).ThenBy(x=>x.Key.Plot)){
                    var h=linked.First().h;
                    if(TrailAddress(h) is not {} address)continue;
                    string flag=RouteFlag(book,address);
                    if(routeWarningsOnly && flag=="")continue;
                    bool fc=linked.Any(x=>x.h.Type=="Free Company house");
                    var kind=fc?"FC":linked.Any(x=>x.c.Name==h.OwnerName)?"Private":"Shared";
                    var full=book.Read(TrailKey(address,false)).Length>0 && (!fc || book.Read(TrailKey(address,true)).Length>0);
                    ImGui.BeginDisabled(visitBusy || captureTrail!=null);
                    bool visit=ImGui.SmallButton("GO SEE###visit-"+TrailKey(address,false));
                    if(ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
                        ImGui.SetTooltip(captureTrail!=null?"Finish or cancel your recording first.":visitBusy?"Log in and finish any active travel or routine first.":
                            $"Visit {h.World} · {h.District} W{h.Ward} P{h.Plot} with your current character. Stops outside without recording.");
                    ImGui.EndDisabled();
                    if(visit){
                        VisitSharedHouse(h);
                        visitBusy=true;
                        trailNotice=HouseRouteTravelActive?"":characterTravelStatus;
                        ImGui.SetNextItemOpen(true,ImGuiCond.Always);
                    }
                    ImGui.SameLine();
                    ImGui.PushStyleColor(ImGuiCol.Text,flag!=""?RouteWarningColor:TrailColor(full));
                    var open=ImGui.TreeNode($"{flag}{kind} · {h.World} · {h.District} W{h.Ward} P{h.Plot}###{TrailKey(address,false)}");
                    ImGui.PopStyleColor();
                    if(flag!="" && ImGui.IsItemHovered())RouteWarningTip(book,address);
                    if(!open)continue;
                    ImGui.TextWrapped(h.Name+" · "+string.Join(", ",linked.Select(x=>x.c.Name).Distinct()));
                    if(fc && captureTrail==null && ImGui.Button("Start full FC route"))
                        BeginTrail(book,address,false,true);
                    DrawTrailLeg(book,address,false);
                    if(fc || book.Warnings.ContainsKey(TrailKey(address,true)))DrawTrailLeg(book,address,true);
                    ImGui.TreePop();
                }
                ImGui.TreePop();
            }
            if(routeWarningsOnly && !shown)ImGui.TextDisabled("No route warnings for this person.");
            ImGui.EndTabItem();
        }
        ImGui.EndTabBar();
    }
    private static Vector4 TrailColor(bool saved)=>saved?new(.46f,.9f,.59f,1):new(1,.45f,.43f,1);
    private void DrawTrailLeg(HouseRouteBook book,Address plot,bool indoor)
    {
        var key=TrailKey(plot,indoor);
        var points=book.Read(key);
        bool saved=points.Length>0;
        ImGui.PushID(key);
        var state=book.Queue.ContainsKey(key)?"Queued":saved?"Paired":"Missing";
        ImGui.TextColored(TrailColor(saved),(indoor?"Inside → Workshop":"Plot → Door")+" · "+state);
        if(saved && ImGui.IsItemHovered())ImGui.SetTooltip($"{points.Length} points · {points.Count(x=>x.Jump)} jumps");
        DrawHousePathWarning(book,key,saved);
        if(book.Conflicts.TryGetValue(key,out var mine)){
            ImGui.TextWrapped("Another client changed this route.");
            if(ImGui.SmallButton(mine.Points.Length==0?"Retry removal":"Use my recording"))SaveHouseTrail(book,key,mine.Points);
            ImGui.SameLine();
            if(ImGui.SmallButton("Keep paired")){book.Conflicts.Remove(key);SaveConfiguration();}
        }else if(captureTrail==null){
            if(ImGui.SmallButton(indoor?"Start inside only":"Start outside only"))
                BeginTrail(book,plot,indoor,false);
            if(saved){
                ImGui.SameLine();
                if(removeTrail!=key){if(ImGui.SmallButton("Remove"))removeTrail=key;}
                else{
                    if(ImGui.SmallButton("Remove for both")){SaveHouseTrail(book,key,[]);removeTrail="";}
                    ImGui.SameLine();if(ImGui.SmallButton("Cancel"))removeTrail="";
                }
            }
        }
        ImGui.PopID();
    }
    private unsafe bool AtTrailPlot(Address a,bool indoor)
    {
        var m=HousingManager.Instance();
        if(m==null || Player.CurrentWorld.RowId!=a.WorldId)return false;
        if(indoor)return ReadEstateInterior(m) is {Workshop:false,Room:0} house && SameEstate(house,a);
        if(m->GetCurrentHousingTerritoryType()!=HousingTerritoryType.Outdoor ||
            Client.TerritoryType!=a.TerritoryTypeId || m->GetCurrentWard()!=a.Ward-1)return false;
        var outside=AddressOf(m->GetCurrentHouseId());
        return outside==null || SameEstate(outside,a);
    }
    private ulong? TrailEntrance(Address plot,bool indoor,Vector3 position)=>indoor
        ? Objects.FirstOrDefault(o=>o.IsTargetable && IsWorkshopDoor(o) && TargetWithinInteractionRange(o))?.GameObjectId
        : ReachablePlotDoor(plot,position);

    private void BeginTrail(HouseRouteBook book,Address plot,bool indoor,bool full)
    {
        if(HouseRouteTravelActive || estateHomeReturn!=null){
            trailNotice="Wait for travel to finish before recording.";
            return;
        }
        if(!Player.IsLoaded || estateTrip!=null || independentMoving || Objects.LocalPlayer==null ||
           !AtTrailPlot(plot,indoor)){
            trailNotice=indoor?"Enter this house first.":"Stand at this plot’s teleport landing first.";
            return;
        }
        trailNotice="";
        captureTrail=new(book,TrailKey(plot,indoor),plot,indoor,Player.ContentId,DateTimeOffset.UtcNow){ContinueInside=full};
        SampleHouseRoute(DateTimeOffset.UtcNow);
    }
    private unsafe void SampleHouseRoute(DateTimeOffset now)
    {
        if(captureTrail is not {} r)return;
        void Discard(){captureTrail=null;trailNotice="Recording stopped · character, location or activity changed.";}
        if(r.Book!=ActiveRoutes() || estateTrip!=null || independentMoving || now-r.Start>TimeSpan.FromMinutes(5)){
            Discard();return;
        }
        // The game drops the player object and estate identity during a zone change.
        // Keep the last outdoor position until the destination itself is confirmed.
        if(Conditions[ConditionFlag.BetweenAreas] || Conditions[ConditionFlag.BetweenAreas51] ||
           !Player.IsLoaded || Objects.LocalPlayer is not {} self)return;
        if(Player.ContentId!=r.Actor || Conditions[ConditionFlag.InCombat]){Discard();return;}
        var manager=HousingManager.Instance();
        if(manager==null)return;
        var inside=ReadEstateInterior(manager);
        if(inside!=null && (!r.Workshop || inside.Workshop || inside.Room!=0)){
            if(!HouseRouteBook.Reached(r.Plot,inside,r.Workshop)){Discard();return;}
            if(r.Points.Count<2){captureTrail=null;trailNotice="Walk a longer route before entering. Previous recording kept.";return;}
            SaveHouseTrail(r.Book,r.Key,r.Points.ToArray());
            captureTrail=null;
            trailNotice="Recorded · "+(r.Workshop?"workshop":"door")+" · "+r.Points.Count+" points.";
            if(!r.Workshop && r.ContinueInside){
                captureTrail=new(r.Book,TrailKey(r.Plot,true),r.Plot,true,r.Actor,now);
                trailNotice="Door route saved. Now enter the workshop.";
                if(!HelperInCutscene())captureTrail.Points.Add(new(self.Position.X,self.Position.Y,self.Position.Z,self.Rotation));
            }
            return;
        }
        if(!AtTrailPlot(r.Plot,r.Workshop)){
            if(r.Waiting==default)r.Waiting=now;
            if(now-r.Waiting>TimeSpan.FromSeconds(15))Discard();
            return;
        }
        r.Waiting=default;
        if(HelperInCutscene())return;
        var pos=self.Position;
        bool air=Conditions[ConditionFlag.Jumping];
        bool jump=air&&!r.Air;
        r.Air=air;
        bool prompt=VisibleFollowAddon(r.Workshop?"SelectString":"SelectYesno");
        if(!jump && now-r.Last<TimeSpan.FromMilliseconds(65))return;
        r.Last=now;
        var last=r.Points.LastOrDefault();
        float distance=last==null?0:Vector3.Distance(last.Position(),pos);
        if(distance>5 || r.Points.Count>=1200){
            captureTrail=null;trailNotice="Recording stopped · position gap or route length limit.";return;
        }
        if(last==null || distance>=.45f || jump || (prompt && distance>.08f)){
            r.Points.Add(new(pos.X,pos.Y,pos.Z,self.Rotation,jump));r.Press=default;
        }else if(!air && FollowMovementKeysHeld() && distance<.12f){
            if(r.Press==default)r.Press=now;
            if(now-r.Press>TimeSpan.FromMilliseconds(200))
                r.Points[^1]=last with {Push=Math.Min(2000,(int)(now-r.Press).TotalMilliseconds),Heading=self.Rotation};
        }else r.Press=default;
    }
    private int JoinHouseTrail(HouseStep[] path,Vector3 pos)
    {
        if(!GameWalkingCollision.Available())return -1;
        return HouseRouteBook.JoinIndex(path,pos,(from,to)=>
            Vector3.DistanceSquared(from,to)<.0025f || independentCollision.Traverse(from,to));
    }
    private void StartHouseTrail(EstateTrip trip,HouseStep[] trail,int start,bool indoor,DateTimeOffset now)
    {
        TrackHousePath(trip,selectingSaved:true);
        trip.TriedPath=start==0;
        StopIndependentWalk("Following saved estate route");
        trip.Trail=trail;trip.TrailPairing=config.PairingKey;trip.TrailIndex=start;trip.PushUntil=default;trip.TrailProgress=now;
        estateTravelStatus=$"Joining saved {(indoor?"workshop":"door")} route · {start+1}/{trail.Length}";
        RecordTravelPrompt("Starting saved house route",new{indoor,trip.Destination.Ward,trip.Destination.Plot,start,count=trail.Length});
    }
    private unsafe bool ReplayHouseRoute(EstateTrip trip,Vector3 pos,DateTimeOffset now)
    {
        bool indoor=trip.Stage==5;
        if(indoor && now-trip.ActionAt<TimeSpan.FromSeconds(3))return true;
        if(trip.Trail==null){
            if(indoor?trip.InteriorChecked:trip.YardChecked)return false;
            if(trip.Door==0 && routeReadTask!=null && now-trip.ActionAt<TimeSpan.FromSeconds(5) &&
                ActiveRoutes()?.Read(TrailKey(trip.Destination,indoor)).Length==0){
                estateTravelStatus="Checking paired house routes";return true;
            }
            if(indoor)trip.InteriorChecked=true;else trip.YardChecked=true;
            if(trip.Door!=0 || ActiveRoutes()?.Read(TrailKey(trip.Destination,indoor)) is not {Length:>=2} trail)return false;
            if(!HouseRouteBook.Valid(trail))return false;
            TrackHousePath(trip,selectingSaved:true);
            if(TrailEntrance(trip.Destination,indoor,pos) is {} ready){
                trip.Door=ready;trip.Stage=indoor?5:2;return false;
            }
            int start=0;
            if(indoor){
                start=JoinHouseTrail(trail,pos);
                if(start<0){
                    if(Vector3.Distance(pos,trail[0].Position())>2.5f)return false;
                    start=0;
                }
            }else if(Vector3.Distance(pos,trail[0].Position())>2.5f)
                throw new InvalidOperationException("Saved door route starts away from the teleport landing. Record again from the landing.");
            StartHouseTrail(trip,trail,start,indoor,now);
        }
        var steps=trip.Trail!;
        if(trip.TrailPairing!=config.PairingKey || !AtTrailPlot(trip.Destination,indoor))
            throw new InvalidOperationException("Saved route stopped · pairing or estate changed.");
        if(FollowMovementKeysHeld())throw new InvalidOperationException("Saved route stopped by your movement.");
        if(IndependentMovementWindow()||FollowStopTextEntryActive()||Conditions[ConditionFlag.OccupiedInEvent]||
           Conditions[ConditionFlag.OccupiedInQuestEvent]||independentInputYield.Waiting(now)){
            independentLease.Revoke();trip.TrailProgress=now;return true;
        }
        if(TrailEntrance(trip.Destination,indoor,pos) is {} door){
            StopIndependentWalk("Saved route reached the entrance");
            trip.Door=door;trip.Stage=indoor?5:2;trip.Trail=null;return true;
        }
        if(MovementInputWaiting(groundMovementRetry,now)){
            trip.TrailProgress=now;estateTravelStatus=independentWalkStatus;return true;
        }
        if(now-trip.TrailProgress>TimeSpan.FromSeconds(5))
            throw new InvalidOperationException("Saved house route blocked · check the furniture or record the route again.");
        while(trip.TrailIndex<steps.Length){
            var target=steps[trip.TrailIndex];
            var delta=target.Position()-pos;
            if(delta.Length()>5)throw new InvalidOperationException("Too far from the saved house route.");
            var horizontal=MathF.Sqrt(delta.X*delta.X+delta.Z*delta.Z);
            if(horizontal>(target.Jump || target.Push>0 ? .35f : .53f)){
                SteerHouseTrail(MathF.Atan2(delta.X,delta.Z));break;
            }
            if(target.Push>0){
                if(trip.PushUntil==default){
                    if(!TryMovementInput(ActivateGroundInput))return true;
                    trip.PushUntil=now.AddMilliseconds(target.Push);
                }
                if(now<trip.PushUntil){SteerHouseTrail(target.Heading);break;}
                trip.PushUntil=default;
            }
            if(target.Jump && !Conditions[ConditionFlag.Jumping]){
                var action=ActionManager.Instance();
                if(action==null || !action->UseAction(ActionType.GeneralAction,2)){independentLease.Revoke();return true;}
            }
            trip.TrailIndex++;trip.TrailProgress=now;
        }
        if(trip.TrailIndex==steps.Length){
            StopIndependentWalk("Saved route complete · checking entrance");
            trip.SavedWorkshopEndpoint=indoor;
            trip.Trail=null;trip.Stage=indoor?5:2;trip.ActionAt=now.AddSeconds(-3);
            estateTravelStatus=indoor?"Saved workshop route complete · checking the chambers entrance":"Saved door route complete · checking entrance";
            return true;
        }
        estateTravelStatus=$"Saved {(indoor?"workshop":"door")} route · {Math.Min(trip.TrailIndex+1,steps.Length)}/{steps.Length}";
        return true;
    }
    private void SteerHouseTrail(float heading)
    {
        if(!TryMovementInput(ActivateGroundInput))return;
        independentHeading=heading;independentSpeed=1;
        independentMoving=true;independentLease.Arm(DateTimeOffset.UtcNow);independentPulseUntil=independentLease.Until;
    }
}
