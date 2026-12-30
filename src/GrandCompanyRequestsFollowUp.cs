using Dalamud.Bindings.ImGui;
using D=EquinoxCompanion.SubmarineDelivery;

namespace EquinoxCompanion;

public sealed partial class Plugin
{
    private sealed record GcLaunch(string Pairing,long Reset,bool Hq,D.Contact Source,GcStop[] Visits);
    private sealed record GcAccepted(string Pairing,string Source,GcDeliveryOffer Offer);
    private sealed record GcAfterTrade(GcAccepted Accepted,string Fingerprint,string Garden,DateTimeOffset Until);
    private GcLaunch? gcCreating;
    private GcAccepted? gcAccepted;
    private sealed record GcConsent(string Session,string Carrier,string Pairing,long Reset);
    private GcConsent? gcConsent;
    private GcAfterTrade? gcAfterTrade;
    private DateTimeOffset gcAfterCheck;
    private string gcJoinPreview="",gcOfferPoll="",gcPreviewChecked="";
    private bool gcJoinEnabled,gcPossible;
    private static bool GcSupplyRound(DeliverySession session)=>session.Plan is
        {Round:true,Supply:true,Collection:null,AccountKeys.Length:2,Legs.Length:>0} &&
        session.Plan.Legs.All(l=>l.TopUp && l.Kit==null);

    private GcDeliveryOffer GcSelection(string session,long reset,bool hq,string account,IEnumerable<GcStop> stops)=>
        new(session,deliveryClientId,reset,hq,account,stops.ToDictionary(
            s=>s.Member.Character.ContentId,s=>GcDeliveryOffer.Selection(s.Rows)));

    // Use the same paired carrier observation as the daily requests. Do not
    // include the pairing key, change the trade manifest, or edit the ALT's data.
    private VentureRoster GcCarrierObservation(string id,GcDeliveryOffer offer)
    {
        var roster=VentureRead<VentureRoster>("c/"+id) ??
            new VentureRoster(VentureTokens(),VentureSpace(),DateTimeOffset.UtcNow.ToUnixTimeSeconds(),[]);
        var updated=roster with{GcAfterDelivery=offer};
        if(!VentureSyncPolicy.ValidRoster(updated) || System.Text.Json.JsonSerializer.Serialize(updated).Length>10000)
            throw new InvalidOperationException("Cannot share GC turn-ins. Check the carrier's bags or select fewer characters.");
        return updated;
    }

    private void CheckGcDeliveryStart(GcRoundDraft draft,GcStop[] visits,string receiving)
    {
        if(gcAfterTrade!=null || GcRequestTurnInBusy || GcCapturePending || VentureBusy ||
            !VoyagesPaired || ventureScope!=draft.Pairing || visits.Any(s=>!s.Member.Synced) ||
            visits.Select(s=>s.Member.Character.ContentId).Distinct().Count()!=visits.Length)
            throw new InvalidOperationException("Check the paired characters and finish any active venture or turn-in first.");
        var remote=visits.Where(s=>s.Member.Account==receiving).ToArray();
        if(remote.Length>0)GcCarrierObservation(draft.Sender.Id,
            GcSelection(Guid.Empty.ToString(),draft.Reset,draft.TurnInHq,receiving,remote));
    }

