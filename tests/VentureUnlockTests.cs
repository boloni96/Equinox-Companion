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
            "manual combat navigation is scoped to the three exact route transitions");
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
    }
}
