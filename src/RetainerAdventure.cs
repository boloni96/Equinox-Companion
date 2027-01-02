using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Game.ClientState.Objects.Enums;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.Game.Control;

namespace EquinoxCompanion;
public sealed partial class Plugin
{
    private enum RetainerStep { Character, Switch, Travel, Bell, List, Seller, Leave }
    private sealed record RetainerStop(string Character, HashSet<ulong> Retainers);
    private sealed record RetainerAdventure(string Board, string Generation, string Pairing, Queue<RetainerStop> Stops, bool Private, bool Apply, bool Restart)
    {
        public RetainerStep Step;
        public bool BellPause, Walking, WorkshopUnavailable, PrivateFallback;
        public DateTimeOffset MissingPlotSince;
        public readonly MissingEstateBell MissingBell = new();
        public int SkippedHousing;
        public bool UsePrivate => Private || PrivateFallback;
        public DateTimeOffset Next, Deadline;
        public ulong Owner;
        public string? BellName;
        public ulong StartBell;
        public uint BellTerritory;
        public Vector3 BellPosition;
    }
    private RetainerAdventure? retainerAdventure;
    private string retainerAdventureStatus = "";

    private void DrawRetainerAdventure(AdventureBoard board)
    {
        if (!board.Stops.Any(s => s.Tasks.Any(t => t.Rule?.Kind == "market"))) return;
        if (ImGui.CollapsingHeader("Automatic retainers"))
        {
            ImGui.BeginDisabled(retainerAdventure != null);
            var location = config.RetainerAdventurePrivate ? 1 : 0;
            if (ImGui.Combo("Bell location", ref location, "FC workshop\0Private house\0"))
            {
                config.RetainerAdventurePrivate = location == 1;
                SaveConfiguration();
            }
            ImGui.TextWrapped(location == 1 ? "Place a summoning bell inside your private house." : "Uses the FC workshop, then your private house if the FC house or workshop is unavailable.");
            var change = config.RetainerAdventureSwitch;
            if (ImGui.Checkbox("Switch assigned characters on this login", ref change))
            {
                config.RetainerAdventureSwitch = change;
                SaveConfiguration();
            }
            var apply = config.RetainerAdventureApplyPrices;
            if (ImGui.Checkbox("Apply Seller price updates", ref apply))
            {
                config.RetainerAdventureApplyPrices = apply;
                SaveConfiguration();
            }
            ImGui.BeginDisabled(!adventureFresh || !Player.IsLoaded || !config.Seller.Enabled);
            if (ImGui.Button("Start automatic retainers")) StartRetainerAdventure(board);
            ImGui.EndDisabled();
            ImGui.EndDisabled();
            if (!config.Seller.Enabled) ImGui.TextDisabled("Enable Market & Seller to run this adventure.");
        }
        if (retainerAdventure != null && ImGui.SmallButton("Stop automatic retainers")) StopRetainerAdventure("Stopped by you.");
        if (retainerAdventureStatus.Length > 0) ImGui.TextWrapped(retainerAdventureStatus);
    }

    private void StartRetainerAdventure(AdventureBoard board, bool restart=false)
    {
        var current = CurrentSharedCharacter();
        if (current == null) { retainerAdventureStatus = "Waiting for the paired character."; return; }
        if (marketLoad != null || marketLoadFailed || !marketHooksEnabled) { retainerAdventureStatus = "Wait for Market to finish loading its records."; return; }
        if (OtherRetainerAdventureWork() || sellerRun.Running || estateTrip != null || estateHomeReturn != null || assignedLogin != null || independentMoving || nativeWorldTrip != null)
        { retainerAdventureStatus = "Finish the active operation first."; return; }
        RememberLoadedLoginAccount();
        var characters = config.SharedRoster!.People.First(p=>p.Characters.Any(c=>c.Id==current.Id)).Characters;
        var stops = board.Stops.SelectMany(s=>s.Tasks).Where(t=>(restart || !t.Done) && t.Rule?.Kind=="market")
            .Select(t=>t.Rule!).Where(r=>ulong.TryParse(r.RetainerId,out var id)&&id!=0)
            .GroupBy(r=>r.Cid).Where(g=>g.Key==current.Id || config.RetainerAdventureSwitch &&
                characters.Any(c=>c.Id==g.Key && GardenServiceAccount(c)>=0))
            .OrderByDescending(g=>g.Key==current.Id)
            .Select(g=>new RetainerStop(g.Key,g.Select(r=>ulong.Parse(r.RetainerId!)).ToHashSet()));
        var queue = new Queue<RetainerStop>(stops);
        if (queue.Count==0) { retainerAdventureStatus="No pending retainer tasks for the selected characters on this login."; return; }
        retainerAdventure=new(board.Id,board.Generation,config.PairingKey,queue,config.RetainerAdventurePrivate,config.RetainerAdventureApplyPrices,restart)
            { Owner=Player.ContentId, Deadline=DateTimeOffset.UtcNow.AddMinutes(2) };
        retainerAdventureStatus="Preparing assigned retainers…";
    }

