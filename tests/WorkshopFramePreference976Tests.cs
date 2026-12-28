using System.Runtime.CompilerServices;
using System.Text.Json;
using EquinoxCompanion;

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

        var q=JsonSerializer.Deserialize<WorkshopQueueSave>("""{"Character":42,"AutoFrames":true}""")!;
        Check(q.AutoFrames && !q.RememberAutoFrames,"old saves keep the current queue only");
        WorkshopPolicy.Clear(q,0,"");
        Check(!q.AutoFrames && !q.RememberAutoFrames,"an old queue grants no future exchanges");

        WorkshopPolicy.SetFramePreference(q,true,true);
        q.World=1;q.House="workshop";q.FrameBases=1;q.Items=[new(21795,"Stern",1)];
        WorkshopPolicy.Clear(q,0,"");
        Check(q.AutoFrames && q.RememberAutoFrames && q.Character==42,"explicit opt-in survives Clear");
        Check(q.Items.Length==0 && q.FrameBases==0 && q.World==0 && q.House=="","Clear still resets the projects and workshop");
        q=JsonSerializer.Deserialize<WorkshopQueueSave>(JsonSerializer.Serialize(q))!;
        Check(q.AutoFrames && q.RememberAutoFrames && q.Character==42,"the saved preference survives reload");
        var other=new WorkshopQueueSave{Character=43};
        Check(!other.AutoFrames && !other.RememberAutoFrames,"a new character starts with both options off");

        q.Items=[new(21795,"Stern",1)];q.Completed=1;q.World=1;q.House="workshop";
        Check(WorkshopPolicy.ClearCompleted(q)==1 && q.Items.Length==0 && q.Completed==0 && q.House==""
            && q.AutoFrames && q.RememberAutoFrames,"removing the final completed project keeps the preference");
        WorkshopPolicy.SetFramePreference(q,true,false);
        Check(q.AutoFrames && !q.RememberAutoFrames,"unchecking Remember leaves the current queue enabled");
        q.Items=[new(21795,"Stern",1)];q.Completed=1;
        Check(WorkshopPolicy.ClearCompleted(q,0)==1 && !q.AutoFrames,"a one-time queue resets on the final row");
        WorkshopPolicy.SetFramePreference(q,true,true);
        WorkshopPolicy.SetFramePreference(q,false,true);
        Check(!q.AutoFrames && !q.RememberAutoFrames,"disabling Automatic frames revokes the preference");
        WorkshopPolicy.Clear(q,0,"");
        Check(!q.AutoFrames && !q.RememberAutoFrames,"clearing a disabled queue leaves it disabled");
        Console.WriteLine($"PASS 976 workshop frame preferences · {checks} checks");
    }
}
