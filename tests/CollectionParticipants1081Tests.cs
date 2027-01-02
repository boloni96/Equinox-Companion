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
                GameAccountKey:new string(account == "a" ? 'a' : account == "b" ? 'b' : 'c',64),ContentId:cid);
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
        // Mixed observations across visits and clients, as in the four-donor collection.
        SharedCharacter Observed(string name, string cid, string account, char key) =>
            C(name,cid,account) with { GameAccountKey = new string(key,64) };
        var four = new[] { Observed("AltOne","110","b",'1'), Observed("AltTwo","111","b",'2'),
            Observed("MainOne","112","a",'3'), Observed("MainTwo","113","a",'4') };
        var rotated = Inspect(main,alt,four.Select(x=>x.Id).ToArray(),four);
        Check(rotated.Blocked == "" && rotated.Skipped.Length == 0 && rotated.Donors.Length == 4 &&
            rotated.VerifyOnLogin.Length == 4,"four linked donors with distinct historical observations");
        Check(rotated.Donors.Where(x=>x.AccountId == main.AccountId).Select(x=>x.Name).SequenceEqual(new[]{"MainOne","MainTwo"}) &&
            rotated.Donors.Where(x=>x.AccountId == alt.AccountId).Select(x=>x.Name).SequenceEqual(new[]{"AltOne","AltTwo"}),
            "retain both Journal account assignments");
        Check(clean.VerifyOnLogin.Length == 0, "matching fingerprints need no extra notice");
        var conflict = Inspect(main,alt,["Donor","Second"],donor with { GameAccountKey=alt.GameAccountKey },second);
        Check(conflict.Donors.Single()==second && conflict.Skipped.Single().Contains("another Journal account"),
            "direct opposite-account conflict stays excluded");
        var disputed = four[0] with { GameAccountKey = four[2].GameAccountKey };
        Check(Inspect(main,alt,["AltOne","MainOne"],disputed,four[2]).Blocked.Length>0,
            "shared observation across different Journal accounts is disputed");
        var third = Observed("Other","114","c",'5');
        Check(Inspect(main,alt,["Other"],third).Blocked.Length>0,"unrelated account remains blocked with a valid login record");
        Check(Inspect(main,alt,["Donor"],donor with {GameAccountKey = new string('z',64)}).Blocked.Length>0,
            "malformed observations stay blocked");
        Console.WriteLine($"Collection roster · {checks} checks passed");
    }
}
