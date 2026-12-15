using EquinoxCompanion;

internal static class VentureAccessTests
{
    [System.Runtime.CompilerServices.ModuleInitializer]
    internal static void Run()
    {
        static void Check(bool ok,string reason)
        {
            if(!ok)throw new InvalidOperationException(reason);
        }

        Check(VentureBellPolicy.Access(false,true,_=>throw new Exception("journal not loaded"))==VentureAccess.Unknown,
            "no reads during loading");
        Check(VentureBellPolicy.Access(true,false,_=>false)==VentureAccess.Unknown &&
            VentureBellPolicy.Access(true,false,_=>true)==VentureAccess.Unknown &&
            VentureBellPolicy.Access(true,true,id=>id==1431)==VentureAccess.Locked,
            "wait for the new character before trusting journal progress");
        foreach(uint city in new uint[]{1432,1433,1434})
            Check(VentureBellPolicy.Access(true,true,id=>id==city)==VentureAccess.Unlocked,
                "each city route unlocks Retainer Ventures");
        Check(VentureBellPolicy.UnlockSummary([])=="" &&
            VentureBellPolicy.UnlockSummary(["One","Two"]).Contains("2 need An Ill-conceived Venture"),
            "show locked characters in the final summary");
        var supplies=new VentureSupplies();
        supplies.VentureQuestNeeded.Add("a");
        var copy=supplies.Copy();
        copy.VentureQuestNeeded.Remove("a");
        Check(supplies.VentureQuestNeeded.SetEquals(["a"]),"isolate unlock observations");

        const string live="Verifying Next Member @ Home on service account 2.";
        Check(VentureBellPolicy.SwitchStatus("Next Member","Home",false,live,null)==live &&
            VentureBellPolicy.SwitchStatus("Next Member","Home",false,"Checking Home…",null)=="Next Member · Checking Home…" &&
            VentureBellPolicy.SwitchStatus("Next Member","Home",true,live,null)=="Returning · "+live &&
            VentureBellPolicy.SwitchStatus("Next Member","Home",false,null,null)=="Loading Next Member @ Home" &&
            VentureBellPolicy.SwitchStatus("Next Member","Home",false,null,"World offline")=="Next Member · World offline",
            "show the live login, return, loading or failure for the active character");
        supplies.Review.Add("legacy");
        supplies.BeginReview("vendor","Buy one item",vendor:true);
        supplies.BeginReview("other","Withdraw gil");
        Check(supplies.ReviewMessage("legacy").Contains("no saved details") &&
            supplies.ReviewMessage("vendor").Contains("Vendor purchase") &&
            supplies.ReviewMessage("other").Contains("Preparation") &&
            !supplies.ReviewMessage("other").Contains("Expert Delivery") &&
            supplies.ReviewMessage("clear")=="" && supplies.Review.Count==3,
            "review messages preserve holds and distinguish old and vendor transactions");
        Console.WriteLine("PASS live venture switch status and transaction review messages");

        const string items="Entrust or withdraw items.",gil="Entrust or withdraw gil.",quit="Quit.",assign="Assign retainer class.";
        string[] menu=[items+" (Slots filled: 84)",gil+" (Gil entrusted: 0\uE049)","Sell items.",quit];
        Check(RetainerMenuPolicy.ClassOptionMissing(menu,items,gil,quit,assign) &&
            !RetainerMenuPolicy.ClassOptionMissing([..menu,assign],items,gil,quit,assign) &&
            !RetainerMenuPolicy.ClassOptionMissing(menu[..2],items,gil,quit,assign) &&
            !RetainerMenuPolicy.ClassOptionMissing([items,"Other",quit],items,gil,quit,assign) &&
            !RetainerMenuPolicy.ClassOptionMissing(menu,items,gil,quit,""),
            "skip only a confirmed retainer main menu missing the localized class action");

        Check(VentureBellPolicy.NextCharacter(10,null)==VentureContinuation.Wait &&
            VentureBellPolicy.NextCharacter(10,false)==VentureContinuation.Continue &&
            VentureBellPolicy.NextCharacter(10,true)==VentureContinuation.Submarines &&
            VentureBellPolicy.NextCharacter(0,null)==VentureContinuation.Continue,
            "an in-progress fleet refresh preserves the queue, due voyages still take priority");

        var start=DateTimeOffset.UnixEpoch.AddHours(1);
        var later=start.AddSeconds(15);
        var deadline=start.AddMinutes(5);
        var verified=new WorldAvailability(start.AddSeconds(-175),new(){["Home"]=true});
        var offline=new WorldAvailability(later,new(){["Home"]=false});
        Check(verified.IsFresh(start) && !verified.IsFresh(later) &&
            WorldAvailability.ForLogin(null,verified,later,deadline)==null &&
            WorldAvailability.ForLogin(verified,verified,later,deadline)==verified &&
            WorldAvailability.ForLogin(verified,null,later,deadline)==verified &&
            WorldAvailability.ForLogin(verified,null,deadline,deadline)==null,
            "carry status only for an already verified switch until its deadline");
        Check(WorldAvailability.ForLogin(verified,offline,later,deadline)==offline &&
            WorldAvailability.ForLogin(offline,verified,later,deadline)==offline &&
            WorldAvailability.ForLogin(offline,null,later.AddMinutes(4),deadline)==offline,
            "a newer offline report wins and cannot be replaced by a stale online result");
        Console.WriteLine("PASS venture access, retainer menu, scan queue and assigned login status");
    }
}
