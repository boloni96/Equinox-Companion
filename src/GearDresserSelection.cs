namespace EquinoxCompanion;

internal enum DresserCheck { Hidden, Disabled, Unchecked, Checked }
internal enum DresserPromptAction { Wait, Check, Confirm, Reject }
internal enum DresserOutfitResult { Individual, Submitted, Declined }
internal enum DresserNextStep { Receipt, Keep, Full, NoPrism, Select }

internal static class GearDresserSelection
{
    internal static bool Matches(uint container,int slot,uint item,uint rowContainer,int rowSlot,uint rowItem)=>
        item>0&&container==rowContainer&&slot==rowSlot&&item%1000000==rowItem%1000000;

    internal static bool PromptCopy(uint container,int slot,string name,long shownContainer,long shownSlot,string shownName,bool hq=false)
    {
        if(slot<0 || container!=shownContainer || slot!=shownSlot || string.IsNullOrWhiteSpace(name))return false;
        var displayed=shownName.Trim();
        // Some prompts include the game HQ symbol after the localized name.
        if(hq && displayed.EndsWith('\uE03C'))displayed=displayed[..^1].TrimEnd();
        return string.Equals(name,displayed,StringComparison.Ordinal);
    }

    // An accepted outfit call has only one follow-up, even if the inventory
    // still looks unchanged. A refusal may fall back to a single selected copy.
    internal static DresserNextStep Individual(DresserOutfitResult outfit,bool present,int held,bool sameCopy,int free,int prisms)
    {
        if(outfit==DresserOutfitResult.Submitted || present && held==0)return DresserNextStep.Receipt;
        if(present || held!=1 || !sameCopy)return DresserNextStep.Keep;
        if(free<1)return DresserNextStep.Full;
        return prisms<1?DresserNextStep.NoPrism:DresserNextStep.Select;
    }

    // Only this warning belongs to individual glamour storage. A different
    // acknowledgement must never be inferred from a disabled Yes button.
    private const string Warning="Using a glamour prism on the selected item and placing it into the glamour dresser "+
        "will reset its spiritbond to 0% and condition to 100%, as well as remove customization including glamours, "+
        "dyes, crests, signatures, materia, and most aetherial bonuses. The item will also be bound to you upon removal. Proceed?";

    internal static DresserPromptAction Next(string label,string prompt,DresserCheck check,bool checkSent,bool yesEnabled)
    {
        if(label.Length==0 && check==DresserCheck.Hidden && !checkSent)
            return yesEnabled?DresserPromptAction.Confirm:DresserPromptAction.Wait;
        if(label!="Store as Glamour" || !NativeEventPolicy.Prompt(Warning,prompt))
            return DresserPromptAction.Reject;
        if(check==DresserCheck.Checked)
            return yesEnabled?DresserPromptAction.Confirm:DresserPromptAction.Wait;
        if(check==DresserCheck.Unchecked && !checkSent && !yesEnabled)return DresserPromptAction.Check;
        return DresserPromptAction.Wait;
    }
}
