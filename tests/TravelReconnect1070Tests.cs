using System.Runtime.CompilerServices;
using EquinoxCompanion;

internal static class TravelReconnect1070Tests
{
    private sealed class Port : IGardenCarePort
    {
        public bool Submitted,Received;
        public int Opens,Actions,Reads,Closes,Resets;
        public DateTimeOffset Sent;
        public void Validate(){}
        public bool Reconnected(int bed,GardenCareAction action){Resets++;return Submitted;}
        public bool Open(int bed){Opens++;return true;}
        public bool Act(int bed,GardenCareAction action){Actions++;return true;}
        public bool Confirmed(int bed,GardenCareAction action,DateTimeOffset sent)
        {Sent=sent;Reads++;return Received;}
        public bool Close(int bed){Closes++;return true;}
        public void Release(){}
    }

    [ModuleInitializer] internal static void Run()
    {
        int checks=0;
        void Check(bool ok,string cause)
        {
            if(!ok)throw new Exception("Garden reconnect · "+cause);
            checks++;
        }
        var now=DateTimeOffset.UnixEpoch;
        var port=new Port();
        var run=new GardenCareRun(port);
        void Tick(){now=now.AddMilliseconds(200);run.Tick(now);}
        void Reconnect(){now=now.AddMinutes(5);run.Reconnected(now);}
        run.Start([1,2],GardenCareAction.Plant,now);
        Tick();Reconnect();Tick();
        Check(run.Running && port.Opens==2 && port.Actions==0,"recover stale menu before action");
        Tick();Reconnect();Tick();
        Check(port.Opens==3 && port.Actions==1 && port.Reads==0,"unsubmitted planting reopens bed");
        port.Submitted=true;
        Tick();
        var sent=now;
        Reconnect();Tick();Reconnect();Tick();
        Check(port.Actions==2 && port.Reads==2 && port.Sent==sent && run.Completed==0,
            "two disconnects preserve original submission without duplicate action");
        port.Received=true;
        Tick();Reconnect();Tick();
        Check(run.Running && run.Completed==1 && port.Closes==1 && port.Actions==2,
            "disconnect after receipt cannot replant a completed bed");
        Tick();Tick();Tick();Tick();
        Check(!run.Running && run.Completed==2 && port.Actions==3 && port.Closes==2,"continue next bed once");
        int resets=port.Resets;
        Reconnect();Tick();
        Check(port.Resets==resets && !run.Running,"completed runs stay closed");
        run.Start([3],GardenCareAction.Harvest,now);
        Tick();run.Stop("manual stop");Reconnect();Tick();
        Check(!run.Running && port.Resets==resets && run.Status=="manual stop","stop cancels recovery");
        port.Received=false;
        run.Start([4],GardenCareAction.Fertilize,now);
        Tick();Tick();Reconnect();Tick();
        now=now.AddMinutes(5);Tick();
        Check(!run.Running && run.Completed==0 && port.Actions==4 && run.Status.Contains("not retried"),
            "missing confirmation times out safely");
        Console.WriteLine($"PASS travel reconnect 1070 · {checks} checks");
    }
}
