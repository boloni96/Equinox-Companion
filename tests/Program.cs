using System.Text.Json;
using EquinoxCompanion;
// Threaded tests must run after module initialization releases the runtime lock.
BackgroundDisplayTests.Run();
var time = DateTimeOffset.Parse("2026-09-29T00:00:00Z");
var gate = new ObservationGate();
void Check(string name, string? actual, string? expected) { if (actual != expected) throw new Exception($"{name}: {actual} != {expected}"); Console.WriteLine($"PASS {name}"); }
var errorDir = Path.Combine(Path.GetTempPath(), "equinox-errors-" + Guid.NewGuid().ToString("N"));
try
{
    var journal = new ErrorJournal(errorDir);
    journal.Record("test", "Known failure", "event-a", "house.entered");
    journal.Record("test", "Known failure", "event-a", "house.entered");
    Check("error log deduplicates repeats", journal.Snapshot().Length.ToString(), "1");
    var reopened = new ErrorJournal(errorDir);
    Check("error history survives reopening", reopened.Snapshot().Length.ToString(), "1");
    var entry = JsonDocument.Parse(reopened.Snapshot()[0]);
    Check("error event remains identifiable", entry.RootElement.GetProperty("eventId").GetString(), "event-a");
    File.WriteAllText(journal.FilePath, new string(' ', 1_000_001));
    journal.Record("test", "Another failure");
    Check("oversized log rotates", File.Exists(journal.FilePath + ".previous").ToString(), "True");
    Check("new log remains bounded", (new FileInfo(journal.FilePath).Length < 10000).ToString(), "True");
    var blocked = Path.Combine(errorDir, "not-a-directory"); File.WriteAllText(blocked, "file");
    var unavailable = new ErrorJournal(blocked); unavailable.Record("test", "Failure");
    Check("log write failure does not crash", (unavailable.WriteFailure is not null).ToString(), "True");
}
finally { Directory.Delete(errorDir, true); }
var houseOwner = new SharedCharacter("owner", "Owner Example", "World A", "", "", "", []);
var houseTenant = houseOwner with { Id = "tenant", Name = "Tenant Example" };
var sharedPrivate = new SharedHouse("house", "", "Private house", "", "World A", "", 1, 1, "", houseOwner.Name, "", "", null, false);
Check("shared private owner counts", SharedHousingEligibility.CountsForCharacter(houseOwner, sharedPrivate, [houseOwner, houseTenant]).ToString(), "True");
Check("shared private tenant excluded", SharedHousingEligibility.CountsForCharacter(houseTenant, sharedPrivate, [houseOwner, houseTenant]).ToString(), "False");
Check("unknown private owner excluded", SharedHousingEligibility.CountsForCharacter(houseOwner, sharedPrivate with { OwnerName = "" }, [houseOwner]).ToString(), "False");
Check("other-world owner excluded", SharedHousingEligibility.CountsForCharacter(houseOwner with { World = "World B" }, sharedPrivate, [houseOwner]).ToString(), "False");
Check("ambiguous private owner excluded", SharedHousingEligibility.CountsForCharacter(houseOwner, sharedPrivate, [houseOwner, houseOwner with { Id = "duplicate" }]).ToString(), "False");
Check("linked FC member counts for bar", SharedHousingEligibility.CountsForCharacter(houseTenant, sharedPrivate with { Type = "Free Company house" }, [houseOwner, houseTenant]).ToString(), "True");
Check("debounce initial location", gate.Observe("house-a", time), null);
Check("startup inside is not entry", gate.Observe("house-a", time.AddSeconds(2)), "house.observedInside");
Check("standing inside does not repeat", gate.Observe("house-a", time.AddSeconds(10)), null);
Check("transient outside", gate.Observe("outside", time.AddSeconds(11)), null);
Check("transient return", gate.Observe("house-a", time.AddMilliseconds(11250)), null);
Check("no false revisit after transient", gate.Observe("house-a", time.AddSeconds(13)), null);
gate.Observe("outside", time.AddSeconds(14)); gate.Observe("outside", time.AddSeconds(16));
gate.Observe("house-a", time.AddSeconds(17));
Check("real revisit", gate.Observe("house-a", time.AddSeconds(19)), "house.entered");
gate.Reset(); gate.Observe("house-a", time.AddSeconds(20));
Check("character switch/reload is not entry", gate.Observe("house-a", time.AddSeconds(22)), "house.observedInside");
gate.Observe("house-b", time.AddSeconds(23));
Check("unseen doorway stays observation", gate.Observe("house-b", time.AddSeconds(25)), "house.observedInside");

var actor = new Actor("synthetic", "Test", 1, 1);
var address = new Address("house-a", 1, 1, 15, 15, 0, false, false);
GardenSnapshot Sample(int ms, string? target, Address? place = null) =>
    new(time.AddMilliseconds(ms), actor, place ?? address, target, target, null, null, false, []);
var context = GardenContext.Capture(null, Sample(0, "bed-a"));
context = GardenContext.Capture(context, Sample(100, null));
Check("retain target after game clears it", context.CandidateAt(time.AddMilliseconds(150))?.TargetId, "bed-a");
Check("do not use stale framework context", context.CandidateAt(time.AddMilliseconds(900))?.TargetId, null);
context = GardenContext.Capture(context, Sample(1900, null));
Check("recent target expires", context.CandidateAt(time.AddMilliseconds(2100))?.TargetId, null);
context = GardenContext.Capture(context, Sample(2200, "bed-b"));
Check("new target replaces old bed", context.CandidateAt(time.AddMilliseconds(2210))?.TargetId, "bed-b");
context = GardenContext.Capture(context, Sample(2250, null, address with { HouseId = "house-b", Plot = 16 }));
Check("house switch clears target", context.CandidateAt(time.AddMilliseconds(2260))?.TargetId, null);
context = GardenContext.Capture(null, Sample(2300, "bed-a"));
context = GardenContext.Capture(context, Sample(2350, null) with { Actor = actor with { ContentId = "other" } });
Check("character switch clears target", context.CandidateAt(time.AddMilliseconds(2360))?.TargetId, null);
context = GardenContext.Capture(null, Sample(2400, null));
Check("zone or recording reset has no old target", context.CandidateAt(time.AddMilliseconds(2410))?.TargetId, null);
context = GardenContext.Capture(null, Sample(2500, "bed-a") with { Address = null });
Check("unknown property cannot match a bed", context.CandidateAt(time.AddMilliseconds(2510))?.TargetId, null);
Check("failed fertilizer is not success", GardenSignals.Classify(4010), "fertilizing.failed.noFertilizer");
Check("healthy crop is not watering proof", GardenSignals.Classify(4017), "crop.status.doingWell");
Check("immature removal is not harvest", GardenSignals.Classify(4025), "crop.removed");
Check("items alone are not harvest proof", GardenSignals.Classify(751), "item.received");
Check("unknown log cannot create garden action", GardenSignals.Classify(603), "unclassified");

var menu = new GardenMenu(1, time, Sample(0, "bed-a"), "1st Bed, 1st Patch", ["Fertilize Crop", "Tend Crop", "Remove Crop", "Quit"]);
Check("resolve submitted tend option", menu.OptionAt(1), "Tend Crop");
Check("quit stays quit", menu.OptionAt(3), "Quit");
Check("negative callback is not tend", menu.OptionAt(-1), null);
Check("out of range callback stays unknown", menu.OptionAt(4), null);
Check("missing callback stays unknown", menu.OptionAt(null), null);
Check("different bed cannot inherit menu", menu.Matches(time.AddSeconds(1), Sample(1000, "bed-b")).ToString(), "False");
Check("matching bed can use menu", menu.Matches(time.AddSeconds(1), Sample(1000, "bed-a")).ToString(), "True");
Check("expired menu cannot match", menu.Matches(time.AddSeconds(61), Sample(61000, "bed-a")).ToString(), "False");
Check("different property cannot inherit menu", menu.Matches(time.AddSeconds(1), Sample(1000, "bed-a", address with { HouseId = "other" })).ToString(), "False");

var intent = TendIntent.From(menu, "Tend Crop", time)!;
Check("successful tend identifies bed", intent.Confirm(4017, time.AddMilliseconds(400), Sample(400, "bed-a"))?.Bed.ToString(), "1");
Check("successful tend identifies patch", intent.Confirm(4017, time.AddMilliseconds(400), Sample(400, "bed-a"))?.Patch.ToString(), "1");
Check("quit never creates intent", TendIntent.From(menu, "Quit", time)?.EventId, null);
Check("unknown title does not invent bed", TendIntent.From(menu with { Title = "Unknown" }, "Tend Crop", time)?.EventId, null);
Check("failure cannot confirm tend", intent.Confirm(4010, time.AddMilliseconds(400), Sample(400, "bed-a"))?.EventId, null);
Check("wrong target cannot confirm", intent.Confirm(4017, time.AddMilliseconds(400), Sample(400, "bed-b"))?.EventId, null);
Check("wrong house cannot confirm", intent.Confirm(4017, time.AddMilliseconds(400), Sample(400, "bed-a", address with { HouseId = "other" }))?.EventId, null);
Check("wrong character cannot confirm", intent.Confirm(4017, time.AddMilliseconds(400), Sample(400, "bed-a") with { Actor = actor with { ContentId = "other" } })?.EventId, null);
Check("stale intent cannot confirm", intent.Confirm(4017, time.AddSeconds(21), Sample(21000, "bed-a"))?.EventId, null);
Check("earlier log cannot confirm", intent.Confirm(4017, time.AddMilliseconds(-1), Sample(0, "bed-a"))?.EventId, null);
Check("missing target cannot confirm", intent.Confirm(4017, time.AddMilliseconds(400), null)?.EventId, null);
Check("duplicate response has same dedupe key", intent.Confirm(4017, time.AddMilliseconds(450), Sample(450, "bed-a"))?.EventId, intent.EventId);

// Optional private replay input; never copy player diagnostics into the repository.
if (args.Length > 0 && args[0] != "--queue" && args[0] != "--garden-chat")
{
    var opts = new System.Text.Json.JsonSerializerOptions { PropertyNameCaseInsensitive = true };
    using var document = System.Text.Json.JsonDocument.Parse(File.ReadAllText(args[0]));
    TendIntent? pending = null;
    var saved = new HashSet<string>();
    var quits = 0;
    foreach (var item in document.RootElement.GetProperty("diagnostics").EnumerateArray().OrderBy(x => x.GetProperty("observedAt").GetDateTimeOffset()))
    {
        var at = item.GetProperty("observedAt").GetDateTimeOffset();
        var data = item.GetProperty("data");
        var kind = item.GetProperty("kind").GetString();
        if (kind == "garden.callbackObservation")
        {
            var target = System.Text.Json.JsonSerializer.Deserialize<GardenSnapshot>(data.GetProperty("candidateTarget").GetRawText(), opts)!;
            var option = data.GetProperty("selectedOptionCandidate").GetString();
            if (option == "Quit") quits++;
            pending = TendIntent.From(new GardenMenu(1, at, target, data.GetProperty("menuTitle").GetString()!, []), option, at);
        }
        else if (kind == "game.logObservation")
        {
            var target = System.Text.Json.JsonSerializer.Deserialize<GardenSnapshot>(data.GetProperty("candidateTarget").GetRawText(), opts);
            var result = pending?.Confirm(data.GetProperty("logMessageId").GetUInt32(), at, target);
            if (result is not null) saved.Add(result.EventId);
        }
    }
    Check("private replay: eight confirmed tends", saved.Count.ToString(), "8");
    Check("private replay: three cancelled selections", quits.ToString(), "3");
}

var plantTarget = Sample(0, "bed-a") with { TargetDetails = new(2003757, 1, "EventObj", 0, 0, 0) };
Check("remove only menu has two visible choices",GardenMenu.VisibleOptionCount(4,4,"Remove Crop","Quit").ToString(),"2");
var removalMenu=menu with {Target=plantTarget};
var removal=RemoveIntent.From(removalMenu,"Remove Crop",time)!;
Check("confirmed crop removal clears exact bed",removal.Confirm(4025,time.AddSeconds(1),plantTarget)?.Bed.ToString(),"1");
Check("confirmed withered removal clears exact bed",removal.Confirm(4018,time.AddSeconds(1),plantTarget)?.Kind,"garden.empty");
Check("removal cancellation creates no intent",RemoveIntent.From(removalMenu,"Quit",time)?.EventId,null);
Check("removal denial never clears",removal.Confirm(4026,time.AddSeconds(1),plantTarget)?.EventId,null);
Check("healthy status never confirms removal",removal.Confirm(4017,time.AddSeconds(1),plantTarget)?.EventId,null);
Check("removal other target rejected",removal.Confirm(4025,time.AddSeconds(1),plantTarget with {TargetId="bed-b"})?.EventId,null);
Check("removal other house rejected",removal.Confirm(4025,time.AddSeconds(1),plantTarget with {Address=address with {HouseId="other"}})?.EventId,null);
Check("removal other actor rejected",removal.Confirm(4025,time.AddSeconds(1),plantTarget with {Actor=actor with {ContentId="other"}})?.EventId,null);
Check("removal expired intent rejected",removal.Confirm(4025,time.AddSeconds(31),plantTarget)?.EventId,null);
Check("removal earlier response rejected",removal.Confirm(4025,time.AddSeconds(-1),plantTarget)?.EventId,null);
Check("removal absent context rejected",removal.Confirm(4025,time.AddSeconds(1),null)?.EventId,null);
Check("removal unknown title rejected",RemoveIntent.From(removalMenu with {Title="Unknown"},"Remove Crop",time)?.EventId,null);
Check("removal non garden rejected",RemoveIntent.From(removalMenu with {Target=plantTarget with {TargetDetails=null}},"Remove Crop",time)?.EventId,null);

var planting = new PlantIntent("plant-test", time, plantTarget, new(7731, "Mirror Apple Seeds", 7766, "Grade 3 Thanalan Topsoil"));
Check("planting requires success response", planting.Confirm(4017, [1, 1], time.AddSeconds(1), plantTarget)?.EventId, null);
Check("planting failed response never records", planting.Confirm(4005, [1, 1], time.AddSeconds(1), plantTarget)?.EventId, null);
Check("planting exact success", planting.Confirm(4015, [2, 8], time.AddSeconds(1), plantTarget)?.Bed.ToString(), "8");
Check("planting uses confirmed patch", planting.Confirm(4015, [2, 8], time.AddSeconds(1), plantTarget)?.Patch.ToString(), "2");
Check("planting wrong target rejected", planting.Confirm(4015, [1, 1], time.AddSeconds(1), plantTarget with {TargetId="other"})?.EventId, null);
Check("planting wrong character rejected", planting.Confirm(4015, [1, 1], time.AddSeconds(1), plantTarget with {Actor=actor with {ContentId="other"}})?.EventId, null);
Check("planting wrong property rejected", planting.Confirm(4015, [1, 1], time.AddSeconds(1), plantTarget with {Address=address with {Plot=16}})?.EventId, null);
Check("planting invalid bed rejected", planting.Confirm(4015, [1, 9], time.AddSeconds(1), plantTarget)?.EventId, null);
Check("planting missing location rejected", planting.Confirm(4015, [], time.AddSeconds(1), plantTarget)?.EventId, null);
Check("planting expired selection rejected", planting.Confirm(4015, [1, 1], time.AddSeconds(31), plantTarget)?.EventId, null);
Check("planting no seed rejected", (planting with {Plant=planting.Plant with {SeedId=0}}).Confirm(4015, [1, 1], time.AddSeconds(1), plantTarget)?.EventId, null);
var matureMenu = new GardenMenu(1,time,plantTarget,"8th Bed, 1st Patch",["Harvest Crop","Quit","",""]);
Check("opening mature bed identifies bed without action",matureMenu.ReadyLocation()?.Bed.ToString(),"8");
Check("opening mature bed identifies patch",matureMenu.ReadyLocation()?.Patch.ToString(),"1");
Check("growing menu cannot mark ready",(matureMenu with {Options=["Tend Crop","Quit"]}).ReadyLocation()?.Bed.ToString(),null);
Check("ambiguous menu cannot mark ready",(matureMenu with {Options=["Harvest Crop","Tend Crop"]}).ReadyLocation()?.Bed.ToString(),null);
Check("unknown title cannot mark ready",(matureMenu with {Title="A different menu"}).ReadyLocation()?.Bed.ToString(),null);
Check("nongarden target cannot mark ready",(matureMenu with {Target=plantTarget with {TargetDetails=null}}).ReadyLocation()?.Bed.ToString(),null);
Check("parse mature crop from system text",CropChatMatcher.Parse("Curiel Root\nThis crop is ready to be harvested."),"Curiel Root");
Check("parse second crop",CropChatMatcher.Parse("Royal Kukuru Bean\r\nThis crop is ready to be harvested."),"Royal Kukuru Bean");
Check("normal chat is not crop evidence",CropChatMatcher.Parse("I harvested some Curiel Root"),null);
Check("status without crop stays unknown",CropChatMatcher.Parse(CropChatMatcher.ReadyText),null);
Check("sender-style system crop",CropChatMatcher.Parse(CropChatMatcher.ReadyText,"Curiel Root"),"Curiel Root");
bool Known(string n) => n is "Curiel Root" or "Royal Kukuru Bean";
var cm = new CropChatMatcher();
cm.Add(new CropChat(time,plantTarget,"Curiel Root\n"+CropChatMatcher.ReadyText));
cm.Add(matureMenu with {OpenedAt=time.AddMilliseconds(100)});
Check("wait for menu before correlation",cm.Drain(time.AddMilliseconds(200),Known).Count.ToString(),"0");
var matched=cm.Drain(time.AddMilliseconds(400),Known);
Check("chat before menu matches crop",matched.Single().Crop.CropName,"Curiel Root");
Check("chat before menu matches bed",matched.Single().Bed.ToString(),"8");
Check("matched chat consumed once",cm.Drain(time.AddSeconds(1),Known).Count.ToString(),"0");
cm.Clear();cm.Add(matureMenu);
cm.Add(new CropChat(time.AddMilliseconds(50),plantTarget,"Royal Kukuru Bean"));
cm.Add(new CropChat(time.AddMilliseconds(100),plantTarget,CropChatMatcher.ReadyText));
Check("split name and status correlate",cm.Drain(time.AddMilliseconds(500),Known).Single().Crop.CropName,"Royal Kukuru Bean");
cm.Clear();cm.Add(matureMenu);cm.Add(new CropChat(time,plantTarget with {TargetId="different-bed"},"Curiel Root\n"+CropChatMatcher.ReadyText));
Check("neighbour target cannot inherit crop",cm.Drain(time.AddSeconds(1),Known).Count.ToString(),"0");
cm.Clear();cm.Add(matureMenu);cm.Add(matureMenu with {Title="1st Bed, 2nd Patch"});cm.Add(new CropChat(time,plantTarget,"Curiel Root\n"+CropChatMatcher.ReadyText));
Check("ambiguous bed association is rejected",cm.Drain(time.AddSeconds(1),Known).Count.ToString(),"0");
cm.Clear();cm.Add(matureMenu);cm.Add(new CropChat(time.AddSeconds(3),plantTarget,"Curiel Root\n"+CropChatMatcher.ReadyText));
Check("late message cannot reuse old menu",cm.Drain(time.AddSeconds(4),Known).Count.ToString(),"0");
cm.Clear();cm.Add(matureMenu);cm.Add(new CropChat(time,plantTarget with {Actor=actor with {ContentId="other"}},"Curiel Root\n"+CropChatMatcher.ReadyText));
Check("other character cannot inherit crop",cm.Drain(time.AddSeconds(1),Known).Count.ToString(),"0");
cm.Clear();cm.Add(matureMenu);cm.Add(new CropChat(time,plantTarget with {Address=address with {Plot=16}},"Curiel Root\n"+CropChatMatcher.ReadyText));
Check("other property cannot inherit crop",cm.Drain(time.AddSeconds(1),Known).Count.ToString(),"0");
cm.Clear();cm.Add(matureMenu);cm.Add(new CropChat(time,plantTarget,"Invented Plant\n"+CropChatMatcher.ReadyText));
Check("unknown game item is rejected",cm.Drain(time.AddSeconds(1),Known).Count.ToString(),"0");
cm.Clear();cm.Add(matureMenu);cm.Add(new CropChat(time,plantTarget,"Curiel Root\n"+CropChatMatcher.ReadyText));cm.Clear();
Check("zone reset discards old association",cm.Drain(time.AddSeconds(1),Known).Count.ToString(),"0");
cm.Add(matureMenu with {Title="1st Bed, 1st Patch"});
cm.Add(matureMenu with {Title="2nd Bed, 1st Patch",OpenedAt=time.AddMilliseconds(200),Target=plantTarget with {TargetId="next-bed"}});
cm.Add(new CropChat(time,plantTarget,"Curiel Root\n"+CropChatMatcher.ReadyText));
cm.Add(new CropChat(time.AddMilliseconds(200),plantTarget with {TargetId="next-bed"},"Royal Kukuru Bean\n"+CropChatMatcher.ReadyText));
var rapid=cm.Drain(time.AddMilliseconds(600),Known);Check("rapid clicks remain separate",string.Join("|",rapid.Select(x=>$"{x.Bed}:{x.Crop.CropName}")),"1:Curiel Root|2:Royal Kukuru Bean");

Check("mature menu stale count uses its two visible options",GardenMenu.VisibleOptionCount(4,2,"Harvest Crop","Quit").ToString(),"2");
Check("mature menu extra slots are not interpreted",GardenMenu.VisibleOptionCount(4,16,"Harvest Crop","Quit").ToString(),"2");
Check("growing menu preserves all option indices",GardenMenu.VisibleOptionCount(4,4,"Fertilize Crop","Tend Crop").ToString(),"4");
Check("truncated growing menu rejected",GardenMenu.VisibleOptionCount(4,2,"Fertilize Crop","Tend Crop").ToString(),"0");
Check("incomplete mature pair rejected",GardenMenu.VisibleOptionCount(4,1,"Harvest Crop",null).ToString(),"0");

// Queue regression and exact housing-age boundaries.
var realActor = new Actor("123456789", "Test Owner", 409, 409, "Kraken", "Kraken");
var realAddress = new Address("019903D3001B002C", 409, 979, 28, 45, 0, false, false);
var chInfo = new CharacterDetails(23, "BRD", 91, 91, "Au Ra", "Xaela", "Male", [new(23, "BRD", 91)], HighestBattleLevel: 91);
var badCharacter = new SyncEvent(new string('a',32), "character.updated", time, realActor with { HomeWorldId = 0, CurrentWorldId = 0 }, null, Character: chInfo);
var goodCharacter = badCharacter with { Id = new string('b',32), Actor = realActor };
var newerCharacter = goodCharacter with { At = time.AddMinutes(1) };
Check("complete newer snapshot supersedes incomplete login", SyncValidation.SupersededIncompleteCharacter(badCharacter, [newerCharacter], time.AddMinutes(2)).ToString(), "True");
Check("different character cannot supersede incomplete snapshot", SyncValidation.SupersededIncompleteCharacter(badCharacter, [newerCharacter with { Actor = realActor with { ContentId = "888" } }], time.AddMinutes(2)).ToString(), "False");
Check("equal time does not supersede incomplete snapshot", SyncValidation.SupersededIncompleteCharacter(badCharacter, [goodCharacter], time).ToString(), "False");
Check("complete snapshots remain sendable", SyncValidation.SupersededIncompleteCharacter(goodCharacter, [newerCharacter], time.AddMinutes(2)).ToString(), "False");
var estateEvent = new SyncEvent(new string('c',32), "house.discovered", time, realActor, realAddress, House: new("Private house", "Small", "owned-estate-id"));
Check("incomplete world held", SyncValidation.CanSend(badCharacter,time).ToString(), "False");
Check("valid character uploads", SyncValidation.CanSend(goodCharacter,time).ToString(), "True");
Check("house behind invalid record uploads", new[]{badCharacter,estateEvent,goodCharacter}.Count(e=>SyncValidation.CanSend(e,time)).ToString(), "2");
Check("incomplete job held", SyncValidation.CanSend(goodCharacter with { Character = chInfo with { JobId = 0 } },time).ToString(), "False");
foreach (var boundary in new[]{ (0d,HousingBand.Recent),(7d,HousingBand.Recent),(7.999d,HousingBand.Recent),(8d,HousingBand.Warning),(30.999d,HousingBand.Warning),(31d,HousingBand.Urgent),(45d,HousingBand.Urgent),(45.001d,HousingBand.Overdue) })
    Check($"housing band {boundary.Item1}",HousingStatus.Band(time,time.AddDays(boundary.Item1)).ToString(),boundary.Item2.ToString());
Check("unknown entry stays unknown", HousingStatus.Band(null,time).ToString(), "Unknown");
var ownerVisit = new HouseObservation("owner",time,"house.entered",realActor,realAddress);
var visitor = realActor with { ContentId = "555", Name = "Guest" };
var guestVisit = ownerVisit with { EventId="guest",Actor=visitor,ObservedAt=time.AddDays(2) };
Check("guest does not reset private estimate", HousingStatus.LastEligibleEntry(estateEvent,[estateEvent],[ownerVisit,guestVisit])?.ToString("O"),time.ToString("O"));
Check("login observation does not reset", HousingStatus.LastEligibleEntry(estateEvent,[estateEvent],[ownerVisit with { Kind="house.observedInside" }])?.ToString("O"),null);
var fcDetail = new HouseDetails("Free Company house","Small","owned-estate-id",new("999","Example FC","FC",409));
var fcEstate = estateEvent with { House=fcDetail };
var memberEstate = fcEstate with { Actor=visitor };
Check("linked FC member counts", HousingStatus.LastEligibleEntry(fcEstate,[fcEstate,memberEstate],[ownerVisit,guestVisit])?.ToString("O"),time.AddDays(2).ToString("O"));
// Optional replay uses a private diagnostic export, never included in a release.
if (args.Length > 1 && args[0] == "--queue") {
    using var recorded = System.Text.Json.JsonDocument.Parse(File.ReadAllText(args[1]));
    var options = new System.Text.Json.JsonSerializerOptions { PropertyNameCaseInsensitive = true };
    var entries = recorded.RootElement.GetProperty("observedDetails").Deserialize<SyncEvent[]>(options)!;
    var at = recorded.RootElement.GetProperty("exportedAt").GetDateTimeOffset();
    var held = entries.Where(e=>!SyncValidation.CanSend(e,at)).ToArray();
    Check("live export holds only bad world record",held.Length.ToString(),"1");
    Check("live export identifies recorded zero world",held[0].Actor.HomeWorldId.ToString(),"0");
    Check("live FC discovery remains sendable",entries.Where(e=>e.Kind=="house.discovered"&&e.At>=at.AddMinutes(-10)).All(e=>SyncValidation.CanSend(e,at)).ToString(),"True");
}

Check("entry chat identifies private owner", HouseEntryNotice.Format(ownerVisit,estateEvent)?.Contains("your Private House").ToString(), "True");
Check("entry chat identifies FC member", HouseEntryNotice.Format(ownerVisit,fcEstate)?.Contains("your FC House").ToString(), "True");
Check("login observation never chats", HouseEntryNotice.Format(ownerVisit with { Kind="house.observedInside" },estateEvent), null);
Check("guest never labelled owner", HouseEntryNotice.Format(guestVisit,estateEvent)?.Contains("ownership unconfirmed").ToString(), "True");
var pairedHome = sharedPrivate with { GameHouseId = realAddress.HouseId, OwnerName = "Paired Owner", Name = "Our home" };
var pairedRoster = new SharedRoster(1,time,[new("person","Person",[houseOwner with { Houses = [pairedHome] }])]);
Check("paired owner appears in visiting chat", HouseEntryNotice.Format(guestVisit,null,pairedRoster)?.Contains("Paired Owner's Private house").ToString(), "True");
Check("paired visitor is never called owner", HouseEntryNotice.Format(guestVisit,null,pairedRoster)?.Contains("your Private House").ToString(), "False");
Check("another estate cannot supply owner", HouseEntryNotice.Format(guestVisit with { Address = realAddress with { HouseId = "0000000000000001" } },null,pairedRoster)?.Contains("ownership unconfirmed").ToString(), "True");
Check("workshop never triggers estate chat", HouseEntryNotice.Format(ownerVisit with { Address=realAddress with { Workshop=true } },estateEvent), null);

