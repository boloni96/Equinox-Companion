using System.Runtime.CompilerServices;
using EquinoxCompanion;

internal static class GcOrganizer1035Tests
{
    [ModuleInitializer] internal static void Run()
    {
        int checks=0;
        void Check(bool pass,string reason)
        {
            if(!pass)throw new InvalidOperationException("GC preview · "+reason);
            checks++;
        }
        long now=60000,reset=GcRequestPolicy.NextReset(now);
        var main=new SharedCharacter("1","Main","World","","","MAIN",[],AccountId:"m");
        var alt=main with{Id="2",Name="Alt",Account="ALT",AccountId="a"};
        var other=main with{Id="3",Name="Partner"};
        SharedPerson[] people=[new("p","Player",[main,alt]),new("q","Partner",[other])];
        var tool=new GcRequest(8,200,1,false,true,0,0,1,1);
        var ore=new GcRequest(16,100,10,false,false,0,0,8,3);
        var lists=new Dictionary<string,GcDailyList>{
            ["1"]=new(now,reset,false,[tool]),
            ["2"]=new(now,reset,false,[tool,ore]),
            ["3"]=new(now,reset,true,[ore,ore with{Job=17}])};
        var book=new VentureBook();
        book.Local["c/1"]=book.Baseline["c/1"]="confirmed";
        book.Local["c/2"]="uploading";
        int reads=0;
        GcDailyList? Read(string id){reads++;return lists.GetValueOrDefault(id);}
        var directory=new GcDirectorySnapshot(people,main.Id,10,now,Read,book);
        var filter=new GcListFilter();
        HashSet<string> exclude=[];
        HashSet<(string Id,int Job)> skip=[];
        var view=directory.Select(filter,0,exclude,skip);
        Check(directory.Confirmed==1 && view.Visible.Length==3 && view.Visible[0].Character==main,
            "current list comes first, local changes are unconfirmed");
        Check(view.Recipients.Length==3 && view.Own.Length==2 && view.Stops==2 && view.Requests==5,
            "turn-ins use own roster, delivery includes both people");
        Check(view.Items==GcRequestPolicy.Combine(main.Id,view.Materials.Lists).Count && view.Items==2 &&
            view.Needs[alt.Id][100]==5 && view.Needs[other.Id][100]==12,
            "shared quantities count bags once and maintain NQ and HQ hand-in splits");
        var key=view.MaterialKey;
        for(int i=0;i<100;i++)
            if(!ReferenceEquals(view,directory.Select(filter,0,exclude,skip)) ||
                !ReferenceEquals(view.MaterialKey,key))throw new InvalidOperationException("GC preview rebuilt on idle frame");
        Check(reads==3 && directory.Current(people,"1",10,now+80),"no repeat reads for idle frames");
        Check(!directory.Current(people,"1",11,now) && !directory.Current(people,"1",10,reset) &&
            !directory.Current(people,"2",10,now) && !directory.Current(people.ToArray(),"1",10,now),
            "Journal, day, login and directory changes invalidate the previous preview");
        skip.Add(("2",16));
        Check(directory.Select(filter,0,exclude,skip).Stops==1,"job deselected");
        skip.Clear();skip.Add(("1",8));
        Check(directory.Select(filter,0,exclude,skip).Stops==2,"same-sized job selection changed");
        exclude.Add("2");
        Check(directory.Select(filter,0,exclude,skip).Recipients.Single().Character==other,"exclude alt");
        exclude.Clear();exclude.Add("3");
        Check(directory.Select(filter,0,exclude,skip).Recipients.Single().Character==alt,"same-sized character selection changed");
        exclude.Clear();skip.Clear();
        Check(directory.Select(new("q","m"),0,exclude,skip).Own.Length==0 &&
            directory.Select(new("p","m"),0,exclude,skip).Recipients.Single().Character==main,
            "same account names on different people");
        Check(directory.Select(filter,1,exclude,skip).Requests==2 && directory.Select(filter,2,exclude,skip).Requests==3 &&
            directory.Select(filter,3,exclude,skip).Stops==0,"supply, provisioning and bonus filters");
        lists["2"]=new(now,reset,false,[tool,ore with{Owned=10,HqOwned=0}]);
        var fresh=new GcDirectorySnapshot(people,"1",11,now,Read,book).Select(filter,0,exclude,skip);
        Check(fresh.MaterialKey!=key && fresh.Stops==1,"fresh inventory changes the preparation and delivery together");
        lists["2"]=lists["2"] with{Captured=now+70};
        var ahead=new GcDirectorySnapshot(people,"1",12,now,Read,book);
        Check(ahead.Lists.Length==2 && ahead.Current(people,"1",12,now+9) && !ahead.Current(people,"1",12,now+10),
            "a future capture gets checked as it enters the clock tolerance");
        Console.WriteLine($"GC Organizer 1035 · {checks} checks passed");
    }
}
