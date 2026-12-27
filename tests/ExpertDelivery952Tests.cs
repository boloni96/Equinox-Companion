using System.Runtime.CompilerServices;
using EquinoxCompanion;
using Step=EquinoxCompanion.ExpertDeliveryScan.Step;

internal static class ExpertDelivery952Tests
{
    [ModuleInitializer] internal static void Run()
    {
        static void Check(bool ok,string reason){
            if(!ok)throw new InvalidOperationException("Expert Delivery list · "+reason);
        }
        var scan=new ExpertDeliveryScan();
        var start=DateTimeOffset.FromUnixTimeSeconds(1798352578);
        DateTimeOffset At(int ms)=>start.AddMilliseconds(ms);
        ExpertDeliveryScan.Page Page(int top,int ms)=>scan.Inspect(13,13,top,5,8,At(ms));
        Check(Page(8,0).Action==Step.Wait && Page(8,120) is {Action:Step.Scroll,First:0},
            "reopen at bottom goes to the first item");
        Check(Page(8,200).Action==Step.Wait && Page(8,500) is {Action:Step.Scroll,First:0},
            "delayed movement retries the same request");
        Check(Page(0,520).Action==Step.Wait && Page(0,630) is {Action:Step.Read,First:0,End:5},
            "only read settled rows");
        Check(!scan.Exhausted(At(630)) && Page(0,650) is {Action:Step.Scroll,First:5},
            "continue at the first unread item");
        Check(Page(7,710).Action==Step.Wait && Page(7,1050) is {Action:Step.Scroll,First:5},
            "never skip unseen rows");
        Check(Page(4,1070).Action==Step.Wait && Page(4,1190) is {Action:Step.Read,First:4,End:9},
            "overlapping pages are safe");
        Check(!scan.Exhausted(At(1190)) && Page(4,1210) is {Action:Step.Scroll,First:9},
            "advance by actual coverage");
        Check(Page(8,1250).Action==Step.Wait && Page(8,1370) is {Action:Step.Read,End:13} &&
            !scan.Exhausted(At(1370)) && Page(8,1800) is {Action:Step.Scroll,First:0},
            "verify remaining items from the top");
        scan.Reasons[37789]="old";
        Check(scan.Inspect(12,13,7,5,7,At(1820)).Action==Step.Wait &&
            scan.Inspect(12,12,7,5,7,At(1900)).Action==Step.Wait && scan.Reasons.Count==0 &&
            scan.Inspect(12,12,7,5,7,At(2020)) is {Action:Step.Scroll,First:0},
            "after delivery, wait for the new count and forget stale evidence");
        scan.Reset();
        Check(scan.Inspect(2,2,0,6,0,At(2100)).Action==Step.Wait &&
            scan.Inspect(2,2,0,6,0,At(2200)) is {Action:Step.Read,First:0,End:2} &&
            !scan.Exhausted(At(2200)) && scan.Inspect(2,2,0,6,0,At(2300)).Action==Step.Wait &&
            scan.Inspect(2,2,0,6,0,At(2600)).Action==Step.Read && scan.Exhausted(At(2600)),
            "two remaining items get one bounded recheck");
        scan.Reset();
        Check(scan.Inspect(0,0,0,0,0,At(3000)).Action==Step.Wait &&
            scan.Inspect(0,0,0,0,0,At(3110)).Action==Step.Read && !scan.Exhausted(At(3110)) &&
            scan.Inspect(2,2,0,5,0,At(3230)).Action==Step.Wait &&
            scan.Inspect(2,2,0,5,0,At(3350)) is {Action:Step.Read,End:2},
            "a briefly empty list can still populate");
        const string gloves="Rinascita Gloves of Healing", legs="Rinascita Poleyns of Maiming";
        Check(VentureReceiptPolicy.DeliveryName(gloves,["Rinascita Gloves\nof Healing"]) &&
            VentureReceiptPolicy.DeliveryName(legs,[legs]) && !VentureReceiptPolicy.DeliveryName(gloves,[legs]) &&
            !VentureReceiptPolicy.DeliveryName(legs,["Augmented "+legs]) &&
            !VentureReceiptPolicy.DeliveryName(gloves,[gloves],legs),"exact names and confirmation dialog");
        Check(ExpertDeliveryScan.Summary(4,2)=="Expert Delivery · 2 delivered · 2 kept · see Activity" &&
            ExpertDeliveryScan.Summary(2,0)=="Expert Delivery · 0 delivered · 2 kept · see Activity" &&
            ExpertDeliveryScan.Summary(2,2)=="Expert Delivery · 2 delivered · 0 kept","hand-in counts");
        Console.WriteLine("PASS 952 Expert Delivery · list refresh, skipped pages, Rinascita verification and results");
    }
}