var collectionEvent=estateEvent with {Kind="collection.observed",Address=null,Collection=new("mount",[1,2],[1],[2])};
Check("collection does not require house",SyncValidation.CanSend(collectionEvent,time).ToString(),"True");
Check("collection rejects unknown unlocked id",SyncValidation.CanSend(collectionEvent with {Collection=new("mount",[1],[9],[])},time).ToString(),"False");
Check("collection rejects null known array",SyncValidation.CanSend(collectionEvent with {Collection=new("mount",null!,[],[])},time).ToString(),"False");
Check("fashion rejects score from another cycle",SyncValidation.CanSend(estateEvent with {Kind="fashion.observed",Address=null,Fashion=new(80,3,0,time.AddDays(-8).ToString("O"))},time).ToString(),"False");
var unmappedTarget=plantTarget with {TargetDetails=plantTarget.TargetDetails! with {EventArgument=5652}};
cm.Clear();cm.Add(new CropChat(time,unmappedTarget,"Curiel Root\n"+CropChatMatcher.ReadyText));
Check("no-permission chat waits for menu",cm.Drain(time.AddMilliseconds(500),Known,true).Count.ToString(),"0");
var pendingCrop=cm.Drain(time.AddMilliseconds(2200),Known,true).Single();
Check("unmapped chat retains crop",pendingCrop.Crop.CropName,"Curiel Root");
Check("unmapped chat never invents patch",pendingCrop.Patch.ToString(),"0");
Check("unmapped chat keeps calibration requirement",pendingCrop.Crop.Evidence,"garden-system-message-awaiting-calibration");
Check("unmapped observation consumed once",cm.Drain(time.AddMilliseconds(2400),Known,true).Count.ToString(),"0");
var emptyMenu = matureMenu with { Options = ["Plant Seeds", "Quit"] };
Check("numbered empty menu identifies bed", emptyMenu.EmptyLocation()?.Bed.ToString(), "8");
Check("mature menu is never empty", matureMenu.EmptyLocation()?.Bed.ToString(), null);
Check("ambiguous empty menu is rejected", (emptyMenu with { Options = ["Plant Seeds", "Tend Crop", "Quit"] }).EmptyLocation()?.Bed.ToString(), null);
Check("unnumbered empty menu is rejected", (emptyMenu with { Title = "Garden" }).EmptyLocation()?.Bed.ToString(), null);
Check("empty menu ignores stale option count", GardenMenu.VisibleOptionCount(4, 2, "Plant Seeds", "Quit").ToString(), "2");
Check("old website keeps house entries flowing", SyncValidation.SupportedByWebsite("house.entered", 1).ToString(), "True");
Check("old website holds new collection observations", SyncValidation.SupportedByWebsite("collection.observed", 1).ToString(), "False");
Check("old website holds empty-bed observations", SyncValidation.SupportedByWebsite("garden.empty", 1).ToString(), "False");
Check("updated website accepts new observations", SyncValidation.SupportedByWebsite("garden.empty", 2).ToString(), "True");
Check("hairstyle uses collection contract", SyncValidation.CanSend(collectionEvent with { Collection = new("hairstyle", [637], [637], []) }, time).ToString(), "True");
Check("storage waits for protocol3", SyncValidation.SupportedByWebsite("storage.observed",2).ToString(), "False");
Check("storage positions accepted by protocol18", SyncValidation.SupportedByWebsite("storage.observed",18).ToString(), "True");
Check("named retainer inventory accepted", SyncValidation.CanSend(collectionEvent with { Kind="storage.observed", Collection=null, Storage=new("retainer:123:10003", "Retainer Example · Inventory 4", [12345]) }, time).ToString(), "True");
Check("empty loaded container accepted", SyncValidation.CanSend(collectionEvent with { Kind="storage.observed", Collection=null, Storage=new("bag:0", "Inventory 1", []) }, time).ToString(), "True");
Check("shared chest has explicit scope", SyncValidation.CanSend(collectionEvent with { Kind="storage.observed", Collection=null, Storage=new("fc:123:20004", "Available in FC Chest · Inventory 5", [12345]) }, time).ToString(), "True");

var profileCompany = new FreeCompanyDetails("9281074407080476924", "Company Test", "TEST", 410, "Master Test", new(30, 5, "company-profile", "Rafflesia", "2021-05-24T00:00:00Z", "Our company", EstateName: "Test Estate"));
Check("unsigned FC profile identity", CompanyProfileIdentity.Id(unchecked((long)9281074407080476924UL)), "9281074407080476924");
Check("FC profile complete", SyncValidation.CompanyReady(profileCompany).ToString(), "True");
Check("FC profile loading rank rejected", SyncValidation.CompanyReady(profileCompany with { Profile=profileCompany.Profile! with {Rank=0} }).ToString(), "False");
Check("FC profile held for older website", SyncValidation.SupportedByWebsite("company.observed", 3).ToString(), "False");
Check("FC profile supported after website update", SyncValidation.SupportedByWebsite("company.observed", 4).ToString(), "True");
var companySign = new PlacardDetails("visitor", new("0000000000000001",410,641,1,2,0,false,false),"Test Estate","Small",2,"Company Test");
Check("FC profile matches viewed estate", CompanyProfileIdentity.MatchesPlacard(profileCompany,companySign).ToString(),"True");
Check("FC profile rejects another world", CompanyProfileIdentity.MatchesPlacard(profileCompany,companySign with {Address=companySign.Address with {WorldId=411}}).ToString(),"False");
Check("FC profile rejects another company", CompanyProfileIdentity.MatchesPlacard(profileCompany,companySign with {OwnerName="Other Company"}).ToString(),"False");
Check("FC profile rejects another estate", CompanyProfileIdentity.MatchesPlacard(profileCompany,companySign with {Name="Other Estate"}).ToString(),"False");

Check("combined profile categories readable", CompanyProfileIdentity.Flags(5,["Tank","Healer","DPS"]),"Tank, DPS");

var deliveryPlanConfig=new Configuration();
var deliveryRoundDraft=new DeliveryRoundDraft("account",["recipient"],"Floaters","owner","","","150x Ceruleum Tank","",true,true);
deliveryPlanConfig.SaveDeliveryPlan(new("Supplies",deliveryRoundDraft,null));
var savedDeliverySnapshot=deliveryPlanConfig.Snapshot();
deliveryPlanConfig.SaveDeliveryPlan(new("supplies",deliveryRoundDraft with {FloaterItems="50x Magitek Repair Materials"},null));
Check("saved delivery plan replaced by name",deliveryPlanConfig.DeliveryPlans.Single().Round!.FloaterItems,"50x Magitek Repair Materials");
Check("saved delivery snapshot retains original items",savedDeliverySnapshot.DeliveryPlans.Single().Round!.FloaterItems,"150x Ceruleum Tank");
var groupedCharacter = new SharedCharacter("group-test", "Test", "Rafflesia", "Dynamis", "NA", "MAIN", [], "main-id", false, false);
Check("boosted without FC remains Regulars", SharedCharacterGrouping.Group(groupedCharacter), "Regulars");
Check("FC member without private house is Floater", SharedCharacterGrouping.Group(groupedCharacter with { FcMember = true }), "Floaters");
Check("unboosted FC member is Floater", SharedCharacterGrouping.Group(groupedCharacter with { NeedsBoost = true, FcMember = true }), "Floaters");
Check("unboosted without FC is Empty", SharedCharacterGrouping.Group(groupedCharacter with { NeedsBoost = true }), "Empty");
Check("stable account identity", SharedCharacterGrouping.AccountKey(groupedCharacter), "main-id");
var memberDisplay = houseOwner with { FcId = "123" };
var ownFcDisplay = sharedPrivate with { Id = "fc", Type = "Free Company house", FcId = "123", OwnerName = "Another Master" };
var sharedFcDisplay = ownFcDisplay with { Id = "shared-fc", FcId = "999" };
var pairedEstate=ownFcDisplay with{OwnerName=houseOwner.Name};
var companyEstateRoster=new SharedRoster(1,DateTimeOffset.UtcNow,[new("person","Person",[houseOwner with{Houses=[pairedEstate]}])]);
Check("linked estate owner resolves missing master flag",SharedHousePresentation.CompanyMaster(companyEstateRoster,"123",houseOwner.World,"")?.Id??"",houseOwner.Id);
Check("external master never inferred from membership",SharedHousePresentation.CompanyMaster(companyEstateRoster with{People=[new("person","Person",[houseTenant with{FcId="123",Houses=[pairedEstate]}])]},"123",houseOwner.World,"")?.Id??"","");
Check("another world does not resolve master",SharedHousePresentation.CompanyMaster(companyEstateRoster,"123","Other World","")?.Id??"","");
Check("private owner display", SharedHousePresentation.Label(memberDisplay,sharedPrivate,true),"Private");
Check("private tenant display", SharedHousePresentation.Label(memberDisplay,sharedPrivate,false),"Shared");
Check("own FC member display", SharedHousePresentation.Label(memberDisplay,ownFcDisplay,false),"FC");
Check("other FC shared display", SharedHousePresentation.Label(memberDisplay,sharedFcDisplay,false),"Shared");
Check("unknown FC membership shared display", SharedHousePresentation.Label(houseTenant,ownFcDisplay,false),"Shared");
var mixedEstates = new[]{(House: sharedPrivate with {Id="shared-private"}, Own:false),(House:sharedFcDisplay, Own:false),(House:ownFcDisplay, Own:false),(House:sharedPrivate, Own:true)};
Check("Private FC then all Shared stable order",string.Join(",",mixedEstates.OrderBy(x=>SharedHousePresentation.Order(SharedHousePresentation.Label(memberDisplay,x.House,x.Own))).Select(x=>x.House.Id)),"house,fc,shared-private,shared-fc");

Check("unknown progress waits", SharedCharacterGrouping.Group(groupedCharacter with { NeedsBoost = null }), "Pending sync");
Check("unknown FC waits", SharedCharacterGrouping.Group(groupedCharacter with { NeedsBoost = true, FcMember = null }), "Pending sync");

var gardenAddress = new Address("0000000000000001",410,641,15,7,0,false,false,"Rafflesia","Shirogane");
var gardenPlan = new SharedGardenPlan("house", "Home", "Rafflesia", "Shirogane", 15, 7, 1, "Krakka Root", DateTimeOffset.UtcNow, [], "0000000000000001", 3);
Check("garden exact estate", SharedGardenLocation.Match(gardenAddress,[gardenPlan])??"none","house");
Check("garden another world rejected", SharedGardenLocation.Match(gardenAddress with {WorldName="Seraph"},[gardenPlan])??"none","none");
Check("garden another ward rejected", SharedGardenLocation.Match(gardenAddress with {Ward=16},[gardenPlan])??"none","none");
Check("garden another estate ID rejected", SharedGardenLocation.Match(gardenAddress with {HouseId="0000000000000002"},[gardenPlan])??"none","none");
Check("garden loading has no previous guide", SharedGardenLocation.Match(null,[gardenPlan])??"none","none");
Check("garden duplicate house rejected", SharedGardenLocation.Match(gardenAddress,[gardenPlan,gardenPlan with {HouseId="other"}])??"none","none");
Check("garden multiple batches same house", SharedGardenLocation.Match(gardenAddress,[gardenPlan,gardenPlan with {Batch=2}])??"none","house");
var careNow=DateTimeOffset.UtcNow;
var careBed=new SharedGardenCareBed(1,false,false,careNow.AddHours(-24),careNow.AddHours(-4),careNow.AddDays(1));
Check("garden due tending reminder",GardenCareStatus.Due(careBed,careNow)??"none","tend");
Check("garden cared-for quiet",GardenCareStatus.Due(careBed with {Watered=careNow,NextTend=careNow.AddHours(12)},careNow)??"none","none");
Check("garden confirmed ready harvest",GardenCareStatus.Due(careBed with {Ready=true},careNow)??"none","harvest");
Check("garden held mature quiet",GardenCareStatus.Due(careBed with {Ready=true,KeepMature=true},careNow)??"none","none");
Check("garden estimated maturity is check",GardenCareStatus.Due(careBed with {Watered=careNow,NextTend=careNow.AddHours(12),HarvestAt=careNow.AddMinutes(-1)},careNow)??"none","check maturity");
Check("garden unknown timing needs care check",GardenCareStatus.Due(careBed with {Watered=null,NextTend=null},careNow)??"none","check care");
Check("garden compact house batches",GardenCareStatus.Message("House X","tend",[3,2,2]),"[Equinox] Tending due at 'House X': Batch 2, 3.");
Check("garden estimated death countdown",GardenCareStatus.Message("House X","tend",[2,3],careNow.AddMinutes(385),careNow),"[Equinox] Tending due at 'House X': Batch 2, 3. [~06h:25m to die]");
Check("garden unknown death never invented",GardenCareStatus.Message("House X","tend",[2],null,careNow),"[Equinox] Tending due at 'House X': Batch 2. [death timer unknown]");
Check("garden expired estimate not declared dead",GardenCareStatus.Message("House X","tend",[2],careNow.AddMinutes(-1),careNow),"[Equinox] Tending due at 'House X': Batch 2. [death risk - check now]");
Check("garden separate batch countdowns",GardenCareStatus.BatchMessage("House X","tend",[(2,careNow.AddMinutes(385)),(3,careNow.AddMinutes(700))],careNow),"[Equinox] Tending due at 'House X': Batch 2 [~06h:25m], Batch 3 [~11h:40m].");
Check("garden earliest bed per batch",GardenCareStatus.BatchMessage("House X","tend",[(2,careNow.AddHours(8)),(2,careNow.AddHours(4))],careNow),"[Equinox] Tending due at 'House X': Batch 2 [~04h:00m].");

Check("garden quiet before twelve hours",GardenCareStatus.Due(careBed with {Watered=careNow.AddHours(-11)},careNow)??"none","none");
Check("garden reminder at twelve hours",GardenCareStatus.Due(careBed with {Watered=careNow.AddHours(-12)},careNow)??"none","tend");
var fertilizeIntent=TendIntent.From(menu,"Fertilize Crop",time)!;
Check("fertilizer successful observed action",fertilizeIntent.Confirm(4016,time.AddSeconds(1),menu.Target)?.Kind,"garden.fertilized");
Check("fertilizer failure never records",fertilizeIntent.Confirm(4012,time.AddSeconds(1),menu.Target)?.Kind,null);
Check("fertilizer cannot masquerade as tending",fertilizeIntent.Confirm(4017,time.AddSeconds(1),menu.Target)?.Kind,null);
Check("fertilizer wrong bed rejected",fertilizeIntent.Confirm(4016,time.AddSeconds(1),Sample(0,"bed-b"))?.Kind,null);
Check("fertilizer old website holds safely",SyncValidation.SupportedByWebsite("garden.fertilized",5).ToString(),"False");
Check("fertilizer protocol6 enabled",SyncValidation.SupportedByWebsite("garden.fertilized",6).ToString(),"True");

var starterJson = """{"bed":1,"crop":"Krakka Root","soil":"Grade 3 Thanalan Topsoil","status":"starter","order":1,"replantOrder":9,"starterSoil":"Potting Soil","checkExisting":true}""";
var starterBed = JsonSerializer.Deserialize<SharedGardenBed>(starterJson, new JsonSerializerOptions { PropertyNameCaseInsensitive = true })!;
Check("starter guide order survives sync", starterBed.Order.ToString(), "1");
Check("starter return step survives sync", starterBed.ReplantOrder.ToString(), "9");
Check("starter soil survives sync", starterBed.StarterSoil, "Potting Soil");
Check("starter unknown warning survives sync", starterBed.CheckExisting.ToString(), "True");
var legacyBed = JsonSerializer.Deserialize<SharedGardenBed>("""{"bed":1,"crop":"Krakka Root","soil":"Potting Soil"}""", new JsonSerializerOptions { PropertyNameCaseInsensitive = true })!;
Check("older saved guide remains readable", legacyBed.ReplantOrder.ToString(), "0");
var shortcut = new Shortcut { Key="F8",Ctrl=true };
Check("shortcut exact modifiers",shortcut.Matches("F8",true,false,false).ToString(),"True");
Check("shortcut other modifiers excluded",shortcut.Matches("F8",true,false,true).ToString(),"False");
Check("shortcut unassigned disabled",new Shortcut().Matches("None",false,false,false).ToString(),"False");
Check("shortcut config roundtrip",JsonSerializer.Deserialize<Shortcut>(JsonSerializer.Serialize(shortcut))!.Label,"Ctrl + F8");
Check("digit shortcut friendly label",new Shortcut{Key="Key1",Alt=true}.Label,"Alt + 1");
string[] availableTabs=["housing","person:a","person:b","submarines","settings"];
Check("repair persons after housing",string.Join(",",TabOrderPolicy.Reconcile(["tests","housing","submarines","settings","person:b","person:a"],availableTabs,true)),"housing,person:b,person:a,submarines,settings");
Check("late roster restores persons before subs",string.Join(",",TabOrderPolicy.Reconcile(["housing","submarines","settings"],availableTabs,false)),"housing,person:a,person:b,submarines,settings");
Check("settings always last",string.Join(",",TabOrderPolicy.Reconcile(["settings","person:b","housing","person:a","submarines"],availableTabs,false)),"person:b,housing,person:a,submarines,settings");
Check("absent person order retained",string.Join(",",TabOrderPolicy.Reconcile(["housing","person:b","person:a","submarines","settings"],["housing","submarines","settings"],false)),"housing,person:b,person:a,submarines,settings");

var arCharacter=new SharedCharacter("ar-c","Member","Rafflesia","","","Account",[],FcMember:true,FcId:"987");
var arSource=JsonSerializer.Deserialize<AutoRetainerCharacter>("""{"CID":123,"Name":"Member","World":"Rafflesia","FCID":987,"Ceruleum":1737,"RepairKits":858,"NumSubSlots":4,"Gil":999999,"OfflineSubmarineData":[{"Name":"Hope","ReturnTime":0}],"AdditionalSubmarineData":{"Hope":{"Level":85,"Part1":21794,"Part2":21795,"Part3":21796,"Part4":21797,"CurrentExp":123,"NextLevelExp":456,"Points":"AQIAAAA="}}}""")!;
Check("AR character and FC matched",AutoRetainerCache.Match(arSource,[arCharacter])?.Id,"ar-c");
Check("AR same name wrong world blocked",AutoRetainerCache.Match(arSource,[arCharacter with{World="Golem"}])?.Id,null);
Check("AR ambiguous identity blocked",AutoRetainerCache.Match(arSource,[arCharacter,arCharacter with{Id="other"}])?.Id,null);
Check("AR stale FC membership blocked",AutoRetainerCache.Match(arSource,[arCharacter with{FcId="999"}])?.Id,null);
Check("AR explicit FC departure blocked",AutoRetainerCache.Match(arSource,[arCharacter with{FcMember=false}])?.Id,null);
var arCache=AutoRetainerCache.Copy(arSource,id=>"Item "+id);
Check("AR caches preserve supplies",arCache.Ceruleum+":"+arCache.RepairKits,"1737:858");
Check("AR valid cached vessel needs no invented registration",AutoRetainerCache.Valid(arCache,DateTimeOffset.UtcNow).ToString(),"True");
arSource.AdditionalSubmarineData["Hope"].Points[0]=99;
Check("AR copied arrays independent of source",arCache.Submarines[0].Route[0].ToString(),"1");
Check("AR unrelated inventory excluded",JsonSerializer.Serialize(arCache).Contains("Gil").ToString(),"False");
Check("AR malformed supply rejected",AutoRetainerCache.Valid(arCache with{RepairKits=-1},DateTimeOffset.UtcNow).ToString(),"False");
Check("AR duplicate vessel rejected",AutoRetainerCache.Valid(arCache with{Submarines=[arCache.Submarines[0],arCache.Submarines[0]]},DateTimeOffset.UtcNow).ToString(),"False");
Check("AR old website held",SyncValidation.SupportedByWebsite("submarines.cached",6).ToString(),"False");
Check("AR protocol7 supported",SyncValidation.SupportedByWebsite("submarines.cached",7).ToString(),"True");

Check("AR routes serialize as numeric arrays",JsonSerializer.Serialize(arCache).Contains("\"Route\":[1,2,0,0,0]").ToString(),"True");

var numericVoyage=new SubmarineDetails(0,"Hope",85,0,1,[1,2,3,4],[1,2]);
Check("direct submarine routes serialize as number array",JsonSerializer.Serialize(numericVoyage).Contains("\"Route\":[1,2]").ToString(),"True");
Check("legacy direct submarine route readable",JsonSerializer.Deserialize<SubmarineDetails>(JsonSerializer.Serialize(numericVoyage).Replace("[1,2]","\"AQI=\""))!.Route.Length.ToString(),"2");

var captureKeys=new ShortcutCapture();
Check("capture modifier alone waits",captureKeys.Step([],true,false,false,false)?.Label,null);
Check("capture chord waits until release",captureKeys.Step(["F8"],true,false,false,false)?.Label,null);
Check("capture waits for modifier release",captureKeys.Step([],true,false,false,false)?.Label,null);
Check("capture release preserves modifiers",captureKeys.Step([],false,false,false,false)?.Label,"Ctrl + F8");
Check("capture does not save twice",captureKeys.Step([],false,false,false,false)?.Label,null);
var multiKeys=new ShortcutCapture();multiKeys.Step(["A","B"],false,false,false,false);
Check("capture rejects multiple ordinary keys",multiKeys.Step([],false,false,false,false)?.Label,null);
multiKeys.Step(["Key1"],false,true,false,false);
Check("capture recovers after bad chord",multiKeys.Step([],false,false,false,false)?.Label,"Alt + 1");

// Immediate guide projection must work before any website round trip.
var liveAt=DateTimeOffset.Parse("2026-10-02T10:00:00Z");
var liveAddress=new Address("0000000000000001",410,641,15,15,0,false,false,"Rafflesia","Shirogane");
var liveActor=new Actor("123","Gardener",410,410,"Rafflesia","Rafflesia");
var liveBeds=Enumerable.Range(1,8).Select(i=>new SharedGardenBed(i,i%2==1?"Krakka Root":"Mirror Apple","Grade 3 Thanalan Topsoil","planned","Not synced yet","",null,null,0,false,Order:i,ReplantOrder:i==1?9:0,StarterSoil:i==1?"Potting Soil":"")).ToArray();
var livePlan=new SharedGardenPlan("h","Haven","Rafflesia","Shirogane",15,15,1,"Curiel Root",liveAt,liveBeds,liveAddress.HouseId);
SyncEvent LivePlant(int bed,int minute,string soil)=>new("live"+minute,"garden.planted",liveAt.AddMinutes(minute),liveActor,liveAddress,1,bed,new PlantDetails(1,liveBeds[bed-1].Crop,2,soil));
var liveEvents=Enumerable.Range(1,8).Select(i=>LivePlant(i,i,i==1?"Potting Soil":"Grade 3 Thanalan Topsoil")).ToArray();
Check("local first plant confirms starter",GardenLive.Apply(livePlan,liveEvents.Take(1),x=>x).Beds[0].Status,"starter");
Check("local neighbours trigger replant",GardenLive.Apply(livePlan,liveEvents,x=>x).Beds[0].Status,"replant");
var localDone=GardenLive.Apply(livePlan,liveEvents.Append(LivePlant(1,10,"Grade 3 Thanalan Topsoil")),x=>x);
Check("local final planting completes plan",(localDone.CompletedAt is not null).ToString(),"True");
// Regression: old website exports changed every no-replant zero into one.
var brokenRoster58=localDone with {Beds=localDone.Beds.Select(b=>b with {ReplantOrder=b.Bed==1?9:1}).ToArray()};
var repairedRoster58=GardenLive.Apply(brokenRoster58,[],x=>x);
Check("58 bogus bed two replant removed",repairedRoster58.Beds[1].ReplantOrder.ToString(),"0");
Check("58 bed two stays confirmed",repairedRoster58.Beds[1].Status,"confirmed");
Check("58 legitimate starter step retained",repairedRoster58.Beds[0].ReplantOrder.ToString(),"9");
Check("58 nine steps not sixteen",repairedRoster58.Beds.Sum(b=>b.ReplantOrder>0?2:1).ToString(),"9");
Check("58 observed planting unchanged",repairedRoster58.Beds[1].Planted.ToString(),localDone.Beds[1].Planted.ToString());
Check("58 observed crop unchanged",repairedRoster58.Beds[1].ActualCrop,localDone.Beds[1].ActualCrop);
var allFalse58=GardenLive.Apply(localDone with {Beds=localDone.Beds.Select(b=>b with {ReplantOrder=1}).ToArray()},[],x=>x);
Check("58 all false replacement flags cleared",allFalse58.Beds.All(b=>b.ReplantOrder==0&&b.Status=="confirmed").ToString(),"True");
var localHarvest=GardenLive.Apply(localDone,[new SyncEvent("empty","garden.empty",liveAt.AddMinutes(11),liveActor,liveAddress,1,2)],x=>x);
Check("local harvest keeps completed plan",(localHarvest.CompletedAt is not null).ToString(),"True");
Check("other batch cannot confirm selected tab",GardenLive.Apply(livePlan,[liveEvents[0] with {Patch=2}],x=>x).Beds[0].Status,"planned");
Check("other world cannot confirm selected tab",GardenLive.Apply(livePlan,[liveEvents[0] with {Address=liveAddress with {WorldName="Halicarnassus"}}],x=>x).Beds[0].Status,"planned");
var localTend=GardenLive.Apply(localDone,[new SyncEvent("tend","garden.tended",liveAt.AddMinutes(12),liveActor,liveAddress,1,2)],x=>x);
Check("local tending preserves planting time",localTend.Beds[1].Planted.ToString(),liveEvents[1].At.ToString());
Check("local tending records actual gardener",localTend.Beds[1].TendedBy,"Gardener @ Rafflesia");

var withClear=GardenLive.Apply(livePlan,liveEvents.Append(new SyncEvent("clear","garden.empty",liveAt.AddMinutes(9),liveActor,liveAddress,1,1)).Append(LivePlant(1,10,"Grade 3 Thanalan Topsoil")),x=>x);
Check("local empty then replant completes",withClear.Beds[0].Status,"confirmed");
Check("local empty then replant complete stamp",(withClear.CompletedAt is not null).ToString(),"True");
var fertBase=GardenLive.Apply(livePlan,[liveEvents[1]],x=>x,_=>5);
var fertEvent=new SyncEvent("fert","garden.fertilized",liveAt.AddHours(1),liveActor,liveAddress,1,2);
var fertResult=GardenLive.Apply(fertBase,[fertEvent],x=>x);
Check("local fertilizer shortens growth",(fertResult.Beds[1].HarvestAt<fertBase.Beds[1].HarvestAt).ToString(),"True");
Check("local fertilizer leaves tending unchanged",fertResult.Beds[1].Watered.ToString(),fertBase.Beds[1].Watered.ToString());
Check("local fertilizer does not double apply",GardenLive.Apply(fertResult,[fertEvent],x=>x).Beds[1].HarvestAt.ToString(),fertResult.Beds[1].HarvestAt.ToString());

Check("guidance starts at bed one",GardenGuidance.Next(livePlan)?.Bed.ToString(),"1");
Check("guidance after starter advances to bed two",GardenGuidance.Next(GardenLive.Apply(livePlan,liveEvents.Take(1),x=>x))?.Bed.ToString(),"2");
Check("guidance unfinished replant is final step",GardenGuidance.Next(GardenLive.Apply(livePlan,liveEvents,x=>x))?.ReplantOrder.ToString(),"9");
Check("completed guide never returns to bed one",(GardenGuidance.Next(localDone) is null).ToString(),"True");
Check("harvest never restarts completed guide",(GardenGuidance.Next(localHarvest) is null).ToString(),"True");
Check("reject batch order that starts elsewhere",GardenGuidance.ValidOrder(livePlan with {Beds=liveBeds.Select(b=>b with {Order=b.Bed==1?2:b.Bed==2?1:b.Order}).ToArray()}).ToString(),"False");
Check("individual bed retains its identity",GardenGuidance.Next(livePlan with {Beds=[liveBeds[4] with {Order=0}]})?.Bed.ToString(),"5");

var wrongPlant=liveEvents[1] with {Plant=liveEvents[1].Plant! with {SoilName="Grade 1 Shroud Topsoil"}};
var wrongGuide=GardenLive.Apply(livePlan,[liveEvents[0],wrongPlant],x=>x);
Check("wrong soil marks only its bed different",wrongGuide.Beds[1].Status,"different");
Check("mistake returns guide to affected bed",GardenGuidance.Next(wrongGuide)?.Bed.ToString(),"2");
Check("mistake preserves starter progress",wrongGuide.Beds[0].Status,"starter");
var repairedGuide=GardenLive.Apply(wrongGuide,[new SyncEvent("repair-clear","garden.empty",liveAt.AddMinutes(3),liveActor,liveAddress,1,2),LivePlant(2,4,"Grade 3 Thanalan Topsoil")],x=>x);
Check("corrected planting clears different mark",repairedGuide.Beds[1].Status,"confirmed");
Check("corrected planting advances guide automatically",GardenGuidance.Next(repairedGuide)?.Bed.ToString(),"3");

Check("death risk survives later maturity estimate",GardenTiming.DeathRisk(false,liveAt.AddHours(48),liveAt.AddDays(3),liveAt.AddDays(4)).ToString(),"True");
Check("maturity before death avoids dead estimate",GardenTiming.DeathRisk(false,liveAt.AddHours(48),liveAt.AddDays(1),liveAt.AddDays(4)).ToString(),"False");
Check("confirmed mature never dies",GardenTiming.DeathRisk(true,liveAt.AddHours(48),null,liveAt.AddDays(4)).ToString(),"False");
Check("unknown care cannot invent death",GardenTiming.DeathRisk(false,null,liveAt.AddDays(3),liveAt.AddDays(4)).ToString(),"False");

