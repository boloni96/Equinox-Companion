using System.Runtime.CompilerServices;
using EquinoxCompanion;

internal static class RetainerExit953Tests
{
    [ModuleInitializer] internal static void Run()
    {
        int count=0;
        void Check(bool ok,string label)
        {
            if(!ok)throw new InvalidOperationException("Companion 953 · "+label);
            count++;
        }
        // Regression sequence from a failed listing. The venture reward came
        // from a different retainer than the one selling it.
        const ulong player=1,seller=2,source=3;
        const uint territory=10;
        var menu=new DateTimeOffset(2026,12,27,7,22,18,TimeSpan.Zero);
        bool Leave(bool automatic=true,bool submitted=true,bool review=true,ulong current=player,
            bool character=true,bool place=true,ulong selected=seller,bool atBell=true)=>
            RetainerExitPolicy.CanLeaveListing(automatic,submitted,review,player,current,character,place,seller,selected,atBell);
        Check(Leave() && Leave(atBell:false,selected:0),"release a timed-out submitted listing while preserving its review");
        Check(!Leave(automatic:false) && !Leave(submitted:false) && !Leave(review:false),"manual bell and pre-submit actions excluded");
        Check(!Leave(current:4) && !Leave(character:false) && !Leave(place:false) && !Leave(selected:source),
            "do not unwind a different character, zone or seller");

        var exit=new RetainerExitPolicy();
        BellExitAction Read(string window,int seconds,ulong selected=seller,bool pending=false)
        {
            var at=menu.AddSeconds(seconds);
            exit.Observe(player,territory,seller,selected,window,at);
            return exit.Next(at,selected,pending);
        }
        Check(Read("RetainerSellList",-3,pending:true)==BellExitAction.Wait,"pending inventory operation");
        Check(Read("RetainerSellList",-2)==BellExitAction.CloseWindow,"close the selling list");
        Check(Read("SelectString",0)==BellExitAction.Menu,"look for enabled Quit");
        exit.SentQuit();
        Check(Read("Waiting for the bell",1,0)==BellExitAction.Wait && exit.Active,"blank frame is not completion");
        Check(Read("Talk",2)==BellExitAction.Dialogue && RetainerMenuPolicy.TalkOwner(seller,seller,seller,true,false),
            "farewell is handled after Quit");
        Check(Read("Talk",3)==BellExitAction.Wait && Read("Talk",4)==BellExitAction.Dialogue,"debounce and retry a missed click");
        Check(!exit.Warn(menu.AddSeconds(16)) && exit.Warn(menu.AddSeconds(17)) && !exit.Warn(menu.AddSeconds(18)),
            "no progress warning fires once, callbacks do not hide a stall");
        Check(Read("Talk",5*3600+25*60)==BellExitAction.Dialogue && Read("Talk",5*3600+25*60+2)==BellExitAction.Wait,
            "after five hours and 25 minutes a recognized farewell is still recoverable, at reduced frequency");
        bool Farewell(ulong current=player,uint zone=territory,bool atBell=true,ulong selected=0,
            ulong active=0,bool blocked=false,string? speaker="Querolasaber")=>
            exit.Farewell(current,zone,atBell,selected,active,blocked,"Querolasaber",speaker);
        Check(Farewell(),"verified named farewell after the active pointer clears");
        Check(!Farewell(current:5) && !Farewell(zone:12) && !Farewell(atBell:false) && !Farewell(selected:source) &&
            !Farewell(active:source) && !Farewell(blocked:true) && !Farewell(speaker:"Mastergoddess") && !Farewell(speaker:null),
            "do not accept another speaker, owner, menu or bell");
        Check(Read("RetainerList",19527,0)==BellExitAction.CloseList && !exit.Warned && exit.Active,
            "return to list and keep waiting for the game to release the bell");
        Check(!exit.SameVisit(player,territory,false),"release the queue only after leaving the bell");
        Check(!GatheringHandoff.CanRestore(player,player,true,false,false) &&
            !GatheringHandoff.CanRestore(player,player,false,true,false) &&
            !GatheringHandoff.CanRestore(player,player,false,false,true),
            "keep gathering paused through the conversation, venture route and inherited fleet pause");
        Check(GatheringHandoff.CanRestore(player,player,false,false,false) &&
            !GatheringHandoff.CanRestore(player,4,false,false,false) &&
            !GatheringHandoff.CanRestore(0,player,false,false,false),
            "restore only our own pause on the gathering character once work releases it");
        exit.Reset();
        Check(!exit.Active && !exit.QuitSent && !Farewell(),"do not carry a Quit into the next session");
        exit.Observe(player,territory,0,seller,"Talk",menu);
        Check(exit.Next(menu,seller,false)==BellExitAction.Dialogue && !Farewell(),"already stuck on Talk needs the normal live owner checks");
        Check(Read("Talk",2,source)==BellExitAction.Wait && exit.ChangedRetainer,"retainer changed while paused");
        foreach(string blocked in new[]{"SelectYesno","JournalAccept","JournalResult","InputNumeric","Trade","Request","RetainerTaskAsk","RetainerTaskResult","Shop","Unknown"})
            Check(Read(blocked,5)==BellExitAction.Wait,blocked+" remains untouched");
        Check(!RetainerMenuPolicy.TalkOwner(seller,source,seller,true,false) &&
            !RetainerMenuPolicy.TalkOwner(seller,seller,seller,false,false) &&
            !RetainerMenuPolicy.TalkOwner(seller,seller,seller,true,true),"no dialogue click without a clean bell session");
        Console.WriteLine($"PASS 953 · {count} retainer exit and listing handoff checks");
    }
}
