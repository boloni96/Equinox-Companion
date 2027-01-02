namespace EquinoxCompanion;

public sealed partial class Plugin
{
    // Sample on the framework thread only. The estimator receives plain timers
    // and never starts a tour, checks a bell or changes a saved voyage wait.
    private WorkshopSchedulePlan ReadWorkshopSchedule(DateTimeOffset now)
    {
        var stamp=now.ToUnixTimeSeconds();
        if(fleetWatch==null && ventureWatcher.Length==0)return new(stamp,[],false);
        if(!VoyagesPaired || !Player.IsLoaded || Player.ContentId==0 ||
            CurrentSharedCharacter() is not {} current || current.ContentId!=Player.ContentId.ToString())
            return new(stamp,[],true);

        List<WorkshopDue> events=[];
        bool incomplete=false;
        SharedPerson? Owner(string id)=>config.SharedRoster?.People.FirstOrDefault(p=>
            p.Id==id && p.Characters.Any(c=>c.Id==current.Id));
        Dictionary<string,bool> eligible=[];
        bool CanUse(SharedCharacter c)
        {
            if(c.Id==current.Id)return true;
            if(!eligible.TryGetValue(c.Id,out bool allowed))
                eligible[c.Id]=allowed=GardenServiceAccount(c)>=0;
            return allowed;
        }
        long Earliest(DateTimeOffset check,DateTimeOffset retry)=>
            Math.Max(stamp,Math.Max(check.ToUnixTimeSeconds(),retry.ToUnixTimeSeconds()));

        if(fleetWatch is {} watch)
        {
            if(watch.Pairing!=config.PairingKey || watch.Run!=null || watch.Preparing ||
                Owner(watch.PersonId) is not {} person || GetFleetView()?.Index is not {} index ||
                submarineDisplayCache.Busy || submarineDisplayCache.Error.Length!=0)
                incomplete=true;
            else
            {
                // Mirror FleetStops without forcing a fresh kit/stock scan.
                HashSet<string> prepared=[];
                if(config.AutoRegisterSubmarines && kitRecipientPairing==config.PairingKey &&
                    ReferenceEquals(kitIndex,index) && kitCharacter==Player.ContentId &&
                    kitAccessRevision==fcAccessRevision && kitMode==workshopUpgradeKit &&
                    kitRestocking==config.RestockSubmarinesFromChest && now<kitRefresh)
                    foreach(var slot in kitSlots)
                        if(slot.Supplied && slot.Holder is {Registration:true} holder &&
                            (!slot.Upgrade || config.AutoUpgradeSharkBridge))prepared.Add(holder.Owner);

                foreach(var fc in person.Characters.Where(c=>c.FcMember!=false && c.FcId.Length>0 &&
                    c.FcId!="0").GroupBy(c=>c.FcId))
                {
                    var timers=RecordedTourTimers(watch.WorkshopTimers,index,fc.Key,now,prune:false);
                    if(timers.Count==0 && !config.VoyageOrders.Any(p=>
                        p.Key.StartsWith(fc.Key+"/",StringComparison.Ordinal) && p.Value!="Off"))continue;
                    var actor=fc.Where(c=>FleetOperator(c).Voyages && CanUse(c))
                        .OrderByDescending(c=>prepared.Contains(c.Id))
                        .ThenByDescending(c=>FleetOperator(c).VerifiedVoyages)
                        .ThenByDescending(c=>config.AutoRegisterSubmarines && FleetOperator(c).Registration)
                        .ThenByDescending(c=>c.Id==current.Id)
                        .ThenByDescending(c=>c.AccountId==current.AccountId)
                        .ThenBy(SubmarineVoyagePolicy.RoleOrder)
                        .ThenByDescending(c=>KnownFleetAccess(c).Launch==true)
                        .ThenByDescending(c=>KnownFleetAccess(c).ChestMask is >0)
                        .FirstOrDefault();
                    if(actor==null)continue;
                    if(timers.Count==0)incomplete=true;
                    foreach(var (name,time) in timers)
                        if(time>0)events.Add(new(true,fc.Key,actor.Id,actor.Id==current.Id,time,
                            Earliest(watch.NextCheck,watch.RetryAfter.GetValueOrDefault((fc.Key,name,time)))));
                }
            }
        }

        if(ventureWatcher.Length!=0)
        {
            if(!ventureSynced || ventureScope!=config.PairingKey || VentureBusy ||
                Owner(ventureWatcher) is not {} person)incomplete=true;
            else
            {
                Dictionary<string,SharedCharacter> unknown=[];
                foreach(var c in person.Characters)
                {
                    if(VS.BellResults.ContainsKey(c.Id) || VS.VentureQuestNeeded.Contains(c.Id))continue;
                    if(VSnapshot(c.Id) is not {} data){unknown[c.Id]=c;continue;}
                    var earliest=Earliest(ventureCheck,ventureRetry.GetValueOrDefault(c.Id));
                    foreach(var row in data.Rows)
                    {
                        if(row.Job<=0)continue;
                        var order=VOrder(VK(c.Id,row));
                        if(!order.Enabled || !CanUse(c))continue;
                        if(row.Task==0 || row.Return<=0)
                        {
                            if(row.Task!=0 || order.Mode!=VentureMode.Collect)incomplete=true;
                            continue;
                        }
                        events.Add(new(false,c.Id,c.Id,c.Id==current.Id,row.Return,earliest));
                    }
                }
                // Unvisited characters without orders do not make the estimate partial.
                if(!incomplete && unknown.Count!=0)
                    foreach(var key in ventureBook.Local.Keys)
                    {
                        if(!key.StartsWith("o/",StringComparison.Ordinal))continue;
                        int end=key.IndexOf('/',2);
                        if(end>2 && unknown.TryGetValue(key[2..end],out var c) &&
                            VOrder(key[2..]).Enabled && CanUse(c))
                        {incomplete=true;break;}
                    }
            }
        }
        return new(stamp,events.ToArray(),incomplete);
    }
}