    private bool OtherRetainerAdventureWork()=>houseEntryRun!=null||RetainerWorkBlocker()!=null;
    private string? RetainerWorkBlocker()
    {
        if(ArtisanReturnActive)return "Returning to the original crafting spot";
        if(WorkshopInProgress)return "FC Workshop · "+workshopStatus;
        if(gardenTendRoute!=null || gardenCareRun?.Running==true)return "Gardening is running";
        if(TraderRunning)return "A trade is in progress";
        if(organizeRunning)return "Organizer · "+organizeStatus;
        if(retrievalRun.Running)return "Transfer · "+retrievalRun.Status;
        if(chestRunning)return "Company chest · "+chestStatus;
        if(retainerGilRunning)return "Retainer gil · "+retainerGilStatus;
        if(followSession.Armed)return "Stop FollowThem first";
        if(shoppingTravel!=null)return "Shopping travel · "+marketTravelStatus;
        if(independentQuestId!=0)return "Finish or stop the current quest";
        if(nativeHousingTrip!=null)return "Housing travel · "+nativeHousingStatus;
        return null;
    }

    private void StopRetainerAdventure(string message)
    {
        var run=retainerAdventure;
        retainerAdventure=null;
        if (run?.Step==RetainerStep.Switch) CancelAssignedLogin(message);
        if (run?.Step==RetainerStep.Travel) StopEstateTravel(message);
        if (run?.Walking==true) StopIndependentWalk(message);
        if (run?.Step==RetainerStep.Seller && sellerRun.Running) sellerRun.Stop(message);
        if (run?.BellPause==true) ReleaseSellerLocks();
        retainerAdventureStatus=message;
    }