    private void BindGcDelivery(DeliverySession session,DeliveryMember member,GcLaunch? launch,bool joined)
    {
        gcAccepted=null;
        if(!joined || gcConsent?.Session!=session.Id)gcConsent=null;
        if(!GcSupplyRound(session) || session.Stopped || session.Status=="complete" ||
            !VoyagesPaired || ventureScope!=deliveryPairing)return;
        if(joined)
        {
            if(gcConsent!=null)
            {
                ReadGcConsent(session,member);
                if(gcAccepted==null)venturePoll=default;
            }
            return;
        }
        if(launch==null || launch.Pairing!=deliveryPairing || launch.Source.Id!=session.Plan.Source ||
            launch.Source.Account!=member.AccountKey || member.CharacterId!=launch.Source.Id ||
            member.ContentId!=launch.Source.Character.ContentId || launch.Source.Account!=session.Plan.AccountKeys[0] ||
            launch.Reset!=GcRequestPolicy.NextReset(DateTimeOffset.UtcNow.ToUnixTimeSeconds()))return;
        foreach(var group in launch.Visits.GroupBy(v=>v.Member.Account))
        {
            if(!session.Plan.AccountKeys.Contains(group.Key))continue;
            var offer=GcSelection(session.Id,launch.Reset,launch.Hq,group.Key,group);
            if(group.Key==member.AccountKey)
                gcAccepted=new(deliveryPairing,launch.Source.Id,offer);
            else
            {
                try{VentureSet("c/"+launch.Source.Id,GcCarrierObservation(launch.Source.Id,offer));}
                catch(InvalidOperationException e){deliveryNotice=e.Message;}
            }
        }
    }

    private bool GcOfferMatchesRound(GcAccepted choice,DeliverySession session)
    {
        var offer=choice.Offer;
        return choice.Pairing==config.PairingKey && choice.Source==session.Plan.Source && GcSupplyRound(session) &&
            !string.IsNullOrEmpty(offer.CarrierClient) && session.Members.TryGetValue(offer.CarrierClient,out var carrier) &&
            carrier.AccountKey==session.Plan.AccountKeys[0] && session.Plan.AccountKeys.Contains(offer.Account) &&
            offer.Matches(session.Id,offer.CarrierClient,offer.Account,DateTimeOffset.UtcNow.ToUnixTimeSeconds());
    }

    // Refresh when a new delivery appears, including while at the title screen.
    // Seeing a shared selection alone must never start a character switch.
    private void ObserveGcRounds(DeliverySession[] sessions)
    {
        if(deliveryRun.Length!=0 || menuDelivery!=null)return;
        var key=string.Join(",",sessions.Where(s=>!s.Stopped && s.Status!="complete" && GcSupplyRound(s))
            .Select(s=>s.Id).Order());
        if(key==gcOfferPoll)return;
        gcOfferPoll=key;
        if(key.Length>0)venturePoll=default;
    }

    private GcAccepted? ReceivingGcOffer(DeliverySession session)
    {
        if(VentureRead<VentureRoster>("c/"+session.Plan.Source)?.GcAfterDelivery is not {} offer ||
            offer.Account!=session.Plan.AccountKeys[1])return null;
        var choice=new GcAccepted(ventureScope,session.Plan.Source,offer);
        return GcOfferMatchesRound(choice,session)?choice:null;
    }

    // The paired carrier observation can arrive during login or while the
    // window is closed. Only a local opt-in on this same round can use it.
    private void ReadGcConsent(DeliverySession session,DeliveryMember member)
    {
        if(gcConsent is not {} consent || consent.Session!=session.Id || consent.Pairing!=deliveryPairing ||
            member.AccountKey!=session.Plan.AccountKeys[1] || ventureScope!=deliveryPairing ||
            ReceivingGcOffer(session) is not {} choice || choice.Offer.CarrierClient!=consent.Carrier ||
            choice.Offer.Reset!=consent.Reset)return;
        gcAccepted=choice;
        gcConsent=null;
    }

