namespace EquinoxCompanion;
public enum NativeTravelStage { Gateway, AetheryteMenu, WorldList, WorldConfirm, WorldQueue, Logout, CharacterMenu, VisitIntro, Destination, TransferConfirm, TransferWait, Login }
public enum LoginTravelRoute { Unavailable, LoginThenWorld, ReturnHome, TransferDc }
public static class NativeTravelPolicy
{
    // An explicit pre-queue refusal is distinct from a slow accepted transfer.
    internal static bool VisitRefused(NativeTravelStage stage,bool selecting,bool committed,string text)=>
        !committed && (stage==NativeTravelStage.WorldConfirm || stage==NativeTravelStage.WorldList && selecting) &&
        text.Trim().Equals("This World is experiencing congestion. Character movement is limited at this time.",StringComparison.OrdinalIgnoreCase);

    internal static bool VisitingAnotherWorld(uint home,uint target)=>home!=0 && target!=0 && home!=target;

    internal static bool RetryFixedVisit(string owner,bool refused,bool retried,bool committed,
        uint source,uint current,ulong expected,ulong actor,int service,int active,bool returningHome=false)=>
        (owner is ("shopping" or "house-entries" or "gc-requests" or "workshop-resume" or "event" or
            "housing" or "estate" or "delivery" or "bring" or "follow") || owner=="delivery-round" && returningHome) &&
        refused && !retried && !committed && source!=0 && source==current && expected!=0 && expected==actor &&
        service is >=0 and <=15 && service==active;

    public static LoginTravelRoute FromCharacterList(uint source,uint home,uint destination,uint sourceDc,uint homeDc,uint destinationDc,bool noLogin,uint sourceRegion=0,uint homeRegion=0,uint destinationRegion=0){
        if(source==0||home==0||destination==0||source==destination||sourceDc==0||homeDc==0||destinationDc==0)return LoginTravelRoute.Unavailable;
        if(sourceRegion!=0&&destinationRegion!=0&&UsesWorldVisit(sourceDc,destinationDc,sourceRegion,destinationRegion))
            return !noLogin?LoginTravelRoute.LoginThenWorld:destination==home?LoginTravelRoute.ReturnHome:LoginTravelRoute.Unavailable;
        if(noLogin&&homeRegion!=0&&destination!=home&&UsesWorldVisit(homeDc,destinationDc,homeRegion,destinationRegion))return LoginTravelRoute.Unavailable;
        if(noLogin&&destinationDc==homeDc&&destination!=home)return LoginTravelRoute.Unavailable;
        if(source!=home&&(destination==home||sourceDc!=destinationDc||noLogin&&homeDc!=destinationDc))return LoginTravelRoute.ReturnHome;
        return sourceDc!=destinationDc?LoginTravelRoute.TransferDc:noLogin?LoginTravelRoute.Unavailable:LoginTravelRoute.LoginThenWorld;
    }
    public static bool TransferBeforeLogin(uint source,uint destination,uint sourceDc,uint destinationDc)=>
        source!=0&&destination!=0&&source!=destination&&sourceDc!=0&&destinationDc!=0&&sourceDc!=destinationDc;
    public static bool AdoptAetheryteMenu(NativeTravelStage stage,bool aetheryte,uint id,float distance,int matchingChoices)=>
        stage==NativeTravelStage.Gateway&&aetheryte&&id is 2 or 8 or 9&&float.IsFinite(distance)&&distance is >=0 and <=20&&matchingChoices==1;
    public static bool HomeReturnSucceeded(NativeTravelStage stage,bool returning,bool committed,uint leg,uint home,string prompt)=>
        stage==NativeTravelStage.TransferWait&&returning&&committed&&home!=0&&leg==home&&
        System.Text.RegularExpressions.Regex.Replace(prompt,@"\s+"," ").Trim()=="Successfully returned to Home World.";
    public static bool DcArrivalReceipt(NativeTravelStage stage,bool committed,string prompt,string character,string home,string destination,string dc)
    {
        if(stage!=NativeTravelStage.TransferWait||!committed||string.IsNullOrWhiteSpace(character)||
           string.IsNullOrWhiteSpace(home)||string.IsNullOrWhiteSpace(destination)||string.IsNullOrWhiteSpace(dc))return false;
        // The home-world icon can disappear when the game text is decoded.
        var text=System.Text.RegularExpressions.Regex.Replace(prompt,@"\s+"," ").Trim();
        var suffix=$" has arrived safely on {destination} in the {dc} data center!";
        return text==character+home+suffix || text==character+" "+home+suffix || text==character+suffix;
    }
    public static bool HomeReturnRejected(NativeTravelStage stage,bool returning,string prompt)=>
        returning && stage is NativeTravelStage.VisitIntro or NativeTravelStage.Destination or NativeTravelStage.TransferConfirm or NativeTravelStage.TransferWait &&
        System.Text.RegularExpressions.Regex.Replace(prompt,@"\s+"," ").Trim()=="Unable to return to Home World. [1000]";
    public static string Progress(NativeTravelStage stage)=>stage switch {
        NativeTravelStage.Gateway=>"1/5",NativeTravelStage.AetheryteMenu=>"2/5",NativeTravelStage.WorldList=>"3/5",NativeTravelStage.WorldConfirm=>"4/5",NativeTravelStage.WorldQueue=>"5/5",
        NativeTravelStage.Logout=>"1/7",NativeTravelStage.CharacterMenu=>"2/7",NativeTravelStage.VisitIntro=>"3/7",NativeTravelStage.Destination=>"4/7",NativeTravelStage.TransferConfirm=>"5/7",NativeTravelStage.TransferWait=>"6/7",_=>"7/7"};
    // Home region determines eligibility even while visiting Oceania.
    // Lodestone, 2026-12-01: NA and Europe can temporarily visit each other.
    public static bool RegionReachable(uint homeRegion,uint destinationRegion)=>
        homeRegion is >=1 and <=4 && destinationRegion is >=1 and <=4 &&
        (homeRegion==destinationRegion || destinationRegion==4 ||
         (homeRegion, destinationRegion) is (2, 3) or (3, 2));
    public static bool UsesWorldVisit(uint sourceDc,uint destinationDc,uint sourceRegion,uint destinationRegion)=>
        SameDataCenter(sourceDc,destinationDc)||sourceDc!=0&&destinationDc!=0&&sourceRegion is >=1 and <=4&&sourceRegion==destinationRegion;
    public static int ExactChoice(IReadOnlyList<string> labels,string expected){
        if(string.IsNullOrWhiteSpace(expected))return -1;
        var found=-1;
        for(var i=0;i<labels.Count;i++)if(string.Equals(labels[i].Trim(),expected,StringComparison.OrdinalIgnoreCase)){if(found>=0)return -1;found=i;}
        return found;
    }
    public static bool SameDataCenter(uint sourceDc,uint destinationDc)=>sourceDc!=0&&sourceDc==destinationDc;
    public static bool ReturnFirst(uint current,uint home,uint currentDc,uint destinationDc)=>current!=home&&currentDc!=destinationDc;
    public static bool ContinueDcFromHome(bool returning,uint leg,uint home,uint destination,uint homeDc,uint destinationDc)=>returning&&leg==home&&destination!=home&&homeDc!=0&&destinationDc!=0&&homeDc!=destinationDc;
    public static bool Arrival(ulong expected,ulong actual,uint destination,uint world,bool loading)=>expected!=0&&expected==actual&&destination==world&&!loading;
    public static bool TransferPrompt(string prompt,string character,string destination,string dc)=>
        character.Length>0&&destination.Length>0&&dc.Length>0&&prompt.Contains(character,StringComparison.Ordinal)&&prompt.Contains(destination,StringComparison.Ordinal)&&prompt.Contains(dc,StringComparison.Ordinal);
    public static bool PartyBlocksTravel(int members,bool hasPartyId,bool crossWorld,bool changingDc)=>
        crossWorld?changingDc:members>1||hasPartyId;
    public static bool LeavePartyPrompt(string prompt)=>prompt.Trim() is "Leave party?" or "Leave the party?";
    public static bool WorldPrompt(string prompt,string destination)
    {
        if(destination.Length==0)return false;
        var text=System.Text.RegularExpressions.Regex.Replace(prompt,@"\s+"," ").Trim();
        var question="Travel to "+destination+"?";
        return text==question||text==question+" Please be advised you must be playing solo or in a cross-world party for your transfer to be processed.";
    }
}