// Asset-state timing boundaries; no game observation is fabricated by a graphic.
var artNow=DateTimeOffset.Parse("2026-10-03T12:00:00Z");
var artBed=new SharedGardenBed(4,"Mirror Apple","Potting Soil","actual","Mirror Apple","Potting Soil",artNow.AddDays(-1),artNow.AddHours(-11),5,false, WiltHours:24);
Check("garden art wet before 12h",GardenVisualState.For(artBed,false,artNow),"wet");
Check("garden art due at exact 12h",GardenVisualState.For(artBed with {Watered=artNow.AddHours(-12)},false,artNow),"due");
Check("garden art wilt is not death",GardenVisualState.For(artBed with {Watered=artNow.AddHours(-25)},false,artNow),"wilt-estimated");
Check("garden art dead after deadline",GardenVisualState.For(artBed with {Watered=artNow.AddHours(-49)},false,artNow),"dead-estimated");
Check("garden art ready immune to old death",GardenVisualState.For(artBed with {Watered=artNow.AddHours(-49),Ready=true},false,artNow),"ready");
Check("garden art mature after two hour buffer",GardenVisualState.For(artBed with {Watered=artNow.AddHours(-49),HarvestAt=artNow.AddHours(-2)},false,artNow),"mature-estimated");
Check("garden art saved plan is distinct",GardenVisualState.For(artBed with {Status="planned",Watered=null,ActualCrop="Not synced yet"},true,artNow),"planned");
Check("garden art confirmed empty has no wet",GardenVisualState.For(artBed with {ActualCrop="Empty"},false,artNow),"empty");
Check("garden art unknown is not empty",GardenVisualState.For(artBed with {ActualCrop="Not synced yet",Watered=null},false,artNow),"unknown");

var deadMenu = matureMenu with {Options=["Remove Crop","Quit"]};
Check("dead removal-only menu identifies bed",deadMenu.DeadLocation()?.Bed.ToString(),"8");
Check("dead menu is not empty",deadMenu.EmptyLocation()?.Bed.ToString(),null);
Check("healthy remove option never proves death",(deadMenu with {Options=["Fertilize Crop","Tend Crop","Remove Crop","Quit"]}).DeadLocation()?.Bed.ToString(),null);
Check("truncated menu cannot prove death",(deadMenu with {Options=["Remove Crop"]}).DeadLocation()?.Bed.ToString(),null);
Check("unknown title cannot prove death",(deadMenu with {Title="Garden"}).DeadLocation()?.Bed.ToString(),null);
Check("non garden cannot prove death",(deadMenu with {Target=plantTarget with {TargetDetails=null}}).DeadLocation()?.Bed.ToString(),null);
Check("old website defers death event",SyncValidation.SupportedByWebsite("garden.dead",8).ToString(),"False");
Check("new website accepts death event",SyncValidation.SupportedByWebsite("garden.dead",9).ToString(),"True");
Check("confirmed death uses distinct visual",GardenVisualState.For(artBed with {DeadConfirmedAt=artNow.AddMinutes(-1)},false,artNow),"dead");
Check("later tending replaces death evidence",GardenVisualState.For(artBed with {DeadConfirmedAt=artNow.AddHours(-2),Watered=artNow.AddHours(-1)},false,artNow),"wet");
var styledRoster=JsonSerializer.Deserialize<SharedRoster>("{\"revision\":1,\"updated\":\"2026-10-03T00:00:00Z\",\"people\":[],\"gardenFrame\":\"simple\",\"gardenCornerTrim\":true}",new JsonSerializerOptions{PropertyNameCaseInsensitive=true})!;
Check("paired frame style deserializes",styledRoster.GardenFrame,"simple");
Check("paired corner trim deserializes",styledRoster.GardenCornerTrim.ToString(),"True");

Check("confirmed dead care notice",GardenCareStatus.Due(careBed with {DeadConfirmedAt=careNow.AddMinutes(-1)},careNow),"dead");
Check("new care replaces old dead notice",GardenCareStatus.Due(careBed with {Watered=careNow,DeadConfirmedAt=careNow.AddMinutes(-1)},careNow)??"none","none");
Check("estimated death remains tending warning",GardenCareStatus.Due(careBed with {DeathAt=careNow.AddMinutes(-1)},careNow),"tend");
Check("harvest chat green",GardenCareStatus.ChatColor("harvest",careNow.AddMinutes(-1),careNow).ToString(),"43");
Check("ordinary tending chat blue",GardenCareStatus.ChatColor("tend",careNow.AddDays(1),careNow).ToString(),"37");
Check("unknown care chat blue",GardenCareStatus.ChatColor("check care",null,careNow).ToString(),"37");
Check("estimated risk chat orange",GardenCareStatus.ChatColor("tend",careNow.AddMinutes(-1),careNow).ToString(),"32");
Check("confirmed death chat red",GardenCareStatus.ChatColor("dead",null,careNow).ToString(),"17");
var manyGardenNotices=Enumerable.Range(1,30).Select(i=>new GardenChatNotice("h"+i,"House "+i,1,"harvest",null)).ToArray();
var compactGardenChat=GardenCareStatus.ChatSummary(manyGardenNotices,careNow);
Check("all thirty houses keep their locations",compactGardenChat.Length.ToString(),"30");
Check("many-house summary names each house",compactGardenChat[0].Text,"Ready to harvest at 'House 1': Batch 1.");
Check("single house keeps its name",GardenCareStatus.ChatSummary([new("h","HAVEN15-11",1,"harvest",null)],careNow)[0].Text,"Ready to harvest at 'HAVEN15-11': Batch 1.");

var noticeSession=new GardenNoticeSession();
Check("first loaded character starts reminder session",noticeSession.ObserveCharacter(123).ToString(),"True");
Check("initial unchanged warning is shown",noticeSession.Add("same-bed-harvest").ToString(),"True");
Check("unchanged warning suppressed while logged in",noticeSession.Add("same-bed-harvest").ToString(),"False");
Check("missing player during loading is not login",noticeSession.ObserveCharacter(0).ToString(),"False");
Check("same player after loading is not login",noticeSession.ObserveCharacter(123).ToString(),"False");
Check("zoning preserves warning suppression",noticeSession.Add("same-bed-harvest").ToString(),"False");
Check("changed urgency can show new warning",noticeSession.Add("same-bed-risk-1h").ToString(),"True");
noticeSession.Login();
Check("same character relog starts new reminder session",noticeSession.ObserveCharacter(123).ToString(),"True");
Check("unchanged warning returns after relog",noticeSession.Add("same-bed-harvest").ToString(),"True");
Check("no repeated warning after login summary",noticeSession.Add("same-bed-harvest").ToString(),"False");
Check("different character gets own login reminder",noticeSession.ObserveCharacter(456).ToString(),"True");
Check("shared warning can show for newly logged character",noticeSession.Add("same-bed-harvest").ToString(),"True");

var setupTarget=unmappedTarget with {ObservedAt=time,Actor=realActor,Address=realAddress};
var emptyChat=new CropChat(time,setupTarget,"There is nothing in this bed.");
Check("visitor native empty text recognized",GardenTargetMap.IsEmptyChat(emptyChat).ToString(),"True");
Check("player empty text rejected",GardenTargetMap.IsEmptyChat(emptyChat with {Sender="Player"}).ToString(),"False");
Check("stale empty target rejected",GardenTargetMap.IsEmptyChat(emptyChat with {At=time.AddSeconds(3)}).ToString(),"False");
var walk=new GardenBedSyncSession(realActor,realAddress,1,time);
Check("walk refuses stale pre-start menu",walk.Observe(setupTarget,time.AddMilliseconds(-1)).ToString(),"False");
Check("walk refuses other character",walk.Observe(setupTarget with {Actor=actor},time).ToString(),"False");
Check("walk refuses other estate",walk.Observe(setupTarget with {Address=realAddress with {Plot=99}},time).ToString(),"False");
Check("walk refuses wrong numbered bed",walk.Observe(setupTarget,time,(1,2)).ToString(),"False");
Check("walk refuses wrong physical patch",walk.Observe(setupTarget,time,(2,1)).ToString(),"False");
Check("walk accepts first inspected bed",walk.Observe(setupTarget,time,(1,1)).ToString(),"True");
Check("walk repeat cannot advance",walk.Observe(setupTarget,time).ToString(),"False");
Check("walk now requests bed two",walk.NextBed.ToString(),"2");
for(var n=2;n<=8;n++)Check($"walk accepts visitor bed {n}",walk.Observe(setupTarget with {TargetId="bed-"+n,TargetDetails=setupTarget.TargetDetails! with {EventArgument=(uint)(5651+n),X=n}},time).ToString(),"True");
Check("eight-bed walk completes",walk.Complete.ToString(),"True");
Check("walk preserves sequential bed identity",string.Join(",",walk.Mappings.Select(e=>e.Bed)),"1,2,3,4,5,6,7,8");
Check("completed walk ignores more observations",walk.Observe(setupTarget,time).ToString(),"False");
Check("restart begins at one",new GardenBedSyncSession(realActor,realAddress,1,time).NextBed.ToString(),"1");
var mappedEmpty=walk.Mappings[0] with {Kind="garden.empty.unmapped",Patch=null,Bed=null,At=time.AddSeconds(1)};
var calibration=GardenTargetMap.FromNumbered(walk.Mappings[0])!;
Check("visitor empty resolves mapped bed",GardenTargetMap.Resolve(mappedEmpty,[calibration]).Bed?.ToString(),"1");
Check("visitor empty resolves actual empty",GardenTargetMap.Resolve(mappedEmpty,[calibration]).Kind,"garden.empty");
Check("missing mapping never guesses",GardenTargetMap.Resolve(mappedEmpty,[]).Kind,"garden.empty.unmapped");
Check("moved target never guesses",GardenTargetMap.Resolve(mappedEmpty,[calibration with {X=calibration.X+1}]).Kind,"garden.empty.unmapped");
Check("invalid coordinates never match",GardenTargetMap.Resolve(mappedEmpty,[calibration with {X=float.NaN}]).Kind,"garden.empty.unmapped");
Check("another house never matches",GardenTargetMap.Resolve(mappedEmpty,[calibration with {GameHouseId="other"}]).Kind,"garden.empty.unmapped");
Check("expired coordinates never match",GardenTargetMap.Resolve(mappedEmpty,[calibration with {At=time.AddDays(-61)}]).Kind,"garden.empty.unmapped");
Check("new moved mapping supersedes old location",GardenTargetMap.Resolve(mappedEmpty,[calibration,calibration with {At=time.AddSeconds(1),X=calibration.X+1}]).Kind,"garden.empty.unmapped");
Check("empty beds produce no chat",GardenCareStatus.Due(careBed with {Empty=true,Ready=true},careNow),null);
Check("new mapping protocol held on older website",SyncValidation.SupportedByWebsite("garden.mapped",9).ToString(),"False");
Check("empty visitor protocol enabled",SyncValidation.SupportedByWebsite("garden.empty.unmapped",10).ToString(),"True");
var visitorRoster=pairedRoster with {People=[new("p","P",[houseOwner with {Houses=[pairedHome]},houseTenant])]};
Check("sync button hidden for owner",GardenBedSyncSession.IsVisitor(visitorRoster,houseOwner.Name,houseOwner.World,pairedHome.Id).ToString(),"False");
Check("sync button available to house-unlinked paired visitor",GardenBedSyncSession.IsVisitor(visitorRoster,houseTenant.Name,houseTenant.World,pairedHome.Id).ToString(),"True");
Check("sync button hidden for unknown character",GardenBedSyncSession.IsVisitor(visitorRoster,"Unknown",houseTenant.World,pairedHome.Id).ToString(),"False");
Check("sync button hidden for linked member",GardenBedSyncSession.IsVisitor(visitorRoster with {People=[new("p","P",[houseTenant with {Houses=[pairedHome]}])]},houseTenant.Name,houseTenant.World,pairedHome.Id).ToString(),"False");
var distanceWalk=new GardenBedSyncSession(realActor,realAddress,1,time);
distanceWalk.Observe(setupTarget,time);
Check("nearby garden target accepted",distanceWalk.CheckDistance(setupTarget.TargetDetails!.X+2,setupTarget.TargetDetails.Y,setupTarget.TargetDetails.Z).ToString(),"True");
Check("far target resets walk",distanceWalk.CheckDistance(setupTarget.TargetDetails.X+20,setupTarget.TargetDetails.Y,setupTarget.TargetDetails.Z).ToString(),"False");
Check("far reset shows bed one",distanceWalk.NextBed.ToString(),"1");
Check("far reset discards temporary mappings",distanceWalk.Mappings.Count.ToString(),"0");
Check("far target cannot become bed one accidentally",distanceWalk.Observe(setupTarget with {TargetDetails=setupTarget.TargetDetails with {X=setupTarget.TargetDetails.X+20}},time).ToString(),"False");
Check("return to original garden resumes at one",distanceWalk.Observe(setupTarget,time).ToString(),"True");

// Optional replay of a user's local exports; the private files are never bundled or published.
if(args.Length>1 && args[0]=="--garden-chat")foreach(var path in args.Skip(1))
{
    using var walkExport=JsonDocument.Parse(File.ReadAllText(path));
    var walkOptions=new JsonSerializerOptions{PropertyNameCaseInsensitive=true};
    var walkChats=walkExport.RootElement.GetProperty("diagnostics").EnumerateArray().Where(x=>x.GetProperty("kind").GetString()=="garden.chatObservation")
        .Select(x=>new CropChat(x.GetProperty("observedAt").GetDateTimeOffset(),x.GetProperty("data").GetProperty("candidateTarget").Deserialize<GardenSnapshot>(walkOptions)!,x.GetProperty("data").GetProperty("text").GetString()!,x.GetProperty("data").GetProperty("sender").GetString()!)).OrderBy(x=>x.At).ToArray();
    Check("native replay contains eight inspected beds",walkChats.Length.ToString(),"8");
    var nativeWalk=new GardenBedSyncSession(walkChats[0].Target.Actor,walkChats[0].Target.Address!,1,walkChats[0].At.AddSeconds(-1));
    var nativeEmpty=0;var nativeNamed=0;
    foreach(var chat in walkChats)
    {
        Check("native target advances one bed",nativeWalk.Observe(chat.Target,chat.At).ToString(),"True");
        if(GardenTargetMap.IsEmptyChat(chat))nativeEmpty++;
        else
        {
            var nativeMatcher=new CropChatMatcher();nativeMatcher.Add(chat);
            var found=nativeMatcher.Drain(chat.At.AddMilliseconds(2200),name=>name is "Krakka Root" or "Mirror Apple",true);
            Check("native named crop is read from system message",found.Count.ToString(),"1");nativeNamed++;
        }
    }
    Check("native eight-bed setup completes",nativeWalk.Complete.ToString(),"True");
    Check("native distinct arguments identify eight shared-position beds",nativeWalk.Mappings.Select(x=>x.GardenTarget!.Argument).Distinct().Count().ToString(),"8");
    Check("native evidence identifies all eight beds",(nativeEmpty+nativeNamed).ToString(),"8");
    Console.WriteLine($"PASS local native export replay: {nativeEmpty} empty, {nativeNamed} named ready crops; identities match the inspected sequence.");
}

// Review regressions: inspection completeness, independent plan/crop art, attribution and care.
var allObserved=Enumerable.Range(1,8).Select(n=>artBed with {Bed=n,ActualCrop="Crop not identified",ObservedAt=artNow}).ToArray();
Check("eight game observations hide setup even without a crop name",GardenBedSyncSession.NeedsSync(allObserved).ToString(),"False");
Check("seven observed beds still need setup",GardenBedSyncSession.NeedsSync(allObserved[..7]).ToString(),"True");
Check("a saved plan alone is not inspection",GardenBedSyncSession.NeedsSync(allObserved.Select(b=>b with {ObservedAt=null})).ToString(),"True");
Check("eight observed empty beds hide setup",GardenBedSyncSession.NeedsSync(allObserved.Select(b=>b with {ActualCrop="Empty"})).ToString(),"False");
Check("duplicate bed IDs cannot complete setup",GardenBedSyncSession.NeedsSync(allObserved.Select(b=>b with {Bed=1})).ToString(),"True");
Check("plan cannot hide actual crop name",GardenVisualState.DisplayCrop(artBed with {Crop="Krakka Root"},true),"Mirror Apple");
Check("plan cannot hide actual wet state",GardenVisualState.For(artBed with {Status="planned"},true,artNow),"wet");
Check("keep mature actual care icon",GardenVisualState.For(artBed with {Ready=true,KeepMature=true},false,artNow),"keep-mature");
Check("seedling estimate early growth",GardenVisualState.SeedlingEstimate(artBed with {Planted=artNow.AddHours(-1),HarvestAt=artNow.AddDays(2)},artNow).ToString(),"True");
Check("seedling estimate requires planting time",GardenVisualState.SeedlingEstimate(artBed with {Planted=null,HarvestAt=artNow.AddDays(2)},artNow).ToString(),"False");
Check("ready is never estimated seedling",GardenVisualState.SeedlingEstimate(artBed with {Ready=true,HarvestAt=artNow.AddDays(2)},artNow).ToString(),"False");
var reminderEstate=new SharedHouse("h","g","Private house","Home","Rafflesia","Goblet",18,49,"Medium","Owner Character","Garden FC","GARD",null,false);
var reminderCare=new SharedGardenCare("h","g","Home","Rafflesia","Goblet",18,49,1,[],[]);
Check("reminder identifies private owner and address",GardenCareStatus.HouseLabel(reminderEstate,reminderCare),"Owner: Owner Character · Rafflesia · Goblet W18 P49");
Check("reminder identifies FC and address",GardenCareStatus.HouseLabel(reminderEstate with {Type="Free Company house"},reminderCare),"FC: Garden FC · Rafflesia · Goblet W18 P49");
Check("missing owner never becomes viewer",GardenCareStatus.HouseLabel(null,reminderCare),"Owner not recorded · Rafflesia · Goblet W18 P49");
var chronological=GardenLive.Apply(livePlan,[..liveEvents,LivePlant(1,10,"Grade 3 Thanalan Topsoil"),new SyncEvent("new-care","garden.tended",liveAt.AddMinutes(20),liveActor with {Name="Paired Visitor"},liveAddress,1,1),new SyncEvent("old-care","garden.tended",liveAt.AddMinutes(15),liveActor,liveAddress,1,1)],x=>x);
Check("out of order care retains actual latest actor",chronological.Beds[0].TendedBy,"Paired Visitor @ Rafflesia");
Check("out of order care retains action timestamp",chronological.Beds[0].Watered?.ToString("O"),liveAt.AddMinutes(20).ToString("O"));
Check("one bed care leaves neighbour unchanged",chronological.Beds[1].Watered?.ToString("O"),liveEvents[1].At.ToString("O"));

var messageDir=Path.Combine(Path.GetTempPath(),"equinox-garden-messages-"+Guid.NewGuid().ToString("N"));
try{
 var savedMessages=new GardenMessageJournal(messageDir);
 savedMessages.Record(new(time,"garden.chatObservation",new {text="This crop is ready to be harvested."}));
 savedMessages.Record(new(time,"player.chat",new {text="excluded"}));
 Check("normal garden evidence survives reopening without timed recording",new GardenMessageJournal(messageDir).Snapshot().Length.ToString(),"1");
 File.WriteAllText(savedMessages.FilePath,new string(' ',256001));savedMessages.Record(new(time,"garden.logTextObservation",new {logMessageId=4017}));
 Check("garden research history rotates",File.Exists(savedMessages.FilePath+".previous").ToString(),"True");
 var noDirectory=Path.Combine(messageDir,"blocked");File.WriteAllText(noDirectory,"file");var failedHistory=new GardenMessageJournal(noDirectory);failedHistory.Record(new(time,"garden.chatObservation",new {text="status"}));
 Check("garden history IO failure never crashes tracking",(failedHistory.WriteFailure is not null).ToString(),"True");
}finally{Directory.Delete(messageDir,true);}

// Verified English inspection table, not paraphrased guide sentences.
foreach(var item in new[]{(Text:"This crop is doing well.",State:"growing"),(Text:"This crop has seen better days...",State:"wilting"),(Text:"This crop is beyond hope.",State:"dead")}){
 var parsed=CropChatMatcher.ParseStatus("Curiel Root\n"+item.Text);
 Check("inspection phrase "+item.State,parsed?.Status,item.State);
 Check("inspection retains crop "+item.State,parsed?.CropName,"Curiel Root");
 cm.Clear();cm.Add(matureMenu with {Options=item.State=="dead"?["Remove Crop","Quit"]:["Fertilize Crop","Tend Crop","Remove Crop","Quit"]});cm.Add(new CropChat(time,plantTarget,"Curiel Root\n"+item.Text));
 var found=cm.Drain(time.AddSeconds(1),Known);
 Check("inspection correlated to physical bed "+item.State,found.Single().Bed.ToString(),"8");
 Check("inspection not harvest "+item.State,found.Single().Crop.Ready.ToString(),"False");
}
Check("guide paraphrase is not native status",CropChatMatcher.ParseStatus("The Curiel Root is growing well.")?.Status,null);
cm.Clear();cm.Add(matureMenu with {Options=["Tend Crop","Quit"]});cm.Add(new CropChat(time,plantTarget,"Curiel Root"));cm.Add(new CropChat(time.AddMilliseconds(100),plantTarget,"This crop is doing well."));
Check("separate healthy name and status",cm.Drain(time.AddSeconds(1),Known).Single().Crop.CropName,"Curiel Root");
cm.Clear();cm.Add(matureMenu with {Options=["Tend Crop","Quit"]});cm.Add(new CropChat(time,plantTarget,"Fake Crop\nThis crop has seen better days..."));
Check("unknown item cannot become crop",cm.Drain(time.AddSeconds(1),Known).Count.ToString(),"0");
cm.Clear();cm.Add(matureMenu);cm.Add(new CropChat(time,plantTarget,"Curiel Root\nThis crop is doing well."));
Check("healthy text cannot override harvest menu",cm.Drain(time.AddSeconds(2),Known,true).Count.ToString(),"0");
cm.Clear();cm.Add(matureMenu with {Options=["Tend Crop","Quit"]});cm.Add(new CropChat(time,plantTarget with {TargetId="other"},"Curiel Root\nThis crop is doing well."));
Check("healthy text cannot borrow other bed",cm.Drain(time.AddSeconds(1),Known).Count.ToString(),"0");
cm.Clear();cm.Add(new CropChat(time,unmappedTarget,"Curiel Root\nThis crop has seen better days..."));
var statusUnmapped=cm.Drain(time.AddSeconds(2),Known,true).Single();
Check("visitor wilt retained for calibration",statusUnmapped.Crop.Evidence,"garden-system-message-awaiting-calibration");
var statusEvent=new SyncEvent(new string('a',32),"garden.status",liveAt.AddHours(2),liveActor,liveAddress,1,2,Crop:new("Mirror Apple",false,Status:"wilting"));
Check("status accepted with protocol11",SyncValidation.SupportedByWebsite(statusEvent.Kind,11).ToString(),"True");
Check("status waits for website update",SyncValidation.SupportedByWebsite(statusEvent.Kind,10).ToString(),"False");
Check("well formed status valid",SyncValidation.CanSend(statusEvent,liveAt.AddHours(3)).ToString(),"True");
Check("malformed status rejected",SyncValidation.CanSend(statusEvent with {Crop=statusEvent.Crop! with {Status="ready"}},liveAt.AddHours(3)).ToString(),"False");
var statusPlan=GardenLive.Apply(fertBase,[statusEvent],x=>x);var statusBed=statusPlan.Beds[1];
Check("observed wilt affects art",GardenVisualState.For(statusBed,false,liveAt.AddHours(3)),"wilted");
Check("inspection preserves watered time",statusBed.Watered?.ToString("O"),fertBase.Beds[1].Watered?.ToString("O"));
Check("inspection does not assign gardener",statusBed.TendedBy,"");
Check("fertilizing cannot cure wilt",GardenLive.Apply(statusPlan,[fertEvent with {At=liveAt.AddHours(3)}],x=>x).Beds[1].WiltedAt?.ToString("O"),statusEvent.At.ToString("O"));
var caredAfterWilt=GardenLive.Apply(statusPlan,[new SyncEvent("care-wilt","garden.tended",liveAt.AddHours(4),liveActor,liveAddress,1,2)],x=>x);
Check("confirmed tending clears wilt",caredAfterWilt.Beds[1].WiltedAt?.ToString(),null);
Check("older wilt cannot override new care",GardenLive.Apply(caredAfterWilt,[statusEvent],x=>x).Beds[1].WiltedAt?.ToString(),null);
var deadStatus=GardenLive.Apply(statusPlan,[statusEvent with {At=liveAt.AddHours(3),Crop=statusEvent.Crop! with {Status="dead"}}],x=>x);
Check("named death keeps identity",deadStatus.Beds[1].ActualCrop,"Mirror Apple");
Check("named death selects dead art",GardenVisualState.For(deadStatus.Beds[1],false,liveAt.AddHours(4)),"dead");
var changedStatus=GardenLive.Apply(statusPlan,[statusEvent with {At=liveAt.AddHours(4),Crop=new("Curiel Root",false,Status:"growing")}],x=>x).Beds[1];
Check("different observed crop discards old water clock",changedStatus.Watered?.ToString(),null);
Check("different observed crop discards old planting",changedStatus.Planted?.ToString(),null);
var growthBed=fertBase.Beds[1] with {Planted=liveAt,Watered=null,WiltHours=null,HarvestAt=liveAt.AddHours(100)};
Check("seedling before33 percent",GardenVisualState.SeedlingEstimate(growthBed,liveAt.AddHours(32)).ToString(),"True");
Check("growing at33 percent",GardenVisualState.SeedlingEstimate(growthBed,liveAt.AddHours(33)).ToString(),"False");
Check("growth66 percentage",GardenVisualState.GrowthPercent(growthBed,liveAt.AddHours(66))?.ToString(),"66");
Check("100percent keeps estimated status",GardenVisualState.For(growthBed,false,liveAt.AddHours(100)),"check-maturity");
Check("observed wilt overrides100percent",GardenVisualState.For(growthBed with {WiltedAt=liveAt.AddHours(99)},false,liveAt.AddHours(100)),"wilted");
Check("house link names the specific house and garden",GardenCareStatus.WebsiteUrl("house-a",2),"https://equinoxjournal.pages.dev/#house=house-a&section=gardening&batch=2");
Check("different house gets different encoded link",GardenCareStatus.WebsiteUrl("house b&x",1),"https://equinoxjournal.pages.dev/#house=house%20b%26x&section=gardening&batch=1");
var healthyOldTimer=growthBed with {Watered=liveAt,WiltHours=24,GrowingObservedAt=liveAt.AddHours(60)};
Check("healthy inspection supersedes already elapsed death estimate",GardenVisualState.For(healthyOldTimer,false,liveAt.AddHours(61)),"due");
bool suppressSync=false;
Check("single sync click starts",GardenBedSyncSession.ButtonAction(true,false,false,ref suppressSync),"start");
Check("second press cancels sync",GardenBedSyncSession.ButtonAction(false,true,true,ref suppressSync),"cancel");
Check("double click release cannot restart",GardenBedSyncSession.ButtonAction(true,false,false,ref suppressSync),null);
Check("later single click starts again",GardenBedSyncSession.ButtonAction(true,false,false,ref suppressSync),"start");

// Crop identity artwork belongs to plans; planted crops use their own growth stage.
var cropPreview=artBed with {Crop="Krakka Root",ActualCrop="Empty",Status="planned",Watered=null,Planted=null,HarvestAt=null,Ready=false};
Check("unplanted plan uses live identity illustration",GardenVisualState.CropArtwork(cropPreview,true,artNow),"plantLive");
foreach(var (percent,wet) in new[]{(0,false),(32,true),(33,false),(66,true),(99,false),(100,true)}){
 var cropStage=artBed with {Planted=artNow.AddHours(-percent),HarvestAt=artNow.AddHours(100-percent),Watered=wet?artNow:null,NextTend=null,WiltHours=null,Ready=false,DeadConfirmedAt=null,WiltedAt=null};
 Check($"crop artwork {percent} percent wet={wet}",GardenVisualState.CropArtwork(cropStage,true,artNow),percent<33?"plantSeedling":"plantGrowing");
}
Check("known planted crop keeps plant art with unknown start",GardenVisualState.CropArtwork(artBed with {Planted=null,HarvestAt=null,Watered=artNow},true,artNow),"plantGrowing");
Check("wilt supersedes recent wet art",GardenVisualState.CropArtwork(artBed with {Watered=artNow.AddHours(-2),WiltedAt=artNow.AddHours(-1)},true,artNow),"plantWilted");
Check("confirmed dead supersedes plan identity",GardenVisualState.CropArtwork(artBed with {Watered=artNow.AddHours(-2),DeadConfirmedAt=artNow.AddHours(-1),Ready=false},true,artNow),"plantDead");

