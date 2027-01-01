using Dalamud.Bindings.ImGui;
using System.Numerics;

namespace EquinoxCompanion;
public sealed partial class Plugin
{
    private string otherGearSearch="";
    private int otherLocation,otherQuality,otherEligibility,otherPriceFilter;
    private static (uint,int,int,bool) OtherKey(SupplyPiece p)=>(p.Id,p.Bag,p.Slot,p.OtherHq);
    private readonly HashSet<(uint,int,int,bool)> otherMarketSelection=[];
    private sealed record OtherReview(ulong Owner,uint Home,int Ceiling,SupplyPiece[] Pieces);
    private OtherReview? otherReview;

    private void ResetOtherFilters()
    {
        otherGearSearch="";
        otherLocation=otherQuality=otherEligibility=otherPriceFilter=0;
        otherMarketSelection.Clear();
        otherReview=null;otherStorageReview=null;
    }

    private bool OtherCanList(SupplyPiece p)=>p.CanPostOther && !otherStorage.Contains(StorageKey(p)) &&
        !supplySelection.Any(p.SameDrop);

    private bool OtherVisible(SupplyPiece p,string query,uint home,int ceiling)
    {
        if(otherLocation==1 && p.Bag>3 || otherLocation==2 && p.Bag<=3 ||
            otherLocation>=3 && p.Bag!=otherLocation-3 || otherQuality>0 && p.OtherHq!=(otherQuality==1))return false;
        // Checking storage or GC must not hide its own row and undo the check.
        // The actual posting action still excludes both selections.
        if(otherEligibility==1 && !p.OtherTradable || otherEligibility==2 && !p.CanPostOther ||
            otherEligibility==3 && !p.CanDeliver || otherEligibility==4 && !p.CanStoreOther ||
            otherEligibility==5 && p.Market || otherEligibility==6 && (!p.OtherTradable || p.CanPostOther))return false;
        if(query.Length>0 && !p.Id.ToString().Contains(query) &&
            !SearchItemName(p.Id).Contains(query,StringComparison.OrdinalIgnoreCase))return false;
        if(otherPriceFilter==0)return true;
        var ask=OtherAsk(p);
        return otherPriceFilter switch
        {
            1=>ask!=null && ask.Price>ceiling,
            2=>ask!=null && ask.Price<=ceiling,
            3=>ask!=null && ask.WorldId==home,
            4=>ask!=null && ask.WorldId!=home,
            _=>p.OtherTradable && ask==null
        };
    }

