namespace EquinoxCompanion;
internal enum RetainerPage { Menu, ChooseClass, ExplainClass, ClassResult, StarterResult, VentureMenu, VentureSent, VentureReturn }

internal static class RetainerMenuPolicy
{
    internal static string Plain(string? line)=>string.Join(" ",(line??"").Split((char[]?)null,StringSplitOptions.RemoveEmptyEntries));

    internal static bool TalkOwner(ulong expected,ulong selected,ulong active,bool atBell,bool otherWindow)=>
        expected!=0 && expected==selected && expected==active && atBell && !otherWindow;

    internal static bool RefreshClass(int step,int chosen,int observed,bool ready,bool menu,bool refreshed,
        TimeSpan elapsed)=>step==3 && chosen>0 && (observed==0 || observed==chosen && !ready) &&
        menu && !refreshed && elapsed>=TimeSpan.FromSeconds(3);

    // These pages can arrive a menu transition late, including during a different
    // retainer operation. A choice, reset or transaction never qualifies here.
    internal static bool Notice(int job,string name,string? line,IReadOnlyDictionary<string,string> labels)
    {
        string text=Plain(line);
        if(text.Length==0 || string.IsNullOrWhiteSpace(name))return false;
        if(Introduction(text,labels))return true;
        if(job<=0)return false;
        bool Match(string key)=>labels.TryGetValue(key,out var value) && text==Plain(value);
        return Match("RECOMMEND_JOB_CHANGE") || Match("SUGGEST_JOB_CHANGE") ||
            Match("FORTUNE_TASK_UNLOCK_1") || Match("FORTUNE_TASK_UNLOCK_2") ||
            Match("FIRST_COMPLETED_2") || text==$"{name} has completed a venture!" ||
            Match("TUTORIAL_EQUIP_1") || Match("TUTORIAL_EQUIP_2") ||
            Match("TUTORIAL_FIRST_CLASS_2") || Match("TUTORIAL_FIRST_CLASS_3") ||
            Match("TUTORIAL_SECOND_CLASS_2");
    }

    internal static RetainerPage PreparationPage(int step)=>step switch
    {
        1=>RetainerPage.ChooseClass,2=>RetainerPage.ExplainClass,
        3=>RetainerPage.ClassResult,4=>RetainerPage.StarterResult,_=>RetainerPage.Menu
    };

    // This informational Talk line has no speaker. It is never a menu action.
    internal static bool AdvancedJobNotice(ulong expected, ulong selected, ulong active, bool atBell,
        bool otherWindow, string? speaker, string? line)
    {
        if (!TalkOwner(expected,selected,active,atBell,otherWindow) ||
            !string.IsNullOrWhiteSpace(speaker) || string.IsNullOrWhiteSpace(line)) return false;
        const string notice = "Your retainer is qualified to be trained in more advanced traditions. Select Assign retainer a job to proceed.";
        return Plain(line) == notice;
    }

    internal static bool ClassConfirmation(string? line,string name,string title)=>
        !string.IsNullOrWhiteSpace(name) && !string.IsNullOrWhiteSpace(title) &&
        new[]{"a","an"}.Any(article=>Plain(line).Equals(
            $"{name} will become {article} {title}. Are you certain you wish to proceed?",StringComparison.OrdinalIgnoreCase));

    internal static bool Introduction(string? line,IReadOnlyDictionary<string,string> labels)
    {
        var text=Plain(line);
        if(text.Length==0)return false;
        for(int i=1;i<=3;i++)
            if(labels.TryGetValue("TUTORIAL_INTRO_"+i,out string? intro) && text==Plain(intro))return true;
        return false;
    }