foreach(var (seconds,colour) in new[]{(0.0,"white"),(.999,"white"),(1.0,"black"),(1.999,"black"),(2.0,"rainbow"),(2.999,"rainbow"),(3.0,"white")})Check($"flower preview at {seconds}s",FlowerColourPreview.At(seconds),colour);
var effectNow=DateTimeOffset.FromUnixTimeSeconds(1800000000);
var effectBed=artBed with {Watered=effectNow,Planted=effectNow.AddMinutes(-1),HarvestAt=effectNow.AddDays(3),WiltedAt=null,DeadConfirmedAt=null,Ready=false};
Check("recent tending keeps dry seedling sprite",GardenVisualState.CropArtwork(effectBed,false,effectNow,true),"plantSeedling");
Check("seedling stays unchanged through animation phase",GardenVisualState.CropArtwork(effectBed,false,effectNow.AddSeconds(1),true),"plantSeedling");
Check("disabling animation does not add droplets after care",GardenVisualState.CropArtwork(effectBed,false,effectNow.AddSeconds(1),false),"plantSeedling");
Check("sparkles alternate at one second",(GardenVisualState.EffectVisible(effectNow)&&!GardenVisualState.EffectVisible(effectNow.AddSeconds(1))&&GardenVisualState.EffectVisible(effectNow.AddSeconds(2))).ToString(),"True");
Check("old shared rosters retain animation default",new SharedRoster(1,effectNow,[]).GardenAnimateEffects.ToString(),"True");

// Required supplies and the starter action follow actual game-confirmed progress.
var pendingStarter=GardenLive.Apply(livePlan,liveEvents.Take(1),x=>x).Beds[0];
var pendingRemoval=GardenLive.Apply(livePlan,liveEvents,x=>x).Beds[0];
var removedStarter=GardenLive.Apply(livePlan,liveEvents.Append(new SyncEvent("remove-starter-test","garden.empty",liveAt.AddMinutes(9),liveActor,liveAddress,1,1)),x=>x).Beds[0];
Check("step one requires potting soil",GardenPlantRequirement.Soil(liveBeds[0]),"Potting Soil");
Check("starter before neighbours has no removal action",GardenPlantRequirement.ActionIcon(pendingStarter),null);
Check("eight confirmed steps select removal action",GardenPlantRequirement.ActionIcon(pendingRemoval),"remove-starter");
Check("removal action retains actual starter",pendingRemoval.ActualCrop,liveBeds[0].Crop);
Check("step nine requires final soil",GardenPlantRequirement.Soil(pendingRemoval),"Grade 3 Thanalan Topsoil");
Check("step nine shown after neighbours",GardenPlantRequirement.Step(pendingRemoval).ToString(),"9");
Check("confirmed removal switches to planting action",GardenPlantRequirement.ActionIcon(removedStarter),"replant");
Check("confirmed removal empties actual crop",removedStarter.ActualCrop,"Empty");
Check("completed planting clears removal action",GardenPlantRequirement.ActionIcon(localDone.Beds[0]),null);
Check("completed starter records final step soil",GardenPlantRequirement.Soil(localDone.Beds[0]),"Grade 3 Thanalan Topsoil");
Check("required item ID is green",GardenPlantRequirement.Required(12,new Dictionary<uint,bool>{{12,true},{13,false}}).ToString(),"True");
Check("other item ID is red",GardenPlantRequirement.Required(13,new Dictionary<uint,bool>{{12,true},{13,false}}).ToString(),"False");
Check("unknown item ID is never guessed",GardenPlantRequirement.Required(14,new Dictionary<uint,bool>{{12,true},{13,false}})?.ToString(),null);
Check("shared seed icon cannot falsely mark another seed green",GardenPlantRequirement.IconMatch(9,[(9u,true),(9u,false)])?.ToString(),null);
Check("duplicate correct seed stacks remain green",GardenPlantRequirement.IconMatch(9,[(9u,true),(9u,true)]).ToString(),"True");
Check("distinct incorrect icon stays red",GardenPlantRequirement.IconMatch(8,[(9u,true),(8u,false)]).ToString(),"False");
Check("recently tended bed has no droplets",GardenVisualState.NeedsWater(effectBed,false,effectNow).ToString(),"False");
Check("twelve hour boundary asks for water",GardenVisualState.NeedsWater(effectBed,false,effectNow.AddHours(12)).ToString(),"True");
Check("step nine starter never asks for water",GardenVisualState.NeedsWater(pendingRemoval with {Watered=artNow.AddHours(-13),HarvestAt=artNow.AddDays(3),WiltHours=null},true,artNow).ToString(),"False");
Check("other beds still ask for water",GardenVisualState.NeedsWater(effectBed with {Watered=effectNow.AddHours(-13)},false,effectNow).ToString(),"True");

var newlyPlanted=GardenLive.Apply(livePlan,liveEvents,x=>x,_=>5,_=>48);
Check("step one temporary starter suppresses tending before neighbours",GardenVisualState.NeedsWater(pendingStarter,true,liveAt.AddMinutes(2)).ToString(),"False");
Check("step one temporary starter suppresses tending after neighbours",GardenVisualState.NeedsWater(newlyPlanted.Beds[0],true,liveAt.AddMinutes(9)).ToString(),"False");
foreach(var bed in newlyPlanted.Beds.Skip(1))Check($"bed {bed.Bed} needs first tending after planting",GardenVisualState.NeedsWater(bed,true,liveAt.AddMinutes(9)).ToString(),"True");
Check("planting clock is not proof of tending",GardenVisualState.For(newlyPlanted.Beds[1],false,liveAt.AddMinutes(9)),"due");
Check("new planting tending time is immediate",newlyPlanted.Beds[1].NextTend.ToString(),liveEvents[1].At.ToString());
Check("step nine final crop needs its own first tending",GardenVisualState.NeedsWater(localDone.Beds[0],false,liveAt.AddMinutes(11)).ToString(),"True");
var finallyTended=GardenLive.Apply(localDone,[new SyncEvent("first-tend","garden.tended",liveAt.AddMinutes(11),liveActor,liveAddress,1,1)],x=>x);
Check("actual tending turns soil wet",GardenVisualState.For(finallyTended.Beds[0],false,liveAt.AddMinutes(11)),"wet");
Check("actual tending removes droplets",GardenVisualState.NeedsWater(finallyTended.Beds[0],false,liveAt.AddMinutes(11)).ToString(),"False");
Check("actual tending retains original growth start",finallyTended.Beds[0].Planted.ToString(),localDone.Beds[0].Planted.ToString());
Check("droplets return exactly twelve hours after actual tend",GardenVisualState.NeedsWater(finallyTended.Beds[0],false,liveAt.AddMinutes(11).AddHours(12)).ToString(),"True");
Check("initial care reminder is due despite planting clock",GardenCareStatus.Due(careBed with {Planted=careNow,Watered=careNow,NextTend=careNow.AddHours(12)},careNow),"tend");
Check("ready crop has no first-tend reminder",GardenVisualState.NeedsWater(localDone.Beds[0] with {Ready=true},false,liveAt.AddMinutes(11)).ToString(),"False");
Check("unknown planting time does not invent first tend",GardenTiming.FirstTendDue(null,null,careNow).ToString(),"False");
Check("seed picker can identify shared artwork by inventory entry",GardenPlantRequirement.PickerEntryMatches(11,11,11,6,6,123,123,9,9).ToString(),"True");
Check("seed picker rejects a changed inventory slot",GardenPlantRequirement.PickerEntryMatches(11,11,11,6,6,123,456,9,9).ToString(),"False");
Check("seed picker rejects recycled renderers",GardenPlantRequirement.PickerEntryMatches(11,11,11,6,1,123,123,9,9).ToString(),"False");
Check("seed picker rejects mismatching menu lengths",GardenPlantRequirement.PickerEntryMatches(11,12,11,6,6,123,123,9,9).ToString(),"False");
Check("seed picker rejects unexpected icons",GardenPlantRequirement.PickerEntryMatches(11,11,11,6,6,123,123,9,8).ToString(),"False");

var eightStep=livePlan with {Beds=liveBeds.Select(b=>b with {ReplantOrder=0,StarterSoil=""}).ToArray()};
var eightPlanted=GardenLive.Apply(eightStep,[LivePlant(1,1,"Grade 3 Thanalan Topsoil")],x=>x,_=>5,_=>48);
Check("eight-step bed one is permanent and needs tending",GardenVisualState.NeedsWater(eightPlanted.Beds[0],true,liveAt.AddMinutes(2)).ToString(),"True");
Check("eight-step bed one has no starter exception",GardenPlantRequirement.SuppressTending(eightPlanted.Beds[0]).ToString(),"False");


// Harvesting must clear the inspected physical bed only after its actual crop is received.
uint HarvestItem(string name) => name switch { "Mirror Apple" => 4810u, "Old World Fig" => 12896u, _ => 0 };
var harvestMenu=matureMenu with {Title="8th Bed, 1st Patch"};
CropChat[] harvestChats=[new(time.AddMilliseconds(-10),plantTarget,"Mirror Apple\n"+CropChatMatcher.ReadyText)];
var harvestIntent=HarvestIntent.From(harvestMenu,"Harvest Crop",time.AddMilliseconds(50),harvestChats,HarvestItem)!;
Check("harvest binds numbered bed eight",harvestIntent.Bed.ToString(),"8");
Check("harvest binds patch one",harvestIntent.Patch.ToString(),"1");
Check("harvest uses actual inspected crop",harvestIntent.CropItemId.ToString(),"4810");
var harvestReceipt=HarvestReceipt.FromTemplate(751,"You obtain <ennoun(Item,1,lnum2,lnum1)>.")!;
Check("harvest receipt slot comes from native template",harvestReceipt.ItemParameter.ToString(),"1");
Check("harvest receipt reads actual item not quantity",harvestReceipt.Item([12,4810]).ToString(),"4810");
Check("harvest receipt normalizes HQ item",harvestReceipt.Item([12,1004810]).ToString(),"4810");
Check("harvest receipt missing slot rejected",harvestReceipt.Item([12])?.ToString(),null);
Check("harvest receipt negative item rejected",harvestReceipt.Item([12,-4810])?.ToString(),null);
Check("harvest changed native template rejected",HarvestReceipt.FromTemplate(751,"Unknown item template")?.ItemParameter.ToString(),null);
Check("harvest multiple item slots rejected",HarvestReceipt.FromTemplate(751,"You obtain <sheet(Item,lnum1)> <sheet(Item,lnum2)>.")?.ItemParameter.ToString(),null);
Check("harvest single item template mapped",HarvestReceipt.FromTemplate(750,"You obtain <ennoun(Item,1,lnum1,1)>.")?.ItemParameter.ToString(),"0");
Check("harvest another receipt category rejected",HarvestReceipt.FromTemplate(752,"You obtain <sheet(Item,lnum1)>.")?.ItemParameter.ToString(),null);
var harvestConfirmed=harvestIntent.Confirm(751,harvestReceipt.Item([12,4810]),time.AddSeconds(1),plantTarget)!;
Check("harvest reward confirms empty",harvestConfirmed.Kind,"garden.empty");
Check("harvest receipt keeps exact bed",harvestConfirmed.Bed.ToString(),"8");
Check("harvest quit creates no intent",HarvestIntent.From(harvestMenu,"Quit",time,harvestChats,HarvestItem)?.EventId,null);
Check("harvest no selection creates no intent",HarvestIntent.From(harvestMenu,null,time,harvestChats,HarvestItem)?.EventId,null);
Check("harvest requires fresh inspection",HarvestIntent.From(harvestMenu,"Harvest Crop",time,[],HarvestItem)?.EventId,null);
Check("harvest cannot use planned crop without observation",HarvestIntent.From(harvestMenu,"Harvest Crop",time,[harvestChats[0] with {Text="Unknown Crop\n"+CropChatMatcher.ReadyText}],HarvestItem)?.EventId,null);
Check("harvest cannot use neighbour inspection",HarvestIntent.From(harvestMenu,"Harvest Crop",time,[harvestChats[0] with {Target=plantTarget with {TargetId="neighbour"}}],HarvestItem)?.EventId,null);
Check("harvest empty menu cannot arm",HarvestIntent.From(harvestMenu with {Options=["Plant Seeds","Quit"]},"Harvest Crop",time,harvestChats,HarvestItem)?.EventId,null);
Check("harvest stale menu rejected",HarvestIntent.From(harvestMenu,"Harvest Crop",time.AddMinutes(2),harvestChats,HarvestItem)?.EventId,null);
Check("harvest old inspection rejected",HarvestIntent.From(harvestMenu,"Harvest Crop",time,[harvestChats[0] with {At=time.AddSeconds(-3)}],HarvestItem)?.EventId,null);
Check("harvest split inspection text supported",HarvestIntent.From(harvestMenu,"Harvest Crop",time,[new(time.AddMilliseconds(-100),plantTarget,"Old World Fig"),new(time,plantTarget,CropChatMatcher.ReadyText)],HarvestItem)?.CropItemId.ToString(),"12896");
Check("harvest ambiguous inspection rejected",HarvestIntent.From(harvestMenu,"Harvest Crop",time,[new(time,plantTarget,"Old World Fig"),new(time,plantTarget,"Mirror Apple"),new(time,plantTarget,CropChatMatcher.ReadyText)],HarvestItem)?.EventId,null);
Check("harvest crossbred seed reward never clears crop",harvestIntent.Confirm(750,8166,time.AddSeconds(1),plantTarget)?.EventId,null);
Check("harvest unrelated received item rejected",harvestIntent.Confirm(751,12896,time.AddSeconds(1),plantTarget)?.EventId,null);
foreach(uint failure in new uint[]{4013,4014,4017,4018})Check("harvest non-success response "+failure,harvestIntent.Confirm(failure,4810,time.AddSeconds(1),plantTarget)?.EventId,null);
Check("harvest wrong character rejected",harvestIntent.Confirm(751,4810,time.AddSeconds(1),plantTarget with {Actor=actor with {ContentId="other"}})?.EventId,null);
Check("harvest wrong house rejected",harvestIntent.Confirm(751,4810,time.AddSeconds(1),plantTarget with {Address=address with {Plot=16}})?.EventId,null);
Check("harvest wrong target rejected",harvestIntent.Confirm(751,4810,time.AddSeconds(1),plantTarget with {TargetId="next-bed"})?.EventId,null);
Check("harvest stale response rejected",harvestIntent.Confirm(751,4810,time.AddSeconds(21),plantTarget)?.EventId,null);
Check("harvest earlier reward rejected",harvestIntent.Confirm(751,4810,time.AddMilliseconds(49),plantTarget)?.EventId,null);
Check("harvest missing context rejected",harvestIntent.Confirm(751,4810,time.AddSeconds(1),null)?.EventId,null);
Check("obtain chat links plural rewards",HarvestReceipt.FromChat("You obtain 12 mirror apples.","",[4810])?.ToString(),"4810");
Check("obtain chat normalizes HQ link",HarvestReceipt.FromChat("You obtain a mirror apple.","",[1004810])?.ToString(),"4810");
Check("obtain chat missing item link rejected",HarvestReceipt.FromChat("You obtain a mirror apple.","",[])?.ToString(),null);
Check("obtain chat player sender rejected",HarvestReceipt.FromChat("You obtain a mirror apple.","Another Player",[4810])?.ToString(),null);
Check("obtain chat other player reward rejected",HarvestReceipt.FromChat("Another Player obtains a mirror apple.","",[4810])?.ToString(),null);
Check("obtain chat failed receipt rejected",HarvestReceipt.FromChat("Unable to obtain a mirror apple.","",[4810])?.ToString(),null);
Check("obtain chat multiline spoof rejected",HarvestReceipt.FromChat("You obtain a mirror apple.\nSomething else.","",[4810])?.ToString(),null);
Check("obtain chat ambiguous links rejected",HarvestReceipt.FromChat("You obtain items.","",[4810,12896])?.ToString(),null);
var receiptAt=time.AddSeconds(4);
var droppedHarvestTarget=plantTarget with {ObservedAt=receiptAt,TargetId=null,TargetDetails=null};
Check("chat harvest survives target disappearing during animation",harvestIntent.ConfirmChat(4810,receiptAt,droppedHarvestTarget)?.Bed.ToString(),"8");
Check("chat harvest binds original patch after target cleared",harvestIntent.ConfirmChat(4810,receiptAt,droppedHarvestTarget)?.Patch.ToString(),"1");
Check("chat and native share dedupe id",harvestIntent.ConfirmChat(4810,receiptAt,droppedHarvestTarget)?.EventId,harvestConfirmed.EventId);
Check("chat harvest keeps exact target",harvestIntent.ConfirmChat(4810,receiptAt,plantTarget with {ObservedAt=receiptAt})?.Kind,"garden.empty");
Check("chat harvest rejects next bed",harvestIntent.ConfirmChat(4810,receiptAt,plantTarget with {ObservedAt=receiptAt,TargetId="next-bed"})?.EventId,null);
Check("chat harvest rejects crossbred seeds",harvestIntent.ConfirmChat(8166,receiptAt,droppedHarvestTarget)?.EventId,null);
Check("chat harvest rejects unrelated crop",harvestIntent.ConfirmChat(12896,receiptAt,droppedHarvestTarget)?.EventId,null);
Check("chat harvest rejects wrong actor",harvestIntent.ConfirmChat(4810,receiptAt,droppedHarvestTarget with {Actor=actor with {ContentId="other"}})?.EventId,null);
Check("chat harvest rejects wrong house",harvestIntent.ConfirmChat(4810,receiptAt,droppedHarvestTarget with {Address=address with {Plot=16}})?.EventId,null);
Check("chat harvest rejects stale observation",harvestIntent.ConfirmChat(4810,receiptAt,droppedHarvestTarget with {ObservedAt=receiptAt.AddSeconds(-1)})?.EventId,null);
Check("chat harvest rejects stale reward",harvestIntent.ConfirmChat(4810,time.AddSeconds(21),droppedHarvestTarget with {ObservedAt=time.AddSeconds(21)})?.EventId,null);
Check("chat harvest rejects missing observation",harvestIntent.ConfirmChat(4810,receiptAt,null)?.EventId,null);
Check("chat harvest rejects reward before submitted action",harvestIntent.ConfirmChat(4810,time.AddMilliseconds(49),droppedHarvestTarget with {ObservedAt=time.AddMilliseconds(49)})?.EventId,null);
var harvestEvents=Enumerable.Range(1,8).Select(n=>new SyncEvent("harvest-"+n,"garden.empty",liveAt.AddMinutes(20).AddSeconds(n),liveActor,liveAddress,1,n)).ToArray();
var fullyHarvested=GardenLive.Apply(localDone with {Beds=localDone.Beds.Select(b=>b with {Ready=true}).ToArray()},harvestEvents,x=>x);
Check("harvesting all eight clears all eight",fullyHarvested.Beds.All(b=>b.ActualCrop=="Empty"&&!b.Ready&&b.Watered is null&&b.HarvestAt is null&&b.NextTend is null).ToString(),"True");
Check("harvest clears effects on all beds",fullyHarvested.Beds.All(b=>GardenVisualState.For(b,false,liveAt.AddMinutes(21))=="empty").ToString(),"True");
Check("harvest preserves completed plan",(fullyHarvested.CompletedAt==localDone.CompletedAt).ToString(),"True");
var afterStaleReady=GardenLive.Apply(fullyHarvested,[new SyncEvent("late-ready","garden.ready",liveAt.AddMinutes(19),liveActor,liveAddress,1,8)],x=>x);
Check("delayed preharvest ready message cannot restore crop",afterStaleReady.Beds[7].ActualCrop,"Empty");
var onlyEight=GardenLive.Apply(localDone,[harvestEvents[7]],x=>x);
Check("harvest bed eight leaves other crops alone",onlyEight.Beds.Take(7).All(b=>b.ActualCrop!="Empty").ToString(),"True");
Check("duplicate harvest response stays empty",GardenLive.Apply(fullyHarvested,harvestEvents,x=>x).Beds[7].ActualCrop,"Empty");


// All-garden overview: ownership grouping and timer presentation reuse observed bed state.
var overviewHouse=new SharedHouse(livePlan.HouseId,livePlan.GameHouseId,"Private house","Garden house",livePlan.World,livePlan.District,livePlan.Ward,livePlan.Plot,"Small","Owner Example","","",null,false);
var overviewOwner=new SharedCharacter("overview-owner","Owner Example",livePlan.World,"","","Main",[overviewHouse]);
var overviewTenant=overviewOwner with {Id="overview-tenant",Name="Tenant Example"};
var overviewPeople=new[]{new SharedPerson("tenant-profile","Tenant profile",[overviewTenant]),new SharedPerson("owner-profile","Owner profile",[overviewOwner])};
var overviewGroups=GardenOverview.Houses(overviewPeople,[localDone]);
Check("overview shared estate counted once",overviewGroups.Length.ToString(),"1");
Check("overview estate grouped under actual owner",overviewGroups[0].Character?.Id,"overview-owner");
Check("overview both linked gardeners retained",overviewGroups[0].LinkedCharacters.Length.ToString(),"2");
Check("overview household grouped under owners person",overviewGroups[0].Person?.Id,"owner-profile");
Check("overview missing character does not lose garden",GardenOverview.Houses([],[localDone]).Length.ToString(),"1");
var overviewFc=overviewHouse with {Type="Free Company house",OwnerName="Master Example",FcId="fc-overview",FcName="Garden FC"};
var overviewMember=overviewTenant with {Houses=[overviewFc],FcId="fc-overview"};
var overviewMaster=overviewOwner with {Name="Master Example",Houses=[overviewFc],FcId="fc-overview"};
var fcGroups=GardenOverview.Houses([new("p","Profile",[overviewMember,overviewMaster])],[localDone]);
Check("overview FC shown once",fcGroups.Length.ToString(),"1");
Check("overview FC master preferred",fcGroups[0].Character?.Name,"Master Example");
var ovNow=liveAt.AddMinutes(11);
var ovFresh=GardenOverview.Bed(localDone,localDone.Beds[0],ovNow);
Check("overview freshly planted permanent crop needs care",ovFresh.Care,"First tend due");
Check("overview fresh permanent crop counted due",ovFresh.TendDue.ToString(),"True");
var ovCared=GardenOverview.Bed(finallyTended,finallyTended.Beds[0],ovNow);
Check("overview real tend starts twelve hour countdown",ovCared.Care,"In 12h 0m");
Check("overview due returns at twelve hours",GardenOverview.Bed(finallyTended,finallyTended.Beds[0],ovNow.AddHours(12)).Care,"Due now");
Check("overview known empty has no timer",GardenOverview.Bed(fullyHarvested,fullyHarvested.Beds[0],ovNow.AddMinutes(15)).Care,"—");
Check("overview dead confirmed has removal guidance",GardenOverview.Bed(localDone,localDone.Beds[0] with {Ready=false,DeadConfirmedAt=ovNow},ovNow).Harvest,"Remove crop");
var ovReady=GardenOverview.Bed(localDone,localDone.Beds[0] with {Ready=true},ovNow);
Check("overview ready crop has no tending",ovReady.Care,"Not needed");
Check("overview ready crop shows game confirmed result",ovReady.Harvest,"Ready");
Check("overview kept mature stays distinct",GardenOverview.Bed(localDone,localDone.Beds[0] with {Ready=true,KeepMature=true},ovNow).Harvest,"Kept mature");
Check("overview temporary starter suppresses care",GardenOverview.Bed(newlyPlanted,newlyPlanted.Beds[0],ovNow).Care,"Not needed");
Check("overview final step nine restores care",GardenOverview.Bed(localDone,localDone.Beds[0],ovNow).TendDue.ToString(),"True");
var ovUnknown=GardenOverview.Bed(livePlan,livePlan.Beds[0] with {ActualCrop="Not synced yet",Planted=null,Watered=null,Ready=false,NextTend=null,HarvestAt=null},ovNow);
Check("overview unknown never becomes empty",ovUnknown.Status,"Awaiting sync");
Check("overview predicted maturity is not confirmed ready",GardenOverview.Bed(localDone,localDone.Beds[0] with {Watered=ovNow,HarvestAt=ovNow},ovNow).Harvest,"Maturing");
Check("overview countdown days",GardenOverview.Remaining(ovNow.AddDays(2).AddHours(3).AddMinutes(4),ovNow),"2d 3h 4m");
Check("overview no negative countdown",GardenOverview.Remaining(ovNow.AddSeconds(-1),ovNow),"now");
Check("overview empty summary remains honest",GardenOverview.Summary([fullyHarvested],ovNow.AddMinutes(15)),"8 empty");
Check("overview no gardens does not throw",GardenOverview.Summary([],ovNow),"No care action due");
Check("name bar empty beds have no care timer",GardenOverview.HeaderSummary([fullyHarvested],ovNow.AddMinutes(15)),"Empty");
Check("name bar no garden remains distinct from empty",GardenOverview.HeaderSummary([],ovNow),"No gardens");
var headerCared=localDone with {Beds=[localDone.Beds[0] with {Watered=ovNow,Ready=false,HarvestAt=ovNow.AddDays(2)}]};
Check("name bar shows tending and harvest clocks",GardenOverview.HeaderSummary([headerCared],ovNow),"T 12h 0m · H ~2d 0h 0m");
var headerReady=headerCared with {Batch=2,Beds=[headerCared.Beds[0] with {Ready=true}]};
Check("name bar ready batch does not hide another batch clocks",GardenOverview.HeaderSummary([headerCared,headerReady],ovNow),"1 ready · T 12h 0m · H ~2d 0h 0m");
var headerDue=headerCared with {Batch=3,Beds=[headerCared.Beds[0] with {Watered=ovNow.AddHours(-13)}]};
Check("name bar overdue batch takes priority over future tending",GardenOverview.HeaderSummary([headerCared,headerDue],ovNow),"1 tend due · H ~2d 0h 0m");
Check("name bar estimated harvest never says ready",GardenOverview.HeaderSummary([headerCared],ovNow.AddDays(2)).Contains("ready").ToString(),"False");
var plantingTabOrder=TabOrderPolicy.Reconcile(["housing","person:a","submarines","settings"],["housing","person:a","planting","submarines","settings"],false);
Check("new planting tab precedes submarines",string.Join("|",plantingTabOrder),"housing|person:a|planting|submarines|settings");
Check("planting tab custom order persists",string.Join("|",TabOrderPolicy.Reconcile(["planting","housing","person:a","submarines","settings"],["housing","person:a","planting","submarines","settings"],false)),"planting|housing|person:a|submarines|settings");

// Restricted-access garden menus declare four choices but expose Tend Crop / Quit.
Check("short tend resolves stale count",GardenMenu.VisibleOptionCount(4,2,"Tend Crop","Quit").ToString(),"2");
Check("short tend ignores stale extra slots",GardenMenu.VisibleOptionCount(4,4,"Tend Crop","Quit").ToString(),"2");
Check("incomplete short tend rejected",GardenMenu.VisibleOptionCount(4,1,"Tend Crop",null).ToString(),"0");
var shortTend=matureMenu with {Title="3rd Bed, 2nd Patch",Options=["Tend Crop","Quit"]};
Check("short tend preserves physical patch",shortTend.NumberedLocation()?.Patch.ToString(),"2");
Check("short tend cannot imply mature",shortTend.ReadyLocation()?.Bed.ToString(),null);
var finalizedTend=shortTend with {ClosedAt=time.AddMilliseconds(100)};
Check("callback after finalize retains bed",finalizedTend.Matches(time.AddMilliseconds(150),plantTarget).ToString(),"True");
Check("closed menu expires quickly",finalizedTend.Matches(time.AddMilliseconds(1101),plantTarget).ToString(),"False");
Check("late callback cannot change beds",finalizedTend.Matches(time.AddMilliseconds(150),plantTarget with {TargetId="other"}).ToString(),"False");
var shortTendIntent=TendIntent.From(shortTend,shortTend.OptionAt(0),time.AddMilliseconds(150))!;
Check("short tend confirms exact bed",shortTendIntent.Confirm(4017,time.AddMilliseconds(450),plantTarget)?.Bed.ToString(),"3");
Check("short quit never records water",TendIntent.From(shortTend,shortTend.OptionAt(1),time)?.EventId,null);
var shortMatcher=new CropChatMatcher();shortMatcher.Add(shortTend);shortMatcher.Add(new CropChat(time.AddMilliseconds(-100),plantTarget,"Curiel Root\nThis crop is doing well."));
var shortCrop=shortMatcher.Drain(time.AddMilliseconds(500),n=>n=="Curiel Root").Single();
Check("short menu identifies actual growing crop",shortCrop.Crop.CropName,"Curiel Root");
Check("short growing observation not mature",shortCrop.Crop.Ready.ToString(),"False");
Check("short growing preserves bed",shortCrop.Bed.ToString(),"3");
var staleMature=artBed with {Ready=true,HarvestAt=artNow.AddHours(-2),Planted=artNow.AddDays(-6),Watered=artNow.AddHours(-13),ObservedAt=artNow.AddHours(-3)};
var carePlan=livePlan with {Beds=[staleMature with {Bed=2},staleMature with {Bed=3}]};
var healthyEvent=new SyncEvent("healthy39","garden.status",artNow.AddMinutes(-2),liveActor,liveAddress,1,2,Crop:new("Mirror Apple",false,Status:"growing"));
var inspectedCare=GardenLive.Apply(carePlan,[healthyEvent],x=>x).Beds[0];
Check("fresh growing defeats old mature estimate",GardenVisualState.For(inspectedCare,false,artNow),"due");
Check("inspection does not pretend to water",inspectedCare.Watered.ToString(),staleMature.Watered.ToString());
Check("contradicted percentage unknown",GardenVisualState.GrowthPercent(inspectedCare,artNow)?.ToString(),null);
var wateredPlan=GardenLive.Apply(carePlan,[healthyEvent,new SyncEvent("care39","garden.tended",artNow,liveActor,liveAddress,1,2)],x=>x);
var cared39=wateredPlan.Beds[0];
Check("tend clears stale readiness",cared39.Ready.ToString(),"False");
Check("tend keeps fresh growing evidence",cared39.GrowingObservedAt.ToString(),artNow.ToString());
Check("tend resolves expired maturity to wet",GardenVisualState.For(cared39,false,artNow),"wet");
Check("tend removes water prompt",GardenVisualState.NeedsWater(cared39,false,artNow).ToString(),"False");
Check("tend wets this bed",GardenVisualState.SoilArtwork(cared39,false,artNow),"wet");
Check("neighbor soil stays independent",GardenVisualState.SoilArtwork(wateredPlan.Beds[1],false,artNow),"normal");
Check("soil stays wet before twelve hours",GardenVisualState.SoilArtwork(cared39,false,artNow.AddHours(11.99)),"wet");
Check("soil dries at twelve hours",GardenVisualState.SoilArtwork(cared39,false,artNow.AddHours(12)),"normal");
Check("mature estimate suppresses tend artwork after buffer",GardenVisualState.NeedsWater(cared39,false,artNow.AddHours(12)).ToString(),"False");
Check("ready observation keeps wet soil",GardenVisualState.SoilArtwork(cared39 with {Ready=true},false,artNow.AddMinutes(1)),"wet");
Check("estimated maturity uses mature artwork after buffer",GardenVisualState.CropArtwork(staleMature with {Ready=false},false,artNow),"plantMature");
Check("confirmed maturity uses mature artwork",GardenVisualState.CropArtwork(staleMature,false,artNow),"plantMature");
Check("planting alone is not wet soil",GardenVisualState.SoilArtwork(cared39 with {Planted=artNow,Watered=artNow},false,artNow),"normal");

