using System.Runtime.CompilerServices;
using EquinoxCompanion;

internal static class WorkshopConfirmation1021Tests
{
    [ModuleInitializer] internal static void Run()
    {
        int checks=0;
        void Check(bool result,string reason)
        {
            if(!result)throw new InvalidOperationException("Workshop confirmation · "+reason);
            checks++;
        }
        const string frame="Whale-class Pressure Hull Frame";
        const string frames="whale-class pressure hull frames";
        const string recorded="Contribute a whale-class pressure hull frame to\r\nthe company project?";
        bool Whale(string prompt,int size=1)=>WorkshopPolicy.ContributionPrompt(prompt,size,frame,frames);
        Check(Whale(recorded),"one frame with wrapped prompt");
        Check(Whale($"Contribute 1 {frame} to the company project?"),"numeric single");
        Check(Whale($"Contribute 3 {frames} to the company project?",3),"numeric plural");
        Check(WorkshopPolicy.ContributionPrompt("Contribute an unkiu-class bow frame to the company project?",
            1,"Unkiu-class Bow Frame","unkiu-class bow frames"),"an before a vowel");
        Check(WorkshopPolicy.ContributionPrompt("Contribute a length of cedar lumber to the company project?",
            1,"Cedar Lumber","lengths of cedar lumber","length of cedar lumber"),"singular unit");
        Check(WorkshopPolicy.ContributionPrompt("Contribute 3 lengths of cedar lumber to the \r\ncompany project?",
            3,"Cedar Lumber","lengths of cedar lumber"),"wrapped plural unit");
        Check(WorkshopPolicy.ContributionPrompt("Contribute 3 galvanized garlond steel to the company project?",
            3,"Galvanized Garlond Steel",""),"unchanged material name");
        Check(!Whale(recorded,8),"bag count is not the set size");
        Check(!Whale(recorded,0),"invalid set size");
        Check(!Whale($"Contribute 2 {frames} to the company project?"),"wrong quantity");
        Check(!Whale($"Contribute 30 {frames} to the company project?",3),"numeric prefix");
        Check(!Whale($"Contribute a {frames} to the company project?"),"article with plural");
        Check(!Whale(recorded.Replace("whale-class","shark-class")),"wrong class");
        Check(!Whale(recorded.Replace(" frame","")),"hull instead of frame");
        Check(!WorkshopPolicy.ContributionPrompt(recorded,1,"Whale-class Pressure Hull","whale-class pressure hulls"),
            "frame instead of hull");
        Check(!Whale(recorded.Replace("whale-class","modified whale-class")),"longer item name");
        Check(!Whale(recorded.Replace("company project","different project")),"wrong destination");
        Check(!Whale(recorded+" Continue?"),"extra question");
        Check(!Whale("Do you really want to trade a high-quality item?"),"separate HQ warning");
        Check(!WorkshopPolicy.ContributionPrompt(recorded,1,"",""),"no item identity");
        Console.WriteLine($"PASS Companion 1021 · {checks} workshop confirmation checks");
    }
}
