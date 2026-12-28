using System.Runtime.CompilerServices;
using EquinoxCompanion;
using V=EquinoxCompanion.SubmarinePartVisits;
using K=EquinoxCompanion.SubmarineKits;
using W=EquinoxCompanion.WeeklySparePlan;

internal static class SubmarineChest977Tests
{
    [ModuleInitializer] internal static void Run()
    {
        int checks=0;
        void Check(bool ok,string reason)
        {
            if(!ok)throw new InvalidOperationException("Auto submarine chest · "+reason);
            checks++;
        }
        var now=DateTimeOffset.UtcNow;
        const string fc="9234567890123456789",world="Cuchulainn";
        string Key(int i)=>$"fc:{fc}:{20000+i}";
        var ids=Enumerable.Range(1,40).ToDictionary(n=>(uint)(1000+n),n=>(ushort)n);
        for(ushort i=1;i<=4;i++){ids.Remove((uint)(1000+i));ids[K.Basic[i-1]]=i;}
        var saved=new W.Pages();
        var local=new Dictionary<string,FleetChestPage>();
        var access=new FleetAccess(true,31,now);
        var profile=new FreeCompanyDetails(fc,"Haven","FC",35,"Test Master",
            new CompanyProfileDetails(6,1,"member-list",world,null,"","","","","","",""));
        saved.ObserveCompany(profile,now.AddHours(-1));
        int Tabs()=>saved.Scope(fc,world,access.ChestMask,now,local).Unlocked;
        V.Survey? Read(int tabs=3,FleetAccess? op=null)=>V.Read(fc,op??access,now,local,saved,ids,tabs);
        var bags=new Dictionary<uint,int>();
        Dictionary<uint,int> Missing(int cost=5,bool reuse=false)=>Read()!.RegistrationShortage(cost,reuse,
            id=>bags.GetValueOrDefault(id),ids);
        for(int i=0;i<3;i++)local[Key(i)]=new(now.AddMinutes(-5),0,0){Parts=[],DiveCredits=0};
        Check(Tabs()==3 && Read(Tabs()) is {Tabs:3,Empty:true,DiveCredits:0} && Read(0)==null,
            "rank six means all three tabs are known, while unknown rank still needs evidence");
        Check(Missing().Count==5 && Missing()[K.Credit]==5 && Missing(3)[K.Credit]==3,
            "skip pointless slot 2 and slot 3 checks for an empty recorded chest");
        Check(V.ScanTabs(3,7)==3 && V.ScanTabs(4,15)==4 && V.ScanTabs(0,7)==5 && V.ScanTabs(3,15)==4 && V.ScanTabs(3,31)==5,
            "rank caps live scan unless contradicted by visible controls");
        Check(Read(4)==null && Read(5)==null,"rank-up needs the additional page before skipping");
        local[Key(3)]=new(now,0,0){Parts=[K.Shark]};
        Check(Tabs()==0,"newer local page overrides an older profile");
        local.Remove(Key(3));
        Check(Read(3,access with{ChestAt=now.AddDays(-4)})==null &&
            Read(3,access with{ChestMask=null})==null,"stale or missing rights cannot prove a shortage");
        local[Key(0)]=new(now.AddHours(-80),0,0){Parts=[]};
        Check(Read()==null,"older pages trigger a live check");
        local[Key(0)]=new(now.AddMinutes(-2),0,0){Parts=[K.Stern,K.Hull],DiveCredits=2};
        local[Key(1)]=new(now.AddMinutes(-2),0,0){Parts=[K.Bow],DiveCredits=2};
        bags[K.Credit]=1;
        Check(Missing().Count==1 && Missing()[K.Shark]==1 && Missing(5,true).Count==0,
            "reuse an equipped bridge only for an eligible later slot");
        Check(Missing(1,true).ContainsKey(K.Shark),"first submarine still requires its own bridge");
        bags[K.Shark]=1;
        Check(Missing().Count==0,"complete kit split over bags and chest still triggers live checks");
        var limited=Read(3,access with{ChestMask=29})!;
        var shortKit=limited.RegistrationShortage(5,false,id=>bags.GetValueOrDefault(id),ids);
        Check(limited.Tabs==2 && shortKit[K.Credit]==2 && shortKit[K.Bow]==1,"ignore inaccessible tab stock");
        bags.Clear();
        local[Key(2)]=new(now.AddMinutes(-1),0,0){Parts=[K.Shark],DiveCredits=0};
        Check(Missing().Count==1 && Missing()[K.Credit]==1,"enough parts with too few credits skips the walk");
        local[Key(2)]=local[Key(2)] with{DiveCredits=null};
        Check(Read()!.DiveCredits==null && Missing().Count==0,"legacy credit total is unknown, never assumed zero");
        saved.Observe(Key(2),now.AddSeconds(-40),[K.Shark,K.Credit],
            [new(K.Shark,1,false,"Bridge"),new(K.Credit,1,false,"Dive Credit")]);
        Check(Read()!.DiveCredits==5 && Missing().Count==0,"new shared tab completes the kit without double counting");
        local[Key(2)]=local[Key(2)] with{PartsPending=now.AddSeconds(-20)};
        Check(Read()==null,"unsettled credit or part moves never suppress a live visit");
        saved.Observe(Key(2),now,[],[]);
        Check(Read()!.DiveCredits==4 && Missing().ContainsKey(K.Shark),"new settled empty tab clears old stock");
        Check(FleetChestPage.From(now,[new(K.Credit,3,false,"Credits")]).DiveCredits==3 &&
            FleetChestPage.From(now,[]).DiveCredits==0,"local capture distinguishes observed zero and missing");
        Console.WriteLine($"PASS 977 automatic submarine FC chest · {checks} checks");
    }
}