var fcFloater=groupedCharacter with {FcMember=true};
var ownedByGrouped=sharedPrivate with {OwnerName=fcFloater.Name,World=fcFloater.World};
Check("private owner with FC stays Regular",SharedCharacterGrouping.Group(fcFloater with {Houses=[ownedByGrouped]}),"Regulars");
Check("private tenant stays Floater",SharedCharacterGrouping.Group(fcFloater with {Houses=[ownedByGrouped with {OwnerName="Another Owner"}]}),"Floaters");
Check("FC master with no private house stays Regular",SharedCharacterGrouping.Group(fcFloater with {Houses=[ownedByGrouped with {Type="Free Company house"}]}),"Regulars");
Check("FC master without recorded estate stays Regular",SharedCharacterGrouping.Group(fcFloater with {FcMaster=true}),"Regulars");
Check("other world owner cannot exempt Floater",SharedCharacterGrouping.Group(fcFloater with {Houses=[ownedByGrouped with {World="Siren"}]}),"Floaters");
Check("FC membership groups before pending progress",SharedCharacterGrouping.Group(fcFloater with {NeedsBoost=null}),"Floaters");
Check("tend bar blue attention",GardenOverview.Attention([carePlan with {Beds=[staleMature with {Ready=false,HarvestAt=null}]}],artNow),"tend");
Check("harvest bar green attention",GardenOverview.Attention([carePlan with {Beds=[staleMature]}],artNow),"harvest");
Check("mixed bar does not hide tending",GardenOverview.Attention([carePlan with {Beds=[staleMature,staleMature with {Ready=false,HarvestAt=null}]}],artNow),"tend");
Check("buffered mature gets harvest color",GardenOverview.Attention([carePlan with {Beds=[staleMature with {Ready=false,Watered=artNow.AddHours(-1)}]}],artNow),"harvest");
var fashionNow=DateTimeOffset.Parse("2026-10-03T20:00:00Z");
var fashionActor=new Actor("123","Fashion Character",410,57,"Rafflesia","Siren");
var fashionEvent=new SyncEvent("fashion39","fashion.observed",fashionNow.AddMinutes(-1),fashionActor,null,Fashion:new(80,3,0,FashionCompletion.Cycle(fashionNow).ToString("O")));
Check("fashion check current character",FashionCompletion.IsComplete(fashionActor,[fashionEvent],[],fashionNow).ToString(),"True");
Check("fashion check other character excluded",FashionCompletion.IsComplete(fashionActor with {ContentId="456"},[fashionEvent],[],fashionNow).ToString(),"False");
Check("fashion check below80 excluded",FashionCompletion.IsComplete(fashionActor,[fashionEvent with {Fashion=fashionEvent.Fashion! with {Score=79}}],[],fashionNow).ToString(),"False");
Check("fashion check clears weekly",FashionCompletion.IsComplete(fashionActor,[fashionEvent],[],fashionNow.AddDays(7)).ToString(),"False");
Check("fashion check logged out hidden",FashionCompletion.IsComplete(null,[fashionEvent],[],fashionNow).ToString(),"False");
var sharedFashion=new SharedPerson("p","Person",[groupedCharacter with {Name=fashionActor.Name,World="Rafflesia",FashionCompletedAt=fashionNow.AddMinutes(-5)}]);
Check("fashion check shared completion after restart",FashionCompletion.IsComplete(fashionActor,[],[sharedFashion],fashionNow).ToString(),"True");
Check("fashion check home world matches while visiting",FashionCompletion.IsComplete(fashionActor with {CurrentWorldName="Other"},[],[sharedFashion],fashionNow).ToString(),"True");
Check("fashion check does not match same name other world",FashionCompletion.IsComplete(fashionActor with {HomeWorldName="Siren"},[],[sharedFashion],fashionNow).ToString(),"False");
Check("fashion check newer game evidence wins",FashionCompletion.IsComplete(fashionActor,[fashionEvent with {Fashion=fashionEvent.Fashion! with {Score=0}}],[sharedFashion],fashionNow).ToString(),"False");
Check("fashion cycle reset boundary",FashionCompletion.Cycle(DateTimeOffset.Parse("2026-10-06T08:00:00Z")).ToString("O"),"2026-10-06T08:00:00.0000000+00:00");

// Combined release: crop aliases, immediate plan edits, mixed status and current-character shortcuts.
var updateNow=DateTimeOffset.UtcNow;
var updateActor=new Actor("123","Test Gardener",21,21,"Rafflesia","Rafflesia");
var updateAddress=new Address("0000000000000001",21,339,15,9,0,false,false,"Rafflesia","Shirogane");
var updateBed=new SharedGardenBed(1,"Royal Kukuru","Potting Soil","confirmed","Royal Kukuru","Potting Soil",updateNow.AddHours(-1),updateNow.AddMinutes(-30),6,false,updateNow.AddHours(11.5),updateNow.AddDays(6).AddHours(-1),PlantEvent:"old");
var updatePlan=new SharedGardenPlan("test-house","Garden Estate","Rafflesia","Shirogane",15,9,1,"Thavnairian Onion",updateNow.AddHours(-2),Enumerable.Range(1,8).Select(n=>updateBed with {Bed=n}).ToArray(),PhysicalPatch:1);
var aliasEvent=new SyncEvent(Guid.NewGuid().ToString("N"),"garden.status",updateNow,updateActor,updateAddress,1,1,Crop:new("Royal Kukuru Bean",false,"garden-menu-and-system-message","growing"));
var aliasPlan=GardenLive.Apply(updatePlan,[aliasEvent],GardenCropIdentity.Canonical);
Check("alias keeps planted",aliasPlan.Beds[0].Planted?.ToString("O"),updateBed.Planted?.ToString("O"));
Check("alias keeps watered",aliasPlan.Beds[0].Watered?.ToString("O"),updateBed.Watered?.ToString("O"));
Check("alias keeps confirmation",aliasPlan.Beds[0].Status,"confirmed");
var favourite40=new GardenFavourite("curiel-royal","person","Owner","Curiel + Royal","Thavnairian Onion","Curiel Root","Royal Kukuru",["Thavnairian Onion"]);
var definition40=GardenPlanEditing.Build(favourite40,updatePlan);
Check("favourite creates clockwise bed1",definition40.Steps[0].Crop,"Curiel Root");
Check("favourite starter replanted ninth",definition40.Steps[0].ReplantOrder.ToString(),"9");
var swap40=GardenPlanEditing.Swap(definition40)!;
Check("swap changes bed1",swap40.Steps[0].Crop,"Royal Kukuru");
Check("swap changes bed2",swap40.Steps[1].Crop,"Curiel Root");
Check("swap twice restores bed1",GardenPlanEditing.Swap(swap40)!.Steps[0].Crop,"Curiel Root");
var edit40=new SyncEvent(Guid.NewGuid().ToString("N"),"garden.plan",updateNow,updateActor,updateAddress,PlanEdit:new(updatePlan.HouseId,1,updatePlan.At,swap40));
Check("valid manual plan edit can sync",SyncValidation.CanSend(edit40,updateNow).ToString(),"True");
Check("plan edit waits for protocol12",SyncValidation.SupportedByWebsite("garden.plan",11).ToString(),"False");
Check("plan edit supported protocol12",SyncValidation.SupportedByWebsite("garden.plan",12).ToString(),"True");
var edited40=GardenPlanEditing.Apply(updatePlan,[edit40]);
Check("plan edit does not change actual",edited40.Beds[0].ActualCrop,updateBed.ActualCrop);
Check("plan edit does not change care",edited40.Beds[0].Watered?.ToString("O"),updateBed.Watered?.ToString("O"));
var reset40=edit40 with {Id=Guid.NewGuid().ToString("N"),At=updateNow.AddSeconds(1),PlanEdit=edit40.PlanEdit! with {BaseAt=updateNow,Plan=null}};
var resetResult40=GardenPlanEditing.Apply(updatePlan,[edit40,reset40]);
Check("reset only clears guidance",resetResult40.Beds[0].Crop,"");
Check("reset keeps actual crop",resetResult40.Beds[0].ActualCrop,updateBed.ActualCrop);
Check("reset keeps care clock",resetResult40.Beds[0].Watered?.ToString("O"),updateBed.Watered?.ToString("O"));
Check("stale edit ignored",GardenPlanEditing.Apply(edited40,[edit40 with {PlanEdit=edit40.PlanEdit! with {Plan=definition40}}]).At.ToString("O"),edited40.At.ToString("O"));
var mixed40=updatePlan with {Beds=[updateBed with {Ready=true},updateBed with {Bed=2,Watered=updateNow.AddHours(-13),Planted=updateNow.AddDays(-1)}]};
var mixedIcons40=GardenOverview.Indicators([mixed40],updateNow);
Check("mixed ready and tending icons together",(mixedIcons40.Contains("ready")&&mixedIcons40.Contains("tend")).ToString(),"True");
Check("cared batch green check",GardenOverview.Indicators([updatePlan],updateNow).Contains("matched").ToString(),"True");
var own40=new SharedHouse("home","0000000000000001","Private house","Estate","Rafflesia","Shirogane",15,9,"Small",updateActor.Name,"","",updateNow.AddDays(-1),false);
var fc40=own40 with {Id="fc-home",Type="Free Company house",OwnerName="Other Master",FcId="fc",FcName="Test FC",LastEntry=updateNow.AddDays(-8)};
var char40=new SharedCharacter("char",updateActor.Name,"Rafflesia","Dynamis","NA","Main",[own40,fc40],FcMember:true,FcId:"fc");
SharedPerson[] people40=[new("person","Owner",[char40])];
Check("current character gets two shortcuts",HouseShortcutSelection.For(updateActor,people40).Length.ToString(),"2");
Check("different logged character gets no shortcuts",HouseShortcutSelection.For(updateActor with {Name="Other Character"},people40).Length.ToString(),"0");
Check("no character no shortcuts",HouseShortcutSelection.For(null,people40).Length.ToString(),"0");
Check("private tenant never gains private button",HouseShortcutSelection.For(updateActor,[new("person","Owner",[char40 with {Houses=[own40 with {OwnerName="Other"}]}])]).Length.ToString(),"0");
Check("house checked before seven day boundary",HouseShortcutSelection.Checked(own40 with {LastEntry=updateNow.AddDays(-7).AddMilliseconds(1)},updateNow).ToString(),"True");
Check("house check disappears at seven days",HouseShortcutSelection.Checked(own40 with {LastEntry=updateNow.AddDays(-7)},updateNow).ToString(),"False");
Check("FC and private check independent",HouseShortcutSelection.Checked(fc40,updateNow).ToString(),"False");
var fashionHover59=DateTimeOffset.Parse("2026-10-04T12:00:00Z");
Check("current week score shown in hover",FashionCompletion.Tooltip(updateActor,[new(Guid.NewGuid().ToString("N"),"fashion.observed",fashionHover59,updateActor,null,Fashion:new(93,3,1,FashionCompletion.Cycle(fashionHover59).ToString("O")))],[],fashionHover59).Contains("93/100").ToString(),"True");

// Supply counts are character inventory, never FC totals or submarine capacity.
var supplyNow=DateTimeOffset.Parse("2026-10-03T22:00:00Z");
var liveSupply=new SharedSubmarineSupplies("ar-c",supplyNow,new("987",0,2,37,140));
var cachedSupply=new SharedCachedVoyage("ar-c","Member","Rafflesia","Empire",supplyNow.AddMinutes(2),arCache with {InventorySpace=90});
Check("AR imports free inventory space independently of sub slots",AutoRetainerCache.Copy(new AutoRetainerCharacter{FCID=987,NumSubSlots=4,InventorySpace=67},_=>"").InventorySpace.ToString(),"67");
Check("AR unknown bag space stays unknown",arCache.InventorySpace is null?"unknown":"known","unknown");
Check("AR impossible bag space rejected",AutoRetainerCache.Valid(arCache with{InventorySpace=141},supplyNow).ToString(),"False");
Check("valid zero tanks and bounded slots",SubmarineSupplyStatus.Valid(liveSupply.Data).ToString(),"True");
Check("occupied inventory over capacity rejected",SubmarineSupplyStatus.Valid(liveSupply.Data with{InventorySpace=141}).ToString(),"False");
Check("negative supplies rejected",SubmarineSupplyStatus.Valid(liveSupply.Data with{RepairKits=-1}).ToString(),"False");
Check("actual supplies win over newly imported stale cache",SubmarineSupplyStatus.Select("987",liveSupply,cachedSupply)?.Ceruleum.ToString(),"0");
Check("direct supplies preserve real observation time",SubmarineSupplyStatus.Select("987",liveSupply,cachedSupply)?.At.ToString("O"),supplyNow.ToString("O"));
Check("cache fallback has no claimed observation",SubmarineSupplyStatus.Select("987",null,cachedSupply)?.Observed.ToString(),"False");
Check("wrong FC supply excluded",SubmarineSupplyStatus.Select("999",liveSupply,cachedSupply) is null?"excluded":"included","excluded");
Check("supply cache is visibly undated",SubmarineSupplyStatus.Freshness(SubmarineSupplyStatus.Select("987",null,cachedSupply)!,supplyNow).Contains("observation time unknown").ToString(),"True");
Check("supply direct stale reading explained",SubmarineSupplyStatus.Freshness(SubmarineSupplyStatus.Select("987",liveSupply,cachedSupply)!,supplyNow.AddDays(2)).Contains("older reading").ToString(),"True");
var supplyEvent=new SyncEvent(Guid.NewGuid().ToString("N"),"submarines.supplies",supplyNow,fashionActor,null,Supplies:liveSupply.Data);
Check("supply event valid without estate",SyncValidation.CanSend(supplyEvent,supplyNow).ToString(),"True");
Check("supply event waits for protocol13",SyncValidation.SupportedByWebsite("submarines.supplies",12).ToString(),"False");
Check("supply protocol13 accepted",SyncValidation.SupportedByWebsite("submarines.supplies",13).ToString(),"True");
Check("supply event isolated from estate events",SyncValidation.CanSend(supplyEvent with{Address=address},supplyNow).ToString(),"False");
var fashionStart=DateTimeOffset.Parse("2026-10-02T08:00:00Z");var fashionEnd=DateTimeOffset.Parse("2026-10-06T08:00:00Z");
Check("fashion starts exactly Friday08UTC",FashionCompletion.Window(fashionNow).Start.ToString("O"),fashionStart.ToString("O"));
Check("fashion ends exactly Tuesday08UTC",FashionCompletion.Window(fashionNow).End.ToString("O"),fashionEnd.ToString("O"));
Check("fashion closed just before judging",FashionCompletion.IsOpen(fashionStart.AddTicks(-1)).ToString(),"False");
Check("fashion open at judging start",FashionCompletion.IsOpen(fashionStart).ToString(),"True");
Check("fashion completion remains to final event instant",FashionCompletion.IsComplete(fashionActor,[fashionEvent],[],fashionEnd.AddTicks(-1)).ToString(),"True");
Check("fashion check and border clear exactly at event end",FashionCompletion.IsComplete(fashionActor,[fashionEvent],[sharedFashion],fashionEnd).ToString(),"False");
Check("fashion remains unchecked between events",FashionCompletion.IsComplete(fashionActor,[fashionEvent],[sharedFashion],fashionEnd.AddDays(1)).ToString(),"False");
Check("fashion tooltip includes exact event end",FashionCompletion.Tooltip(fashionActor,[fashionEvent],[],fashionNow).Contains("Event ends:").ToString(),"True");
Check("closed fashion tooltip explains closure",FashionCompletion.Tooltip(fashionActor,[fashionEvent],[],fashionEnd).Contains("judging is closed").ToString(),"True");

var sharedZero=sharedFashion with{Characters=[sharedFashion.Characters[0] with{FashionCompletedAt=null,FashionScore=0,FashionCycle=FashionCompletion.Cycle(fashionNow),FashionObservedAt=fashionNow}]};
Check("newer shared incomplete score clears older local check",FashionCompletion.IsComplete(fashionActor,[fashionEvent],[sharedZero],fashionNow).ToString(),"False");

// One login summary for all paired Persons, with no mature-crop noise.
var loginCare=careBed with {Watered=careNow.AddHours(-13),NextTend=careNow.AddHours(-1),WiltHours=48,DeathAt=careNow.AddHours(59),HarvestAt=careNow.AddDays(2)};
Check("login ordinary care is tending",GardenLoginSummary.Kind(loginCare,careNow),"tend");
Check("login mature crops never notify",GardenLoginSummary.Kind(loginCare with {Ready=true,DeathAt=careNow.AddHours(-1)},careNow),null);
Check("login kept mature crops never notify",GardenLoginSummary.Kind(loginCare with {Ready=true,KeepMature=true},careNow),null);
Check("login empty beds never notify",GardenLoginSummary.Kind(loginCare with {Empty=true},careNow),null);
Check("login freshly tended beds quiet",GardenLoginSummary.Kind(loginCare with {Watered=careNow,DeathAt=careNow.AddHours(72)},careNow),null);
Check("login near death needs check",GardenLoginSummary.Kind(loginCare with {DeathAt=careNow.AddHours(2)},careNow),"check");
Check("login estimated death needs check",GardenLoginSummary.Kind(loginCare with {DeathAt=careNow.AddHours(-1)},careNow),"check");
Check("login confirmed wilt needs check",GardenLoginSummary.Kind(loginCare with {WiltedAt=careNow.AddMinutes(-1)},careNow),"check");
Check("login confirmed dead needs check",GardenLoginSummary.Kind(loginCare with {DeadConfirmedAt=careNow.AddMinutes(-1)},careNow),"check");
Check("login stale death estimate corrected by healthy observation",GardenLoginSummary.Kind(loginCare with {DeathAt=careNow.AddHours(-1),GrowingObservedAt=careNow},careNow),"tend");
Check("login unknown time does not invent tending",GardenLoginSummary.Kind(loginCare with {Watered=null,NextTend=null,DeathAt=null},careNow),null);
var loginMessages=GardenLoginSummary.Messages([new("g","Equinox Empire","tend"),new("g","Equinox Empire","tend"),new("s","Sir Haven","tend"),new("g","Equinox Empire","check")]);
Check("login at most two messages for mixed persons",loginMessages.Length.ToString(),"2");
Check("login all accounts deduplicated by Person",loginMessages[0].Text,"Equinox Empire and Sir Haven need to tend their Gardens.");
Check("login tending light blue",loginMessages[0].Color.ToString(),"37");
Check("login same person can also need risk attention",loginMessages[1].Text,"Equinox Empire needs to check their Gardens.");
Check("login risk orange",loginMessages[1].Color.ToString(),"32");
Check("login mature-only categories omitted",GardenLoginSummary.Messages([new("g","Equinox Empire","harvest")]).Length.ToString(),"0");
var loginGarden=new SharedGardenCare(overviewHouse.Id,overviewHouse.GameHouseId,"Garden",overviewHouse.World,overviewHouse.District,1,1,1,[overviewTenant.Id,overviewOwner.Id],[loginCare]);
Check("login reminder names owner Person not visiting Person",GardenLoginSummary.Person(overviewPeople,loginGarden)?.Id,"owner-profile");
Check("login FC master Person preferred to other Person member",GardenLoginSummary.Person([new("a","Member",[overviewMember]),new("z","Master",[overviewMaster])],loginGarden)?.Id,"z");
Check("login no current character filter on paired alt",GardenLoginSummary.Person([new("g","Goddess",[overviewOwner with {Account="Alt"}])],loginGarden)?.Name,"Goddess");
var singleLogin=new GardenNoticeSession();singleLogin.ObserveCharacter(123);
Check("quiet login consumes summary",singleLogin.TrySummary().ToString(),"True");
Check("later urgency cannot repeat login summary",singleLogin.TrySummary().ToString(),"False");
singleLogin.ObserveCharacter(0);singleLogin.ObserveCharacter(123);
Check("zoning cannot repeat login summary",singleLogin.TrySummary().ToString(),"False");
singleLogin.Login();singleLogin.ObserveCharacter(123);
Check("relogin gets one new summary",singleLogin.TrySummary().ToString(),"True");
singleLogin.ObserveCharacter(456);
Check("switch character gets one new summary",singleLogin.TrySummary().ToString(),"True");

var registrationRoster=new SharedRoster(1,time,[new("her","Goddess",[new("c1","Known","Rafflesia","Dynamis","North America","Main",[],AccountId:"main",GameAccountKey:new string('a',64),ContentId:"100")],[new("main","Main"),new("alt","Alt")]),new("him","Sir Haven",[new("c2","His","Sophia","Materia","Oceania","Main",[],AccountId:"his",GameAccountKey:new string('b',64))])]);
Check("registration identifies account across character switch",CharacterRegistrationPolicy.Destination(registrationRoster,new string('a',64))?.ToString(),("her","main").ToString());
Check("registration identifies other Person",CharacterRegistrationPolicy.Destination(registrationRoster,new string('b',64))?.ToString(),("him","his").ToString());
Check("new character alongside known service account",CharacterRegistrationPolicy.Destination(registrationRoster,"",newId:101,visibleCharacters:[100,101])?.ToString(),("her","main").ToString());
Check("another character list is insufficient",CharacterRegistrationPolicy.Destination(registrationRoster,"",newId:101,visibleCharacters:[100])?.ToString(),null);
Check("list contradicting account fingerprint needs picker",CharacterRegistrationPolicy.Destination(registrationRoster,new string('b',64),newId:101,visibleCharacters:[100,101])?.ToString(),null);
Check("same client remembered slot registers after logout",CharacterRegistrationPolicy.Destination(registrationRoster,"",slotWitnesses:new HashSet<string>{"c1"})?.ToString(),("her","main").ToString());
Check("switched slot resolves its own account",CharacterRegistrationPolicy.Destination(registrationRoster,"",slotWitnesses:new HashSet<string>{"c2"})?.ToString(),("him","his").ToString());
Check("conflicting slot history keeps picker",CharacterRegistrationPolicy.Destination(registrationRoster,"",slotWitnesses:new HashSet<string>{"c1","c2"})?.ToString(),null);
Check("registration missing identity asks in game",CharacterRegistrationPolicy.Destination(registrationRoster,"")?.ToString(),null);
Check("registration ambiguous account never guessed",CharacterRegistrationPolicy.Destination(registrationRoster with {People=[..registrationRoster.People,new("third","Third",[new("c3","Third","Rafflesia","Dynamis","North America","Other",[],AccountId:"other",GameAccountKey:new string('a',64))])]},new string('a',64))?.ToString(),null);
Check("registration stable content identity survives rename",CharacterRegistrationPolicy.Find(registrationRoster,new("100","Renamed",410,410,"Rafflesia"))?.Id,"c1");
Check("registration same name different home world is new",CharacterRegistrationPolicy.Find(registrationRoster,new("101","Known",410,410,"Sophia"))?.Id,null);
Check("registration valid empty-account destination",CharacterRegistrationPolicy.Valid(new("her","alt")).ToString(),"True");
Check("registration rejects control names",CharacterRegistrationPolicy.Valid(new("her","alt",PersonName:"bad\nname")).ToString(),"False");
Check("registration held for older website",SyncValidation.SupportedByWebsite("character.registered",13).ToString(),"False");
Check("registration sends with new website",SyncValidation.SupportedByWebsite("character.registered",14).ToString(),"True");

QuickLootTests.Run(Check);

// Batch following reads only confirmed identities and physical-patch assignments.
var selectedAddress50=realAddress with {WorldName="Rafflesia",DistrictName="Shirogane"};
var selectedTarget50=setupTarget with {Address=selectedAddress50};
var selectedMapping50=calibration with {World="Rafflesia",District="Shirogane"};
var selectionPlan50=livePlan with {HouseId="selected",World="Rafflesia",District="Shirogane",Ward=realAddress.Ward,Plot=realAddress.Plot,GameHouseId=realAddress.HouseId,Batch=2,PhysicalPatch=1};
Check("selected mapped bed opens assigned batch",GardenTargetMap.SelectedBatch(selectedTarget50,[selectedMapping50],[selectionPlan50])?.ToString(),("selected",2,1).ToString());
Check("unknown bed leaves current tab",GardenTargetMap.SelectedBatch(selectedTarget50,[],[selectionPlan50])?.ToString(),null);
Check("moved bed leaves current tab",GardenTargetMap.SelectedBatch(selectedTarget50,[selectedMapping50 with {X=calibration.X+1}],[selectionPlan50])?.ToString(),null);
Check("wrong estate leaves current tab",GardenTargetMap.SelectedBatch(selectedTarget50 with {Address=selectedAddress50 with {HouseId="other"}},[selectedMapping50],[selectionPlan50])?.ToString(),null);
Check("ambiguous patch assignment leaves current tab",GardenTargetMap.SelectedBatch(selectedTarget50,[selectedMapping50],[selectionPlan50,selectionPlan50 with {Batch=3}])?.ToString(),null);
Check("ordinary game target leaves current tab",GardenTargetMap.SelectedBatch(selectedTarget50 with {TargetDetails=selectedTarget50.TargetDetails! with {DataId=1}},[selectedMapping50],[selectionPlan50])?.ToString(),null);
Check("mapping tie keeps original identity",GardenTargetMap.CreateResolver([calibration,calibration with {Bed=2}])(mappedEmpty).Bed?.ToString(),"1");
var early50=GardenLive.Apply(wateredPlan,[new SyncEvent("early50","garden.tended",artNow.AddHours(3),liveActor,liveAddress,1,2)],x=>x);
Check("early tending restarts water time",early50.Beds[0].Watered.ToString(),artNow.AddHours(3).ToString());
Check("early tending restarts twelve hour suggestion",early50.Beds[0].NextTend.ToString(),artNow.AddHours(15).ToString());
Check("early tending remains wet at old deadline",GardenVisualState.SoilArtwork(early50.Beds[0],false,artNow.AddHours(12)),"wet");
Check("early tending dries at new deadline",GardenVisualState.SoilArtwork(early50.Beds[0],false,artNow.AddHours(15)),"normal");
Check("early tending preserves another bed",early50.Beds[1].Watered.ToString(),wateredPlan.Beds[1].Watered.ToString());
// Exercise a large mapping history, including newer moved calibrations, against the original lookup.
var mappingHistory50=Enumerable.Range(0,6000).Select(i=>calibration with {Argument=(uint)(i%64),At=time.AddSeconds(i/64),Bed=i%8+1}).ToArray();
var eventHistory50=Enumerable.Range(0,6000).Select(i=>mappedEmpty with {GardenTarget=mappedEmpty.GardenTarget! with {Argument=(uint)(i%64)},At=time.AddMinutes(2)}).ToArray();
var baseline50=System.Diagnostics.Stopwatch.StartNew();
var expected50=eventHistory50.Select(e=>mappingHistory50.Where(m=>m.Argument==e.GardenTarget!.Argument).OrderByDescending(m=>m.At).First().Bed).ToArray();
baseline50.Stop();
var indexed50=System.Diagnostics.Stopwatch.StartNew();
var resolve50=GardenTargetMap.CreateResolver(mappingHistory50);
var actual50=eventHistory50.Select(e=>resolve50(e).Bed!.Value).ToArray();indexed50.Stop();
Check("indexed 6000-event history preserves mapping results",actual50.SequenceEqual(expected50).ToString(),"True");
Console.WriteLine($"BENCH mapping lookup 6000 events/6000 mappings: original {baseline50.Elapsed.TotalMilliseconds:F2} ms; indexed {indexed50.Elapsed.TotalMilliseconds:F2} ms (CPU synthetic, not game FPS)");

