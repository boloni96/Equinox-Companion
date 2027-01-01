namespace EquinoxCompanion;

internal static class VenturePlanReport
{
    internal sealed record TaskInfo(uint Id,string Name,int Cost,int Minutes,string Requirement);
    internal sealed record Prediction(string Action,string Check,int? Assigned,int? Length,string? End,TaskInfo? Assignment);
    internal sealed record ReturnFunding(long At,int Gap,string Action,string Check="");

    internal static ReturnFunding? PreviewReturn(SupplyForecast? forecast,SupplySettings settings,
        SupplyOwner? owner,int today,long now,bool review,long retryAfter)
    {
        if(!settings.Enabled || !settings.Buy || !settings.Valid() || forecast is not {} f ||
           f.NextReturn.At<=now || f.ReturnGap(settings)==0)return null;
        long at=f.NextReturn.At;
        int gap=f.ReturnGap(settings);
        ReturnFunding Held(string why)=>new(at,gap,"Check GC supplies",why);
        if(review)return Held("Review the previous transaction before restocking");
        if(retryAfter>at)return Held("Supply retry pending at return");
        if(owner is not {Company:>0,Rank:>0,Max:>0} || owner.Seals<0 || owner.Seals>owner.Max)
            return Held("Verify Company Seals on return");

        // SupplyToday counts purchases by UTC day. Estimate one visit for all
        // retainers due together, without crediting any unverified turn-ins.
        int used=at/86400>now/86400?0:today;
        var projected=f with{DispatchCost=f.NextReturn.Cost};
        int total=projected.PurchaseTotal(settings,owner.Seals,used);
        if(total>=gap)return new(at,gap,$"Check GC · restock up to {total} Venture"+(total==1?"":"s"));
        if(used<0 || settings.Daily-used<gap)return Held("Check daily Venture purchase limit");
        if(settings.Deliver && owner.Rank>=6)
            return new(at,gap,"Check Expert Delivery",$"Need {gap-total} more Ventures after available seals");
        return Held($"Spendable seals fall short by {gap-total} Ventures");
    }

    internal static string SpendingBlock(int tokens,int cost,SupplyForecast? forecast,SupplySettings settings,bool eligible=false)
    {
        var reason=VenturePolicy.Funds(tokens,cost);
        if(reason!="" || forecast is not {} f)return reason;
        if(settings.Enabled && f.Unknown>0)return "Check unavailable plans before spending";
        return (f with{Tokens=tokens}).CanAssign(settings,cost,eligible)?"":"Holding emergency Venture reserve";
    }

    // NextVenture and the bell supply policy provide the task. Never advance progress on export.
    internal static Prediction Predict(VentureProfile profile,long now,VentureOrder order,VenturePlan? plan,
        VentureProgress? progress,TaskInfo? task,bool atCap,bool questNeeded,int free,int tokens,
        SupplyForecast? forecast,SupplySettings settings,ReturnFunding? funding=null)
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
        string block=task.Requirement!=""?task.Requirement:SpendingBlock(tokens,task.Cost,forecast,settings,order.Enabled);
        if(profile.State(now)==VentureState.Away && task.Requirement=="" &&
            funding!=null && funding.At==row.Return)
            return Result(prefix+funding.Action+(funding.Check==""?" → "+task.Name:" · assignment pending"),funding.Check,task);
        if(task.Requirement=="" && forecast is {} ready && tokens>=task.Cost &&
            ((ready with{Tokens=tokens}).UsesReserve(settings,task.Cost) ||
             (ready with{Tokens=tokens}).UsesReserve(settings,ready.DispatchCost)) &&
            (profile.State(now)==VentureState.Away || ready.DispatchCost<=tokens))
            return Result(prefix+(collect?"Collect → ":"Send → ")+task.Name+(settings.Buy?" → check restock":""),
                settings.Buy?"Use Venture reserve if needed, then check seals and eligible rewards":"Uses Venture reserve · automatic purchases off",task);
        if(profile.State(now)!=VentureState.Away && task.Requirement=="" && settings.Enabled && settings.Buy &&
            forecast is {} f && f.DispatchGap(settings)>0)
            return Result("Check seals and restock → "+task.Name,
                settings.UseReserveForAssignments?$"Ready orders need {Math.Max(0,f.DispatchCost-tokens)} more Ventures even with the reserve":
                    $"Ready orders need {f.DispatchGap(settings)} more Ventures to keep the reserve",task);
        if(block!="")return Result(stop+" · assignment on hold",block,task);
        return Result(prefix+(collect?"Collect → ":"Send → ")+task.Name,"",task);
    }
}
