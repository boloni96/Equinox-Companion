using System.Runtime.CompilerServices;
using EquinoxCompanion;
using A=EquinoxCompanion.SubmarineJobOptimizer;
using B=EquinoxCompanion.SubmarineBuildSearch;
using P=EquinoxCompanion.SubmarineProgression;
using L=EquinoxCompanion.SubmarineLevelKits;
using X=EquinoxCompanion.SubmarineExchange;

internal static class SubmarineAuto915Tests
{
    private static void Check(bool ok,string message)
    {
        if(!ok)throw new InvalidOperationException("Weekly best by job · "+message);
    }

    [ModuleInitializer]
    internal static void Run()
    {
        Check(L.Automatic(L.Decode(L.Encode(L.ByJob()))) && !L.Automatic(L.Decode("Off")) &&
            !L.Automatic(L.Decode("Preset · Level Keep")) && !L.Normal(L.ByJob()),"opt-in and exact mode encoding");
        // Small, reproducible slices of the game's part, rank and sector tables.
        var parts=new B.Part[41];
        foreach(var part in new B.Part[]{
            new(1,1,5,10,-20,50,40,15,1),new(2,1,5,20,20,20,20,20,1),
            new(3,1,5,20,40,-10,30,20,1),new(4,1,5,60,30,-30,20,15,1),
            new(6,15,9,25,30,25,5,30,2),new(8,15,9,30,40,15,0,25,2),
            new(21,50,20,15,-15,55,50,25,6),new(24,50,20,70,35,-25,25,25,6),
            new(25,50,20,25,-10,65,25,20,6),new(26,50,20,30,35,30,10,40,6),
            new(31,50,20,40,20,-10,55,30,6),new(32,50,20,5,60,20,20,20,6),
            new(34,50,20,35,-10,60,20,30,6),new(39,50,20,30,-15,10,80,10,6)})parts[part.Id]=part;
        A.Site[] sites=[
            new(0,1,new(483,927,0),0,0,0,0),new(10,1,new(900,600,600),12,480,20,146210),
            new(15,1,new(630,490,500),14,660,30,231750),
            new(73,4,new(177,927,0),0,0,0,0),new(74,4,new(201,748,200),37,1180,90,1751567),
            new(75,4,new(427,704,700),37,1180,90,1751567),new(76,4,new(340,532,300),37,1180,90,1751567),
            new(77,4,new(447,253,200),38,1190,91,1926724),new(78,4,new(583,593,800),39,1210,92,2119397),
            new(79,4,new(687,644,400),40,1220,93,2331337),new(80,4,new(66,383,900),41,1250,95,2820919)];
        var chart=new A.Chart(parts,sites,[new(P.Routes.First(x=>x.Route=="OJ"),[15,10],[80,115,120,160,90])]);
        B.Level r91=new(91,80,41,62,57,70,51),r95=new(95,80,45,70,60,80,55);
        var bags=new int[41];for(int i=1;i<=4;i++)bags[i]=1;
        var req=new A.Request(chart,new(0,r91,[3,32,21,26]),new(2,r95,[39,8,1,6]),new(bags,new int[41],20,false),true,false);
        var workshop=A.Workshop(req);
        Check(workshop.Farmer is {Daily:>0} farm && farm.Parts.SequenceEqual(P.GilKit()) &&
            workshop.Leveler is {Daily:>0} xp && L.Normal(xp.Parts),"workshop uses WSUC+ and a normal EXP/day kit");
        var r=A.Find(req);
        Check(r.Gil.Seconds/60==1794 && r.Pick is {Linked:true} p && p.Gil.Daily>r.Gil.Daily &&
            p.Level.Daily>=r.Level.Daily,"Hope and Honesty still optimize when both qualify");
        var trust=req with{Gil=req.Gil with{Rank=new(89,80,40,60,50,64,49)},
            Level=req.Level with{Rank=new(94,80,45,68,58,74,54)}};
        var t=A.Find(trust);
        Check(t.Gil.Seconds/60==1803 && t.Pick!=null && t.Pick.Gil.Daily>=t.Gil.Daily &&
            t.Pick.Level.Daily>t.Level.Daily && t.Pick.Value>=t.Gil.Daily*t.Level.Daily*1.01,
            "Trust can hold its gil rate while Truth improves leveling");
        var shift=req with{Gil=new(2,r95,[3,8,1,6]),Level=new(0,r91,[39,32,21,26])};
        Check(A.Find(shift).Pick is {Linked:true},"new gil pair can borrow modified parts from a leveler");
        string[] crew=["Hope","Trust","Honesty","Truth"];
        var names=sites.ToDictionary(s=>s.Id,s=>"Sector "+s.Id);
        var comparison=WeeklyPlanReport.Explain(req,r,crew,names);
        Check(comparison.Gil is {Slot:1,Name:"Hope",Route:"OJ"} && comparison.Linked &&
            comparison.Level is {Slot:3,Name:"Honesty"} && comparison.Level.RouteLabel.Contains("Sector ") &&
            comparison.Gil.Daily==r.Pick!.Gil.Daily && comparison.Level.BeforeDaily==r.Level.Daily &&
            comparison.SpareTypes.Length>0,"forecast reflects job scores and actual changed slots");
        Check(comparison.SparesAvailable==null && WeeklyPlanReport.Explain(req,r,crew,names,bags).SparesAvailable==true &&
            WeeklyPlanReport.Explain(req,r,crew,names,new int[41]).SparesAvailable==false,
            "separate unknown, verified and missing temporary spares");
        var pair2=trust with{Gil=trust.Gil with{Slot=1},Level=trust.Level with{Slot=3}};
        var next2=shift with{Gil=shift.Gil with{Slot=3},Level=shift.Level with{Slot=1}};
        var audit=WeeklyPlanReport.Compare([req,pair2,shift,next2],crew,names);
        var emptyBags=WeeklyPlanReport.Compare([req,pair2,shift,next2],crew,names,new int[41],"Operator");
        Check(emptyBags.Checks.Any(c=>c.Contains("Operator") && c.Contains("Next week")) &&
            !audit.Checks.Any(c=>c.Contains("temporary spares")),"flag missing spares only for verified bags");
        Console.WriteLine("PASS weekly bag check: forecast unchanged while missing spares are identified");
        Check(audit.Lines.Contains("Next week") && audit.Lines.Any(l=>l.Contains("#4 Truth")&&l.Contains("Gil")) &&
            audit.Lines.Any(l=>l.Contains("#2 Trust")&&l.Contains("EXP/day")),"both role reversals appear in report");
        Check(A.Find(req with{Items=req.Items with{Bags=new int[41]}}).Pick==null,"no spare, no linked swap");
        var offer=new int[41];
        for(int i=1;i<=4;i++)offer[i]=2;
        var borrow=req with{Items=new(new int[41],new int[41],4,false){Spares=offer}};
        var fromChest=A.Live(borrow);
        Check(fromChest.Pick is {Linked:true,Withdraw.Length:0} swap && swap.Gil.Parts.SequenceEqual(r.Pick!.Gil.Parts)
            && swap.Level.Parts.SequenceEqual(r.Pick.Level.Parts),"temporary access works independently of permanent fitting");
        var spares=X.Temporary(fromChest.Pick!.Moves);
        Check(spares.Length>0 && spares.All(i=>i<=4) && spares.Distinct().Count()==spares.Length,"one Shark spare per changed slot");
        var empty=borrow with{Items=borrow.Items with{Spares=new int[41]}};
        var absent=A.Live(empty);
        var forecast=WeeklySparePlan.Automatic(empty);
        Check(forecast.Used.Order().SequenceEqual(spares.Order()) &&
            WeeklySparePlan.Summarize([forecast,forecast],empty.Items).Missing.Length==spares.Length &&
            WeeklySparePlan.Summarize([WeeklySparePlan.Automatic(borrow)],borrow.Items).Missing.Length==0,
            "automatic spare checks use the same exchange as the live dispatcher");
        Check(absent.Pick==null && absent.Missing.Order().SequenceEqual(spares.Order()),"only ask to craft missing temporary parts");
        var noRoom=A.Live(borrow with{Items=borrow.Items with{Room=0}});
        Check(noRoom.Pick==null && noRoom.Missing.Length==0,"bag capacity is not a crafting shortage");
        var preview=WeeklyPlanReport.Compare([req,pair2,shift,next2],crew,names,new int[41],"Operator",true);
        Check(preview.Lines.Any(l=>l.Contains("Borrow missing")) && !preview.Checks.Any(c=>c.Contains("restocking is off")),
            "do not infer missing chest stock from empty bags");
        var direct=new X.Option(3,[39,32,1,6],[3,8,21,26],true,100);
        var manual=X.Moves(direct,2,0,shift.Gil.Parts,shift.Level.Parts,_=>0,(_,_)=>true,offer);
        Check(X.Temporary(manual).Order().SequenceEqual(new ushort[]{3,4}) &&
            X.Moves(direct,2,0,shift.Gil.Parts,shift.Level.Parts,_=>0,(_,_)=>true).Length==0,
            "legacy two-part swap only borrows a hull and stern");
        var full=X.Moves(direct,2,0,shift.Gil.Parts,shift.Level.Parts,id=>id is 3 or 8?1:0,(_,_)=>true,offer);
        Check(X.Temporary(full).Order().SequenceEqual(new ushort[]{3,8}),"always prefer compatible bag spares");
        var after=new Dictionary<ushort,int>{{3,1},{4,1},{39,0},{8,0},{32,0}};
        foreach(var m in manual){Check(after[m.To]>0,"physical part required");after[m.To]--;after[m.From]++;}
        Check(after[3]==1 && after[4]==1 && after.Values.Sum()==2,"both borrowed parts reusable");
        var ticket=new VoyageLoan(100,42,3,21794,20001,7,true,"planned");
        ChestStack slot=new(20001,7,21794,1,false,1,false),free=new(1,6,0,0,false,0);
        ChestStack here=slot with{Container=1,Slot=6},vacant=free with{Container=20001,Slot=7};
        Check(X.LoanMove(ticket,false,20001,[slot],[free])==new ChestMove(slot,free,1)
            && X.LoanMove(ticket,false,20001,[slot with{CanDeposit=true}],[free])==null
            && X.LoanMove(ticket,false,20001,[slot],[here,free])==null,"only withdraw a verified missing part");
        var held=ticket with{State="held"};
        Check(X.LoanMove(held,true,20001,[vacant],[here])==new ChestMove(here,vacant,1)
            && X.LoanMove(held,true,20000,[vacant],[here])==null
            && X.LoanMove(held,true,20001,[slot],[here])==null
            && X.LoanMove(held,true,20001,[vacant],[here,here with{Slot=8}])==null
            && X.LoanMove(held with{State="returning"},true,20001,[vacant],[here])==null,
            "only a single checked-out item can return to its original FC tab");
        Console.WriteLine("PASS 2+2 spare loans: bags first, both planners, return receipts and craft checks");
        Check(A.Find(req with{Gil=req.Gil with{Fixed=true}}).Pick==null,"assigned refits stay pinned");
        var missing=chart with{Sites=sites.Where(a=>a.Id!=15).ToArray()};
        Check(A.Find(req with{Data=missing}).Pick==null,"locked OJ");
        var other=chart with{Routes=[..chart.Routes,new(P.Routes.First(x=>x.Route=="MOJ"),[15,10,13],[80,115,120,160,90])],
            Sites=[..sites,new(13,1,new(900,600,600),1,10,20,1)]};
        var options=req with{Data=other};
        Check(A.Find(options).Gil.Route=="MOJ" && A.Find(options with{Best=false}).Gil.Route=="OJ",
            "BEST follows daily earnings, fixed OJ stays fixed");
        var goal=chart with{Sites=sites.Select(s=>s.Id==74?s with{Goal=2}:s).ToArray()};
        var unlock=A.Find(req with{Data=goal,Unlock=true});
        Check(unlock.Level.Goal==74 && (unlock.Pick?.Level??unlock.Level).Route.Split(',').Contains("74"),"preserve unlock objective");

        B.Level r77=new(77,80,21,26,34,45,25);
        var chest=new int[41];foreach(var id in P.GilKit())chest[id]=1;
        var loose=new A.Request(chart,new(0,r77,[39,8,1,6]),new(2,r77,[3,4,1,6],true),
            new(new int[41],chest,4,true),true,false);
        var gain=A.Find(loose);
        Check(gain.Gil.Daily>0 && gain.Pick is {Linked:false} f && f.Gil.Parts.SequenceEqual(P.GilKit()) &&
            f.Withdraw.Length==4,"complete R77 kit improves an already working Y+USU");
        Check(A.Find(loose with{Items=loose.Items with{Loose=false}}).Pick==null,"loose auto-fit disabled");
        var twin=loose with{Gil=loose.Gil with{Slot=1},Level=loose.Level with{Slot=3}};
        Check(A.Shopping([loose,twin],15,loose.Items).Order().SequenceEqual(P.GilKit().Order()) &&
            A.Shopping([loose],4,loose.Items).Length==0,"one chest kit cannot serve two subs or an absent recipient");
        var done=loose with{Gil=loose.Gil with{Parts=P.GilKit()}};
        Check(A.Find(done).Pick==null,"no churn on repeat");
        Check(A.Find(loose with{Gil=loose.Gil with{Rank=r77 with{Capacity=45}}}).Pick?.Gil.Parts.SequenceEqual(P.GilKit())!=true,
            "reject overweight kit");

        var change=r.Pick!;
        var counts=change.Moves.SelectMany(m=>new[]{m.From,m.To}).Distinct().ToDictionary(id=>id,id=>bags[id]);
        var plan=new VoyageExchange(100,0,2,1,2,"Hope","Honesty",req.Gil.Parts,req.Level.Parts,
            change.Moves,new(counts)){JobStamp="test"};
        var g=req.Gil.Parts.ToArray();var l=req.Level.Parts.ToArray();
        for(int i=0;i<change.Moves.Length;i++){
            Check(X.Stage(plan,g,l,id=>counts[id])==i,"resume at verified stage "+i);
            var m=change.Moves[i];
            (m.Slot==0?g:l)[m.Part]=m.To;counts[m.To]--;counts[m.From]++;
        }
        Check(X.Stage(plan,g,l,id=>counts[id])==change.Moves.Length &&
            g.SequenceEqual(change.Gil.Parts) && l.SequenceEqual(change.Level.Parts) &&
            counts.All(k=>bags[k.Key]==k.Value),"both sets verified and temporary spares returned");
    }
}