var now=selectedTarget50.ObservedAt;
var follow51=new GardenSelectionFollow();
Check("follow waits for mapping",follow51.Update(selectedTarget50,[],[selectionPlan50],now)?.ToString(),null);
Check("follow throttles unresolved mapping",follow51.Update(selectedTarget50,[selectedMapping50],[selectionPlan50],now.AddMilliseconds(100))?.ToString(),null);
Check("follow retries unchanged target after mapping arrives",follow51.Update(selectedTarget50,[selectedMapping50],[selectionPlan50],now.AddMilliseconds(300))?.Batch.ToString(),"2");
Check("follow preserves manual tab after selection",follow51.Update(selectedTarget50,[selectedMapping50],[selectionPlan50],now.AddMilliseconds(600))?.ToString(),null);
follow51.Reset();
Check("reopening follows selected bed",follow51.Update(selectedTarget50,[selectedMapping50],[selectionPlan50],now.AddSeconds(1))?.Batch.ToString(),"2");

foreach(var order52 in new int[][]{[1,2,3],[1,3,2],[2,1,3],[2,3,1],[3,1,2],[3,2,1]}){
 var source52=Enumerable.Range(1,3).Select(i=>selectionPlan50 with {Batch=i,PhysicalPatch=i,Capacity=3}).ToArray();
 var event52=mappedEmpty with {Kind="garden.batch-order",At=time,BatchOrder=new("selected",order52,null)};
 var mapped52=GardenBatchOrdering.Apply(source52,[],[event52]);
 Check("batch order "+string.Join(',',order52),string.Join(',',mapped52.OrderBy(p=>p.Batch).Select(p=>p.PhysicalPatch)),string.Join(',',order52));
 Check("batch order retains beds "+string.Join(',',order52),mapped52.All(p=>ReferenceEquals(p.Beds,source52[p.PhysicalPatch-1].Beds)).ToString(),"True");
 Check("selected patch follows reordered tab "+string.Join(',',order52),GardenTargetMap.SelectedBatch(selectedTarget50,[selectedMapping50],mapped52)?.Batch.ToString(),(Array.IndexOf(order52,1)+1).ToString());
 Check("stale order ignored "+string.Join(',',order52),GardenBatchOrdering.Apply(source52,[new("selected",[1,2,3],time.AddMinutes(1))],[event52])[0].Batch.ToString(),"1");
 Check("duplicate order idempotent "+string.Join(',',order52),string.Join(',',GardenBatchOrdering.Apply(source52,[],[event52,event52]).Select(p=>p.Batch)),string.Join(',',mapped52.Select(p=>p.Batch)));
}
Check("batch swap two occupied labels",string.Join(',',GardenBatchOrdering.Swap([1,2,3],1,3)),"3,2,1");
Check("batch order rejects duplicates",GardenBatchOrdering.Valid(new("h",[1,1],null)).ToString(),"False");
Check("batch order rejects missing positions",GardenBatchOrdering.Valid(new("h",[2],null)).ToString(),"False");
Check("FC request placeholder rejected", CompanyProfileIdentity.Id(unchecked((long)0xE000000000000000UL)), "");
Check("FC 32 bit placeholder rejected", CompanyProfileIdentity.ValidId("3758096384").ToString(), "False");
Check("FC ulong overflow rejected", CompanyProfileIdentity.ValidId("18446744073709551616").ToString(), "False");
var identity53 = new FreeCompanyDetails("9235475460853372045", "Company", "TAG", 86, "Master");
Check("FC placeholder matched proxy", CompanyProfileIdentity.Resolve(unchecked((long)0xE000000000000000UL), "Company", 86, "Master", identity53), identity53.Id);
Check("FC placeholder wrong world", CompanyProfileIdentity.Resolve(unchecked((long)0xE000000000000000UL), "Company", 56, "Master", identity53), "");
Check("FC placeholder wrong master", CompanyProfileIdentity.Resolve(unchecked((long)0xE000000000000000UL), "Company", 86, "Other", identity53), "");
Check("FC placeholder no proxy", CompanyProfileIdentity.Resolve(unchecked((long)0xE000000000000000UL), "Company", 86, "Master", null), "");
Check("FC conflicting native IDs held", CompanyProfileIdentity.Resolve(unchecked((long)9281074407080476924UL), "Company", 86, "Master", identity53), "");

// Optional local features: absence, stop and visit boundaries are the risky transitions.
var follow54 = new FollowThemSession();
Check("FollowThem starts stopped",follow54.Phase.ToString(),"Stopped");
Check("FollowThem stopped never restarts on proximity",follow54.Observe(true,true,false,true,true).ToString(),"None");
follow54.Arm();
Check("FollowThem absent waits without movement",follow54.Observe(true,true,false,false,true).ToString(),"None");
Check("FollowThem absence is not following",follow54.Phase.ToString(),"Waiting");
Check("FollowThem nearby starts once",follow54.Observe(true,true,false,true,true).ToString(),"Start");
Check("FollowThem stable target does not repeat commands",follow54.Observe(true,true,false,true,true).ToString(),"None");
Check("FollowThem losing target cancels movement",follow54.Observe(true,true,false,false,true).ToString(),"Stop");
follow54.Stop();
Check("FollowThem explicit stop cancels waiting",follow54.Observe(true,true,false,true,true).ToString(),"None");
follow54.Arm();follow54.Observe(true,true,false,true,true);
Check("FollowThem loading clears movement request",follow54.Observe(true,true,true,false,true).ToString(),"None");
Check("FollowThem after loading reacquires",follow54.Observe(true,true,false,true,true).ToString(),"Start");
Check("FollowThem disabled stops active movement",follow54.Observe(false,true,false,true,true).ToString(),"Stop");
follow54.Arm();follow54.Observe(true,true,false,false,false);
Check("FollowThem resume-off absence disarms",follow54.Armed.ToString(),"False");
follow54.Arm();follow54.Observe(true,true,false,true,true);
Check("FollowThem logout cancels movement",follow54.Observe(true,false,false,true,true).ToString(),"Stop");
Check("FollowThem wrong world cannot match",FollowThemSession.Matches("Goddess Example",1,"Goddess Example",2).ToString(),"False");
Check("FollowThem unknown world cannot match",FollowThemSession.Matches("Goddess Example",0,"Goddess Example",0).ToString(),"False");
Check("FollowThem exact identity matches",FollowThemSession.Matches("Goddess Example",1,"Goddess Example",1).ToString(),"True");
Check("FollowThem party teleport positive",FollowThemSession.IsPartyTeleportPrompt("Accept Teleport to Limsa Lominsa?").ToString(),"True");
foreach(var prompt54 in new[]{"Teleport to the entrance?","Would you like to purchase this item?","Accept Raise?","Use the teleporter?","Accept Teleport to"})
    Check("FollowThem refuses unrelated or incomplete confirmation "+prompt54,FollowThemSession.IsPartyTeleportPrompt(prompt54).ToString(),"False");
var chest54=new CofferMemory();
var point54=new CofferPoint(1,20,new System.Numerics.Vector3(1,2,3),false,true);
chest54.Observe([point54]);
Check("Coffer first observation unopened",chest54.Points.Single().Opened.ToString(),"False");
chest54.Observe([]);
Check("Missing unopened coffer is not fabricated as green",chest54.Points.Count.ToString(),"0");
chest54.Observe([point54 with {Opened=true}]);chest54.Observe([]);
Check("Opened coffer retained after disappearance",chest54.Points.Single().Opened.ToString(),"True");
Check("Retained coffer no longer present",chest54.Points.Single().Present.ToString(),"False");
chest54.Observe([point54]);
Check("Confirmed opening survives transient stale state",chest54.Points.Single().Opened.ToString(),"True");
chest54.Observe([point54 with {Position=new(20,2,3)}]);
Check("Reused object ID elsewhere is not green",chest54.Points.Single().Opened.ToString(),"False");
chest54.Observe([point54 with {Opened=true}]);chest54.Observe([point54 with {BaseId=21}]);
Check("Reused object ID different coffer is not green",chest54.Points.Single().Opened.ToString(),"False");
chest54.Clear();
Check("Coffer visit reset removes history",chest54.Points.Count.ToString(),"0");
chest54.Observe(Enumerable.Range(1,130).Select(i=>new CofferPoint((ulong)i,20,new(i,0,0),true,true)));
Check("Coffer visit history is bounded",chest54.Points.Count.ToString(),"100");
chest54.Clear();
Check("New coffer triggers marker refresh",chest54.Observe([point54]).ToString(),"True");
Check("Unchanged coffer does not refresh markers",chest54.Observe([point54]).ToString(),"False");
Check("Opening coffer triggers marker refresh",chest54.Observe([point54 with {Opened=true}]).ToString(),"True");
Check("Unchanged open coffer does not refresh markers",chest54.Observe([point54 with {Opened=true}]).ToString(),"False");
var relayTime54=DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
var signal54=new FollowPortalSignal(new string('a',32),"Goddess Example",1,2,"123",10,50,2000001,2,1,2,3,relayTime54,"Use the teleporter?",relayTime54+15000);
bool CanRelay54(FollowPortalSignal s,long? armed=null,string seen="123",double age=1,System.Numerics.Vector3? at=null)=>FollowPortalPolicy.CanUse(s,relayTime54,armed??relayTime54-1000,"Goddess Example",1,2,10,50,seen,age,at??new(1,2,3));
Check("Portal relay accepts fresh nearby same-instance instruction",CanRelay54(signal54).ToString(),"True");
foreach(var bad54 in new[]{signal54 with {HomeWorld=3},signal54 with {CurrentWorld=3},signal54 with {Territory=11},signal54 with {MapId=51},signal54 with {Name="Other Example"},signal54 with {HandlerType=4},signal54 with {ExpiresAt=relayTime54},signal54 with {SentAt=relayTime54-16000},signal54 with {SentAt=relayTime54+6000},signal54 with {X=float.NaN},signal54 with {Confirmation="Purchase this for 100 gil?"}})
 Check("Portal relay rejects wrong identity/location/type/time/prompt "+bad54.Id+bad54.GetHashCode(),CanRelay54(bad54).ToString(),"False");
Check("Portal relay never replays before new Start",CanRelay54(signal54,relayTime54+1).ToString(),"False");
Check("Portal relay requires matching nearby game entity",CanRelay54(signal54,seen:"456").ToString(),"False");
Check("Portal relay requires recent nearby observation",CanRelay54(signal54,age:121).ToString(),"False");
Check("Portal relay cannot click a distant portal",CanRelay54(signal54,at:new(10,2,3)).ToString(),"False");
Check("Portal relay boundary within three yalms",CanRelay54(signal54,at:new(4,2,3)).ToString(),"True");
Check("Portal relay will not autoaccept a paid travel prompt",FollowPortalPolicy.IsConfirmationSupported("Travel to Limsa Lominsa for 100 gil?").ToString(),"False");
var ready55=new FollowReadyGate();
var t55=DateTimeOffset.Parse("2026-10-06T05:25:00Z");
Check("Follow duty loading holds commands",ready55.Observe(t55,false).ToString(),"False");
Check("Follow first playable frame still waits",ready55.Observe(t55.AddSeconds(1),true).ToString(),"False");
Check("Follow stable 749ms still waits",ready55.Observe(t55.AddMilliseconds(1749),true).ToString(),"False");
Check("Follow stable 750ms permits command",ready55.Observe(t55.AddMilliseconds(1750),true).ToString(),"True");
Check("Follow occupied event resets readiness",ready55.Observe(t55.AddSeconds(2),false).ToString(),"False");
Check("Follow occupied clear needs fresh stable interval",ready55.Observe(t55.AddSeconds(3),true).ToString(),"False");
ready55.Reset();
Check("Follow new start resets readiness",ready55.Observe(t55.AddSeconds(4),true).ToString(),"False");
var notices55=new FollowNoticeGate();
Check("Follow initial status emits",notices55.Changed("WAITING").ToString(),"True");
for(var i55=0;i55<100;i55++)if(notices55.Changed("WAITING"))throw new Exception("Follow idle chat spam");
Check("Follow changed status emits",notices55.Changed("FOLLOWING").ToString(),"True");
Check("Follow waiting again emits",notices55.Changed("WAITING").ToString(),"True");
Check("Follow chat setting defaults on",new FollowThemSettings().ChatMessages.ToString(),"True");
Check("Follow rejected command detected",FollowCommandFeedback.IsRejection("The command “/follow <t>” is unavailable at this time.","/follow <t>").ToString(),"True");
Check("Follow rejected stop detected",FollowCommandFeedback.IsRejection("The command “/automove off” is unavailable at this time.","/automove off").ToString(),"True");
Check("Follow unrelated chat ignored",FollowCommandFeedback.IsRejection("Event canceled.","/follow <t>").ToString(),"False");
Check("Follow other command ignored",FollowCommandFeedback.IsRejection("The command /dance is unavailable", "/follow <t>").ToString(),"False");
Check("Coffer map accepts exact current floor",CofferMapProjection.SameMap(10,20,10,20).ToString(),"True");
Check("Coffer map hides other floor",CofferMapProjection.SameMap(10,20,10,21).ToString(),"False");
Check("Coffer map hides other territory",CofferMapProjection.SameMap(10,20,11,20).ToString(),"False");
Check("Coffer map hides missing map",CofferMapProjection.SameMap(10,0,10,0).ToString(),"False");
Check("Coffer map world origin is texture center",CofferMapProjection.TexturePosition(new(0,0,0),0,0,1).ToString(),new System.Numerics.Vector2(.5f,.5f).ToString());
Check("Coffer map offset and size factor applied",CofferMapProjection.TexturePosition(new(100,8,-200),-100,200,2).ToString(),new System.Numerics.Vector2(.5f,.5f).ToString());
Check("Coffer map east edge correct",CofferMapProjection.TexturePosition(new(512,0,0),0,0,2).X.ToString(),"1");
Check("Auto-open nearby eligible chest",CofferAutoOpenPolicy.Eligible(true,true,true,true,true,false,2.5f).ToString(),"True");
Check("Auto-open disabled never acts",CofferAutoOpenPolicy.Eligible(false,true,true,true,true,false,1).ToString(),"False");
Check("Auto-open busy never acts",CofferAutoOpenPolicy.Eligible(true,false,true,true,true,false,1).ToString(),"False");
Check("Auto-open ignores non-treasure portals",CofferAutoOpenPolicy.Eligible(true,true,false,true,true,false,1).ToString(),"False");
Check("Auto-open ignores untargetable chest",CofferAutoOpenPolicy.Eligible(true,true,true,false,true,false,1).ToString(),"False");
Check("Auto-open ignores missing chest",CofferAutoOpenPolicy.Eligible(true,true,true,true,false,false,1).ToString(),"False");
Check("Auto-open ignores opened chest",CofferAutoOpenPolicy.Eligible(true,true,true,true,true,true,1).ToString(),"False");
Check("Auto-open respects range",CofferAutoOpenPolicy.Eligible(true,true,true,true,true,false,2.51f).ToString(),"False");
Check("Auto-open rejects invalid distance",CofferAutoOpenPolicy.Eligible(true,true,true,true,true,false,float.NaN).ToString(),"False");
var auto57=new CofferAutoOpenPolicy();var at57=DateTimeOffset.Parse("2026-10-06T06:00:00Z");
var chest57=new CofferPoint(51,100,new(1,0,1),false,true);
Check("Auto-open first attempt reserved",auto57.Reserve(chest57,at57).ToString(),"True");
Check("Auto-open same frame duplicate prevented",auto57.Reserve(chest57,at57).ToString(),"False");
Check("Auto-open global cooldown across different chests",auto57.Reserve(chest57 with {Id=52},at57.AddMilliseconds(200)).ToString(),"False");
Check("Auto-open per-chest cooldown",auto57.Reserve(chest57,at57.AddSeconds(2)).ToString(),"False");
Check("Auto-open second attempt after cooldown",auto57.Reserve(chest57,at57.AddSeconds(3)).ToString(),"True");
Check("Auto-open refuses third attempt",auto57.Reserve(chest57,at57.AddSeconds(30)).ToString(),"False");
Check("Auto-open can continue to another chest",auto57.Reserve(chest57 with {Id=52},at57.AddSeconds(31)).ToString(),"True");
Check("Auto-open never reserves already opened",auto57.Reserve(chest57 with {Id=53,Opened=true},at57.AddSeconds(40)).ToString(),"False");
Check("Auto-open never reserves retained absent chest",auto57.Reserve(chest57 with {Id=53,Present=false},at57.AddSeconds(40)).ToString(),"False");
var quick117=new CofferAutoOpenPolicy();
Check("117 first nearby coffer gets one click",quick117.Reserve(chest57,at57).ToString(),"True");
Check("117 next coffer need not wait two seconds",quick117.Reserve(chest57 with {Id=52},at57.AddMilliseconds(250)).ToString(),"True");
Check("117 opened confirmation stops all later clicks",quick117.CanAttempt(chest57 with {Opened=true},at57.AddSeconds(10)).ToString(),"False");
Check("117 failed click is not spammed while waiting",quick117.CanAttempt(chest57,at57.AddMilliseconds(500)).ToString(),"False");
Check("117 missing coffer is not clicked",quick117.CanAttempt(chest57 with {Present=false},at57.AddSeconds(10)).ToString(),"False");
auto57.Clear();
Check("Auto-open new visit resets attempts",auto57.Reserve(chest57,at57.AddMinutes(1)).ToString(),"True");
Check("Garden group ready plus unsynced stays green",GardenOverview.CombineAttention(["harvest","none"]),"harvest");
Check("Garden group cared plus unsynced stays green",GardenOverview.CombineAttention(["cared","none"]),"cared");
Check("Garden group tending wins over ready",GardenOverview.CombineAttention(["harvest","tend","none"]),"tend");
Check("Garden group risk remains orange",GardenOverview.CombineAttention(["risk","cared"]),"risk");
Check("Garden group unknown only remains neutral",GardenOverview.CombineAttention(["none"]),"none");
Check("Garden group empty has no false tending",GardenOverview.CombineAttention([]),"none");

var supply59=new SubmarineSupplyView(100,30,50,140,DateTimeOffset.UtcNow,true);
var now59=DateTimeOffset.UtcNow.ToUnixTimeSeconds();
foreach (bool? voyage in new bool?[]{true,false,null})
foreach (bool? register in new bool?[]{true,false,null})
{
    var rights=SubmarineOperatorRights.Resolve(true,voyage,register);
    Check($"744 floater voyages {voyage}/{register}",rights.Voyages.ToString(),(voyage==true).ToString());
    Check($"744 floater registration {voyage}/{register}",rights.Registration.ToString(),(voyage==true && register==true).ToString());
}
Check("59 fleet sailing green",SubmarineAttention.Evaluate([now59+100],[false],supply59,1,now59).Level.ToString(),"1");
Check("59 idle yellow",SubmarineAttention.Evaluate([0],[false],supply59,1,now59).Level.ToString(),"2");
Check("124 returned calm green",SubmarineAttention.Evaluate([now59],[false],supply59,1,now59).Level.ToString(),"1");
Check("59 repairs orange",SubmarineAttention.Evaluate([0],[true],supply59,1,now59).Level.ToString(),"3");
Check("59 fuel orange",SubmarineAttention.Evaluate([0],[false],supply59 with {Ceruleum=0},1,now59).Level.ToString(),"3");
Check("59 kits orange",SubmarineAttention.Evaluate([0],[false],supply59 with {RepairKits=0},1,now59).Level.ToString(),"3");
Check("59 space orange",SubmarineAttention.Evaluate([0],[false],supply59 with {InventorySpace=0},1,now59).Level.ToString(),"3");
Check("59 unlocked vacant slot yellow",SubmarineAttention.Evaluate([now59+100],[false],supply59,2,now59).Level.ToString(),"2");
Check("59 available slot count",SubmarineAttention.Evaluate([now59+100],[false],supply59,3,now59).OpenSlots.ToString(),"2");
Check("59 unknown capacity not inferred",SubmarineAttention.Evaluate([now59+100],[null],null,null,now59).OpenSlots.ToString(),"0");
Check("59 absent fleet neutral",SubmarineAttention.Evaluate([],[],null,null,now59).Level.ToString(),"0");
Check("59 worst state reaches account",SubmarineAttention.Combine([1,2,3,0]).ToString(),"3");
Check("59 repair data roundtrip",System.Text.Json.JsonSerializer.Deserialize<SubmarineDetails>(System.Text.Json.JsonSerializer.Serialize(new SubmarineDetails(0,"Test",1,0,1,[1,2,3,4],[],true)))?.NeedsRepair.ToString(),"True");

var stuck59=new FollowStuckWatch();var time59=DateTimeOffset.Parse("2026-10-06T09:00:00Z");
Check("59 stationary start not stuck",stuck59.Observe(time59,System.Numerics.Vector3.Zero,10,true,60).ToString(),"False");
Check("59 no early stuck",stuck59.Observe(time59.AddSeconds(59),System.Numerics.Vector3.Zero,10,true,60).ToString(),"False");
Check("59 stuck at configurable deadline",stuck59.Observe(time59.AddSeconds(60),System.Numerics.Vector3.Zero,10,true,60).ToString(),"True");
Check("59 stays waiting with leader far",stuck59.Observe(time59.AddSeconds(70),System.Numerics.Vector3.Zero,10,true,60).ToString(),"True");
Check("59 pickup resumes nearby",stuck59.Observe(time59.AddSeconds(75),System.Numerics.Vector3.Zero,2,true,60).ToString(),"False");
stuck59.Reset();stuck59.Observe(time59,System.Numerics.Vector3.Zero,10,true,10);
Check("59 custom ten seconds",stuck59.Observe(time59.AddSeconds(10),System.Numerics.Vector3.Zero,10,true,10).ToString(),"True");
Check("59 resume disabled stays waiting",stuck59.Observe(time59.AddSeconds(11),System.Numerics.Vector3.Zero,2,false,10).ToString(),"True");
stuck59.Reset();stuck59.Observe(time59,System.Numerics.Vector3.Zero,2,true,60);
Check("59 standing together never stuck",stuck59.Observe(time59.AddMinutes(5),System.Numerics.Vector3.Zero,2,true,60).ToString(),"False");
stuck59.Reset();stuck59.Observe(time59,System.Numerics.Vector3.Zero,10,true,60);
Check("59 movement resets timer",stuck59.Observe(time59.AddSeconds(59),new(1,0,0),10,true,60).ToString(),"False");
Check("59 renewed movement time",stuck59.Observe(time59.AddSeconds(61),new(1,0,0),10,true,60).ToString(),"False");
var session59=new FollowThemSession();session59.Arm();session59.Observe(true,true,false,true,true);session59.Pause();
Check("59 manual movement pause stays armed",session59.Armed.ToString(),"True");
Check("59 resumes after manual movement",session59.Observe(true,true,false,true,true).ToString(),"Start");
session59.Observe(true,true,false,false,true);
Check("59 absent target waiting",session59.Phase.ToString(),"Waiting");
Check("59 absent target remains armed",session59.Armed.ToString(),"True");
Check("59 return target resumes",session59.Observe(true,true,false,true,true).ToString(),"Start");
Check("59 stop on movement defaults off",new FollowThemSettings().StopOnMovement.ToString(),"False");
Check("59 stuck timeout defaults sixty",new FollowThemSettings().StuckSeconds.ToString(),"60");
var flight59=new FollowFlightGate();Check("59 takeoff first try",flight59.Try(time59).ToString(),"True");
Check("59 takeoff not repeated immediately",flight59.Try(time59).ToString(),"False");flight59.Try(time59.AddSeconds(1));flight59.Try(time59.AddSeconds(2));
Check("59 takeoff bounded attempts",flight59.Try(time59.AddSeconds(10)).ToString(),"False");flight59.Reset();Check("59 takeoff resets",flight59.Try(time59.AddSeconds(11)).ToString(),"True");
var travel59=new FollowPortalSignal(new string('a',32),"Leader",1,2,"10",3,4,0,0,0,0,0,time59.ToUnixTimeMilliseconds(),"",time59.AddSeconds(15).ToUnixTimeMilliseconds(),"teleport",5);
bool CanTravel59(FollowPortalSignal s)=>FollowTravelPolicy.CanUse(s,time59.ToUnixTimeMilliseconds(),time59.AddSeconds(-1).ToUnixTimeMilliseconds(),"Leader",1,2,3,4,"10",2,System.Numerics.Vector3.Zero);
Check("59 matching travel allowed",CanTravel59(travel59).ToString(),"True");
Check("59 different leader blocked",CanTravel59(travel59 with {Name="Other"}).ToString(),"False");
Check("59 different world blocked",CanTravel59(travel59 with {CurrentWorld=9}).ToString(),"False");
Check("59 expired travel blocked",CanTravel59(travel59 with {ExpiresAt=time59.ToUnixTimeMilliseconds()}).ToString(),"False");
Check("59 unknown kind blocked",CanTravel59(travel59 with {TravelKind="coffer"}).ToString(),"False");
Check("59 destination missing blocked",CanTravel59(travel59 with {AetheryteId=0}).ToString(),"False");
Check("59 far crystal blocked",CanTravel59(travel59 with {TravelKind="aethernet",BaseId=1,Destination="Market",X=4}).ToString(),"False");
Check("59 nearby named crystal allowed",CanTravel59(travel59 with {TravelKind="aethernet",BaseId=1,Destination="Market",X=2}).ToString(),"True");

Check("59 valid ward travel",CanTravel59(travel59 with {TravelKind="ward",BaseId=9,Ward=15,DestinationTerritory=339,Confirmation="Travel to Ward 15?"}).ToString(),"True");
Check("59 invalid ward blocked",CanTravel59(travel59 with {TravelKind="ward",BaseId=9,Ward=0,DestinationTerritory=339,Confirmation="Travel to Ward 15?"}).ToString(),"False");
Check("59 unrelated ward confirmation blocked",CanTravel59(travel59 with {TravelKind="ward",BaseId=9,Ward=15,DestinationTerritory=339,Confirmation="Delete this item?"}).ToString(),"False");

Check("60 default gil budget",new FollowThemSettings().TeleportGilLimit.ToString(),"5000");
Check("60 crystal surface distance",CanTravel59(travel59 with {TravelKind="aethernet",BaseId=1,Destination="Market",X=6,SourceRadius=4}).ToString(),"True");
Check("60 radius bounded",CanTravel59(travel59 with {TravelKind="aethernet",BaseId=1,Destination="Market",X=6,SourceRadius=100}).ToString(),"False");
Check("60 boundary ward",CanTravel59(travel59 with {TravelKind="ward",BaseId=0,SourceKind="boundary",Ward=2,DestinationTerritory=339,Confirmation="Travel to Ward 2?"}).ToString(),"True");
Check("60 unknown empty source rejected",CanTravel59(travel59 with {TravelKind="ward",BaseId=0,Ward=2,DestinationTerritory=339,Confirmation="Travel to Ward 2?"}).ToString(),"False");
foreach(var choice60 in new[]{"Travel to Gangos.","Board the ferry to Limsa Lominsa.","Enter the Bozjan Southern Front?"})Check("60 transport choice "+choice60,FollowTransportPolicy.Choice(choice60).ToString(),"True");
foreach(var choice60 in new[]{"Buy a ticket","Open the treasure coffer?","Discard this item?","Talk about travel"})Check("60 unrelated choice "+choice60,FollowTransportPolicy.Choice(choice60).ToString(),"False");
Check("60 fee allowed",FollowTransportPolicy.Affordable("Travel to Limsa for 1,200 gil?",5000).ToString(),"True");
Check("60 fee blocked",FollowTransportPolicy.Affordable("Travel to Limsa for 6,000 gil?",5000).ToString(),"False");
Check("60 unknown fee blocked",FollowTransportPolicy.Affordable("Travel for gil?",5000).ToString(),"False");
var config60=new Configuration();config60.FollowThem.TeleportGilLimit=5000;config60.CharacterOrders["test"]=["A"];config60.SentEvents.Add("first");
var snapshot60=config60.Snapshot();config60.FollowThem.TeleportGilLimit=10;config60.CharacterOrders["test"].Add("B");config60.SentEvents.Add("second");
Check("60 snapshot isolated setting",snapshot60.FollowThem.TeleportGilLimit.ToString(),"5000");
Check("60 snapshot isolated nested list",snapshot60.CharacterOrders["test"].Count.ToString(),"1");
Check("60 snapshot isolated sent events",snapshot60.SentEvents.Count.ToString(),"1");
using(var entered60=new ManualResetEventSlim())using(var release60=new ManualResetEventSlim()){
 var writes60=new List<string>();var writer60=new LatestSnapshotWriter<string>(value=>{if(value=="first"){entered60.Set();if(!release60.Wait(TimeSpan.FromSeconds(5)))throw new TimeoutException();}writes60.Add(value);});
 writer60.Enqueue("first");if(!entered60.Wait(TimeSpan.FromSeconds(5)))throw new TimeoutException();
 writer60.Enqueue("second");writer60.Enqueue("third");release60.Set();writer60.Flush("final");
 Check("60 latest snapshot final",writes60.Last(),"final");Check("60 stale queued snapshot coalesced",writes60.Contains("second").ToString(),"False");
}
var failing60=true;var recovered60="";var retry60=new LatestSnapshotWriter<string>(value=>{if(failing60)throw new IOException();recovered60=value;});
try{retry60.Flush("old");}catch(IOException){}
Check("60 write failure visible",(retry60.Failure!=null).ToString(),"True");failing60=false;retry60.Flush("latest");Check("60 retry preserves latest",recovered60,"latest");

