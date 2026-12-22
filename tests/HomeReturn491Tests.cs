using System.Runtime.CompilerServices;
using EquinoxCompanion;
internal static class HomeReturn491Tests
{
    [ModuleInitializer] internal static void Run(){
        foreach(var stage in new[]{NativeTravelStage.VisitIntro,NativeTravelStage.TransferConfirm,NativeTravelStage.TransferWait})
            if(!NativeTravelPolicy.HomeReturnRejected(stage,true,"Unable to return to Home World.\n[1000]"))throw new Exception("Home rejection must be recognized before and after submission");
        if(NativeTravelPolicy.HomeReturnRejected(NativeTravelStage.Login,true,"Unable to return to Home World. [1000]")||
           NativeTravelPolicy.HomeReturnRejected(NativeTravelStage.TransferWait,false,"Unable to return to Home World. [1000]")||
           NativeTravelPolicy.HomeReturnRejected(NativeTravelStage.TransferWait,true,"Arrived safely on Raiden"))throw new Exception("Unrelated dialog classified as home rejection");
        Console.WriteLine("491 explicit home-return rejection stage guards passed.");
        CheckAutomaticRetry();
    }

    private static void CheckAutomaticRetry()
    {
        const string rejection="Unable to return to Home World. \r[1000]";
        var retry=new HomeReturnRetry();
        var now=DateTimeOffset.UnixEpoch;
        bool Accept(string text=rejection,NativeTravelStage stage=NativeTravelStage.TransferConfirm,
            bool returning=true,bool succeeded=false,uint leg=410,uint home=410)=>
            retry.CanDismiss(stage,returning,succeeded,leg,home,text);

        if(!Accept() || !Accept(stage:NativeTravelStage.TransferWait) || !Accept(stage:NativeTravelStage.Destination) ||
           Accept(stage:NativeTravelStage.CharacterMenu) || Accept(stage:NativeTravelStage.Login) ||
           Accept(returning:false) || Accept(succeeded:true) || Accept(leg:87) || Accept(leg:0,home:0) ||
           Accept("Unable to return to Home World. [1001]") || Accept("Unable to log in. [1000]") ||
           Accept("Successfully returned to Home World.") || Accept(rejection+" Additional message"))
            throw new Exception("Only the current home return's exact [1000] rejection may be dismissed.");

        foreach(var seconds in new[]{5,10,20,30,30}){
            if(!Accept() || retry.Waiting || retry.Resume(now,false))
                throw new Exception("An attempt must start with the matching game refusal.");
            retry.Dismissed(now);
            var due=now.AddSeconds(seconds);
            if(Accept() || !retry.Waiting || retry.RetryAt!=due)
                throw new Exception("A lingering popup must not receive another click.");
            retry.Dismissed(now.AddMilliseconds(500));
            if(retry.RetryAt!=due || retry.Resume(due.AddMilliseconds(-1),false) || retry.Resume(due,true) ||
               !retry.Resume(due.AddMilliseconds(500),false) || retry.Resume(due.AddSeconds(1),false))
                throw new Exception("Retry exactly once after both the countdown and dialog close.");
            now=due.AddSeconds(15);
        }
        var nextTrip=new HomeReturnRetry();
        if(retry.Attempts!=5 || nextTrip.Waiting || nextTrip.Attempts!=0)
            throw new Exception("Return attempts must belong to one trip.");
        Console.WriteLine("Home return [1000] exact dialog, delayed dismissal, retry countdown and trip isolation passed.");
    }
}