    private void DrawGcAfterOption(DeliverySession session)
    {
        if(!GcSupplyRound(session) || ventureScope!=config.PairingKey || session.Stopped || session.Status=="complete")return;
        bool running=deliveryRun==session.Id;
        if(running && gcAccepted is {} active && active.Offer.Session==session.Id)
        {
            ImGui.TextWrapped($"After delivery · GC turn-ins on this client · {active.Offer.Requests.Count} characters · {(active.Offer.Hq?"HQ first":"NQ only")}");
            if(ImGui.SmallButton("Cancel turn-ins on this client")){gcAccepted=null;gcConsent=null;gcJoinEnabled=false;gcJoinPreview=session.Id;}
            return;
        }
        string receiving=session.Plan.AccountKeys[1];
        if(running && deliveryAccount!=receiving || !running && Player.IsLoaded && CurrentDeliveryAccount()!=receiving)return;
        var source=DeliveryCharacters().FirstOrDefault(x=>x.Character.Id==session.Plan.Source);
        if(source.Person==null || session.Plan.AccountKeys[0]!=RoundAccount(session.Plan.Source) ||
            !source.Person.Characters.Any(c=>source.Person.Id+"/"+c.AccountId==receiving))return;
        var carrier=session.Members.FirstOrDefault(x=>x.Value.AccountKey==session.Plan.AccountKeys[0]).Key;
        if(string.IsNullOrEmpty(carrier))return;
        var offer=ReceivingGcOffer(session)?.Offer;
        if(offer==null && gcJoinPreview!=session.Id)
        {
            // A fast join can beat the first sync. Show the conditional choice
            // only for a top-up matching a daily request on this account.
            if(running)return;
            if(gcPreviewChecked!=session.Id)
            {
                gcPreviewChecked=session.Id;
                gcPossible=session.Plan.Legs.Any(l=>l.ToAccount==receiving &&
                    GcToday(l.To).Any(r=>!r.Done && (l.Requested??l.Items).Any(i=>i.ItemId==r.Item)));
            }
            if(!gcPossible)return;
        }
        if(gcJoinPreview!=session.Id)
        {
            gcJoinPreview=session.Id;
            gcJoinEnabled=!running && menuDelivery==null;
        }
        ImGui.Checkbox(offer==null?"Include GC turn-ins if selected by my carrier":"Auto turn-in after delivery",ref gcJoinEnabled);
        if(offer!=null)ImGui.TextWrapped($"{offer.Requests.Count} characters on this account · {(offer.Hq?"HQ first":"NQ only")} · teleports may cost gil.");
        else MarketHelp("Only if selected on your other client for this round. Uses the carrier's HQ setting. Teleports may cost gil.");
        if(!gcJoinEnabled)gcConsent=null;
        else if(gcConsent?.Session!=session.Id)
            gcConsent=new(session.Id,carrier,ventureScope,GcRequestPolicy.NextReset(DateTimeOffset.UtcNow.ToUnixTimeSeconds()));
        if(running && session.Members.TryGetValue(deliveryClientId,out var me))ReadGcConsent(session,me);
    }

    private bool QueueGcAfterTrade(DeliverySession session,DeliveryMember member,DateTimeOffset now)
    {
        if(gcConsent?.Session==session.Id)ReadGcConsent(session,member);
        gcConsent=null;
        var choice=gcAccepted;
        gcAccepted=null;
        if(choice==null || !GcDeliveryOffer.Finished(choice.Offer.Session,session.Id,session.Status,session.Index,
            session.Plan.Legs.Length,session.Stopped,session.Paused) || !GcOfferMatchesRound(choice,session) ||
            member.AccountKey!=choice.Offer.Account || member.Fingerprint.Length==0 ||
            choice.Pairing!=deliveryPairing || session.Members.Count!=2)return false;
        gcAfterTrade=new(choice,member.Fingerprint,deliveryResumeGarden,now.AddMinutes(3));
        deliveryResumeGarden="";
        gcAfterCheck=default;
        deliveryNotice=gcTourMessage="Delivery finished · waiting to start GC turn-ins.";
        return true;
    }

    private void CancelGcAfterTrade(string message)
    {
        gcAfterTrade=null;
        deliveryNotice=gcTourMessage=message;
    }

