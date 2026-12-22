using System.Runtime.CompilerServices;
using EquinoxCompanion;
using K=EquinoxCompanion.SubmarineKits;

internal static class SubmarineKits887Tests
{
    private static void Require(bool ok,string message){if(!ok)throw new Exception(message);}

    [ModuleInitializer] internal static void Run()
    {
        K.Bag Stock(string id,int n,int credits,uint bridge=K.Unkiu)=>new(id,id,true,false,
            new(){[K.Hull]=n,[K.Stern]=n,[K.Bow]=n,[bridge]=n,[K.Credit]=credits});
        K.Company Second(string id,K.Bag bag)=>new(id,id,1,2,[new("First",true,true)],[bag]);
        var fcs=Enumerable.Range(1,13).Select(i=>Second(i.ToString(),Stock("operator"+i,i<=4?1:0,i<=4?3:0))).ToList();
        fcs.Add(fcs[0] with{Name="same FC on another account"});
        fcs.Add(new("locked","locked",1,1,[],[]));
        var slots=K.Plan(fcs,true);
        Require(slots.Count==13 && slots.Count(x=>x.Supplied)==4 &&
            slots.Count(x=>x.Missing.Length==4)==9 && slots.Sum(s=>s.CreditsMissing)==27,"Thirteen slots less four supplied.");
        var queue=K.ToQueue(slots,[],0);
        Require(queue.Count==4 && queue[K.Unkiu]==9 && queue.Values.Sum()==36 && !queue.ContainsKey(K.Credit),"Only craft nine SSSU kits.");
        Require(K.ToQueue(slots,queue.Select(p=>(p.Key,p.Value)),0).Count==0,"Repeat click duplicated pending projects.");
        Require(K.ToQueue(slots,[(K.Hull,3),(K.Hull,2),(K.Stern,5)],4)[K.Hull]==8,"Count unfinished queue suffix only.");
        var basic=K.ToQueue(K.Plan(fcs,false),[],0);
        Require(basic[K.Shark]==9 && !basic.ContainsKey(K.Unkiu),"SSSS must still recognize delivered upgrade sets.");
        var noCredit=K.Plan([Second("1",Stock("a",1,2))],true).Single();
        Require(!noCredit.Supplied && noCredit.CreditsMissing==1 && noCredit.Missing.Length==0,"No duplicate parts for a missing credit.");
        var multi=K.Plan([Second("1",Stock("a",2,7)) with{Slots=3}],true);
        Require(multi[0].Supplied && multi[1].CreditsMissing==1 && multi[1].Missing.SequenceEqual(new[]{K.Shark}),"A donor and three credits cannot be used twice.");
        var spare=K.Plan([Second("1",Stock("a",1,3,K.Shark))],true).Single();
        Require(spare.Supplied && !spare.Upgrade,"An available Shark bridge takes priority.");
        var unknown=K.Plan([new("1","FC",0,1,[],[new("x","x",true,false,null)])],true).Single();
        Require(!unknown.Known && !unknown.Supplied && !unknown.Upgrade && unknown.Cost==1,"Unknown bags and first sub.");
        var a=Stock("a",1,3);a.Counts!.Remove(K.Bow);
        var b=Stock("b",1,3);b.Counts!.Remove(K.Hull);
        var split=K.Plan([Second("1",a) with{Members=[a,b]}],true).Single();
        Require(!split.Supplied && split.Missing.Length==1,"Never borrow another character's part.");
        var held=K.Plan([Second("1",Stock("a",1,3)) with{Donors=[new("First",false,false)]}],true).Single();
        Require(held.Supplied && held.Readiness.Contains("rank"),"Separate supplied kits from a rank-ready swap.");
        Require(K.AllShark(3,4,1,2) && !K.AllShark(3,4,1,6) && K.CanSwap(true,3,3,1,1,1,0,1)
            && !K.CanSwap(false,3,3,1,1,1,0,1) && !K.CanSwap(true,3,3,1,1,1,1,1)
            && !K.CanSwap(true,3,2,1,1,1,0,1) && !K.CanSwap(true,1,3,1,1,1,0,1)
            && !K.CanSwap(true,3,3,1,0,1,0,1),"Invalid bridge swap preconditions.");
        Require(K.ReceivedBridge(0,1,1,0,6) && !K.ReceivedBridge(0,1,0,0,6)
            && !K.ReceivedBridge(0,1,1,0,2) && !K.ReceivedBridge(0,1,1,1,6),"Both sides of a bridge swap must be verified.");
        CheckArtisan();
        Console.WriteLine("887 kits passed · 13 open / 4 supplied / 9 missing · split bags, credits, queue, bridge receipts and Artisan handoff.");
    }

    private static void CheckArtisan()
    {
        var list=new ArtisanActivity(true,false,false,false);
        var paused=list with{Paused=true,StopRequested=true};
        var idle=new ArtisanActivity(false,false,false,false);
        Require(list.Before(true,true,false)==ArtisanStep.Wait && list.Before(false,true,false)==ArtisanStep.Request &&
            paused.Before(false,true,true)==ArtisanStep.Wait && paused.Before(false,false,true)==ArtisanStep.Continue &&
            (list with{Paused=true}).Before(false,false,false)==ArtisanStep.Continue &&
            idle.Before(false,false,false)==ArtisanStep.Continue,"Wait for synthesis and preserve other people's pauses.");
        var loggedOut=paused with{List=false,Paused=false};
        Require(paused.After(1,2,false,true,ArtisanTask.List,true,true)==ArtisanStep.Wait &&
            paused.After(1,1,true,true,ArtisanTask.List,true,false)==ArtisanStep.Wait &&
            paused.After(1,1,false,false,ArtisanTask.List,true,false)==ArtisanStep.Wait &&
            paused.After(1,1,false,true,ArtisanTask.List,true,false)==ArtisanStep.Resume &&
            loggedOut.After(1,1,false,true,ArtisanTask.List,true,true)==ArtisanStep.Resume &&
            loggedOut.After(1,1,false,true,ArtisanTask.List,false,true)==ArtisanStep.KeepPaused &&
            loggedOut.After(1,1,false,true,ArtisanTask.List,true,false)==ArtisanStep.KeepPaused &&
            idle.After(1,1,false,true,ArtisanTask.List,true,false)==ArtisanStep.KeepPaused,"Guard the original owner's pause across logins.");
        Require((idle with{Repeat=true}).Before(false,false,false)==ArtisanStep.Request &&
            loggedOut.After(1,1,false,true,ArtisanTask.Repeat,true,true)==ArtisanStep.Resume,"Repeat recipe handoff.");
        var checkpoint=new ArtisanListMark(17,1,[11,12,12],[(11,1),(12,2)]);
        Require(checkpoint.Matches(new(17,1,[11,12,12],[(11,1),(12,2)])) &&
            !checkpoint.Matches(checkpoint with{Index=0}) && !checkpoint.Matches(checkpoint with{Id=18}) &&
            !checkpoint.Matches(checkpoint with{Recipes=[(11,1),(12,3)]}) &&
            !checkpoint.Matches(checkpoint with{Sequence=[11,13,12]}),"Never rewind, substitute or restart a changed list.");
    }
}
