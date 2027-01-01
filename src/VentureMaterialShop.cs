using FFXIVClientStructs.FFXIV.Client.UI;
using FFXIVClientStructs.FFXIV.Component.GUI;

namespace EquinoxCompanion;

public sealed partial class Plugin
{
    private static unsafe GcRowFlag MaterialFlag(AtkUnitBase* shop,int index)
    {
        if(index>=shop->AtkValuesCount)return GcRowFlag.Unknown;
        var value=shop->AtkValues[index];
        if(value.Type is AtkValueType.Undefined or AtkValueType.Null)return GcRowFlag.Unset;
        if(value.Type==AtkValueType.Bool)return value.Bool?GcRowFlag.Yes:GcRowFlag.No;
        if((value.Type is AtkValueType.Int or AtkValueType.UInt) && value.UInt<=1)
            return value.UInt==1?GcRowFlag.Yes:GcRowFlag.No;
        return GcRowFlag.Unknown;
    }

    private unsafe GcMaterialRow? MaterialExchangeRow(AtkUnitBase* shop,VentureMaterialQuote quote,int rank,
        out GcPageStep need,out string reason)
    {
        need=GcPageStep.Wait;
        reason="Waiting for the quartermaster";
        if(shop==null || !shop->IsVisible || !shop->IsReady || shop->AtkValues==null)return null;
        bool readable=ShopUInt(shop,2,out var tab);
        var node=shop->GetNodeById(39);
        var radio=node==null?null:node->GetAsAtkComponentRadioButton();
        if(readable?tab!=2:radio==null || !radio->IsSelected)
        {
            need=GcPageStep.High;
            reason=readable?$"Rank tab {tab} · expected High (2)":"Rank tab unavailable";
            return null;
        }
        need=GcPageStep.Materials;
        if(!ShopUInt(shop,1,out var count) || count is <1 or >50)
        {reason=$"High · waiting for rows ({count})";return null;}
        int row=-1,read=0;
        for(int i=0;i<count;i++)
        {
            if(!ShopUInt(shop,317+i,out var id))continue;
            read++;
            if(id!=quote.Item)continue;
            if(row>=0){need=GcPageStep.Wait;reason=$"Duplicate item {id} on High";return null;}
            row=i;
        }
        if(row<0){reason=$"High · item {quote.Item} missing · read {read}/{count} rows";return null;}
        need=GcPageStep.Wait;
        if(!ShopUInt(shop,67+row,out var price) || !ShopUInt(shop,417+row,out var required) ||
           shop->AtkValuesCount<=467+row)
        {reason=$"Incomplete row {row+1} · {shop->AtkValuesCount} values";return null;}
        var offer=new GcMaterialRow(row,quote.Item,price,required,MaterialFlag(shop,267+row),MaterialFlag(shop,467+row));
        reason=offer.Reject(quote,rank,OrganizerStackLimit(quote.Item));
        if(reason.Length==0)return offer;
        reason+=$" · shop rank field {required} · stackable {offer.Stackable}, currency {offer.Currency}";
        return null;
    }

    // The two navigation callbacks use tier index 2 and subcategory ID 4.
    // They cannot place orders (action 0). Re-read the live rows after each.
    private static unsafe void SelectGcMaterialTab(AtkUnitBase* shop,GcPageStep step)
    {
        if(shop==null || !shop->IsReady || !shop->IsVisible ||
            step is not (GcPageStep.High or GcPageStep.Materials))return;
        bool high=step==GcPageStep.High;
        var args=stackalloc AtkValue[9];
        for(int i=0;i<9;i++)args[i]=default;
        args[0]=new(){Type=AtkValueType.Int,Int=high?1:2};
        args[1]=new(){Type=AtkValueType.Int,Int=high?2:4};
        shop->FireCallback(9,args,false);
    }

    private unsafe void TickMaterialExchange(VRun run,SupplyVisit v,DateTimeOffset now,int seals)
    {
        if(v.Material is not {} quote)return;
        ventureStatus=$"{run.Target.Name} · {quote.Amount:N0} × {quote.Name}"+MaterialOrderLabel(quote)+$" · {v.Phase}";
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
        var offer=MaterialExchangeRow(shop,quote,funds.Rank,out var need,out var reason);
        if(v.Phase==SupplyPhase.Shop)
        {
            var step=v.Page.Observe(now,v.Changed,need,offer);
            if(step==GcPageStep.Skip)
            {
                SkipMaterialExchange(run,v,now,(reason.Length>0?reason:"Offer did not settle")+" · "+v.Page.Attempts);
                return;
            }
            if(step!=GcPageStep.Ready)
            {
                if(reason.Length>0)ventureStatus+=" · "+reason;
                if(step is GcPageStep.High or GcPageStep.Materials)
                    SelectGcMaterialTab(shop,step);
                run.Next=now.AddMilliseconds(400);
                return;
            }
        }
        if(offer is not {} live || v.Page.Candidate!=live || quote.Amount is <1 or >99)
        {
            StopVentures("GC material offer changed · "+(reason.Length>0?reason:quote.Name)+" · nothing confirmed.",true);
            return;
        }

        if(!VentureInventorySettled() || v.Phase==SupplyPhase.Confirm && !VisibleFollowAddon("SelectYesno"))return;
        if(funds.Company!=v.Company || funds.Balance!=seals || quote.Item is 0 or 21072 ||
            quote.Price<=0 || quote.Before<0 || VS.Review.Contains(run.Target.Id))
        {StopVentures("GC company, seals or review status changed. Nothing confirmed.",true);return;}
        // Rebuild the workshop allocation once per decision, including manual
        // purchases or another helper covering the shortage during travel.
        int held=MaterialBagCount(quote.Item);
        if(held<0)return;
        if(held!=quote.Before || !MaterialQuoteStillValid(run,v,seals))
        {
            if(v.Phase==SupplyPhase.Shop && (held!=quote.Before || seals!=v.Seals || v.SharedPlan!=Guid.Empty))
            {
                ContinueMaterialVisit(run,v,now);
                return;
            }
            StopVentures("Material stock or spending limit changed. Nothing confirmed.",true);
            return;
        }
        if(v.Phase==SupplyPhase.Shop)
        {
            v.Seals=seals;
            var args=stackalloc AtkValue[9];
            for(int i=0;i<9;i++)args[i]=default;
            args[0].Type=AtkValueType.Int;
            args[1]=new(){Type=AtkValueType.Int,Int=live.Index};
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