    // Keys identify individual, informational pages in the game's retainer dialogue sheet.
    // The localized text must match in full. No menu choice or confirmation is in this list.
    internal static bool Information(RetainerPage page,int job,int chosen,string name,string title,
        string? line,IReadOnlyDictionary<string,string> labels)
    {
        var text=Plain(line);
        if(text.Length==0 || string.IsNullOrWhiteSpace(name))return false;
        bool Is(string key)=>labels.TryGetValue(key,out var value) && text==Plain(value);
        bool Series(string prefix,int start,int end)
        {
            for(int i=start;i<=end;i++)if(Is(prefix+i))return true;
            return false;
        }
        if((chosen==0 || job==0 || job==chosen) && Notice(job,name,text,labels))return true;
        if(page==RetainerPage.Menu)return false;
        if(page==RetainerPage.ChooseClass)
            return job==0 && chosen>0 && (Series("TUTORIAL_CLASS_",1,4) || Is("CLASS_EXPLAIN_START"));
        if(page==RetainerPage.ExplainClass)
        {
            if(job!=0)return false;
            return chosen switch
            {
                1 or 2 or 3 or 4 or 5 or 6 or 7 or 26 or 29=>Is("CLASS_EXPLAIN_BATTLE") ||
                    text=="As a Disciple of War or Magic, your retainer will be able to undertake hunting and field exploration ventures.",
                16=>Is("CLASS_EXPLAIN_MINER"),17=>Is("CLASS_EXPLAIN_BOTANIST"),18=>Is("CLASS_EXPLAIN_FISHER"),
                _=>false
            };
        }
        if(page==RetainerPage.ClassResult)
        {
            if(chosen<=0 || job!=0 && job!=chosen || string.IsNullOrWhiteSpace(title))return false;
            // The game can display the result before its class field updates.
            return new[]{"a","an"}.Any(a=>text.Equals($"{name} has become {a} {title}!",StringComparison.OrdinalIgnoreCase)) ||
                Series("TUTORIAL_FIRST_CLASS_",2,3) || Is("TUTORIAL_SECOND_CLASS_2") ||
                Series("TUTORIAL_CLASS_RESET_",1,2) || Series("TUTORIAL_EQUIP_",1,2);
        }
        if(job<=0)return false;
        return page switch
        {
            RetainerPage.StarterResult=>job==chosen && (text==$"You have equipped a main arm to {name}!" ||
                Series("TUTORIAL_FIRST_WEAPON_",2,3)),
            RetainerPage.VentureMenu=>Series("ABOUT_VENTURES_",1,6) || Series("ABOUT_FORTUNE_TASK_",1,4),
            RetainerPage.VentureSent=>text==$"You have assigned {name} a venture!" || Series("FIRST_VENTURE_",2,6),
            RetainerPage.VentureReturn=>text==$"{name} has gained experience for completing a venture!" ||
                Series("TUTORIAL_FINISHED_",2,4) || Series("FORTUNE_TASK_UNLOCK_",1,2),
            _=>false
        };
    }

    // Match the localized action, ignoring the game's trailing inventory/gil
    // counter. Never accept an arbitrary action prefix (e.g. Withdraw and sell).
    internal static string Normalize(string text)
    {
        var value=text.Trim();
        // Addon labels contain the static action; SelectString appends a live
        // parenthesised counter. Handle full-width punctuation in localized UI.
        foreach(var pair in new[]{('(',')'),('（','）')}){
            var start=value.LastIndexOf(pair.Item1);
            if(start>0&&value.EndsWith(pair.Item2)&&value.AsSpan(start).IndexOfAny(':','：')>=0)
                value=value[..start].TrimEnd();
        }
        return string.Join(" ",value.TrimEnd('.', '。').Split((char[]?)null,StringSplitOptions.RemoveEmptyEntries));
    }
    internal static bool Matches(string? actual,string? expected)=>!string.IsNullOrWhiteSpace(expected)&&Normalize(actual??"").Equals(Normalize(expected),StringComparison.OrdinalIgnoreCase);
    internal static bool SelectedMenu(ulong expected,ulong selected,ulong active,bool atBell,IEnumerable<string> entries,string items,string gil)=>expected!=0&&expected==selected&&expected==active&&atBell&&entries.Any(x=>Matches(x,items))&&entries.Any(x=>Matches(x,gil));
    internal static bool ClassOptionMissing(IReadOnlyList<string> entries,string items,string gil,string quit,string assign)=>
        !string.IsNullOrWhiteSpace(assign) && entries.Any(x=>Matches(x,items)) && entries.Any(x=>Matches(x,gil)) &&
        entries.Any(x=>Matches(x,quit)) && !entries.Any(x=>Matches(x,assign));
}