    private unsafe void TickRetainerAdventure(DateTimeOffset now)
    {
        if (retainerAdventure is not {} run || now<run.Next) return;
        run.Next=now.AddMilliseconds(250);
        try
        {
            if (!config.SyncEnabled || !config.Seller.Enabled || config.PairingKey!=run.Pairing || adventureSelected!=run.Board ||
                OtherRetainerAdventureWork() || (sellerRun.Running && run.Step!=RetainerStep.Seller))
                throw new InvalidOperationException("Adventure, settings or active operation changed.");
            if (run.Step!=RetainerStep.Seller && now>run.Deadline) throw new InvalidOperationException("Timed out: "+retainerAdventureStatus);
            var board=adventureBoards.FirstOrDefault(b=>b.Id==run.Board && b.Generation==run.Generation);
            if (board==null || !adventureFresh) throw new InvalidOperationException("Adventure unavailable. Resume after sync.");
            if (Conditions[ConditionFlag.InCombat] || Conditions[ConditionFlag.BoundByDuty]) throw new InvalidOperationException("Stopped for combat or duty.");
            if (!Player.IsLoaded || Conditions[ConditionFlag.BetweenAreas] || Conditions[ConditionFlag.BetweenAreas51]) return;
            var stop=run.Stops.Peek();
            var current=CurrentSharedCharacter();
            if (current==null) return;
            if (run.Step==RetainerStep.Switch)
            {
                if (current.Id!=stop.Character || assignedLogin!=null)
                {
                    if (assignedLogin==null && assignedLoginError.Length>0) throw new InvalidOperationException(assignedLoginError);
                    return;
                }
                run.Owner=Player.ContentId;
                run.Step=RetainerStep.Character;
            }
            if (run.Owner!=Player.ContentId) throw new InvalidOperationException("The active character changed.");
            var destination=EstateTravelCommand.Parse(run.UsePrivate?"epriv":"ws")!.Value;
            if (run.Step==RetainerStep.Character)
            {
                var currentBoard=FilterAdventure(board);
                stop.Retainers.IntersectWith(currentBoard.Stops.SelectMany(s=>s.Tasks)
                    .Where(t=>(run.Restart || !t.Done) && t.Rule?.Kind=="market" && t.Rule.Cid==stop.Character)
                    .Select(t=>ulong.TryParse(t.Rule!.RetainerId,out var id)?id:0UL));
                if (stop.Retainers.Count==0) { Advance(); return; }
                if (current.Id!=stop.Character)
                {
                    var target=config.SharedRoster!.People.SelectMany(p=>p.Characters).First(c=>c.Id==stop.Character);
                    if (!HasRecentWorldStatus(now)){retainerAdventureStatus="Waiting for World status";return;}
                    if (LoginRestriction(target) is {} blocked){PrintEquinox("Skipping "+target.Name+" · "+blocked);Advance();return;}
                    if (!StartAssignedCharacterSwitch(target,allowLinkedAccounts:true,adventureOwner:run)) throw new InvalidOperationException(characterTravelStatus);
                    run.Step=RetainerStep.Switch;run.Deadline=now.AddMinutes(6);retainerAdventureStatus="Switching to "+target.Name;return;
                }
                if (!(SellerAddon("RetainerList")!=null && AtDestination()) && WorkflowWait(now) is {} startWait)
                { retainerAdventureStatus=startWait;return; }
                if (Player.CurrentWorld.RowId == Player.HomeWorld.RowId && Objects.LocalPlayer is {} operatorPlayer &&
                    FindBell(operatorPlayer.Position) is {} localBell && TargetWithinInteractionRange(localBell))
                {
                    run.StartBell = localBell.GameObjectId;
                    run.BellTerritory = Client.TerritoryType;
                    run.BellPosition = localBell.Position;
                }
                if (run.StartBell==0 && Player.CurrentWorld.RowId==Player.HomeWorld.RowId && !HasPlot(destination.Property))
                {
                    if (run.MissingPlotSince==default) run.MissingPlotSince=now;
                    if (now-run.MissingPlotSince<TimeSpan.FromSeconds(5))
                    { retainerAdventureStatus="Checking estate ownership for "+current.Name;return; }
                    if (!run.UsePrivate) { TryPrivate("No FC house");return; }
                    run.SkippedHousing++;
                    PrintEquinox("Skipping "+current.Name+" · no verified private house for the summoning bell.");
                    Advance();return;
                }
                run.MissingPlotSince=default;
                if (!AtDestination())
                {
                    StartEstateTravelCommand(destination, refreshYard: true);
                    if (estateTrip==null && estateHomeReturn==null) throw new InvalidOperationException("Estate travel could not start. Check the travel message.");
                }
                run.Step=RetainerStep.Travel;run.Deadline=now.AddMinutes(10);retainerAdventureStatus="Travelling to "+destination.Label;return;
            }
            if (run.Step==RetainerStep.Travel)
            {
                if (estateTrip!=null || estateHomeReturn!=null) return;
                if (run.WorkshopUnavailable && !run.UsePrivate)
                { TryPrivate("FC workshop unavailable");return; }
                if (!AtDestination())
                {
                    // Visiting characters only get their estate data after returning home.
                    if (Player.CurrentWorld.RowId==Player.HomeWorld.RowId && !HasPlot(destination.Property))
                    { run.Step=RetainerStep.Character;return; }
                    throw new InvalidOperationException("The selected estate interior was not reached. "+estateTravelStatus);
                }
                if(assignedLogin != null)return;
                var pause=sellerAutoRetainerPause.Acquire(now);
                if (pause.Error.Length>0) { if(sellerAutoRetainerPause.Held) ReleaseSellerLocks(); throw new InvalidOperationException(pause.Error); }
                run.BellPause=true;run.Step=RetainerStep.Bell;run.Deadline=now.AddMinutes(2);retainerAdventureStatus="Finding the summoning bell…";
            }
            if (!AtDestination()) throw new InvalidOperationException("Left the selected estate.");
            if (run.Step is RetainerStep.Bell or RetainerStep.List)
            {
                var pause=sellerAutoRetainerPause.Check(now);
                if (pause.Error.Length>0) throw new InvalidOperationException(pause.Error);
                if (!pause.Ready) { run.MissingBell.Reset(); retainerAdventureStatus=pause.Status; return; }
                if (SellerAddon("RetainerList")!=null)
                {
                    if (ReadSellerRetainers().Length==0) { retainerAdventureStatus="Bell opened · waiting for the game to load your retainers…"; return; }
                    if (run.Walking) { StopIndependentWalk("Bell reached");run.Walking=false; }
                    StartSeller(run.Apply,stop.Retainers);
                    if (!sellerRun.Running) throw new InvalidOperationException(sellerNotice);
                    run.BellPause=false;run.Step=RetainerStep.Seller;retainerAdventureStatus="Seller · "+current.Name;return;
                }
                if (run.Step==RetainerStep.List) return;
                if (WorkflowWait(now) is {} bellWait) { run.MissingBell.Reset();retainerAdventureStatus=bellWait;return; }
                var self=Objects.LocalPlayer;if(self==null){run.MissingBell.Reset();return;}
                var bell = FindBell(self.Position);
                if (bell == null)
                {
                    if (run.Walking)
                    {
                        StopIndependentWalk("The summoning bell disappeared.");
                        run.Walking=false;
                        run.MissingBell.Reset();
                        return;
                    }
                    var idle=run.BellPause && !independentMoving && !AtSummoningBell && !StorageOperationsPending() &&
                        !VisibleFollowAddon("RetainerList") && !WorkflowTravelActive() && !sellerRun.Running &&
                        assignedLogin==null && current.Id==stop.Character;
                    var missing=run.MissingBell.Observe(run.UsePrivate,idle,run.Step==RetainerStep.Bell,run.StartBell,now);
                    if (missing!=MissingBellAction.Wait)
                    {
                        ReleaseSellerLocks();
                        run.BellPause=false;
                        if (missing==MissingBellAction.TryPrivate)
                        {
                            TryPrivate("No summoning bell in the FC workshop");
                            return;
                        }
                        run.SkippedHousing++;
                        PrintEquinox("Skipping "+current.Name+" · no summoning bell found inside the private house.");
                        Advance();
                        return;
                    }
                    retainerAdventureStatus = run.UsePrivate ? "Looking for a placed Summoning Bell inside your private house…"
                        : "Looking for the Summoning Bell inside the FC workshop…";
                    return;
                }
                run.MissingBell.Reset();
                var distance = Vector3.Distance(self.Position, bell.Position);
                if (distance > 4)
                {
                    run.Walking = true;
                    IndependentWalk(bell.Position, 4, now, allowFlight:false, geometryOnly:true, objectRangeArrival:true);
                    retainerAdventureStatus = $"Walking to the summoning bell · {distance:F1} yalms";
                    return;
                }
                if (run.Walking) { StopIndependentWalk("Bell reached"); run.Walking = false; }
                if (!bell.IsTargetable) { retainerAdventureStatus = "Bell found · waiting for it to become targetable…"; return; }
                TargetSystem.Instance()->InteractWithObject((FFXIVClientStructs.FFXIV.Client.Game.Object.GameObject*)bell.Address,false);
                run.Step=RetainerStep.List;run.Deadline=now.AddSeconds(20);retainerAdventureStatus="Opening the retainer list…";return;
            }
            if (run.Step==RetainerStep.Seller)
            {
                if (sellerRun.Running) { retainerAdventureStatus=sellerRun.Status;return; }
                if (!sellerRun.Status.StartsWith("Finished",StringComparison.Ordinal)) throw new InvalidOperationException(sellerRun.Status);
                adventureNext=default;
                if (run.Stops.Count>1 && SellerAddon("RetainerList")!=null) CloseSellerAddon("RetainerList");
                run.Step=RetainerStep.Leave;run.Deadline=now.AddSeconds(20);
            }
            if (run.Step==RetainerStep.Leave)
            {
                if (run.Stops.Count>1 && WorkflowWait(now) is {} leaveWait) { retainerAdventureStatus=leaveWait;return; }
                Advance();
            }

            Dalamud.Game.ClientState.Objects.Types.IGameObject? FindBell(Vector3 position)
            {
                run.BellName ??= DataManager.GetExcelSheet<Lumina.Excel.Sheets.EObjName>()
                    .GetRowOrDefault(2000401)?.Singular.ToString();
                return Objects.Where(o => o.Address != 0 &&
                    (o.ObjectKind is ObjectKind.HousingEventObject or ObjectKind.EventObj or ObjectKind.EventNpc) &&
                    ((o.ObjectKind == ObjectKind.EventObj && o.BaseId == 2000401) ||
                     (!string.IsNullOrEmpty(run.BellName) && string.Equals(o.Name.TextValue, run.BellName, StringComparison.OrdinalIgnoreCase)) ||
                     string.Equals(o.Name.TextValue, "Summoning Bell", StringComparison.OrdinalIgnoreCase) ||
                     o.Name.TextValue == "リテイナーベル" ||
                     (o.ObjectKind != ObjectKind.HousingEventObject &&
                      string.Equals(DataManager.GetExcelSheet<Lumina.Excel.Sheets.EObjName>(Dalamud.Game.ClientLanguage.English)
                          .GetRowOrDefault(o.BaseId)?.Singular.ToString(), "summoning bell", StringComparison.OrdinalIgnoreCase))))
                    .Where(o => run.StartBell == 0 || o.GameObjectId == run.StartBell)
                    .OrderByDescending(o => o.IsTargetable)
                    .ThenBy(o => Vector3.DistanceSquared(position, o.Position)).FirstOrDefault();
            }
            bool HasPlot(int property) => AddressOf(EstateDestinationHouse(property)) is { Apartment:false } plot &&
                plot.WorldId==Player.HomeWorld.RowId;
            void TryPrivate(string reason)
            {
                run.MissingBell.Reset();
                run.PrivateFallback=true;
                run.MissingPlotSince=default;
                run.Step=RetainerStep.Character;
                run.Deadline=now.AddMinutes(2);
                retainerAdventureStatus=reason+" · trying the private house for "+current.Name;
                PrintEquinox(retainerAdventureStatus);
            }
            bool AtDestination()
            {
                if (Player.CurrentWorld.RowId!=Player.HomeWorld.RowId) return false;
                if (run.StartBell != 0) return Client.TerritoryType == run.BellTerritory && Objects.LocalPlayer is {} operatorPlayer &&
                    Vector3.DistanceSquared(operatorPlayer.Position, run.BellPosition) <= 16;
                var estate=AddressOf(EstateDestinationHouse(destination.Property));
                var inside=ReadEstateInterior(HousingManager.Instance());
                return estate!=null && inside!=null && EstateTravelCommand.InteriorArrived(destination.Mode,SameEstate(inside,estate),inside.Workshop,inside.Room);
            }
            void Advance()
            {
                run.MissingBell.Reset();
                run.StartBell=0;
                run.WorkshopUnavailable=run.PrivateFallback=false;
                run.MissingPlotSince=default;
                run.Stops.Dequeue();
                if (run.Stops.Count==0) { retainerAdventure=null;retainerAdventureStatus=run.SkippedHousing>0
                    ? $"Retainer route finished · {run.SkippedHousing} skipped for missing housing or bells."
                    : "Retainer route finished. Journal confirmation follows the recorded checks.";return; }
                run.Step=RetainerStep.Character;run.Deadline=now.AddMinutes(2);
            }
        }
        catch(Exception ex) { StopRetainerAdventure(ex.Message); }
    }
}
