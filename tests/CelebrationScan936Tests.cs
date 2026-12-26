using System.Runtime.CompilerServices;
using EquinoxCompanion;

internal static class CelebrationScan936Tests
{
    [ModuleInitializer] internal static void Run()
    {
        static void Check(bool ok,string why)
        {
            if(!ok)throw new InvalidOperationException("Account evidence · "+why);
        }
        var now=DateTimeOffset.UtcNow;
        var people=Enumerable.Range(1,118).Select(i=>new SharedCharacter(i.ToString(),"Test "+i,"World","DC","Region","MAIN",[],
            AccountId:"one",KeyboundWishlist:[new("Reward",true,false)])).ToArray();
        var pages=Enumerable.Range(0,3369).Select(i=>new SharedItemLocation((i%118+1).ToString(),"Test",
            "retainer:"+i+":10000","Page",now,[1,2,3])).ToArray();
        var roster=new SharedRoster(1,now,[new SharedPerson("one","Person",people)],ItemLocations:pages);
        var task=new AdventureTask("task","Task","Group",false,true,Rule:new(Kind:"event",Cid:"1",Eid:"one"));
        AdventureBoard[] Boards(AdventureTask item)=>[new("board","gen","","multi","Board",
            [new("Visit","","",1,[item])],0,1)];
        var boards=Boards(task);
        var input=new CelebrationInputs(roster,boards,true);
        var first=input.Scan(null);
        var refresh=roster with{Updated=now.AddSeconds(15),Revision=2};
        Check(input.Matches(roster,boards,true) && !input.Matches(refresh,boards,true) &&
            !input.Matches(roster,Boards(task),true) && !input.Matches(roster,boards,false),"ignore an obsolete result");
        var stable=(input with{Roster=refresh}).Scan(first);
        Check(stable.Roster==first.Roster && stable.Boards==first.Boards,"refresh alone does not replay a celebration");
        var changed=pages.ToArray();
        changed[^1]=changed[^1] with{Items=[1,2,3,99]};
        Check((input with{Roster=refresh with{ItemLocations=changed}}).Scan(first).Roster!=first.Roster,"last retainer page included");
        var people2=people.ToArray();
        people2[^1]=people2[^1] with{KeyboundWishlist=[new("Reward",true,true)]};
        Check((input with{Roster=refresh with{People=[new("one","Person",people2)]}}).Scan(first).Roster!=first.Roster,
            "new wishlist evidence");
        var done=(input with{Boards=Boards(task with{Done=true,ServerConfirmed=true})}).Scan(first);
        Check(done.Boards!=first.Boards && done.Roster==first.Roster && (input with{Fresh=false}).Scan(first).Boards!=first.Boards,
            "completion and freshness changes");
        Console.WriteLine("PASS 936 account evidence · 118 characters, 3369 pages, changed rewards and stale results");
    }
}