var recovery60=new FollowRecoveryWatch();
Check("60 recovery starts tracking",recovery60.Retry(time,new(0,0,0),8).ToString(),"False");
Check("60 recovery detects missed follow",recovery60.Retry(time.AddSeconds(4),new(0,0,0),8).ToString(),"True");
Check("60 recovery does not spam",recovery60.Retry(time.AddSeconds(4.2),new(0,0,0),8).ToString(),"False");
recovery60.Retry(time.AddSeconds(8),new(0,0,0),8);recovery60.Retry(time.AddSeconds(12),new(0,0,0),8);
Check("60 recovery bounded attempts",recovery60.Retry(time.AddSeconds(20),new(0,0,0),8).ToString(),"False");
Check("60 actual progress resets recovery",recovery60.Retry(time.AddSeconds(21),new(2,0,0),8).ToString(),"False");
Check("60 recovery eligible after progress",recovery60.Retry(time.AddSeconds(25),new(2,0,0),8).ToString(),"True");
var estate60=travel59 with {TravelKind="estate",EstateId="0123456789ABCDEF"};
Check("60 exact estate instruction",CanTravel59(estate60).ToString(),"True");
Check("60 ambiguous estate rejected",CanTravel59(estate60 with {EstateId=""}).ToString(),"False");
var friend60=travel59 with {TravelKind="friendestate",SourceKind="FriendEstate",FriendContentId="12345",Steps=[new("Private Estate"),new("Teleport to the estate for 100 gil?",true)]};
Check("60 friend estate menu valid",CanTravel59(friend60).ToString(),"True");
Check("60 missing friend identity rejected",CanTravel59(friend60 with {FriendContentId=""}).ToString(),"False");
Check("60 door only native object",FollowTransportPolicy.Valid(travel59 with {TravelKind="door",BaseId=9,SourceKind="EventObj",Steps=[]}).ToString(),"True");
Check("60 treasure never door",FollowTransportPolicy.Valid(travel59 with {TravelKind="door",BaseId=9,SourceKind="Treasure",Steps=[]}).ToString(),"False");
var visible60=new FollowStuckWatch();visible60.Observe(time,System.Numerics.Vector3.Zero,20,true,5,new(20,0,0));visible60.Observe(time.AddSeconds(5),System.Numerics.Vector3.Zero,20,true,5,new(20,0,0));
Check("63 leader moving farther does not restart stuck follower",visible60.Observe(time.AddSeconds(6),System.Numerics.Vector3.Zero,21,true,5,new(21,0,0)).ToString(),"True");
Check("63 leader approaching resumes pickup",visible60.Observe(time.AddSeconds(7),System.Numerics.Vector3.Zero,18,true,5,new(18,0,0)).ToString(),"False");
var status60=new FollowRecoveryWatch();status60.Retry(time,System.Numerics.Vector3.Zero,8);status60.Retry(time.AddSeconds(2),System.Numerics.Vector3.Zero,8);
Check("60 stalled follow shows waiting",status60.AwaitingMovement.ToString(),"True");
status60.Retry(time.AddSeconds(3),new(1,0,0),8);Check("60 observed progress clears waiting",status60.AwaitingMovement.ToString(),"False");
var stationary61=new FollowStationaryGate();
Check("61 stop is not instant",stationary61.Observe(time,new(0,0,0),true).ToString(),"False");
Check("61 stable 750ms permits travel",stationary61.Observe(time.AddMilliseconds(750),new(0,0,0),true).ToString(),"True");
Check("61 moving resets stationary",stationary61.Observe(time.AddSeconds(1),new(.1f,0,0),true).ToString(),"False");
Check("61 loading resets stationary",stationary61.Observe(time.AddSeconds(2),new(.1f,0,0),false).ToString(),"False");
Check("61 loaded must settle again",stationary61.Observe(time.AddSeconds(3),new(.1f,0,0),true).ToString(),"False");
var approach61=signal54 with {Approach=new(10,2,3)};
Check("61 bounded approach",FollowApproachPolicy.CanApproach(approach61,new(1,2,3)).ToString(),"True");
Check("61 far approach rejected",FollowApproachPolicy.CanApproach(approach61,new(100,2,3)).ToString(),"False");
Check("61 another floor rejected",FollowApproachPolicy.CanApproach(approach61,new(10,12,3)).ToString(),"False");
Check("61 invalid approach rejected",FollowApproachPolicy.CanApproach(approach61 with {Approach=new(float.NaN,2,3)},new(1,2,3)).ToString(),"False");
Check("61 world does not approach",FollowApproachPolicy.CanApproach(approach61 with {TravelKind="world"},new(1,2,3)).ToString(),"False");
Check("61 duty leave defaults off",new FollowThemSettings().LeaveDuties.ToString(),"False");
Check("61 captured workshop confirmation",FollowTransportPolicy.Valid(travel59 with {TravelKind="door",BaseId=9,SourceKind="EventObj",Steps=[new("Move to the company workshop."),new("Enter the company workshop?",true)]}).ToString(),"True");
Check("61 house exit confirmation",FollowTransportPolicy.StepSupported("Leave the estate hall?",true).ToString(),"True");
Check("61 never treats coffer as travel",FollowTransportPolicy.StepSupported("Open the treasure coffer?",true).ToString(),"False");
Check("61 loading window accepted",FollowPortalPolicy.CanUse(signal54 with {SentAt=relayTime54-60000,ExpiresAt=relayTime54+60000},relayTime54,relayTime54-70000,"Goddess Example",1,2,10,50,"123",60,new(1,2,3)).ToString(),"True");
Check("61 previous session remains rejected",FollowPortalPolicy.CanUse(signal54 with {SentAt=relayTime54-60000,ExpiresAt=relayTime54+60000},relayTime54,relayTime54-1000,"Goddess Example",1,2,10,50,"123",60,new(1,2,3)).ToString(),"False");
Check("62 party invite opt in",new FollowThemSettings().AcceptPartyInvites.ToString(),"False");
Check("62 duty accept opt in",new FollowThemSettings().AcceptDutyReady.ToString(),"False");
Check("62 dismount enabled",new FollowThemSettings().FollowDismount.ToString(),"True");
Check("62 remote teleport opt in",new FollowThemSettings().MeetAtTeleports.ToString(),"False");
Check("62 residential exit supported",FollowTransportPolicy.Choice("Leave residential district.").ToString(),"True");
Check("62 unrelated leave unsupported",FollowTransportPolicy.Choice("Leave your free company.").ToString(),"False");
var room62=new FollowMenuStep("Recorded private chamber selection",Addon:"HousingSelectRoom",Arguments:[0,2],MenuSignature:new string('A',64));
Check("62 captured room valid",FollowTransportPolicy.RoomStep(room62).ToString(),"True");
Check("62 unrelated addon blocked",FollowTransportPolicy.RoomStep(room62 with {Addon="Shop"}).ToString(),"False");
Check("62 absent menu fingerprint blocked",FollowTransportPolicy.RoomStep(room62 with {MenuSignature=""}).ToString(),"False");
Check("62 excessive callback blocked",FollowTransportPolicy.RoomStep(room62 with {Arguments=[1,2,3,4,5]}).ToString(),"False");
Check("62 room steps accepted only on door",FollowTransportPolicy.Valid(travel59 with {TravelKind="door",BaseId=9,SourceKind="EventObj",Steps=[new("Move to specified private chambers"),room62]}).ToString(),"True");
Check("62 remote correct target allowed",FollowTravelPolicy.CanUse(travel59,time59.ToUnixTimeMilliseconds(),time59.AddSeconds(-1).ToUnixTimeMilliseconds(),"Leader",1,2,99,99,"",999,new(1000,0,0),true).ToString(),"True");
Check("62 remote other leader blocked",FollowTravelPolicy.CanUse(travel59,time59.ToUnixTimeMilliseconds(),time59.AddSeconds(-1).ToUnixTimeMilliseconds(),"Other Example",1,2,99,99,"",999,new(1000,0,0),true).ToString(),"False");
Check("62 remote portal cannot bypass source",FollowTravelPolicy.CanUse(travel59 with {TravelKind="aethernet",BaseId=123,Destination="Crystal"},time59.ToUnixTimeMilliseconds(),time59.AddSeconds(-1).ToUnixTimeMilliseconds(),"Leader",1,2,99,99,"",999,new(1000,0,0),true).ToString(),"False");
Check("62 movement toggle rejection recognized",FollowCommandFeedback.IsRejection("The command “/automove” is unavailable at this time.","/automove").ToString(),"True");

Check("63 already near destination is not departure",FollowArrivalPolicy.HasDeparted(travel59,false,false,travel59.CurrentWorld,travel59.Territory,travel59.MapId,new(0,0,0),new(0,0,0)).ToString(),"False");
Check("63 approach movement is not arrival",FollowArrivalPolicy.HasDeparted(travel59,true,false,travel59.CurrentWorld,travel59.Territory,travel59.MapId,new(0,0,0),new(25,0,0)).ToString(),"False");
Check("63 same territory loading confirms departure",FollowArrivalPolicy.HasDeparted(travel59,false,true,travel59.CurrentWorld,travel59.Territory,travel59.MapId,new(0,0,0),new(0,0,0)).ToString(),"True");
Check("63 source map transition confirms departure",FollowArrivalPolicy.HasDeparted(travel59,false,false,travel59.CurrentWorld,travel59.Territory,travel59.MapId+1,new(0,0,0),new(0,0,0)).ToString(),"True");
Check("63 estate fee 606",FollowEstatePrice.Read(["Free Company Estate","Plot 11, 15th Ward, Shirogane (Small)","606"])?.ToString(),"606");
Check("63 estate formatted fee",FollowEstatePrice.Read(["Private Estate","1,005 gil"])?.ToString(),"1005");
Check("63 estate missing fee rejected",FollowEstatePrice.Read(["Private Estate","Unavailable"])?.ToString(),null);
Check("63 estate ambiguous numbers rejected",FollowEstatePrice.Read(["Private Estate","606","1000"])?.ToString(),null);
Check("63 estate alternate currency rejected",FollowEstatePrice.Read(["Private Estate","606 MGP"])?.ToString(),null);

// Recorded Ul'dah list: section headings and the main crystal both use callback 0.
var menu64=new[]{(Kind:4u,Name:"Ul'dah - Steps of Nald",Callback:0u),(Kind:0u,Name:"Ul'dah Aetheryte Plaza",Callback:0u),(Kind:0u,Name:"Adventurers' Guild",Callback:1u),(Kind:4u,Name:"Other",Callback:0u)};
Check("64 crystal callback zero resolves without section headers",string.Join(",",menu64.Where(x=>FollowAethernetEntry.IsDestination(x.Kind,x.Name)&&x.Callback==0).Select(x=>x.Name)),"Ul'dah Aetheryte Plaza");
Check("64 ordinary shard preserved",menu64.Count(x=>FollowAethernetEntry.IsDestination(x.Kind,x.Name)&&x.Callback==1).ToString(),"1");
Check("64 nearby estate loading is departure",FollowDeparturePolicy.Arrived(339,339,339,2,true,true).ToString(),"True");
Check("64 nearby estate without departure not sent",FollowDeparturePolicy.Arrived(339,339,339,2,false,true).ToString(),"False");
Check("64 wrong estate territory not accepted",FollowDeparturePolicy.Arrived(132,339,282,50,true,true).ToString(),"False");
var chamber64=new FollowRoomTarget(1,"Leonis Verelle").Step();
Check("64 chamber target survives relay JSON",FollowRoomTarget.Read(JsonSerializer.Deserialize<FollowMenuStep>(JsonSerializer.Serialize(chamber64))!)?.Room.ToString(),"1");
Check("64 chamber owner preserved",FollowRoomTarget.Read(chamber64)?.Owner,"Leonis Verelle");
Check("64 altered chamber identity rejected",FollowRoomTarget.Read(chamber64 with {Arguments=[2]})?.Owner,null);
Check("64 chamber range rejected",FollowRoomTarget.Read(new FollowRoomTarget(513,"Leonis Verelle").Step())?.Owner,null);
Check("64 legacy room fingerprint not semantic",FollowRoomTarget.Read(room62)?.Owner,null);
Check("64 own chamber confirmation for owner",FollowRoomTarget.Confirmation("Retire to your own chambers?",true).ToString(),"True");
Check("64 own chamber confirmation not for visitor",FollowRoomTarget.Confirmation("Retire to your own chambers?",false).ToString(),"False");
Check("64 visitor chamber confirmation",FollowRoomTarget.Confirmation("Enter private chambers?",false).ToString(),"True");
Check("64 unrelated confirmation rejected",FollowRoomTarget.Confirmation("Buy private chambers?",false).ToString(),"False");
Check("64 exit private chambers choice",FollowTransportPolicy.Choice("Leave private chambers.").ToString(),"True");
Check("64 delete private chambers rejected",FollowTransportPolicy.Choice("Delete private chambers.").ToString(),"False");
Check("64 semantic room steps valid",FollowTransportPolicy.Valid(travel59 with {TravelKind="door",BaseId=9,SourceKind="EventObj",Steps=[new("Move to specified private chambers"),chamber64]}).ToString(),"True");

var edge64=FollowCrystalApproach.Point(new(0,0,0),new(4,1,0),0);
Check("69 elevated crystal approach stays within 3D reach",(edge64.X>0 && Math.Abs(edge64.Length()-1.75f)<.001f).ToString(),"True");
Check("64 crystal approach preserves floor",edge64.Y.ToString(),"1");
Check("64 nearby valid crystal approach unchanged",FollowCrystalApproach.Point(new(0,0,0),new(1,1,0),0).ToString(),new System.Numerics.Vector3(1,1,0).ToString());

// .65: do not synthesize UI/menu commands or modified shortcuts while stopping.
Check("stop accepts configured backward letter",FollowStopKeyPolicy.Allowed(0x53,0).ToString(),"True");
Check("stop accepts configured arrow",FollowStopKeyPolicy.Allowed(0x28,0).ToString(),"True");
Check("stop rejects modifier shortcut",FollowStopKeyPolicy.Allowed(0x53,2).ToString(),"False");
foreach(var unsafeStopKey in new[]{0,1,2,0x0D,0x1B,0x20,0x09,0x70})
    Check("stop rejects non-movement key "+unsafeStopKey,FollowStopKeyPolicy.Allowed(unsafeStopKey,0).ToString(),"False");
var jumpingStuck65=new FollowStuckWatch();
var jumpLeader65=new System.Numerics.Vector3(20,0,0);
jumpingStuck65.Observe(time,System.Numerics.Vector3.Zero,20,true,10,jumpLeader65);
for(var sec65=1;sec65<10;sec65++) jumpingStuck65.Observe(time.AddSeconds(sec65),new(0,sec65%2==0?0:2,0),20,true,10,jumpLeader65);
Check("jumping at wall does not reset ten-second timeout",jumpingStuck65.Observe(time.AddSeconds(10),new(0,1,0),20,true,10,jumpLeader65).ToString(),"True");
Check("stuck follower stays waiting while leader stationary",jumpingStuck65.Observe(time.AddSeconds(11),new(0,2,0),20,true,10,jumpLeader65).ToString(),"True");
Check("stuck follower resumes when leader returns closer",jumpingStuck65.Observe(time.AddSeconds(12),new(0,0,0),2,true,10,new(2,0,0)).ToString(),"False");

Check("66 bare follow invalid target",FollowCommandFeedback.IsRejection("\"/follow\" requires a valid target name.","/follow").ToString(),"True");
Check("66 target follow invalid target",FollowCommandFeedback.IsRejection("\"/follow\" requires a valid target name.","/follow <t>").ToString(),"True");
Check("66 bare follow unavailable",FollowCommandFeedback.IsRejection("The command /follow is unavailable at this time.","/follow").ToString(),"True");
Check("66 unrelated target rejection ignored",FollowCommandFeedback.IsRejection("/dance requires a valid target name.","/follow <t>").ToString(),"False");
Check("66 unrelated stop rejection ignored",FollowCommandFeedback.IsRejection("/follow requires a valid target name.","/automove").ToString(),"False");

var arrival66=travel59 with {TravelKind="aethernet",Arrival=new(10,0,10),ArrivalWorld=2,ArrivalTerritory=30,ArrivalMap=40};
Check("66 manually completed aethernet reconciles",FollowArrivalPolicy.AlreadyAtAethernetArrival(arrival66,2,30,40,new(10,0,10)).ToString(),"True");
Check("66 wrong world cannot reconcile",FollowArrivalPolicy.AlreadyAtAethernetArrival(arrival66,3,30,40,new(10,0,10)).ToString(),"False");
Check("66 source proximity cannot reconcile",FollowArrivalPolicy.AlreadyAtAethernetArrival(arrival66 with {ArrivalTerritory=3,ArrivalMap=4},2,3,4,new(10,0,10)).ToString(),"False");
Check("66 wrong floor cannot reconcile",FollowArrivalPolicy.AlreadyAtAethernetArrival(arrival66,2,30,40,new(10,4,10)).ToString(),"False");
Check("66 distant arrival cannot reconcile",FollowArrivalPolicy.AlreadyAtAethernetArrival(arrival66,2,30,40,new(40,0,10)).ToString(),"False");
Check("66 missing arrival cannot reconcile",FollowArrivalPolicy.AlreadyAtAethernetArrival(arrival66 with {Arrival=null},2,30,40,new(10,0,10)).ToString(),"False");

// .67: exact room identity and instance-aware travel.
Check("67 named room confirmation",FollowRoomTarget.Confirmation("Enter Leonis Verelle's room?",false,"Leonis Verelle").ToString(),"True");
Check("67 named room curly apostrophe",FollowRoomTarget.Confirmation("Enter Leonis Verelle’s room?",false,"Leonis Verelle").ToString(),"True");
Check("67 other owner rejected",FollowRoomTarget.Confirmation("Enter Dorian Example's room?",false,"Leonis Verelle").ToString(),"False");
Check("67 owner prefix rejected",FollowRoomTarget.Confirmation("Enter Leonis Verelle Extra's room?",false,"Leonis Verelle").ToString(),"False");
Check("67 unrelated named action rejected",FollowRoomTarget.Confirmation("Buy Leonis Verelle's room?",false,"Leonis Verelle").ToString(),"False");
var instanceChoices67=new[]{"No preference.","Central Shroud \uE0B1. (0)","Central Shroud \uE0B2. (0)","Central Shroud \uE0B3. (1)"};
Check("67 chooses instance not row guess",FollowInstancePolicy.Choice(instanceChoices67,2).ToString(),"2");
Check("67 absent instance stays manual",FollowInstancePolicy.Choice(instanceChoices67,8).ToString(),"-1");
Check("67 duplicate instance rejected",FollowInstancePolicy.Choice([..instanceChoices67,instanceChoices67[2]],2).ToString(),"-1");
Check("67 unrelated single numbered text ignored",FollowInstancePolicy.Choice(["Reward \uE0B2"],2).ToString(),"-1");
Check("67 zero instance does not click no preference",FollowInstancePolicy.Choice(instanceChoices67,0).ToString(),"-1");
Check("67 wrong instance not arrival",FollowInstancePolicy.Arrived(2,1).ToString(),"False");
Check("67 exact instance arrival",FollowInstancePolicy.Arrived(2,2).ToString(),"True");
Check("67 legacy non-instance arrival",FollowInstancePolicy.Arrived(0,1).ToString(),"True");
var boundary67=travel59 with {TravelKind="boundary",BaseId=0,SourceKind="boundary",Approach=new(1,0,0),Arrival=new(2,0,0),ArrivalWorld=2,ArrivalTerritory=30,ArrivalMap=40,ArrivalInstance=2};
Check("67 valid boundary replay",CanTravel59(boundary67).ToString(),"True");
Check("67 boundary missing arrival rejected",CanTravel59(boundary67 with {Arrival=null}).ToString(),"False");
Check("67 boundary cross world rejected",CanTravel59(boundary67 with {ArrivalWorld=3}).ToString(),"False");
Check("67 boundary same territory rejected",CanTravel59(boundary67 with {ArrivalTerritory=3}).ToString(),"False");
Check("71 boundary duty permitted with runtime duty identity guard",CanTravel59(boundary67 with {DutyId=1}).ToString(),"True");
Check("67 invalid instance rejected",CanTravel59(boundary67 with {ArrivalInstance=10}).ToString(),"False");
Check("67 instance JSON roundtrip",JsonSerializer.Deserialize<FollowPortalSignal>(JsonSerializer.Serialize(boundary67))!.ArrivalInstance.ToString(),"2");

var progress67=new FollowApproachProgress();
progress67.Reset(time,new(0,0,0),new(10,0,0));
Check("67 approach initially moving",progress67.Stuck(time.AddSeconds(9),new(0,2,0),new(10,0,0),10).ToString(),"False");
Check("67 approach wall timeout ignores jumps",progress67.Stuck(time.AddSeconds(10),new(0,2,0),new(10,0,0),10).ToString(),"True");
progress67.Reset(time,new(0,0,0),new(10,0,0));
Check("67 approach progress resets timeout",progress67.Stuck(time.AddSeconds(9),new(2,0,0),new(10,0,0),10).ToString(),"False");
Check("67 continued approach before new timeout",progress67.Stuck(time.AddSeconds(18),new(2,0,0),new(10,0,0),10).ToString(),"False");
Check("67 approach new timeout",progress67.Stuck(time.AddSeconds(19),new(2,0,0),new(10,0,0),10).ToString(),"True");

// 0.5.1.68: party arrivals and independent queue recovery.
var party68=arrival66 with {TravelKind="teleport"};
Check("68 party arrival skips late relay",FollowArrivalPolicy.AlreadyAtTravelArrival(party68,2,30,40,new(10,0,10),true).ToString(),"True");
Check("68 independent teleport arrival reconciles",FollowArrivalPolicy.AlreadyAtTravelArrival(party68,2,30,40,new(10,0,10),false).ToString(),"True");
Check("68 wrong destination never reconciles",FollowArrivalPolicy.AlreadyAtTravelArrival(party68,2,31,40,new(10,0,10),true).ToString(),"False");
Check("68 wrong floor never reconciles",FollowArrivalPolicy.AlreadyAtTravelArrival(party68,2,30,40,new(10,4,10),true).ToString(),"False");
Check("68 same source without accepted offer remains actionable",FollowArrivalPolicy.AlreadyAtTravelArrival(party68 with {ArrivalTerritory=3,ArrivalMap=4},2,3,4,new(10,0,10),false).ToString(),"False");
Check("68 same source accepted offer reconciles",FollowArrivalPolicy.AlreadyAtTravelArrival(party68 with {ArrivalTerritory=3,ArrivalMap=4},2,3,4,new(10,0,10),true).ToString(),"True");
Check("69 completed door arrival reconciles",FollowArrivalPolicy.AlreadyAtTravelArrival(party68 with {TravelKind="door"},2,30,40,new(10,0,10),true).ToString(),"True");
var recoverNow68=time59.ToUnixTimeMilliseconds();
var failedDoor68=travel59 with {Id="door",TravelKind="door"};
var recoverWorld68=travel59 with {Id="world",TravelKind="world"};
var recoverTeleport68=travel59 with {Id="teleport",TravelKind="teleport"};
Check("68 failed door retains world and following steps",string.Join(",",FollowArrivalPolicy.RecoveryTail([failedDoor68,recoverWorld68,failedDoor68],recoverNow68,false).Select(x=>x.Id)),"world,door");
Check("68 failed door skips dependent trips",FollowArrivalPolicy.RecoveryTail([failedDoor68,failedDoor68],recoverNow68,true).Length.ToString(),"0");
Check("68 remote teleport preserved when enabled",string.Join(",",FollowArrivalPolicy.RecoveryTail([failedDoor68,recoverTeleport68],recoverNow68,true).Select(x=>x.Id)),"teleport");
Check("68 remote teleport not assumed when disabled",FollowArrivalPolicy.RecoveryTail([failedDoor68,recoverTeleport68],recoverNow68,false).Length.ToString(),"0");
Check("68 expired world does not recover",FollowArrivalPolicy.RecoveryTail([recoverWorld68 with {ExpiresAt=recoverNow68}],recoverNow68,true).Length.ToString(),"0");
Check("68 fresher world after expired world recovers",string.Join(",",FollowArrivalPolicy.RecoveryTail([recoverWorld68 with {ExpiresAt=recoverNow68},recoverWorld68],recoverNow68,false).Select(x=>x.Id)),"world");

var doorSource69=new System.Numerics.Vector3(84.638626f,23.830397f,44.91763f);
var doorLeader69=new System.Numerics.Vector3(82.777504f,22.153255f,46.942158f);
var doorGoal69=FollowCrystalApproach.Point(doorSource69,doorLeader69,0);
Check("69 reported door approach includes height and tolerance",(System.Numerics.Vector3.Distance(doorSource69,doorGoal69)+.5f<3).ToString(),"True");
Check("69 approach retains ground height",doorGoal69.Y.ToString(),doorLeader69.Y.ToString());
var partySignal69=travel59 with {SentAt=recoverNow68+3000,TravelKind="teleport",AetheryteId=5};
Check("69 accepted party destination matches late relay",FollowPartyTeleportPolicy.Matches(partySignal69,5,2,recoverNow68,recoverNow68+17000,recoverNow68-1000).ToString(),"True");
Check("69 unrelated party destination excluded",FollowPartyTeleportPolicy.Matches(partySignal69,6,2,recoverNow68,recoverNow68+17000,recoverNow68-1000).ToString(),"False");
Check("69 old party offer cannot swallow later trip",FollowPartyTeleportPolicy.Matches(partySignal69 with {SentAt=recoverNow68+30000},5,2,recoverNow68,recoverNow68+31000,recoverNow68-1000).ToString(),"False");
Check("69 old session party offer excluded",FollowPartyTeleportPolicy.Matches(partySignal69,5,2,recoverNow68,recoverNow68+17000,recoverNow68+1).ToString(),"False");
Check("69 wrong world party offer excluded",FollowPartyTeleportPolicy.Matches(partySignal69,5,3,recoverNow68,recoverNow68+17000,recoverNow68-1000).ToString(),"False");
Check("69 expired party offer excluded",FollowPartyTeleportPolicy.Matches(partySignal69,5,2,recoverNow68,recoverNow68+120001,recoverNow68-1000).ToString(),"False");
Check("69 completed boundary reconciles",FollowArrivalPolicy.AlreadyAtTravelArrival(arrival66 with {TravelKind="boundary"},2,30,40,new(10,0,10),false).ToString(),"True");
Check("69 boundary still at source not completed",FollowArrivalPolicy.AlreadyAtTravelArrival(arrival66 with {TravelKind="boundary",ArrivalTerritory=3,ArrivalMap=4},2,3,4,new(10,0,10),false).ToString(),"False");

var abi70=NativeInputAbi.Probe();
Check("70 legacy ABI reproduces false-positive input",abi70.LegacyFalse.ToString(),"True");
Check("70 native byte ABI preserves false despite upper bits",abi70.FixedFalse.ToString(),"0");
Check("70 native byte ABI preserves true",abi70.FixedTrue.ToString(),"1");

var worlds71=new (uint Id,string Name)[]{(1,"Siren"),(2,"Rafflesia"),(3,"Raiden"),(4,"Sir")};
Check("71 exact World beats prefix",FollowWorldNames.Matches(worlds71,"sir")[0].Id.ToString(),"4");
Check("71 unique case insensitive prefix",FollowWorldNames.Matches(worlds71," RAFF ")[0].Id.ToString(),"2");
Check("71 ambiguous prefix returns choices",FollowWorldNames.Matches(worlds71,"ra").Length.ToString(),"2");
Check("71 empty World never selects",FollowWorldNames.Matches(worlds71," ").Length.ToString(),"0");
Check("71 unrelated li command not a World",FollowWorldNames.Matches(worlds71,"fc").Length.ToString(),"0");

