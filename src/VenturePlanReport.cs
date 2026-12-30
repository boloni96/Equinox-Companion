namespace EquinoxCompanion;

internal static class VenturePlanReport
{
    internal sealed record TaskInfo(uint Id,string Name,int Cost,int Minutes,string Requirement);
    internal sealed record Prediction(string Action,string Check,int? Assigned,int? Length,string? End,TaskInfo? Assignment);

    internal static string SpendingBlock(int tokens,int cost,SupplyForecast? forecast,SupplySettings settings)
    {
        var reason=VenturePolicy.Funds(tokens,cost);
        if(reason!="" || forecast is not {} f)return reason;
        if(settings.Enabled && f.Unknown>0)return "Check unavailable plans before spending";
        return (f with{Tokens=tokens}).CanSpend(settings,cost)?"":"Holding emergency Venture reserve";
    }

    // NextVenture and the bell supply policy provide the task. Never advance progress on export.
    internal static Prediction Predict(VentureProfile profile,long now,VentureOrder order,VenturePlan? plan,
        VentureProgress? progress,TaskInfo? task,bool atCap,bool questNeeded,int free,int tokens,
        SupplyForecast? forecast,SupplySettings settings)
    {
        var row=profile.Row;
        int? assigned=plan==null?null:VenturePolicy.Index(plan,order,progress);
        Prediction Result(string action,string check="",TaskInfo? expected=null)=>
            new(action,check,assigned,plan?.Length,plan?.End.ToString(),expected);
        if(!order.Enabled)return Result("Off");
        if(questNeeded)return Result("Check access","Complete the retainer venture unlock quest");
        if(profile.State(now)==VentureState.Unrecorded)return Result("Verify at bell","No confirmed bell timer or roster");
        if(row.Job<=0)return Result("Preparation","Assign a retainer class");
        bool collect=row.Task!=0;
        string prefix=profile.State(now)==VentureState.Away?"On return · ":"";
        if(collect && free is >=0 and <2)return Result(prefix+"Check space before collection","Need two free bag slots for rewards",task);
        string stop=prefix+(collect?"Collect only":"Idle");
        if(order.Mode==VentureMode.Collect)return Result(stop);
        if(order.Mode==VentureMode.Plan && plan==null)return Result(stop,"Choose a saved plan");
        if(plan!=null && plan.Next(assigned!.Value)==0)return Result(stop+" · plan finished");
        if(order.EffectiveMode(row.Level)==VentureMode.Level && atCap)return Result(stop,"Character level cap reached");
        if(task==null)return Result(stop,order.Mode switch{
            VentureMode.Repeat=>"No previous venture",VentureMode.Level=>"No eligible level-up venture",_=>"Verify task at bell"});
        string block=task.Requirement!=""?task.Requirement:SpendingBlock(tokens,task.Cost,forecast,settings);
        if(profile.State(now)!=VentureState.Away && task.Requirement=="" && settings.Enabled && settings.Buy &&
            forecast is {} f && f.DispatchGap(settings)>0)
            return Result("Check seals and restock → "+task.Name,
                $"Ready orders need {f.DispatchGap(settings)} more Ventures to keep the reserve",task);
        if(block!="")return Result(stop+" · assignment on hold",block,task);
        return Result(prefix+(collect?"Collect → ":"Send → ")+task.Name,"",task);
    }
}