    private void TickGcAfterTrade(DateTimeOffset now)
    {
        if(gcAfterTrade is not {} follow || now<gcAfterCheck)return;
        gcAfterCheck=now.AddMilliseconds(400);
        var choice=follow.Accepted;
        var offer=choice.Offer;
        if(!VoyagesPaired || choice.Pairing!=config.PairingKey || choice.Pairing!=ventureScope ||
            offer.Reset!=GcRequestPolicy.NextReset(now.ToUnixTimeSeconds()) || deliveryRun.Length!=0 ||
            menuDelivery!=null || roundAction.Length!=0 || gcRoundDraft!=null || GcTourActive)
        {CancelGcAfterTrade("GC turn-ins cancelled · day, pairing or active work changed.");return;}
        if(fleetRun!=null || fleetTour!=null || fleetWatch?.Preparing==true)
        {
            gcAfterTrade=follow with{Until=now.AddMinutes(3)};
            return;
        }
        if(now>=follow.Until)
        {CancelGcAfterTrade("GC turn-ins could not start. Review GC requests in Organizer.");return;}
        if(!Player.IsLoaded || character!=Player.ContentId || TraderRunning || GcDeliveryActive ||
            VentureBusy || WorkshopUiBusy || GcCapturePending || GcRequestTurnInBusy || VentureDuty(true) ||
            VisibleFollowAddon("GrandCompanySupplyList") || VisibleFollowAddon("ContentsInfoDetail") ||
            VisibleFollowAddon("Request") || VisibleFollowAddon("GrandCompanySupplyReward") ||
            VisibleFollowAddon("SelectYesno") || WorkflowTravelActive() || NavigationArrivalPending(now) ||
            VentureStartBlocker(false,false,now,out _)!=null)return;
        var current=CurrentSharedCharacter();
        var person=config.SharedRoster?.People.FirstOrDefault(p=>p.Characters.Any(c=>c.Id==choice.Source));
        if(current==null || CurrentLoginServiceAccount()<0)return;
        if(current.ContentId!=Player.ContentId.ToString() || person==null ||
            CurrentDeliveryAccount()!=offer.Account || current.GameAccountKey!=follow.Fingerprint ||
            !person.Characters.Any(c=>c.Id==current.Id) || CurrentLoginServiceAccount()!=roundServiceSlot)
        {CancelGcAfterTrade("GC turn-ins cancelled · check the character and service account.");return;}
        var targets=person.Characters.Where(c=>person.Id+"/"+c.AccountId==offer.Account &&
            c.GameAccountKey==follow.Fingerprint && offer.Requests.ContainsKey(c.ContentId)).ToArray();
        if(targets.Length!=offer.Requests.Count || targets.Select(t=>t.ContentId).Distinct().Count()!=targets.Length ||
            targets.Select(t=>t.Id).Distinct().Count()!=targets.Length)
        {CancelGcAfterTrade("GC recipients changed. Review the selected characters.");return;}
        var lists=new Dictionary<string,GcTourList>();
        foreach(var target in targets)
        {
            var rows=offer.Resolve(target.ContentId,GcSnapshot(target.Id),now.ToUnixTimeSeconds());
            if(rows==null){CancelGcAfterTrade($"GC requests changed for {target.Name}. Review today's list.");return;}
            if(rows.Length>0)lists[target.Id]=new(target.ContentId,target.AccountId,target.World,rows);
        }
        if(lists.Count==0)
        {
            CancelGcAfterTrade("Delivery finished · all selected GC requests already complete.");
            ResumeGcGarden(follow.Garden);
            return;
        }
        var tour=new GcTour(ventureScope,offer.Reset,offer.Hq,lists,follow.Garden,follow.Fingerprint);
        RequestVentures(person,targets.Where(c=>lists.ContainsKey(c.Id)),action:SupplyAction.GcRequests,daily:tour);
        if(ventureRequest?.Daily!=tour)return;
        gcAfterTrade=null;
        deliveryNotice=gcTourMessage=$"Delivery finished · starting GC turn-ins for {lists.Count} characters.";
    }

    private void ResumeGcGarden(string id)
    {
        if(id.Length>0 && adventureBoards.FirstOrDefault(b=>b.Id==id) is {} board)StartTendAdventure(board);
    }
}
