using System.Numerics;
using Dalamud.Game.ClientState.Objects.Enums;
using Dalamud.Game.ClientState.Objects.Types;
namespace EquinoxCompanion;
public sealed partial class Plugin
{
    private readonly Queue<Vector3> escortTrail=new();
    private Vector3? escortLastSample;
    private ulong escortActor;
    private float escortPace=1;
    private bool escortHolding;
    private static readonly Vector3 TorgalStart=new(433.423f,7.74111f,151.393f);
    private bool torgalDeparted,torgalRestarting,torgalReachedDestination,torgalPlayerReachedMarker;
    private int torgalRetries;
    private DateTimeOffset torgalRetryAt;
    private void ResetTorgalRecovery(){torgalPlayerReachedMarker=torgalReachedDestination=torgalDeparted=torgalRestarting=false;torgalRetries=0;torgalRetryAt=default;}
    private unsafe bool CloseFollowingTutorial(){
        var manager=FFXIVClientStructs.FFXIV.Client.UI.RaptureAtkUnitManager.Instance();
        if(manager==null)return false;
        var addon=manager->AtkUnitManager.FocusedAddon;
        if(addon==null||!addon->IsReady||!addon->IsVisible)return false;
        var lines=TravelNodeText(&addon->UldManager);
        if(!lines.Any(t=>t.Contains("What Following Entails",StringComparison.Ordinal))||
           !lines.Any(t=>t.Contains("follow an NPC to a designated location",StringComparison.Ordinal)))return false;
        HoldEscort("Closing the Following tutorial");addon->Close(true);return true;
    }
    private unsafe bool RecoverTorgal(IGameObject? leader,DateTimeOffset now){
        if(leader?.BaseId!=1046053)return false;
        var distance=Vector3.Distance(leader.Position,TorgalStart);
        if(distance>16){torgalDeparted=true;torgalRestarting=false;return false;}
        if(distance>7||!torgalDeparted)return false;
        if(!torgalRestarting){
            ClearEscortTrail();StopIndependentWalk("Torgal returned to the start");
            independentStep=0;ClearQuestCheckpoint();torgalRetryAt=now.AddSeconds(2);torgalRestarting=true;
        }
        if(now<torgalRetryAt){HoldEscort("Waiting for Torgal to start moving");return true;}
        var npc=leader.IsTargetable?leader:Objects.FirstOrDefault(o=>o.BaseId==1046052&&o.IsTargetable&&Vector3.Distance(o.Position,TorgalStart)<7);
        if(npc==null){HoldEscort("Waiting for the escort restart interaction");return true;}
        if(!IndependentWalk(npc.Position,InteractionLimit(npc),now,allowFlight:false,interactionTarget:npc,useInteractionRegion:true))return true;
        if(torgalRetries>=3){StopIndependentQuest("Escort restart was not confirmed. Speak to the NPC at the starting point and resume.",true);return true;}
        var system=FFXIVClientStructs.FFXIV.Client.Game.Control.TargetSystem.Instance();if(system==null)return true;
        Targets.Target=npc;independentNpc=npc.BaseId;independentActionAt=now;
        system->InteractWithObject((FFXIVClientStructs.FFXIV.Client.Game.Object.GameObject*)npc.Address,true);
        torgalRetries++;torgalRetryAt=now.AddSeconds(8);questToolsStatus="Restarting the Torgal escort";return true;
    }
    private void ClearEscortTrail(){escortTrail.Clear();escortLastSample=null;escortActor=0;escortHolding=false;escortPace=1;}
    private void HoldEscort(string status){
        if(independentPath!=null||independentSearch!=null||independentMoving)StopIndependentWalk(status);
        questToolsStatus+=" · "+status;
    }
    private bool FollowQuestActor(IGameObject? actor,Vector3 marker,DateTimeOffset now){
        if(Objects.LocalPlayer is not {} self)return false;
        if(actor==null){ClearEscortTrail();HoldEscort("Waiting for the escort NPC to appear");return false;}
        var here=actor.Position;
        if(escortActor!=actor.GameObjectId){if(escortActor!=0)StopIndependentWalk("Escort actor changed");ClearEscortTrail();escortActor=actor.GameObjectId;}
        if(Vector3.Distance(here,marker)<=7&&Vector3.Distance(self.Position,marker)<=10)return true;
        var gap=Vector3.Distance(self.Position,here);
        if(gap<=(escortHolding?3f:1.8f)){
            escortHolding=true;
            escortTrail.Clear();escortLastSample=null;HoldEscort("Keeping pace with "+actor.Name.TextValue);return false;
        }
        escortHolding=false;
        escortPace=Math.Clamp((gap-1.5f)/4,.3f,1f);
        if(escortLastSample==null||Vector3.DistanceSquared(here,escortLastSample.Value)>=1){
            if(escortTrail.Count>=160){HoldEscort("Escort moved out of reach");return false;}
            escortTrail.Enqueue(here);escortLastSample=here;
        }
        questToolsStatus+=" · following "+actor.Name.TextValue;
        if(independentEscortWaypoint && (independentPath!=null || independentSearch!=null || independentRetryAt!=default)){
            ExtendEscortPath(self.Position);
            return false;
        }
        if(independentEscortWaypoint && independentWalkFailure.Length>0)throw new InvalidOperationException(independentWalkFailure);
        while(escortTrail.TryPeek(out var reached)&&Vector3.Distance(self.Position,reached)<=1)escortTrail.Dequeue();
        if(escortTrail.TryPeek(out var point)){
            var arrived=IndependentWalk(point,.65f,now,allowFlight:false,geometryOnly:true,escortWaypoint:true);
            if(arrived || independentEscortWaypoint && (independentPath!=null || independentSearch!=null))
                escortTrail.Dequeue();
        }
        return false;
    }
    private void ExtendEscortPath(Vector3 position)
    {
        if(independentPath is not {Length:>0} path || independentSearch!=null || independentPendingPath!=null ||
            independentBacktracking || independentRetryAt!=default || independentWaypoint>=path.Length ||
            !escortTrail.TryPeek(out var next))return;
        // Keep a short rolling path. A blocked bend remains queued for the ordinary route search.
        if(Vector3.DistanceSquared(independentGoal,position)>64)return;
        var tail=path[^1];
        var extension=VerifiedWalkingOpening.ShortDirect(independentCollision,tail,next,8);
        if(extension.Length<2 || !AvoidStalledTargets.ClearOfBlocked(tail,next,independentBlockedTargets))return;
        var keepFrom=Math.Max(0,independentWaypoint-1);
        independentPath=[..path[keepFrom..],..extension[1..]];
        independentWaypoint-=keepFrom;
        independentCheckedWaypoint=-1;
        independentGoal=next;
        escortTrail.Dequeue();
    }
    private IGameObject? FindTorgal(Vector3 self)=>Objects.Where(o=>o.ObjectKind is ObjectKind.EventNpc or ObjectKind.BattleNpc)
        .Where(o=>o.BaseId is 1046053 or 1046057 && Vector3.DistanceSquared(o.Position,self)<=60*60)
        .OrderByDescending(o=>o.GameObjectId==escortActor).ThenBy(o=>Vector3.DistanceSquared(o.Position,self)).FirstOrDefault();
}
