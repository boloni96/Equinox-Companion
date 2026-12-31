using Dalamud.Bindings.ImGui;
using Dalamud.Game.ClientState.Conditions;

namespace EquinoxCompanion;
public sealed partial class Plugin
{
    // Losing the route's verified character is different from a slow menu.
    // Only continue from the original owner on the same paired route.
    private bool OwnsVentureRoute(VRun run)=>
        Player.IsLoaded && Player.ContentId==run.Owner && VoyagesPaired &&
        CurrentSharedCharacter() is {} actor &&
        config.SharedRoster?.People.FirstOrDefault(p=>p.Id==run.Request.Person) is {} person &&
        AutoVisitHistory.CanContinue(person,run.Origin,actor,run.Owner) &&
        (run.Returning || person.Characters.Any(c=>AutoVisitHistory.SameLogin(run.Target,c)));

    private void RetryVentureHome(VRun run,DateTimeOffset now,string reason)
    {
        var delay=VentureRecoveryPolicy.ReturnDelay(run.HomeRetries++);
        run.Go(VStage.Prepare,now,180);
        run.HomeSwitchStarted=true;
        run.Next=now+delay;
        run.Deadline+=delay;
        ventureStatus=$"Returning to {run.Origin.Name} · retry in {delay.TotalSeconds:0}s · {reason}";
        VentureNote(run.Origin.Name,ventureStatus);
    }

    private bool RecoverVentureTimeout(VRun run,DateTimeOffset now,string reason,bool blocked=false)
    {
        if(run.Request.Action!=SupplyAction.Normal || run.Request.AtBell)return false;
        bool changing=!Player.IsLoaded || Conditions[ConditionFlag.LoggingOut] ||
            Conditions[ConditionFlag.BetweenAreas] || Conditions[ConditionFlag.BetweenAreas51] ||
            run.Stage==VStage.Switch && assignedLogin?.Target.Id==run.Target.Id;
        // A login can finish on the exact tick the route clock runs out.
        // Let the existing Switch branch verify the target and adopt its ID.
        bool landed=run.Stage==VStage.Switch && !changing && CurrentSharedCharacter() is {} actor &&
            actor.ContentId==Player.ContentId.ToString() && AutoVisitHistory.SameLogin(run.Target,actor);
        bool prompt=blocked || VisibleFollowAddon("Talk") || VisibleFollowAddon("SelectOk") ||
            VisibleFollowAddon("SelectYesno") || VisibleFollowAddon("Request") ||
            VisibleFollowAddon("GrandCompanySupplyReward") || VisibleFollowAddon("ShopExchangeCurrencyDialog");
        var action=VentureRecoveryPolicy.Timeout(run.Request.Action,run.Request.AtBell,
            changing || landed || OwnsVentureRoute(run),run.Stage,run.Returning,changing || landed,prompt);
        switch(action)
        {
            case VentureTimeoutAction.Stop:return false;
            case VentureTimeoutAction.Wait:
                run.Deadline=now.AddSeconds(30);
                run.Next=now.AddSeconds(1);
                if(prompt && run.Visit is {} waiting)waiting.Changed=now;
                run.TimingHold=prompt?"Game window":"Waiting for game";
                if(!blocked)ventureStatus=prompt?$"{run.Target.Name} · waiting for the open prompt to clear":
                    $"{run.Target.Name} · waiting for {run.Stage}";
                return true;
            case VentureTimeoutAction.Home:
                RetryVentureHome(run,now,reason);
                return true;
        }

        if(run.Stage==VStage.Travel && run.Location<2 && (estateTrip!=null || estateHomeReturn!=null))
            StopEstateTravel("Venture travel timed out");
        if(run.Visit is {Npc:>0} visit && Targets.Target?.GameObjectId==visit.Npc)
        {
            string addon=visit.Delivery?"GrandCompanySupplyList":"GrandCompanyExchange";
            if(VisibleFollowAddon(addon))CloseSellerAddon(addon);
            else if(VisibleFollowAddon("SelectString"))CloseSellerAddon("SelectString");
        }
        if(run.PriceCheck!=null)ventureMarket.Cancel();
        if(AtSummoningBell && run.Territory==Client.TerritoryType)
            run.ExitRetainer=run.Posting?.Retainer.Id ?? run.Equipment?.Retainer ?? run.Retainer;
        // Gear, shop and listing holds were persisted before submission. Keep
        // them. A fresh bell check, never this timed-out callback, handles a
        // delayed assignment. Do not try to buy supplies again on the way out.
        run.Equipment=null;
        run.Selection=null;
        run.Merge=null;
        run.BeforeLoot=null;
        run.RecheckGear=false;
        run.Supplied=true;
        run.SupplyAfterPost=run.PendingDelivery=run.CleanupDue=false;
        var note=reason+(VS.Review.Contains(run.Target.Id)?" · transaction held for review":"");
        SkipVentureStop(run,now,note);
        ventureStatus=run.Target.Name+" · deferred · "+note;
        return true;
    }
}

public sealed partial class Plugin
{
    private void SaveVentureProgress(VRun run,DateTimeOffset now,bool finished=false)
    {
        if(!AutoVentureTour(run.Request))return;
        var pending=run.Stops.Concat(run.Deferred.Values).DistinctBy(c=>c.Id).Select(VentureStopKey.For).ToArray();
        ventureBook.Route=finished && pending.Length==0?null:
            new(run.Request.Person,VentureStopKey.For(run.Origin),pending,now);
        ventureDirty=true;
    }

    private void DrawVentureProgress(SharedPerson person,SharedCharacter current)
    {
        if(ventureBook.Route is not {} saved || saved.Person!=person.Id || saved.Origin==null ||
            saved.Remaining==null || VentureBusy || ventureWatcher.Length!=0)return;
        int count=saved.Remaining.Length;
        ImGui.TextDisabled($"Saved · {count} left · return to {saved.Origin.Name} · {saved.At.ToLocalTime():dd MMM HH:mm}");
        bool valid=Player.IsLoaded && current.ContentId==Player.ContentId.ToString() && saved.Verify(person)!=null;
        ImGui.BeginDisabled(!valid);
        if(ImGui.SmallButton(count==0?"Resume return":"Resume Auto Ventures") && valid)
        {
            var ids=saved.Remaining.Select(k=>k.Id).ToHashSet();
            RequestVentures(person,person.Characters.Where(c=>ids.Contains(c.Id)));
            if(ventureRequest is {} request)ventureRequest=request with{Checkpoint=saved};
        }
        ImGui.EndDisabled();
        if(ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
            ImGui.SetTooltip(valid?"Recheck remaining orders and return to the original login. Unverified receipts stay on hold. Always ON stays off.":
                "Check the saved logins before resuming.");
        ImGui.SameLine();
        if(ImGui.SmallButton("Forget route"))
        {
            ventureBook.Route=null;
            ventureDirty=true;
        }
    }
}