// Lives on the original trip. Its travel deadline, cancellation and World
// availability checks stay active while the game rebuilds the title screen.
internal sealed class HomeReturnRetry
{
    internal int Attempts { get; private set; }
    internal DateTimeOffset RetryAt { get; private set; }
    internal bool Waiting => RetryAt != default;

    internal bool CanDismiss(NativeTravelStage stage,bool returning,bool succeeded,uint leg,uint home,string message) =>
        !Waiting && !succeeded && home!=0 && leg==home &&
        NativeTravelPolicy.HomeReturnRejected(stage,returning,message);

    internal void Dismissed(DateTimeOffset now)
    {
        if(Waiting)return;
        Attempts++;
        RetryAt=now.AddSeconds(Attempts switch { 1=>5, 2=>10, 3=>20, _=>30 });
    }

    internal bool Resume(DateTimeOffset now,bool dialogVisible)
    {
        if(!Waiting || dialogVisible || now<RetryAt)return false;
        RetryAt=default;
        return true;
    }
}

internal enum TravelContextAction { Use, Wait, Reopen, Stop }
internal sealed class TravelContextRecovery
{
    public int Retries { get; private set; }
    public DateTimeOffset RequestedAt { get; private set; }
    public void Requested(DateTimeOffset now)=>RequestedAt=now;
    public void Reset(){Retries=0;RequestedAt=default;}
    public TravelContextAction Check(bool visible,bool sent,ulong hovered,ulong expected,DateTimeOffset now)
    {
        if(visible&&sent&&expected!=0&&hovered==expected)return TravelContextAction.Use;
        if(sent&&now-RequestedAt<TimeSpan.FromSeconds(2))return TravelContextAction.Wait;
        return ++Retries<=3?TravelContextAction.Reopen:TravelContextAction.Stop;
    }
}

internal sealed class TravelLoginListGate
{
    private int previousRow = -1;
    private DateTimeOffset first, last;

    public bool Ready(int row, DateTimeOffset now)
    {
        if (row < 0 || row != previousRow || now - last > TimeSpan.FromSeconds(1))
            first = now;
        previousRow = row;
        last = now;
        return row >= 0 && now - first >= TimeSpan.FromSeconds(2);
    }

    public static bool IsNamedLoginPrompt(string text, string name) =>
        !string.IsNullOrWhiteSpace(name) &&
        text.Split(new[] { '\r', '\n' }, 2)[0].Trim() == $"Logging in with {name}.";
}