Check("71 same territory duty crossing with distant arrival",CanTravel59(boundary67 with {DutyId=1,ArrivalTerritory=3,Arrival=new(40,0,0)}).ToString(),"True");
Check("71 same territory small movement not crossing",CanTravel59(boundary67 with {DutyId=1,ArrivalTerritory=3}).ToString(),"False");

Check("71 arrival clears intent without prior world sample",FollowWorldIntentPolicy.Clear(410,TimeSpan.FromSeconds(60),true,1,1,410).ToString(),"True");
Check("71 loading preserves world intent",FollowWorldIntentPolicy.Clear(410,TimeSpan.FromSeconds(60),false,1,0,0).ToString(),"False");
Check("71 character switch clears world intent",FollowWorldIntentPolicy.Clear(410,TimeSpan.FromSeconds(60),true,1,2,35).ToString(),"True");
Check("71 pending world stays captured",FollowWorldIntentPolicy.Clear(410,TimeSpan.FromSeconds(60),true,1,1,35).ToString(),"False");
Check("71 world intent expires",FollowWorldIntentPolicy.Clear(410,TimeSpan.FromMinutes(30),false,1,0,0).ToString(),"True");

var trip72=boundary67 with {TravelKind="teleport",ArrivalInstance=2};
bool Arrive72(bool accepted=true,bool seen=true,bool loading=false,bool loaded=true,uint world=2,uint territory=30,uint map=40,uint instance=2)=>FollowArrivalPolicy.CompletedNativeTeleport(trip72,accepted,seen,loading,loaded,world,territory,map,instance);
Check("72 accepted loaded destination completes without leader proximity",Arrive72().ToString(),"True");
Check("72 rejected native teleport cannot complete",Arrive72(accepted:false).ToString(),"False");
Check("72 cancelled cast without loading cannot complete",Arrive72(seen:false).ToString(),"False");
Check("72 still loading cannot complete",Arrive72(loading:true).ToString(),"False");
Check("72 missing player cannot complete",Arrive72(loaded:false).ToString(),"False");
Check("72 wrong world cannot complete",Arrive72(world:3).ToString(),"False");
Check("72 wrong territory cannot complete",Arrive72(territory:31).ToString(),"False");
Check("72 wrong map cannot complete",Arrive72(map:41).ToString(),"False");
Check("72 wrong instance cannot complete",Arrive72(instance:1).ToString(),"False");
Check("72 doors retain spatial validation",FollowArrivalPolicy.CompletedNativeTeleport(trip72 with {TravelKind="door"},true,true,false,true,2,30,40,2).ToString(),"False");
var resumed72=new FollowThemSession();resumed72.Arm();resumed72.Observe(true,true,false,true,true);resumed72.Pause();
Check("72 follow resumes after travel pause",resumed72.Observe(true,true,false,true,true).ToString(),"Start");

var world73=trip72 with {TravelKind="world",CurrentWorld=73,DestinationWorld=57,Name="Leader Example",HomeWorld=410,SentAt=1000000,ExpiresAt=1120000};
Check("73 announcement survives intent flag clearing",FollowWorldReplayPolicy.Announced(world73,"Leader Example",410,57,1001000).ToString(),"True");
Check("73 unannounced menu trip retains fallback",FollowWorldReplayPolicy.Announced(null,"Leader Example",410,57,1001000).ToString(),"False");
Check("73 different World retains fallback",FollowWorldReplayPolicy.Announced(world73,"Leader Example",410,73,1001000).ToString(),"False");
Check("73 different leader retains fallback",FollowWorldReplayPolicy.Announced(world73,"Other Example",410,57,1001000).ToString(),"False");
Check("73 expired announcement retains fallback",FollowWorldReplayPolicy.Announced(world73,"Leader Example",410,57,2800000).ToString(),"False");
Check("73 already at Siren removes stale source trip",FollowWorldReplayPolicy.AlreadyArrived(world73,"Leader Example",410,57,999000,1001000).ToString(),"True");
Check("73 not yet at Siren keeps pending trip",FollowWorldReplayPolicy.AlreadyArrived(world73,"Leader Example",410,73,999000,1001000).ToString(),"False");
Check("73 old session not reconciled",FollowWorldReplayPolicy.AlreadyArrived(world73,"Leader Example",410,57,1001000,1001000).ToString(),"False");
Check("73 wrong character not reconciled",FollowWorldReplayPolicy.AlreadyArrived(world73,"Other Example",410,57,999000,1001000).ToString(),"False");
Check("73 expired trip not reconciled",FollowWorldReplayPolicy.AlreadyArrived(world73,"Leader Example",410,57,999000,1120000).ToString(),"False");
Check("73 return to Adamantoise removes only completed return",FollowWorldReplayPolicy.AlreadyArrived(world73 with {CurrentWorld=57,DestinationWorld=73},"Leader Example",410,73,999000,1001000).ToString(),"True");
Check("73 queued later different destination retained",FollowWorldReplayPolicy.AlreadyArrived(world73 with {CurrentWorld=57,DestinationWorld=73},"Leader Example",410,57,999000,1001000).ToString(),"False");

Check("73 DC gateway not sent as separate World trip",FollowWorldReplayPolicy.SuppressFallback(world73,"Leader Example",410,35,1001000,true).ToString(),"True");
Check("73 unrelated later menu destination not suppressed",FollowWorldReplayPolicy.SuppressFallback(world73,"Leader Example",410,35,1001000,false).ToString(),"False");
Check("73 arrived destination suppressed after flag cleared",FollowWorldReplayPolicy.SuppressFallback(world73,"Leader Example",410,57,1001000,false).ToString(),"True");

var destinations74=new (uint Id,uint Territory,string Name)[]{(62,144,"The Gold Saucer"),(2,132,"New Gridania"),(9,130,"Ul'dah - Steps of Nald"),(183,963,"Radz-at-Han"),(72,401,"Camp Cloudtop")};
foreach(var d in destinations74){
    foreach(var variant in new[]{d.Name,d.Name.ToLowerInvariant(),d.Name.ToUpperInvariant(),"  "+d.Name+"  ","the "+FollowPartyDestination.Normalize(d.Name),d.Name.Replace(" ","  ")})
        Check("74 game destination variant "+variant,FollowPartyDestination.Resolve(variant,destinations74)?.Id.ToString(),d.Id.ToString());
}
Check("74 ambiguous name never guesses",(FollowPartyDestination.Resolve("Gold Saucer",destinations74.Append((999u,144u,"Gold Saucer")))==null).ToString(),"True");
Check("74 unknown name never guesses",(FollowPartyDestination.Resolve("Unmapped",destinations74)==null).ToString(),"True");
Check("74 article alone never selects",(FollowPartyDestination.Resolve("the ",destinations74)==null).ToString(),"True");
Check("74 unknown accepted trip held",FollowPartyDestination.Hold(1000000,1001000,999000,false).ToString(),"True");
Check("74 unknown hold ends after arrival",FollowPartyDestination.Hold(1000000,1001000,999000,true).ToString(),"False");
Check("74 failed party hold bounded",FollowPartyDestination.Hold(1000000,1045000,999000,false).ToString(),"False");
var unknown74=trip72 with {CurrentWorld=2,SentAt=1001000};
Check("74 observed unknown party arrival suppresses matching relay",FollowPartyDestination.UnknownArrivalMatches(unknown74,2,30,40,2,1000000,1005000,999000).ToString(),"True");
Check("74 unknown arrival does not suppress different map",FollowPartyDestination.UnknownArrivalMatches(unknown74,2,30,41,2,1000000,1005000,999000).ToString(),"False");
Check("74 unknown arrival does not suppress later trip",FollowPartyDestination.UnknownArrivalMatches(unknown74 with {SentAt=1030000},2,30,40,2,1000000,1031000,999000).ToString(),"False");


Check("75 literal target rejection recognized",FollowCommandFeedback.IsRejection("\"<t>\" is not a valid target name.","/follow <t>").ToString(),"True");
Check("75 other command target error ignored",FollowCommandFeedback.IsRejection("\"<t>\" is not a valid target name.","/automove").ToString(),"False");
Check("75 malformed aethernet header",FollowAethernetEntry.RowCount(262).ToString(),"0");
Check("75 compact Saucer list",FollowAethernetEntry.RowCount(273).ToString(),"11");
Check("75 larger town list",FollowAethernetEntry.RowCount(294).ToString(),"32");
Check("75 maximum town list",FollowAethernetEntry.RowCount(326).ToString(),"64");
Check("75 excessive native values rejected",FollowAethernetEntry.RowCount(1025).ToString(),"0");

Check("75 private friend row",FollowFriendEstateSelection.Kind(["Private Estate","123 gil"])??"none","Private Estate");
Check("75 FC friend row",FollowFriendEstateSelection.Kind(["Free Company Estate","50 gil"])??"none","Free Company Estate");
Check("75 ambiguous estate rejected",FollowFriendEstateSelection.Kind(["Private Estate","Free Company Estate"])??"none","none");
Check("75 shared estate not mistaken for private",FollowFriendEstateSelection.Kind(["Shared Estate"])??"none","none");

var source76=trip72 with {BaseId=1,SourceKind="Aetheryte",Name="Leader",HomeWorld=1,CurrentWorld=2,Territory=3,MapId=4,EntityId="5",SentAt=1000000,Approach=FollowTravelPosition.From(new System.Numerics.Vector3(0,0,0))};
Check("76 retained clicked source",FollowAethernetSource.Matches(source76,1001000,"Leader",1,2,3,4,"5").ToString(),"True");
Check("76 expired click rejected",FollowAethernetSource.Matches(source76,1120001,"Leader",1,2,3,4,"5").ToString(),"False");
Check("76 other map rejected",FollowAethernetSource.Matches(source76,1001000,"Leader",1,2,3,6,"5").ToString(),"False");
Check("76 other leader rejected",FollowAethernetSource.Matches(source76,1001000,"Other",1,2,3,4,"5").ToString(),"False");
Check("76 other entity rejected",FollowAethernetSource.Matches(source76,1001000,"Leader",1,2,3,4,"6").ToString(),"False");
Check("76 future click rejected",FollowAethernetSource.Matches(source76,999999,"Leader",1,2,3,4,"5").ToString(),"False");
var raised76=source76 with {TravelKind="aethernet",SourceRadius=6.25f};
Check("76 raised crystal from clicked ground point",FollowAethernetSource.InRange(raised76,new(0,0,0),new(0,8,0),1,3).ToString(),"True");
Check("76 raised crystal not from distant ground point",FollowAethernetSource.InRange(raised76,new(5,0,0),new(0,8,0),1,3).ToString(),"False");
Check("76 NPC range unchanged",FollowAethernetSource.InRange(raised76 with {TravelKind="transport"},new(0,0,0),new(0,8,0),1,3).ToString(),"False");

var arrival77=trip72 with {TravelKind="aethernet",ArrivalWorld=410,ArrivalTerritory=144,ArrivalMap=196,ArrivalInstance=0};
var crystal77=new System.Numerics.Vector3(-.01532f,3.49426f,-.01532f);
foreach(var landing in new[]{new System.Numerics.Vector3(9.016339f,.27211f,-5.487076f),new System.Numerics.Vector3(-5.225811f,0,-11.097652f)})
    Check("77 opposite-side Saucer landing "+landing,FollowAethernetArrival.Confirmed(arrival77,true,true,false,true,410,144,196,0,landing,crystal77).ToString(),"True");
Check("77 no selection cannot complete",FollowAethernetArrival.Confirmed(arrival77,false,true,false,true,410,144,196,0,new(0,0,0),crystal77).ToString(),"False");
Check("77 no loading cannot complete",FollowAethernetArrival.Confirmed(arrival77,true,false,false,true,410,144,196,0,new(0,0,0),crystal77).ToString(),"False");
Check("77 still loading cannot complete",FollowAethernetArrival.Confirmed(arrival77,true,true,true,true,410,144,196,0,new(0,0,0),crystal77).ToString(),"False");
Check("77 wrong world cannot complete",FollowAethernetArrival.Confirmed(arrival77,true,true,false,true,411,144,196,0,new(0,0,0),crystal77).ToString(),"False");
Check("77 wrong map cannot complete",FollowAethernetArrival.Confirmed(arrival77,true,true,false,true,410,144,197,0,new(0,0,0),crystal77).ToString(),"False");
Check("77 distant destination cannot complete",FollowAethernetArrival.Confirmed(arrival77,true,true,false,true,410,144,196,0,new(40,0,0),crystal77).ToString(),"False");
Check("77 wrong floor cannot complete",FollowAethernetArrival.Confirmed(arrival77,true,true,false,true,410,144,196,0,new(0,18,0),crystal77).ToString(),"False");

var observedTimestampEvent = new SyncEvent(new string('e',32), "house.entered", time, realActor, realAddress);
Check("Original observation timestamp", observedTimestampEvent.ObservedAt?.ToString("O"), time.ToString("O"));
Check("Cache observation time stays unknown", (observedTimestampEvent with {Kind="submarines.cached"}).ObservedAt?.ToString("O"), null);
var timestampJson = JsonSerializer.Serialize(observedTimestampEvent, new JsonSerializerOptions {PropertyNamingPolicy=JsonNamingPolicy.CamelCase});
var timestampRoundtrip = JsonSerializer.Deserialize<SyncEvent>(timestampJson,new JsonSerializerOptions {PropertyNameCaseInsensitive=true})!;
Check("Queue roundtrip preserves original time", timestampRoundtrip.ObservedAt?.ToString("O"),time.ToString("O"));

var dyeVessel = new SubmarineDetails(0,"Test",10,0,1,[3,4,1,2],[],null,[1,0,5,0]);
var dyeJson=JsonSerializer.Serialize(dyeVessel,new JsonSerializerOptions {PropertyNamingPolicy=JsonNamingPolicy.CamelCase});
Check("Dyes use numeric array not base64",JsonDocument.Parse(dyeJson).RootElement.GetProperty("stains").ValueKind.ToString(),"Array");
Check("Legacy vessel has unknown dyes",JsonSerializer.Deserialize<SubmarineDetails>("{\"slot\":0,\"name\":\"Old\",\"rank\":1,\"returnTime\":0,\"registerTime\":1,\"parts\":[3,4,1,2],\"route\":[]}",new JsonSerializerOptions {PropertyNameCaseInsensitive=true})!.Stains is null?"unknown":"known","unknown");

var itemRecord = new StorageDetails("bag:0","Inventory 1",[10],[new StorageStack(10,7,true,"Test item")]);
var itemJson=JsonSerializer.Serialize(itemRecord,new JsonSerializerOptions{PropertyNamingPolicy=JsonNamingPolicy.CamelCase});
var restoredItem=JsonSerializer.Deserialize<StorageDetails>(itemJson,new JsonSerializerOptions{PropertyNameCaseInsensitive=true})!;
Check("Item stack quantity roundtrip",restoredItem.Stacks![0].Quantity.ToString(),"7");
Check("Item HQ roundtrip",restoredItem.Stacks[0].Hq?"HQ":"NQ","HQ");
Check("Legacy item quantity stays unknown",new StorageDetails("bag:0","Inventory 1",[10]).Stacks is null?"unknown":"known","unknown");
Check("Item data waits for supporting Journal",SyncValidation.SupportedByWebsite("storage.observed",15)?"send":"hold","hold");
Check("Item data supported by V129",SyncValidation.SupportedByWebsite("storage.observed",18)?"send":"hold","send");

var positioned=new StorageStack(10,7,true,"Test item",[new(2,3),new(14,4)]);
var slotRoundtrip=JsonSerializer.Deserialize<StorageStack>(JsonSerializer.Serialize(positioned))!;
Check("Multiple stack slots retained",string.Join(",",slotRoundtrip.Positions!.Select(p=>p.Slot)),"2,14");
Check("Multiple slot quantities retained",slotRoundtrip.Positions.Sum(p=>p.Quantity).ToString(),"7");
Check("Older stack slot remains unknown",new StorageStack(10,7,true,"Test item").Positions is null?"unknown":"known","unknown");
Check("Housing observations wait for V129",SyncValidation.SupportedByWebsite("storage.observed",17)?"send":"hold","hold");

var housingStorageEvent=new SyncEvent(Guid.NewGuid().ToString("N"),"storage.observed",DateTimeOffset.UtcNow,new Actor("123","Owner",410,410),null,Storage:new("house:0000000000000001:27001","Rafflesia · Shirogane W1 P1 · Indoor storeroom 1",[10],[new(10,2,false,"Chair",[new(1,2)])]));
Check("Housing storage observation accepted",SyncValidation.CanSend(housingStorageEvent,DateTimeOffset.UtcNow).ToString(),"True");
Check("Unsupported housing container rejected",SyncValidation.CanSend(housingStorageEvent with{Storage=housingStorageEvent.Storage! with{Key="house:0000000000000001:99999"}},DateTimeOffset.UtcNow).ToString(),"False");
Check("Housing identity required",SyncValidation.CanSend(housingStorageEvent with{Storage=housingStorageEvent.Storage! with{Key="house:wrong:27001"}},DateTimeOffset.UtcNow).ToString(),"False");
Check("New observation wakes idle upload in half a second", (SyncSchedule.Wake(time,time.AddSeconds(30),time.AddMinutes(-1),0)-time).TotalMilliseconds.ToString(),"500");
Check("Observation burst respects upload spacing", (SyncSchedule.Wake(time,time.AddSeconds(30),time,0)-time).TotalSeconds.ToString(),"2");
Check("New observations do not postpone an already scheduled upload", SyncSchedule.Wake(time,time.AddMilliseconds(200),time.AddMinutes(-1),0).ToString("O"),time.AddMilliseconds(200).ToString("O"));
Check("New observations preserve failed upload backoff", SyncSchedule.Wake(time,time.AddMinutes(2),time,1).ToString("O"),time.AddMinutes(2).ToString("O"));

Check("124 no fleet zero reserves neutral",SubmarineAttention.Evaluate([],[],supply59 with {Ceruleum=0,RepairKits=0,InventorySpace=0},null,now59).Level.ToString(),"0");
Check("124 empty workshop registration only",SubmarineAttention.Evaluate([],[],supply59 with {Ceruleum=0,RepairKits=0},1,now59).Text,"1 new submarine slot(s) available");
Check("124 invalid capacity neutral",SubmarineAttention.Evaluate([],[],supply59,9,now59).Level.ToString(),"0");
Check("124 orphan repair ignored",SubmarineAttention.Evaluate([],[true],supply59,null,now59).Level.ToString(),"0");
Check("124 Solari one vessel low repair retained",SubmarineAttention.Evaluate([now59+100],[false],supply59 with {RepairKits=0},1,now59).Level.ToString(),"3");
Check("124 unknown supplies sailing",SubmarineAttention.Evaluate([now59+100],[null],null,null,now59).Level.ToString(),"1");
Check("124 no-workshop rows do not taint group",SubmarineAttention.Combine([SubmarineAttention.Evaluate([],[],supply59 with {Ceruleum=0},null,now59).Level,1]).ToString(),"1");

var displayCache124=new UiProjectionCache<int>();var source124=new object();var builds124=0;
int Build124()=>++builds124;
Check("124 display builds once",displayCache124.Get(source124,"a",0,Build124).ToString(),"1");
Check("124 display reuses frame projection",displayCache124.Get(source124,"a",16,Build124).ToString(),"1");
Check("124 new event invalidates immediately",displayCache124.Get(source124,"b",17,Build124).ToString(),"2");
Check("124 shared roster invalidates immediately",displayCache124.Get(new object(),"b",18,Build124).ToString(),"3");
Check("124 display refreshes bounded stale input",displayCache124.Get(source124,"b",300,Build124).ToString(),"4");
Check("124 stable source cache",displayCache124.Get(source124,"b",400,Build124).ToString(),"4");
Check("124 ttl expires for same source",displayCache124.Get(source124,"b",550,Build124).ToString(),"5");

var cache125=new UiProjectionCache<int>(0);var builds125=0;var identity125=new object();
Check("125 unchanged history not rebuilt after time passes",cache125.Get(identity125,"same",0,()=>++builds125).ToString(),"1");
Check("125 unchanged history remains cached",cache125.Get(identity125,"same",100000,()=>++builds125).ToString(),"1");
Check("125 changed history rebuilds immediately",cache125.Get(identity125,"new",100001,()=>++builds125).ToString(),"2");
var char125=new SharedCharacter("c125","Fleet Tester","Test World","DC","Region","Main",[],FcMember:true,FcId:"123");
var roster125=new SharedRoster(1,time,[new SharedPerson("p125","Person",[char125])]);
var actor125=new Actor("999","Fleet Tester",1,1,"Test World");
var fleet125=new SubmarineDetails(0,"Test vessel",1,9999999999,1,[1,1,1,1],[]);
var history125=new[]{
 new SyncEvent("new","submarines.observed",time.AddMinutes(2),actor125,null,Voyage:new("123",[fleet125],4)),
 new SyncEvent("old","submarines.observed",time,actor125,null,Voyage:new("123",[],1)),
 new SyncEvent("stock","submarines.supplies",time,actor125,null,Supplies:new("123",72,286,20,140)),
 new SyncEvent("cache","submarines.cached",time,actor125,null,CachedVoyage:new("123","autoretainer",1,2,4,[])),
 new SyncEvent("foreign","submarines.supplies",time.AddMinutes(3),actor125,null,Supplies:new("456",0,0,0,140))
};
var enumerated125=0;
IEnumerable<SyncEvent> Read125(){foreach(var e in history125){enumerated125++;yield return e;}}
var index125=SubmarineDisplayIndex.Build(roster125,Read125());
Check("125 history enumerated once",enumerated125.ToString(),history125.Length.ToString());
Check("125 newest fleet retained",index125.Direct["123"].Submarines.Length.ToString(),"1");
Check("125 observed slot count retained",index125.Direct["123"].Slots.ToString(),"4");
Check("125 supply identity respected",index125.Supplies["c125"].Data.Ceruleum.ToString(),"72");
Check("125 cache linked by unique name/world",index125.Caches.Count.ToString(),"1");
var duplicate125=roster125 with{People=[new SharedPerson("p125","Person",[char125,char125 with{Id="other"}])]};
Check("125 ambiguous actor remains unlinked",SubmarineDisplayIndex.Build(duplicate125,history125).Supplies.Count.ToString(),"0");
var departed125=roster125 with{People=[new SharedPerson("p125","Person",[char125 with{FcMember=false}])]};
Check("125 former member cache excluded",SubmarineDisplayIndex.Build(departed125,history125).Caches.Count.ToString(),"0");

await Market126Tests.Run();

Market127Tests.Run();

await Market128Tests.Run();

Market129Tests.Run();

Maintenance133Tests.Run();

var fcCalibrationRoster=visitorRoster with {People=[new("p","P",[houseTenant with {Houses=[pairedHome]}])]};
Check("FC member with unmatched inspection can calibrate",GardenBedSyncSession.CanCalibrate(fcCalibrationRoster,houseTenant.Name,houseTenant.World,pairedHome.Id,true).ToString(),"True");
Check("linked member without unmatched inspection remains automatic",GardenBedSyncSession.CanCalibrate(fcCalibrationRoster,houseTenant.Name,houseTenant.World,pairedHome.Id,false).ToString(),"False");
Check("unmatched evidence does not register unknown character",GardenBedSyncSession.CanCalibrate(fcCalibrationRoster,"Unknown",houseTenant.World,pairedHome.Id,true).ToString(),"False");
cm.Clear();cm.Add(new CropChat(time,unmappedTarget,"Old World Fig"));cm.Add(new CropChat(time.AddMilliseconds(100),unmappedTarget,CropChatMatcher.ReadyText));cm.Add(new CropChat(time.AddMilliseconds(150),unmappedTarget,"You are not authorized to harvest crops."));
var deniedInspection=cm.Drain(time.AddMilliseconds(2200),n=>n=="Old World Fig",true).Single();
Check("denied harvest keeps observed mature crop",deniedInspection.Crop.Ready.ToString(),"True");
Check("denied harvest never guesses bed",deniedInspection.Bed.ToString(),"0");
Check("denied harvest retains crop identity",deniedInspection.Crop.CropName,"Old World Fig");

var ownerHouse169=pairedHome with {OwnerName=houseOwner.Name,World=houseOwner.World};
Check("house owner selection ignores tenant ordering",SharedHousePresentation.Owner(ownerHouse169,[houseTenant,houseOwner])?.Id,houseOwner.Id);
Check("missing owner does not promote tenant",SharedHousePresentation.Owner(ownerHouse169 with {OwnerName="Missing Owner"},[houseTenant,houseOwner])?.Id,null);
Check("same name on wrong world is not owner",SharedHousePresentation.Owner(ownerHouse169,[houseOwner with {World="Other World"}])?.Id,null);
Check("ambiguous owner stays unknown",SharedHousePresentation.Owner(ownerHouse169,[houseOwner,houseOwner with {Id="duplicate169"}])?.Id,null);

var legacySaved=SavedPlotRecovery.Read("""[{"World":91,"District":"Lavender Beds","Ward":11,"Plot":35}]""");
Check("legacy saved house retained",legacySaved.Length.ToString(),"1");
Check("legacy saved notes normalized",legacySaved[0].Notes,"");
Check("legacy saved world name normalized",legacySaved[0].WorldName,"");
var nullSaved=SavedPlotRecovery.Read("""{"PairingKey":"not-uploaded","BidFavorites":[{"World":91,"District":"Lavender Beds","Ward":11,"Plot":35,"Notes":null,"WorldName":null}]}""");
Check("null legacy fields safe",nullSaved[0].Notes+nullSaved[0].WorldName,"");
Check("empty import response must not erase local saves",SavedPlotRecovery.ContainsAll(legacySaved,[]).ToString(),"False");
Check("import acknowledgement required",SavedPlotRecovery.ContainsAll(legacySaved,nullSaved).ToString(),"True");

CameraHeight194Tests.Run();

var eventRule195=JsonSerializer.Deserialize<AdventureTaskRule>("""{"Kind":"event","Quests":[71004]}""");
Check("saved adventure quest IDs retained for priority scanning",eventRule195?.Quests?.Single().ToString(),"71004");

// Regression: the actual Festival.csv row 176 has a blank Name.
Check("unnamed All Saints festival retains quest", EventQuestPolicy.FestivalLabel(176, ""), "All Saints' Wake");
Check("unnamed future festival retains quest", EventQuestPolicy.FestivalLabel(999, "  "), "Seasonal festival 999");
Check("named festival is preserved", EventQuestPolicy.FestivalLabel(176, "Game festival"), "Game festival");
var blankFestivalQuest196 = new EventQuestDefinition(71004, "Grim and Grisly Games", 176,
    EventQuestPolicy.FestivalLabel(176, ""), 15, [71003], [new(52402, "Grisly Bear Head"), new(52403, "Grisly Bear Suit")]);
Check("blank festival quest observation passes upload validation", EventQuestPolicy.Valid(new CollectionDetails(
    "quest", [71004], [71004], [], 1, [blankFestivalQuest196], [])).ToString(), "True");

OwnedCompany200Tests.Run();

await DiagnosticExportTests.Run();
PairedMarket251Tests.Run();
OptionalTools257Tests.Run();


GardenCare312Tests.Run();

Armoire350Tests.Run();

GearSetProtection365Tests.Run();

GearCategory366Tests.Run();
OrganizerStorage368Tests.Run();

AdventureNavigation370Tests.Run();

AdventureFollow371Tests.Run();

ItemQuantity372Tests.Run();

QuestTools373Tests.Run();

GardenNotice420Tests.Run();

var celebrationGate=new CelebrationCheckGate();
Check("idle celebrations never poll",celebrationGate.Take(time.AddDays(1),true).ToString(),"False");
celebrationGate.Request(time);
Check("celebration coalesces evidence",celebrationGate.Take(time.AddMilliseconds(100),true).ToString(),"False");
celebrationGate.Request(time.AddMilliseconds(400));
Check("new evidence does not postpone forever",celebrationGate.Take(time.AddMilliseconds(500),true).ToString(),"True");
Check("unchanged evidence never repeats",celebrationGate.Take(time.AddSeconds(2),true).ToString(),"False");
celebrationGate.Request(time.AddSeconds(3));
Check("unready character retains evidence",celebrationGate.Take(time.AddSeconds(4),false).ToString(),"False");
Check("ready character checks pending evidence",celebrationGate.Take(time.AddSeconds(5),true).ToString(),"True");

var celebrationSteps=0;
IEnumerable<bool> CelebrationSteps(){for(var i=0;i<10;i++){celebrationSteps++;yield return true;}}
using(var work=CelebrationSteps().GetEnumerator()){
    Check("celebration frame yields before finishing",CelebrationWorkBudget.Advance(work,3,1000).ToString(),"True");
    Check("celebration frame limits work",celebrationSteps.ToString(),"3");
    Check("celebration work resumes",CelebrationWorkBudget.Advance(work,3,1000).ToString(),"True");
    Check("celebration resume keeps progress",celebrationSteps.ToString(),"6");
    while(CelebrationWorkBudget.Advance(work,3,1000)){}
    Check("celebration completes all work",celebrationSteps.ToString(),"10");
}
