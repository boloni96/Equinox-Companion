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
}
