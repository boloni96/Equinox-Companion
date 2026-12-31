using FFXIVClientStructs.FFXIV.Client.UI;
using FFXIVClientStructs.FFXIV.Component.GUI;

namespace EquinoxCompanion;

public sealed partial class Plugin
{
    // The quartermaster's High / Materials rows are ordinary stack purchases.
    // A Venture instead opens ShopExchangeCurrencyDialog and uses its own flow.
    private static unsafe int MaterialExchangeRow(AtkUnitBase* shop,VentureMaterialQuote quote,int rank)
    {
        if(shop==null || !shop->IsReady || shop->AtkValues==null ||
            !ShopUInt(shop,2,out var tab) || tab!=2 || !ShopUInt(shop,1,out var count) || count is <1 or >50)
            return -1;
        int row=-1;
        for(int i=0;i<count;i++)
        {
            if(!ShopUInt(shop,317+i,out var id) || id!=quote.Item)continue;
            if(row>=0 || !ShopUInt(shop,67+i,out var price) || price!=quote.Price ||
                !ShopUInt(shop,417+i,out var required) || required<9 || required>rank ||
                shop->AtkValuesCount<=467+i ||
                shop->AtkValues[267+i].Type!=AtkValueType.Bool || !shop->AtkValues[267+i].Bool ||
                shop->AtkValues[467+i].Type!=AtkValueType.Bool || shop->AtkValues[467+i].Bool)
                return -1;
            row=i;
        }
        return row;
    }

    private unsafe void TickMaterialExchange(VRun run,SupplyVisit v,DateTimeOffset now,int seals)
    {
        if(v.Material is not {} quote)return;
        ventureStatus=$"{run.Target.Name} · {quote.Amount:N0} × {quote.Name} · {v.Phase}";
        if(v.Phase==SupplyPhase.Purchased)
        {
            // No second click on a delayed receipt. The review saved before
            // confirmation stays in force if either side fails to settle.
            if(VisibleFollowAddon("SelectYesno") || !VentureInventorySettled() ||
                !VentureMaterialPolicy.MatchReceipt(quote,v.Seals,seals,MaterialBagCount(quote.Item)))return;
            MaterialPurchased(run,v,now);
            return;
        }
        if(v.Phase is not (SupplyPhase.Shop or SupplyPhase.Confirm) || VisibleFollowAddon("ShopExchangeCurrencyDialog"))
        {StopVentures("Unexpected material exchange dialog. Check the quartermaster.",true);return;}

        var shop=SellerAddon("GrandCompanyExchange");
        var funds=SupplyFunds();
        int row=MaterialExchangeRow(shop,quote,funds.Rank);
        if(v.Phase==SupplyPhase.Shop)
        {
            var elapsed=now-v.Changed;
            if(elapsed<TimeSpan.FromMilliseconds(700))return;
            if(row<0)
            {
                if(elapsed>=TimeSpan.FromSeconds(4))
                {SkipMaterialExchange(run,v,now,"No verified offer at the expected price and rank");return;}
                if(shop==null || !shop->IsReady || !ShopUInt(shop,2,out var tab))return;
                if(tab!=2)
                {
                    if(!v.MaterialRank)v.MaterialRank=SupplyRadio(shop,39);
                }
                else if(!v.MaterialCategory)v.MaterialCategory=SupplyRadio(shop,47);
                run.Next=now.AddMilliseconds(500);
                return;
            }
        }

        if(!VentureInventorySettled() || v.Phase==SupplyPhase.Confirm && !VisibleFollowAddon("SelectYesno"))return;
        // Another helper may have covered this shortage during travel. No
        // purchase callback has been sent in Shop, so re-plan from live data.
        if(v.Phase==SupplyPhase.Shop && v.SharedPlan!=Guid.Empty && funds.Company==v.Company &&
            (MaterialBagCount(quote.Item)!=quote.Before || !MaterialQuoteStillValid(run,v,seals)))
        {
            ContinueMaterialVisit(run,v,now);
            return;
        }
        if(row<0 || funds.Company!=v.Company || funds.Balance!=seals || quote.Item is 0 or 21072 ||
            quote.Price<=0 || quote.Amount is <1 or >999 || quote.Before<0 ||
            MaterialBagCount(quote.Item)!=quote.Before || VS.Review.Contains(run.Target.Id) ||
            !MaterialQuoteStillValid(run,v,seals))
        {StopVentures("Material offer, stock or spending limit changed. Nothing confirmed.",true);return;}
        if(v.Phase==SupplyPhase.Shop)
        {
            v.Seals=seals;
            var args=stackalloc AtkValue[9];
            for(int i=0;i<9;i++)args[i]=default;
            args[0].Type=AtkValueType.Int;
            args[1]=new(){Type=AtkValueType.Int,Int=row};
            args[2]=new(){Type=AtkValueType.UInt,UInt=(uint)quote.Amount};
            args[4].SetBool(true);
            args[5].SetBool(false);
            v.To(SupplyPhase.Confirm,now);
            shop->FireCallback(9,args,true);
            return;
        }

        var confirm=(AddonSelectYesno*)SellerAddon("SelectYesno");
        if(confirm==null || confirm->PromptText==null || confirm->YesButton==null || !confirm->YesButton->IsEnabled)return;
        string prompt=TravelMenuText(confirm->PromptText->NodeText.StringPtr)??"";
        if(prompt.Length==0)return;
        var item=DataManager.GetExcelSheet<Lumina.Excel.Sheets.Item>().GetRowOrDefault(quote.Item);
        if(seals!=v.Seals || item is null || !VentureMaterialPolicy.ExchangePrompt(prompt,quote,
            item?.Singular.ToString()??"",item?.Plural.ToString()??""))
        {StopVentures("Check the material name, quantity and seal total. Nothing confirmed.",true);return;}
        try{ReserveWorkshopPurchase(quote);}
        catch(InvalidOperationException e){StopVentures(e.Message+" Nothing confirmed.",true);return;}
        SupplyPending(run.Target.Id,$"Exchange for {quote.Amount:N0} × {quote.Name} · {quote.Amount*quote.Price:N0} seals · {seals:N0} seals before exchange");
        v.To(SupplyPhase.Purchased,now);
        if(!VentureClick(&confirm->AtkUnitBase,confirm->YesButton))
            StopVentures("Review the material purchase before trying again.",true);
    }
}
