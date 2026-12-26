namespace EquinoxCompanion;

internal enum DresserCheck { Hidden, Disabled, Unchecked, Checked }
internal enum DresserPromptAction { Wait, Check, Confirm, Reject }

internal static class GearDresserSelection
{
    internal static bool Matches(uint container,int slot,uint item,uint rowContainer,int rowSlot,uint rowItem)=>
        item>0&&container==rowContainer&&slot==rowSlot&&item%1000000==rowItem%1000000;

    internal static bool PromptCopy(uint container,int slot,string name,long shownContainer,long shownSlot,string shownName)=>
        slot>=0 && container==shownContainer && slot==shownSlot &&
        !string.IsNullOrWhiteSpace(name) && string.Equals(name,shownName.Trim(),StringComparison.Ordinal);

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
