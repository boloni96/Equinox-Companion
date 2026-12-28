using System.Runtime.CompilerServices;
using System.Text.Json;
using EquinoxCompanion;
using JsonConvert=Newtonsoft.Json.JsonConvert;

internal static class WorkshopFramePreference976Tests
{
    [ModuleInitializer] internal static void Run()
    {
        int checks=0;
        void Check(bool ok,string why)
        {
            if(!ok)throw new InvalidOperationException("Workshop frame preference · "+why);
            checks++;
        }

        // Snapshot uses System.Text.Json. The config file uses Newtonsoft.Json.
        static WorkshopQueueSave[] Reload(params WorkshopQueueSave[] queues)
        {
            var snapshot=JsonSerializer.Deserialize<WorkshopQueueSave[]>(JsonSerializer.Serialize(queues))!;
            return JsonConvert.DeserializeObject<WorkshopQueueSave[]>(JsonConvert.SerializeObject(snapshot))!;
        }
        const string reset="""{"Character":42,"AutoFrames":false,"RememberAutoFrames":false}""";
        const string remembered="""{"Character":43,"AutoFrames":true,"RememberAutoFrames":true}""";
        var q=JsonConvert.DeserializeObject<WorkshopQueueSave>(reset)!;
        var other=JsonConvert.DeserializeObject<WorkshopQueueSave>(remembered)!;
        Check(new WorkshopQueueSave().AutoFrames && other.AutoFrames,"new and previously enabled queues default on");
        Check(q.AutoFrames && JsonSerializer.Deserialize<WorkshopQueueSave>(reset)!.AutoFrames,
            "legacy queue resets are not explicit opt-outs");
        const string disabled="""{"AutoFramesDisabled":true,"AutoFrames":true,"RememberAutoFrames":true}""";
        Check(!JsonConvert.DeserializeObject<WorkshopQueueSave>(disabled)!.AutoFrames &&
            !JsonSerializer.Deserialize<WorkshopQueueSave>(disabled)!.AutoFrames,"stale fields cannot override a newer opt-out");

        q.AutoFrames=false;
        q.World=1;q.House="workshop";q.FrameBases=1;q.Items=[new(21795,"Stern",1)];
        WorkshopPolicy.Clear(q,0,"");
        Check(!q.AutoFrames && q.Character==42 && q.Items.Length==0 && q.FrameBases==0 && q.World==0 && q.House=="",
            "Clear resets project progress and preserves the character's off choice");
        var saved=Reload(q,other);
        q=saved.Single(x=>x.Character==42);
        Check(!q.AutoFrames && saved.Single(x=>x.Character==43).AutoFrames,"reload preserves independent character choices");

        var upgrade=new RetrievalEntry(101,"Upgrade",1){Purpose=WorkshopPurpose.Upgrade};
        var kit=new RetrievalEntry(102,"Kit",1){Purpose=WorkshopPurpose.Registration};
        var original=new RetrievalEntry(103,"Original",1){Purpose=WorkshopPurpose.FrameOriginal};
        static uint Part(ushort id)=>id==21?101u:0u;
        q.Items=[upgrade,kit,original];
        WorkshopPolicy.BindForRun(q,1,"workshop");
        Check(WorkshopPartPlan.Schedule(q,Part) && q.Items.SequenceEqual(new[]{kit,upgrade,original}) && !q.AutoFrames,
            "starting an upgrade queue with frames off only prioritizes the registration kit");
        q.Completed=3;
        Check(WorkshopPolicy.ClearCompleted(q)==3 && q.Items.Length==0 && q.House=="" && !q.AutoFrames,
            "clearing the final completed projects keeps frames off");
        q=Reload(q).Single();
        Check(!q.AutoFrames,"an empty queue remembers off on the next login");
        q.AutoFrames=true;
        q.Items=[upgrade,kit,original];
        Check(WorkshopPartPlan.Schedule(q,Part) && q.Items.SequenceEqual(new[]{kit,original,upgrade}) && q.AutoFrames,
            "manual re-enable restores frame preparation before upgrades");
        WorkshopPolicy.Clear(q,0,"");
        Check(Reload(q).Single().AutoFrames,"manual re-enable survives clearing and reload");
        q.Items=[kit];q.Completed=1;
        Check(WorkshopPolicy.ClearCompleted(q,0)==1 && q.AutoFrames,"trimming the final row keeps frames on");
        Console.WriteLine($"PASS workshop frame preferences · {checks} checks");
    }
}
