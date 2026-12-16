namespace EquinoxCompanion;
internal static class IndependentDialoguePolicy
{
    // Match the entire localized menu before dispatching the intended response.
    public static int FirstAnswer(IReadOnlyList<string> choices,IReadOnlyList<string?> expected,Func<string,string,bool> matches)
    {
        if(choices.Count!=expected.Count || expected.Count==0)return -1;
        var used=new bool[choices.Count];
        int first=-1;
        foreach(var label in expected){
            if(string.IsNullOrWhiteSpace(label))return -1;
            int found=-1;
            for(var i=0;i<choices.Count;i++){
                if(!matches(label,choices[i]))continue;
                if(found>=0 || used[i])return -1;
                found=i;
            }
            if(found<0)return -1;
            used[found]=true;
            if(first<0)first=found;
        }
        return first;
    }
    public static bool OwnedScene(uint quest,uint eventId,uint npc,uint intended,bool alreadyOwned,bool recent,bool continuingCutscene=false)=>
        quest!=0&&eventId==65536+quest&&((intended!=0&&npc==intended&&(recent||alreadyOwned))||(alreadyOwned&&(npc==0||continuingCutscene)));

    // Separate from OwnedScene. A receptionist greeting can prove one Talk
    // page, never ownership of a cutscene, a confirmation, or a quest result.
    internal static bool GuildPage(uint quest,uint intro,uint join,uint intended,uint eventId,uint source,
        bool sameTarget,bool named,bool speakerMatches,bool localizedLine,bool blocked,double age)
    {
        if(quest==0 || intro==0 || join==0 || quest!=intro && quest!=join || intended==0 ||
            blocked || age is <.75 or >30 || source!=0 && source!=intended)return false;
        if((eventId>>16)==1 && eventId!=65536+quest && !(quest==join && eventId==65536+intro))return false;
        if(!sameTarget && source!=intended)return false;
        return named?speakerMatches:localizedLine;
    }
}
