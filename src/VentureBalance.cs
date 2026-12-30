using Dalamud.Bindings.ImGui;
using Dalamud.Game.ClientState.Conditions;
using FFXIVClientStructs.FFXIV.Client.UI.Agent;
using FFXIVClientStructs.FFXIV.Client.UI.Info;
using FFXIVClientStructs.FFXIV.Component.GUI;

namespace EquinoxCompanion;

public sealed partial class Plugin
{
    private FcBalanceMonitor fcBalance=new();
    private DateTimeOffset nextFcBalance;
    private bool waitForFcClose;

    // Observe the game's windows even when the Expert Delivery tab is closed.
    // A bad reading must never interrupt the rest of Auto Ventures.
    private void TickFcBalance(DateTimeOffset now)
    {
        if(now<nextFcBalance)return;
        nextFcBalance=now.AddMilliseconds(325);
        try
        {
            if(fcBalance.Observe(VS.Credits,ReadFcBalance(now),now))ventureDirty=true;
        }
        catch(Exception ex)
        {
            fcBalance.Observe(VS.Credits,null,now);
            nextFcBalance=now.AddSeconds(5);
            Log.Debug(ex,"FC credit reading deferred");
        }
    }

    private bool FcBalanceReady(DateTimeOffset now)=>Player.IsLoaded && character!=0 && Player.ContentId==character &&
        now>=characterReadyAt && Player.HomeWorld.RowId!=0 && Player.CurrentWorld.RowId==Player.HomeWorld.RowId &&
        !Conditions[ConditionFlag.LoggingOut] && !Conditions[ConditionFlag.BetweenAreas] && !Conditions[ConditionFlag.BetweenAreas51];

    private unsafe FcBalanceReading? ReadFcBalance(DateTimeOffset now)
    {
        if(!FcBalanceReady(now)){waitForFcClose=false;return null;}
        var main=SellerAddon("FreeCompany");
        var shop=SellerAddon("FreeCompanyCreditShop");
        // A header left behind the shop may still show the pre-purchase amount.
        if(main==null)waitForFcClose=false;
        else if(shop!=null)waitForFcClose=true;
        if(shop==null && (main==null || waitForFcClose))return null;
        var member=InfoProxyFreeCompanyMember.Instance();
        var fc=InfoProxyFreeCompany.Instance();
        var world=Player.HomeWorld.RowId;
        if(member==null || fc==null || fc->Id==0 || fc->Id!=member->FreeCompanyId || fc->HomeWorldId!=world ||
            fc->Rank==0 || SellerAddon("FreeCompanyProfile")!=null)return null;
        bool mine=false;
        if(member->EntryCount is >0 and <=512 && member->CharData!=null)
            for(int i=0;i<member->EntryCount;i++)
                if(member->CharData[i].ContentId==character &&
                    (member->CharData[i].HomeWorld==0 || member->CharData[i].HomeWorld==world)){mine=true;break;}
        // Large FCs may only have one member page in memory.
        if(!mine && !(CurrentSharedCharacter() is {FcMember:not false} c &&
            c.ContentId==character.ToString() && c.FcId==fc->Id.ToString()))return null;

        if(shop!=null)
        {
            if(shop->AtkValues==null || shop->AtkValuesCount<=9)return null;
            var count=shop->AtkValues[9];
            if(!(count.Type==AtkValueType.UInt && count.UInt>0 || count.Type==AtkValueType.Int && count.Int>0))return null;
            var value=shop->AtkValues[3];
            long amount=value.Type switch{AtkValueType.UInt=>value.UInt,AtkValueType.Int=>value.Int,_=>-1};
            return new(character,fc->Id,world,Client.TerritoryType,(nint)shop,FcBalanceSource.Shop,amount);
        }

        var agent=AgentFreeCompany.Instance();
        var stage=AtkStage.Instance();
        if(agent==null || !agent->IsAgentActive() || agent->InfoProxyFreeCompany==null ||
            agent->InfoProxyFreeCompany->Id!=fc->Id || agent->InfoProxyFreeCompany->HomeWorldId!=world || stage==null)return null;
        var data=stage->GetNumberArrayData(NumberArrayType.FreeCompanyExchange);
        var names=stage->GetStringArrayData(StringArrayType.FreeCompanyExchange);
        if(data==null || data->IntArray==null || data->AtkArrayData.Size<10 ||
            names==null || names->StringArray==null || names->AtkArrayData.Size<2)return null;
        string? name=TravelMenuText(names->StringArray[1].Value);
        if(FcBalanceMonitor.Header(new ReadOnlySpan<int>(data->IntArray,10),fc->Rank,fc->NameString,name) is not {} balance)
            return null;
        return new(character,fc->Id,world,Client.TerritoryType,(nint)main,FcBalanceSource.Company,balance);
    }

    private unsafe void DrawFcBalanceRefresh()
    {
        if(SellerAddon("FreeCompanyCreditShop")!=null || SellerAddon("FreeCompany")!=null)
        {
            ImGui.TextDisabled(waitForFcClose && SellerAddon("FreeCompanyCreditShop")==null
                ?"Reopen Free Company to refresh after shopping.":"Balance updates automatically while open.");
            return;
        }
        ImGui.BeginDisabled(VentureBusy || !FcBalanceReady(DateTimeOffset.UtcNow) || Conditions[ConditionFlag.InCombat]);
        if(ImGui.SmallButton("Open Free Company"))
        {
            var agent=AgentFreeCompany.Instance();
            if(agent!=null && !agent->IsAgentActive())agent->Show();
        }
        ImGui.EndDisabled();
    }
}
