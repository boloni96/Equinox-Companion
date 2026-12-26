using System.Runtime.CompilerServices;
using EquinoxCompanion;

internal static class DresserPromptTests
{
    [ModuleInitializer] internal static void Run()
    {
        const string warning="Using a glamour prism on the selected item and \r\nplacing it into the glamour dresser will reset its "+
            "\r\nspiritbond to 0% and condition to 100%, as well \r\nas remove customization including glamours, "+
            "\r\ndyes, crests, signatures, materia, and most \r\naetherial bonuses. The item will also be bound \r\nto you upon removal. Proceed?";
        const string label="Store as Glamour";
        static void Check(bool ok,string message)
        {
            if(!ok)throw new InvalidOperationException("Dresser prompt · "+message);
        }
        Check(GearDresserSelection.PromptCopy(3500,39,"Iron Lance",3500,39,"Iron Lance") &&
            !GearDresserSelection.PromptCopy(3500,39,"Iron Lance",3500,38,"Iron Lance") &&
            !GearDresserSelection.PromptCopy(3500,39,"Iron Lance",0,39,"Iron Lance") &&
            !GearDresserSelection.PromptCopy(3500,39,"Iron Lance",3500,39,"Iron Lance Replica") &&
            !GearDresserSelection.PromptCopy(3500,39,"Iron Lance",-1,-1,"Iron Lance"),
            "the displayed container, slot and exact item must all match");
        Check(GearDresserSelection.Next("",warning,DresserCheck.Hidden,false,true)==DresserPromptAction.Confirm &&
            GearDresserSelection.Next("",warning,DresserCheck.Hidden,false,false)==DresserPromptAction.Wait,
            "ordinary confirmation does not touch a hidden checkbox");
        Check(GearDresserSelection.Next(label,warning,DresserCheck.Unchecked,false,false)==DresserPromptAction.Check &&
            GearDresserSelection.Next(label,warning,DresserCheck.Unchecked,true,false)==DresserPromptAction.Wait &&
            GearDresserSelection.Next(label,warning,DresserCheck.Checked,true,false)==DresserPromptAction.Wait &&
            GearDresserSelection.Next(label,warning,DresserCheck.Checked,true,true)==DresserPromptAction.Confirm,
            "acknowledge once, then wait for the game to enable Yes");
        Check(GearDresserSelection.Next(label,warning,DresserCheck.Checked,false,true)==DresserPromptAction.Confirm &&
            GearDresserSelection.Next(label,warning,DresserCheck.Unchecked,true,true)==DresserPromptAction.Wait &&
            GearDresserSelection.Next(label,warning,DresserCheck.Disabled,false,false)==DresserPromptAction.Wait &&
            GearDresserSelection.Next(label,warning,DresserCheck.Hidden,false,false)==DresserPromptAction.Wait,
            "never toggle a checked, hidden or disabled control or submit while unchecked");
        Check(GearDresserSelection.Next(label,"Discard?",DresserCheck.Unchecked,false,false)==DresserPromptAction.Reject &&
            GearDresserSelection.Next("Proceed",warning,DresserCheck.Checked,true,true)==DresserPromptAction.Reject &&
            GearDresserSelection.Next("",warning,DresserCheck.Hidden,true,true)==DresserPromptAction.Reject,
            "reject changed prompts even after a check");
        Check(!GearStoragePolicy.DeliveryConfirmed(true,false) && !GearStoragePolicy.DeliveryConfirmed(false,true) &&
            GearStoragePolicy.DeliveryConfirmed(true,true),"storage requires both inventory and dresser evidence");
        Check(GearDresserSelection.PromptCopy(3203,28,"Wristwraps of Legend",3203,28,"Wristwraps of Legend \uE03C",true) &&
            GearDresserSelection.PromptCopy(3206,20,"Thavnairian Babouches",3206,20,"Thavnairian Babouches",true) &&
            !GearDresserSelection.PromptCopy(3206,20,"Thavnairian Babouches",3206,21,"Thavnairian Babouches",true) &&
            !GearDresserSelection.PromptCopy(3203,28,"Wristwraps of Legend",3203,28,"Wristwraps of Legend \uE03C") &&
            !GearDresserSelection.PromptCopy(3203,28,"Wristwraps of Legend",3203,28,"Wristwraps of Legend Replica \uE03C",true),
            "only the selected HQ copy can match an optional HQ suffix");
        static DresserNextStep AfterRefusal(bool present=false,int held=1,bool unchanged=true,int free=1,int prisms=1)=>
            GearDresserSelection.Individual(DresserOutfitResult.Declined,present,held,unchanged,free,prisms);
        Check(AfterRefusal()==DresserNextStep.Select &&
            AfterRefusal(free:0)==DresserNextStep.Full && AfterRefusal(prisms:0)==DresserNextStep.NoPrism &&
            AfterRefusal(unchanged:false)==DresserNextStep.Keep && AfterRefusal(held:2)==DresserNextStep.Keep &&
            AfterRefusal(held:0)==DresserNextStep.Keep && AfterRefusal(present:true)==DresserNextStep.Keep,
            "rejected outfits can use one slot only with a prism and an unchanged unique piece");
        Check(AfterRefusal(true,0,false,0,0)==DresserNextStep.Receipt &&
            GearDresserSelection.Individual(DresserOutfitResult.Submitted,false,1,true,1,1)==DresserNextStep.Receipt,
            "accepted or late-confirmed outfits cannot trigger a second deposit");
        Console.WriteLine("PASS outfit refusal, individual fallback, HQ selection and delayed storage receipt");
        Console.WriteLine("PASS Dresser prompt · exact copy, optional acknowledgement, delayed Yes and receipts");
    }
}
