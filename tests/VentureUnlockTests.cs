using EquinoxCompanion;

internal static class VentureUnlockTests
{
    [System.Runtime.CompilerServices.ModuleInitializer]
    internal static void Run()
    {
        static void Check(bool ok,string reason)
        {
            if(!ok)throw new InvalidOperationException(reason);
        }
        Check(VentureUnlockPolicy.Candidate(true,false,false,2) &&
            VentureUnlockPolicy.Candidate(true,false,false,10) &&
            !VentureUnlockPolicy.Candidate(false,false,false,10) &&
            !VentureUnlockPolicy.Candidate(true,true,false,2) &&
            !VentureUnlockPolicy.Candidate(true,false,true,10) &&
            !VentureUnlockPolicy.Candidate(true,false,false,0),
            "only flagged, hired and unheld characters are offered");
        foreach(uint accepted in new uint[]{1432,1433,1434})
            Check(VentureUnlockPolicy.Choose(129,id=>id==accepted,_=>throw new Exception("already accepted"))==accepted,
                "resume an accepted route before considering new offers");
        Check(VentureUnlockPolicy.Choose(132,_=>true,_=>true)==0 &&
            VentureUnlockPolicy.Choose(133,_=>false,_=>false)==0 &&
            VentureUnlockPolicy.Choose(128,_=>false,_=>true)==1433 &&
            VentureUnlockPolicy.Choose(131,_=>false,_=>true)==1434 &&
            VentureUnlockPolicy.Choose(133,_=>false,id=>id==1433)==1433 &&
            VentureUnlockPolicy.Choose(0,_=>false,_=>true)==1432,
            "reject ambiguity, prefer the current city, then a verified alternative");
        Check(VentureUnlockPolicy.Encounter(1432,1,152,1008951) &&
            VentureUnlockPolicy.Encounter(1433,1,138,1005413) &&
            VentureUnlockPolicy.Encounter(1434,1,145,1008799) &&
            !VentureUnlockPolicy.Encounter(1432,1,138,1005413) &&
            !VentureUnlockPolicy.Encounter(1434,255,145,1008799) &&
            !VentureUnlockPolicy.Encounter(9999,1,152,1008951),
            "rescue navigation is scoped to the three exact route transitions");
        var gridania=new System.Numerics.Vector3(-53.214554f,-8.980761f,297.15152f);
        Check(VentureUnlockPolicy.Rescue(1432,1,152,1008951,12,gridania) &&
            VentureUnlockPolicy.Rescue(1433,1,138,1005413,397,new(248.49304f,-11.838913f,97.45935f)) &&
            VentureUnlockPolicy.Rescue(1434,1,145,1008799,138,new(-240.09776f,-37.803402f,105.18645f)) &&
            !VentureUnlockPolicy.Rescue(1432,1,152,1008951,397,gridania) &&
            !VentureUnlockPolicy.Rescue(1432,1,152,1008951,12,default),
            "only known rescue markers and enemy rows are accepted");
        static bool Enemy(uint actual=12,uint fate=0,uint icon=60100,uint owner=0,bool other=false,float range=9)=>
            VentureUnlockPolicy.RescueEnemy(1432,12,actual,fate,icon,owner,other,range,range);
        Check(Enemy() && Enemy(icon:0,owner:65536+1432) && !Enemy(icon:0) && !Enemy(fate:1) &&
            !Enemy(icon:60093) && !Enemy(icon:60732) && !Enemy(owner:65536+1433) &&
            !Enemy(other:true) && !Enemy(actual:397) && !Enemy(range:30),
            "skip FATEs, other players, ordinary mobs, different quests and distant enemies");
        var sent=new HashSet<ulong>();
        bool Shot(ulong id,uint action=16495,uint job=23,bool enabled=true)=>
            VentureUnlockPolicy.CanStrike(enabled,id,sent,job,action);
        Check(Shot(7) && Shot(7,97,5) && !Shot(7,enabled:false) && !Shot(7,0,16) &&
            !Shot(7,16495,31) && !Shot(7,110) && !Shot(0) && !Shot(0xE0000000),
            "require a supported single-target action and enabled batch");
        sent.Add(7);
        Check(!Shot(7) && Shot(8),"separate enemies with the same row each get one shot");
        var picked=new HashSet<(ulong,int)>();
        bool Select(ulong id,ulong? current,int attempt=1)=>VentureUnlockPolicy.SelectForStrike(id,current,attempt,picked);
        Check(Select(7,null) && !Select(7,7) && !Select(7,null) && Select(8,7) && !Select(8,8) &&
            Select(8,null,2) && !Select(8,7,2) && !Select(8,7,3) && !Select(0,8) && Shot(8),
            "select the second live enemy independently, recheck once per attempt, and never count selecting as a hit");
        bool Bow(uint raw=565,uint status=0,bool targeted=true,bool visible=true,float distance=3.61f)=>
            VentureUnlockPolicy.RescueReady(23,16495,raw,status,targeted,visible,distance);
        Check(Bow() && Bow(566) && Bow(0,targeted:false,visible:false) && !Bow(562) && !Bow(563) &&
            !Bow(status:565) && !Bow(0,status:582) && !Bow(targeted:false) && !Bow(visible:false) &&
            !Bow(distance:16) && !Bow(distance:float.NaN) &&
            !VentureUnlockPolicy.RescueReady(31,2866,565,0,true,true,4),
            "a contradictory raw range result requires selected-target range, visibility, proximity, job and action readiness");
        var grouped=new[]{new RescueUnit(7,344,0,1,true),new RescueUnit(8,344,4,.8f,true)};
        int Rain(RescueUnit[] units,uint job=23,int level=45,bool enabled=true,bool used=false,ulong center=7)=>
            VentureUnlockPolicy.RainTargets(job,level,enabled,used,center,units).Length;
        Check(Rain(grouped)==2 && Rain(grouped,job:5)==0 && Rain(grouped,level:44)==0 &&
            Rain(grouped,enabled:false)==0 && Rain(grouped,used:true)==0 && Rain(grouped,center:8)==0 &&
            Rain([grouped[0]])==0 && Rain([grouped[0],grouped[0]])==0 &&
            Rain([grouped[0],grouped[1] with{Fresh=false}])==0 &&
            Rain([..grouped,new(9,200,7,0,false)])==0 && Rain([..grouped,new(9,100,10,2,false)])==0 &&
            Rain([..grouped,new(9,100,15,1,false)])==2 && Rain([..grouped,new(9,100,float.NaN,1,false)])==0,
            "one Rain of Death only for fresh grouped quest actors with no nearby bystanders, FATE or prior target");
        Check(VentureUnlockPolicy.RescueReady(23,117,565,0,true,true,3.6f) &&
            !VentureUnlockPolicy.RescueReady(23,117,565,3,true,true,3.6f) &&
            !VentureUnlockPolicy.RescueReady(5,117,565,0,true,true,3.6f),
            "Rain needs an available Bard action on the selected visible enemy");
        var rescueOrigin=new System.Numerics.Vector3(248.024f,-11.952f,98.572f);
        var nearMantis=rescueOrigin+System.Numerics.Vector3.UnitZ*3.6f;
        Check(VentureUnlockPolicy.RescueStep(rescueOrigin,nearMantis,rescueOrigin,565) is {} nudge &&
            Math.Abs(System.Numerics.Vector3.Distance(nudge,rescueOrigin)-1.25f)<.001f &&
            VentureUnlockPolicy.RescueStep(rescueOrigin,nearMantis,rescueOrigin,563)==null &&
            VentureUnlockPolicy.RescueStep(rescueOrigin,nearMantis,gridania,565)==null &&
            VentureUnlockPolicy.RescueStep(rescueOrigin,rescueOrigin,rescueOrigin,565)==null &&
            VentureUnlockPolicy.RescueStep(rescueOrigin,nearMantis+System.Numerics.Vector3.UnitY*5,rescueOrigin,565)==null,
            "bounded adjustment stays on the rescue floor and never chases a missing or invalid enemy");
        Console.WriteLine("PASS Bard Rain of Death grouping, area exclusions, fallback and short rescue approach");
        Console.WriteLine("PASS rescue selected bow target, contradictory range result, blocked view and cooldown");
        Console.WriteLine("PASS rescue quest scope, FATE exclusions, ranged actions and one shot per enemy");
        RescueReceipt Result(double seconds,bool rejected,uint hp=100,int attempts=1,bool present=true)=>
            VentureUnlockPolicy.Receipt(TimeSpan.FromSeconds(seconds),rejected,present,hp==0,100,hp,attempts);
        Check(Result(.42,true)==RescueReceipt.Wait && Result(1.6,true)==RescueReceipt.Retry &&
            Result(1.6,true,attempts:2)==RescueReceipt.Unconfirmed &&
            Result(2,true,99)==RescueReceipt.Damaged && Result(2,true,0)==RescueReceipt.Gone &&
            Result(2,true,present:false)==RescueReceipt.Gone && Result(6,false)==RescueReceipt.Unconfirmed &&
            Result(1,false)==RescueReceipt.Wait,"retry a confirmed invalid target once and never replay ambiguous results");
        Console.WriteLine("PASS rescue rejection, delayed damage, disappearance and one retry");
        int Missing(int rows,int accountMax,int edit=0,VentureBellResult notice=VentureBellResult.Unknown,int hired=0)=>
            VentureBellPolicy.MissingRetainers(VentureBellPolicy.HiredCount(notice,rows,hired),
                VentureBellPolicy.RetainerTarget(edit,accountMax));
        Check(Missing(4,10)==6 && Missing(3,10)==7 && Missing(10,10)==0 && Missing(2,2)==0 &&
            Missing(2,10,2)==0 && Missing(0,10)==0 && Missing(0,10,notice:VentureBellResult.NoneHired)==10 &&
            Missing(0,2,notice:VentureBellResult.NoneHired)==2 && Missing(4,10,hired:10)==0 &&
            Missing(2,10,notice:VentureBellResult.HiringLocked)==0,
            "per-account hiring targets distinguish unknown, unavailable, none hired, and locked");
        Console.WriteLine("PASS missing retainers per account, unavailable hires and unscanned characters");
        Check(!VentureUnlockPolicy.CanResume(true,true,true,true,true) &&
            !VentureUnlockPolicy.CanResume(false,false,true,true,true) &&
            !VentureUnlockPolicy.CanResume(false,true,false,false,false) &&
            VentureUnlockPolicy.CanResume(false,true,true,false,false) &&
            VentureUnlockPolicy.CanResume(false,true,false,true,false) &&
            VentureUnlockPolicy.CanResume(false,true,false,false,true),
            "same-sequence combat needs the next NPC and a progress signal");
        foreach(bool stopped in new[]{true,false})
        foreach(bool retry in new[]{true,false})
        {
            Check(VentureUnlockPolicy.Next(VentureAccess.Unknown,false,stopped,retry)==VentureUnlockNext.Wait &&
                VentureUnlockPolicy.Next(VentureAccess.Unlocked,true,stopped,retry)==VentureUnlockNext.Wait &&
                VentureUnlockPolicy.Next(VentureAccess.Locked,true,stopped,retry)==VentureUnlockNext.Wait &&
                VentureUnlockPolicy.Next(VentureAccess.Unlocked,false,stopped,retry)==VentureUnlockNext.Prepare &&
                VentureUnlockPolicy.Next(VentureAccess.Locked,false,stopped,retry)==
                    (stopped&&!retry?VentureUnlockNext.Pause:VentureUnlockNext.StartHelper),
                "no repeated quest start, spending or class changes until journal completion and idle");
        }
        Check(!VentureUnlockPolicy.Summary(9,8,1,9,0,0,0).Contains("remaining") &&
            VentureUnlockPolicy.Summary(9,3,1,4,1,2,0).Contains("4 remaining"),
            "character progress is independent of skipped retainer assignments");
        Console.WriteLine("PASS bulk venture unlock selection, quest routing, manual combat and preparation gate");
        foreach(var (job,intro,join) in new[]{(16,192u,597u),(17,193u,3u),(18,1134u,1107u)})
        {
            uint Next(int level,uint accepted=0,uint completed=0)=>VentureUnlockPolicy.NextGuildQuest(
                job,level,id=>id==accepted,id=>id==completed);
            Check(Next(0)==intro && Next(0,intro)==intro && Next(0,join)==join &&
                Next(0,0,intro)==join && Next(0,0,join)==0 && Next(1)==0 && Next(-1)==0 &&
                VentureUnlockPolicy.Supported(intro) && VentureUnlockPolicy.Supported(join) &&
                !VentureUnlockPolicy.City(intro) && !VentureUnlockPolicy.City(join),
                "resume the exact guild quest, never turn a completed quest into a fabricated class level");
        }
        Check(VentureUnlockPolicy.NextGuildQuest(5,0,_=>false,_=>false)==0 &&
            !VentureUnlockPolicy.Supported(0) && !VentureUnlockPolicy.Supported(131),"no unrelated guild unlock");
        var supplies=new VentureSupplies();
        var levels=new int[64];levels[5]=91;
        supplies.Owners["d"]=new(1,1,0,0,levels);
        VentureRetainer[] Empty(int n)=>Enumerable.Range(1,n).Select(i=>new VentureRetainer(i.ToString(),"R"+i,0,0,0,0)).ToArray();
        var rows=Empty(10);
        rows[0]=rows[0] with{Job=5,Task=395};
        supplies.Prepare["d/2"]=supplies.Prepare["d/3"]=5;
        var plan=VentureSupplyPolicy.UnlockChoices(supplies,"d",rows,0,true);
        Check(plan.Length==9 && plan.Count(x=>x.Suggested)==7 && plan.Count(x=>x.Job==16)==3 &&
            plan.Count(x=>x.Job==17)==3 && plan.Count(x=>x.Job==18)==1 &&
            VentureSupplyPolicy.ChoicesMatch(supplies,"d",rows,plan) && levels[16]==0 && supplies.Prepare.Count==2 &&
            VentureSupplyPolicy.UnlockChoices(supplies,"d",rows,0,false).Length==2 &&
            !VentureSupplyPolicy.SuggestStarters(supplies,"d",supplies.Owners["d"],rows).Any(),
            "Dorian keeps one away and two pending archers, previews only seven new gatherers");
        rows[3]=rows[3] with{Job=17};
        Check(!VentureSupplyPolicy.ChoicesMatch(supplies,"d",rows,plan),"recheck the roster before applying");
        rows[3]=rows[3] with{Job=0};
        supplies.Prepare["d/4"]=18;
        Check(!VentureSupplyPolicy.ChoicesMatch(supplies,"d",rows,plan),"a manual edit invalidates approval");
        supplies.Owners["a"]=supplies.Owners["b"]=supplies.Owners["d"];
        var pair=Empty(2);
        var balanced=VentureSupplyPolicy.PairGatherers(supplies,["b","a"],_=>new VentureRoster(0,0,0,pair),true);
        Check(balanced["a"]==16 && balanced["b"]==17 &&
            VentureSupplyPolicy.UnlockChoices(supplies,"b",pair,balanced["b"],true).Select(x=>x.Job).SequenceEqual(new[]{5,17}),
            "one combat plus one balanced gatherer per locked pair");
        supplies.Prepare["a/2"]=18;
        supplies.HeldStarters["b/1"]=5;
        Check(VentureSupplyPolicy.UnlockChoices(supplies,"a",pair,16,true).All(x=>x.Job is 5 or 18) &&
            VentureSupplyPolicy.UnlockChoices(supplies,"b",pair,17,true).All(x=>x.Key!="b/1") &&
            VentureSupplyPolicy.UnlockChoices(supplies,"unknown",pair,16,true).Length==0,
            "preserve a saved fisher, held drafts and unscanned owners");
        Console.WriteLine("PASS class unlock plans, guild quest continuation and bell revalidation");
        const string failed="Route calculation timed out after 90 seconds. Route retries used: 3/3.";
        bool Resume(int before,int after,bool accepted=true,bool nearby=false,uint quest=1432,string? reason=null)=>
            VentureUnlockPolicy.MayResumeRoute(quest,before,failed,reason??"Stopped: "+failed,accepted,after,nearby);
        Check(Resume(0,1) && Resume(0,255) && Resume(1,255,quest:1433) && Resume(0,0,false,true,1434) &&
            !Resume(0,0) && !Resume(1,1) && !Resume(0,0,false) && !Resume(0,1,false) && !Resume(1,0,false,true) &&
            !Resume(255,1) && !Resume(0,1,quest:192) && !Resume(0,1,reason:"Stopped by you") &&
            !Resume(0,1,reason:"Review the quest choices") && !Resume(-1,1),
            "resume only confirmed progress on the stalled venture quest or arrival at its offer");
        Console.WriteLine("PASS venture route pause, manual acceptance, next objective and stop protection");
        var retrying=new VentureRouteRecovery(1432,1,2,152,gridania);
        var clock=DateTimeOffset.UnixEpoch;
        var ledge=new System.Numerics.Vector3(-174.77228f,3.390692f,291.62067f);
        Check(retrying.Matches(1432,1,2,152,gridania) && !retrying.Matches(1433,1,2,152,gridania) &&
            !retrying.Matches(1432,0,2,152,gridania) && !retrying.Matches(1432,1,3,152,gridania) &&
            !retrying.Matches(1432,1,2,133,gridania) && !retrying.Matches(1432,1,2,152,ledge),
            "route recovery cannot leak to a different quest, step, zone or destination");
        retrying.Failed(clock,ledge,true,false);
        Check(retrying.Strategy==0 && retrying.AvoidShortcut && !retrying.Ready(clock,ledge) &&
            retrying.Ready(clock,ledge+System.Numerics.Vector3.UnitX*2) &&
            !retrying.TryFlight(false,true,false,120) && !retrying.TryFlight(true,false,false,120) &&
            !retrying.TryFlight(true,true,false,4) && retrying.TryFlight(true,true,false,120) &&
            !retrying.TryFlight(true,true,false,120),
            "respect manual progress and only try a new flight once for an eligible rescue");
        for(int i=1;i<=16;i++){
            retrying.Failed(clock,ledge,false,i==1);
            Check(retrying.Attempts==i+1 && retrying.Strategy==i%4 && retrying.AvoidShortcut &&
                retrying.FlightTried && !retrying.Ready(clock,ledge) && retrying.Ready(clock.AddSeconds(6),ledge),
                "keep rotating routes without losing the failed shortcut or requiring a manual retry");
        }
        Check(retrying.FailuresHere(ledge)==17 && retrying.FailuresHere(gridania)==0,
            "change search parameters only after repeated failures at the same location");
        retrying.Failed(clock,gridania,false,false);
        Check(retrying.FailuresHere(gridania)==1,"manual progress starts a fresh search series");
        Console.WriteLine("PASS same-objective recovery, manual movement, rescue flight and repeated obstruction");
        Check(VentureUnlockPolicy.LocalApproach(193,133,133,1000294,"AcceptQuest",true) &&
            VentureUnlockPolicy.LocalApproach(3,133,133,1000294,"Interact",true) &&
            !VentureUnlockPolicy.LocalApproach(193,132,133,1000294,"AcceptQuest",true) &&
            !VentureUnlockPolicy.LocalApproach(193,133,133,0,"AcceptQuest",true) &&
            !VentureUnlockPolicy.LocalApproach(193,133,133,1000294,"AcceptQuest",false) &&
            !VentureUnlockPolicy.LocalApproach(193,133,133,1000294,"Duty",true) &&
            !VentureUnlockPolicy.LocalApproach(131,133,133,1000294,"AcceptQuest",true),
            "unavailable optional travel can only give way to a local approach with an identified target");
        Console.WriteLine("PASS Botanist guild local route and territory guards");
        Check(VentureBellPolicy.AfterBell(10,true)==10 && VentureBellPolicy.AfterBell(10,false)==9 &&
            VentureBellPolicy.NextCharacter(VentureBellPolicy.AfterBell(1,true),true)==VentureContinuation.Submarines &&
            VentureBellPolicy.NextCharacter(VentureBellPolicy.AfterBell(1,false),true)==VentureContinuation.Continue &&
            VentureBellPolicy.NextCharacter(VentureBellPolicy.AfterBell(10,true),false)==VentureContinuation.Continue,
            "an unpurchased quote keeps the current character at the head, including the last stop");
        Check(VentureBellPolicy.SafeToRequote(true,false,0,false,false) &&
            !VentureBellPolicy.SafeToRequote(false,false,0,false,false) &&
            !VentureBellPolicy.SafeToRequote(true,true,0,false,false) &&
            !VentureBellPolicy.SafeToRequote(true,false,89,false,false) &&
            !VentureBellPolicy.SafeToRequote(true,false,0,true,false) &&
            !VentureBellPolicy.SafeToRequote(true,false,0,false,true),
            "resuming cannot replay purchases, inventory moves or interrupted work");
        supplies.Prepare.Remove("d/4");
        var savedChoices=VentureSupplyPolicy.SavedAtBell(plan,[17]);
        foreach(var c in plan.Where(c=>c.Suggested && c.Job!=17))supplies.Prepare[c.Key]=c.Job;
        Check(VentureSupplyPolicy.ChoicesMatch(supplies,"d",rows,savedChoices) &&
            savedChoices.Count(c=>c.Suggested)==3 && plan.Count(c=>c.Suggested)==7 &&
            !VentureSupplyPolicy.ChoicesMatch(supplies,"d",rows,plan),
            "the new bell revalidates committed suggestions while a pending guild stays blank");
        supplies.Prepare["d/2"]=18;
        Check(!VentureSupplyPolicy.ChoicesMatch(supplies,"d",rows,savedChoices),
            "a class edit during submarine work must block shopping");
        Console.WriteLine("PASS preparation resumes after submarine priority · ten stops, final stop, receipts and saved classes");
    }
}