    private SupplyPiece[] DrawOtherGearMarket(SharedPerson person,SharedCharacter c,SupplySettings cfg,SupplyPiece[] all)
    {
        ImGui.BeginDisabled(VentureBusy);
        ImGui.SetNextItemWidth(-1);
        ImGui.InputTextWithHint("##otherGearSearch","Search gear by name or item ID…",ref otherGearSearch,100);
        VentureCombo("##otherLocation",ref otherLocation,["All locations","Inventory","Armoury Chest","Bag 1","Bag 2","Bag 3","Bag 4"],142);
        SameLineIfFits(115);
        VentureCombo("##otherQuality",ref otherQuality,["All quality","HQ","NQ"],105);
        SameLineIfFits(160);
        VentureCombo("##otherEligible",ref otherEligibility,["All gear","Marketable","Eligible to post","GC eligible","Can store","Untradable","Price only"],150);
        SameLineIfFits(164);
        VentureCombo("##otherPrice",ref otherPriceFilter,["All prices","Above ceiling","At or below ceiling","Home listing","DC fallback","No current price"],155);
        SameLineIfFits(92);
        if(ImGui.SmallButton("Reset filters"))ResetOtherFilters();

        uint home=Player.HomeWorld.RowId;
        var query=otherGearSearch.Trim();
        var view=all.Where(p=>OtherVisible(p,query,home,cfg.SaleLimit)).ToArray();
        var market=view.Where(p=>p.OtherTradable).ToArray();
        // A changing price or bag filter must never leave hidden pieces in a sale.
        if(otherMarketSelection.Count!=0)otherMarketSelection.IntersectWith(market.Select(OtherKey));
        ImGui.TextDisabled($"{view.Length}/{all.Length} pieces · {market.Length} marketable · home first, then {OtherDcName}");
        ImGui.BeginDisabled(market.Length==0);
        if(ImGui.SmallButton("Select all marketable##otherMarket"))
            otherMarketSelection.UnionWith(market.Where(p=>!otherStorage.Contains(StorageKey(p))).Select(OtherKey));
        ImGui.EndDisabled();
        MarketHelp("Select visible marketable gear for prices and manual posting. Hidden pieces leave this selection. Delivery and storage have separate checkboxes.");
        SameLineIfFits(68);
        if(ImGui.SmallButton("Clear##otherMarket"))otherMarketSelection.Clear();
        var selected=market.Where(p=>otherMarketSelection.Contains(OtherKey(p))).ToArray();
        SameLineIfFits(168);
        ImGui.BeginDisabled(OtherPricesBusy || selected.Length==0);
        if(ImGui.SmallButton($"Check selected ({selected.Length})###priceSelected"))CheckOtherPrices(selected);
        ImGui.EndDisabled();
        SameLineIfFits(142);
        ImGui.BeginDisabled(OtherPricesBusy || market.Length==0);
        if(ImGui.SmallButton($"Check all ({market.Length})###priceAll"))CheckOtherPrices(market);
        ImGui.EndDisabled();
        MarketHelp("Check every marketable piece matching these filters. Reset filters to include all bags. Prices do not authorize GC delivery or sales.");
        if(OtherPriceStatus!="")ImGui.TextWrapped(OtherPriceStatus);

        var eligible=selected.Where(OtherCanList).ToArray();
        string block=VS.Review.Contains(c.Id)?"Review pending actions first":PostingBlock(cfg);
        bool ready=block=="" && !OtherPricesBusy && !VentureBusy && VentureRewardPolicy.OtherBatch(eligible);
        ImGui.BeginDisabled(!ready);
        if(ImGui.SmallButton($"Post selected ({eligible.Length})###otherPost"))
        {
            otherReview=new(Player.ContentId,home,cfg.SaleLimit,eligible);
            ImGui.OpenPopup("Review selected gear");
        }
        ImGui.EndDisabled();
        MarketHelp("Post selected never turns in gear. Skips protected, bound, damaged, modified or duplicate pieces and anything marked for storage or GC. Live prices are checked at a retainer.\n"+GearSaleHelp);
        SameLineIfFits(233);
        ImGui.TextWrapped(block!=""?block:$"Post only above {cfg.SaleLimit:N0} gil · {selected.Length-eligible.Length} excluded");
        ImGui.EndDisabled();
        if(BeginVenturePopup("Review selected gear",34,modal:true))
        {
            if(otherReview is {} review)
            {
                ImGui.TextWrapped($"{c.Name} · {review.Pieces.Length} pieces. Check home at the bell, then {OtherDcName}. Post only above {review.Ceiling:N0} gil. "+GearHqMatchHelp);
                ImGui.TextWrapped("Armoury gear lists directly. No GC hand-ins. A listed item can sell immediately.");
                if(ImGui.BeginChild("##reviewGear",new Vector2(0,ImGui.GetTextLineHeightWithSpacing()*9),true))
                {
                    ImGui.PushTextWrapPos(0);
                    foreach(var p in review.Pieces)
                    {
                        ImGui.TextWrapped($"{SearchItemName(p.Id)} · {(p.OtherHq?"HQ":"NQ")} · {SupplyLocation(p.Bag,p.Slot)}");
                        if(OtherPriceText(p) is {Length:>0} quote)ImGui.TextDisabled(quote);
                    }
                    ImGui.PopTextWrapPos();
                }
                ImGui.EndChild();
                bool unchanged=ready && review.Owner==Player.ContentId && review.Home==home &&
                    review.Ceiling==cfg.SaleLimit && eligible.Length==review.Pieces.Length &&
                    review.Pieces.All(p=>eligible.Any(p.SameOther));
                if(!unchanged)ImGui.TextColored(SupplyOrange,"Selection or settings changed. Cancel and review again.");
                ImGui.BeginDisabled(!unchanged);
                if(ImGui.Button("Confirm and post") && unchanged)
                {
                    RequestVentures(person,[c],atBell:VisibleFollowAddon("RetainerList"),action:SupplyAction.Post,batch:review.Pieces);
                    otherMarketSelection.Clear();otherReview=null;
                    ImGui.CloseCurrentPopup();
                }
                ImGui.EndDisabled();SameLineIfFits(ButtonWidth("Cancel"));
            }
            if(ImGui.Button("Cancel")){otherReview=null;ImGui.CloseCurrentPopup();}
            EndVenturePopup();
        }
        return view;
    }

    private void DrawOtherMarketSelection(SupplyPiece p)
    {
        bool selected=otherMarketSelection.Contains(OtherKey(p));
        ImGui.BeginDisabled(otherStorage.Contains(StorageKey(p)));
        if(ImGui.Checkbox("Market",ref selected))
        {
            if(selected)otherMarketSelection.Add(OtherKey(p));
            else otherMarketSelection.Remove(OtherKey(p));
        }
        ImGui.EndDisabled();ImGui.SameLine();
    }
}
