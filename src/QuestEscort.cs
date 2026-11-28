using System.Numerics;
using Dalamud.Game.ClientState.Objects.Enums;
using Dalamud.Game.ClientState.Objects.Types;
namespace EquinoxCompanion;
public sealed partial class Plugin
{
    private readonly Queue<Vector3> escortTrail=new();
    private Vector3? escortLastSample;
    private ulong escortActor;
    private void ClearEscortTrail(){escortTrail.Clear();escortLastSample=null;escortActor=0;}
    private void HoldEscort(string status){
        if(independentPath!=null||independentSearch!=null||independentMoving)StopIndependentWalk(status);
        questToolsStatus+=" · "+status;
    }
    private bool FollowQuestActor(IGameObject? actor,Vector3 marker,DateTimeOffset now){
        if(Objects.LocalPlayer is not {} self)return false;
        if(actor==null){ClearEscortTrail();HoldEscort("Waiting for the escort NPC to appear");return false;}
        var here=actor.Position;
        if(escortActor!=actor.GameObjectId){ClearEscortTrail();escortActor=actor.GameObjectId;}
        if(Vector3.Distance(here,marker)<=7&&Vector3.Distance(self.Position,marker)<=10)return true;
        if(Vector3.Distance(self.Position,here)<=3){
            escortTrail.Clear();escortLastSample=here;HoldEscort("Keeping pace with "+actor.Name.TextValue);return false;
        }
        if(escortLastSample==null||Vector3.Distance(here,escortLastSample.Value)>=2||escortTrail.Count==0){
            if(escortTrail.Count>=160){HoldEscort("Escort moved out of reach");return false;}
            escortTrail.Enqueue(here);escortLastSample=here;
        }
        while(escortTrail.TryPeek(out var reached)&&Vector3.Distance(self.Position,reached)<=2)escortTrail.Dequeue();
        if(escortTrail.TryPeek(out var point)){
            if(IndependentWalk(point,1.5f,now,allowFlight:false,geometryOnly:true))escortTrail.Dequeue();
            questToolsStatus+=" · following "+actor.Name.TextValue;
        }
        return false;
    }
    private IGameObject? FindTorgal(Vector3 self)=>Objects.Where(o=>o.ObjectKind is ObjectKind.EventNpc or ObjectKind.BattleNpc)
        .Where(o=>o.BaseId is 1046053 or 1046057 && Vector3.DistanceSquared(o.Position,self)<=60*60)
        .OrderByDescending(o=>o.GameObjectId==escortActor).ThenBy(o=>Vector3.DistanceSquared(o.Position,self)).FirstOrDefault();
}
