using EquinoxCompanion;
using System.Runtime.CompilerServices;

internal static class CollectionParticipants1081Tests
{
    [ModuleInitializer]
    internal static void Run()
    {
        int checks=0;
        void Check(bool good,string detail)
        {
            if(!good)throw new InvalidOperationException("Collection roster · "+detail);
            checks++;
        }
        SharedCharacter C(string id,string cid,string account="a") =>
            new(id,id,"Rafflesia","Dynamis","NA",account,[],AccountId:account,
                GameAccountKey:"account-"+account,ContentId:cid);
        var person=new SharedPerson("p","Sir",[]);
        var main=C("Main","101");
        var alt=C("Alt","102","b");
        var donor=C("Donor","103");
        var second=C("Second","104","b");
        var worlds=new HashSet<string>{"Rafflesia"};
        CollectionParticipants Inspect(SharedCharacter m,SharedCharacter a,string[] selected,params SharedCharacter[] extras)
        {
            var all=new[]{m,a}.Concat(extras).Select(c=>(person,c)).ToArray();
            return CollectionParticipants.Review(all,m,a,selected.ToHashSet(),worlds);
        }

        var clean=Inspect(main,alt,["Donor","Second"],second,donor);
        Check(clean.Blocked=="" && clean.Skipped.Length==0 && clean.Donors.SequenceEqual(new[]{donor,second}),"two accounts");
        Check(Inspect(main,alt,[]).Blocked=="","intentional Alt-only transfer");
        Check(Inspect(main,alt with { ContentId="0" },[]).Blocked.Contains("Alt"),"unsynced Alt");
        Check(Inspect(main with { GameAccountKey="" },alt,[]).Blocked.Contains("Main"),"unbound Main");
        Check(Inspect(main,alt with { ContentId=main.ContentId },[]).Blocked.Length>0,"repeated character");
        Check(Inspect(main,alt with { GameAccountKey=main.GameAccountKey },[]).Blocked.Length>0,"same game account");
        Check(Inspect(main,alt,["Missing"]).Blocked.Length>0,"stale selection never turns into Alt-only");
        Check(Inspect(main,alt,["Donor"],donor,donor).Blocked.Length>0,"duplicate Journal row");
        foreach(var bad in new[]{donor with { ContentId="" },donor with { ContentId="0" },donor with { World="Typo" },
            donor with { GameAccountKey="" },donor with { ContentId="102" },donor with { AccountId="" },
            donor with { GameAccountKey="other" },donor with { AccountId="outside" }})
        {
            var result=Inspect(main,alt,["Donor","Second"],bad,second);
            Check(result.Blocked=="" && result.Donors.Single()==second && result.Skipped.Single().Contains("Donor"),
                "skip invalid donor and keep valid donor");
        }
        Check(Inspect(main,alt,["Donor"],donor with { ContentId=main.ContentId }).Donors.Length==0,"carrier alias");
        Console.WriteLine($"Collection roster · {checks} checks passed");
    }
}
