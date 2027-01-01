using Dalamud.Bindings.ImGui;
using System.Numerics;

namespace EquinoxCompanion;
public sealed partial class Plugin
{
    private const string GearHqMatchHelp="NQ gear uses the HQ price when HQ is cheaper or no NQ listing exists. A Seller minimum cannot override the ceiling.";
    private const string GearSaleHelp="Zero protects all marketable gear. Seller posts only when both the market price and the final price exceed the ceiling. "+GearHqMatchHelp;
    private const string GearCleanupHelp="At or below the ceiling, cleanup checks normal GC eligibility if Expert Delivery is enabled. Ineligible gear stays with you.";
    private static readonly Vector4 SupplyBlue=new(.4f,.78f,1,1), SupplyGreen=new(.38f,.91f,.57f,1),
        SupplyRed=new(1,.42f,.42f,1), SupplyOrange=new(1,.64f,.3f,1), SupplyYellow=new(1,.86f,.38f,1);
    private readonly Dictionary<string,(long Revision,long Until,SupplyForecast Value)> supplyDisplay=[];
    private readonly HashSet<string> prepMembers=[];
    private readonly HashSet<string> unlockMembers=[];
    private bool unlockRecommendations=true;
    private bool unlockRescueAttacks=true,unlockRainOfDeath=true;
    private PreparationDraft prepDraft=new();
    private readonly HashSet<SupplyPiece> supplySelection=[];
    private readonly HashSet<uint> blockedCopyDeliveries=[];
    private bool CanSelectDelivery(SupplyPiece piece)=>piece.CanDeliver && !blockedCopyDeliveries.Contains(piece.Id) &&
        !otherStorage.Contains(StorageKey(piece));
    private readonly HashSet<VenturePopupPolicy.StorageKey> otherStorage=[];
    private VenturePopupPolicy.StorageReview? otherStorageReview;
    private static VenturePopupPolicy.StorageKey StorageKey(SupplyPiece p)=>VenturePopupPolicy.Key(p);
    private int supplySource,supplyRarity;
    private List<SupplyPiece> supplyView=[];
    private (SupplyPiece? Row,float Height)[] supplyRowHeights=[];
    private readonly List<(uint Id,int Bag,int Slot)> supplyRelics=[];
    private string supplyPageOwner="",supplyAccount="",supplyFilter="";
    private bool supplyRegulars=true,supplyOnlyMissing,supplyMissingRetainers;
    private int supplyWindow=1;
    private long previewRefresh;
    private void ClearSupplyView()
    {
        lastGcStockCheck=null;
        blockedCopyDeliveries.Clear();
        supplyDisplay.Clear();prepMembers.Clear();unlockMembers.Clear();prepDraft=new();supplySelection.Clear();otherStorage.Clear();ResetOtherFilters();supplyView.Clear();supplyRelics.Clear();
        movedRewardOptions=movedRewardReview=null;
        supplyPageOwner=supplyFilter=supplyAccount="";
        supplyMissingRetainers=false;
        starterOwner="";starterQuote.Clear();supplyApproved=[];CancelOtherPrices();ventureMarket.Cancel(clear:true);previewRefresh=0;
    }
    private SupplyForecast DisplayForecast(string cid,VentureRoster data)
    {
        long now=Environment.TickCount64;
        if(supplyDisplay.TryGetValue(cid,out var saved) && saved.Revision==ventureRevision && now<saved.Until)return saved.Value;
        var f=Forecast(cid,data);
        supplyDisplay[cid]=(ventureRevision,now+2500,f);
        return f;
    }
    private void SupplyBadge(string cid,VentureRoster data)
    {
        var f=DisplayForecast(cid,data);var s=SupplyFor(cid);
        bool recovering=f.Recovery(s,VS.Recovering.Contains(cid));
        int gap=s.Enabled?f.ReturnGap(s):0;
        bool flexible=s.Enabled && s.UseReserveForAssignments;
        int readyGap=s.Enabled?f.DispatchGap(s):0;
        int shortNow=flexible?Math.Max(0,f.DispatchCost-f.Tokens):readyGap;
        int shortLater=flexible?Math.Max(0,f.NextReturn.Cost-f.Tokens):gap;
        string mode=!f.Known || !s.Enabled?"":shortNow>0?$"Need {shortNow} more for ready orders":
            readyGap>0?"Ready · reserve available":
            gap>0?(shortLater>0?$"Need {shortLater} more on return":"Reserve on return"):
            f.Tokens<=f.For(s.Reserve)?"Reserve":recovering?"Recovery":f.Below(s.Restock)?"Restock":"Healthy";
        ImGui.TextColored(!f.Known?SupplyBlue:mode=="Reserve"?SupplyRed:recovering?SupplyOrange:
            f.NeedsRestock(s) || gap>0?SupplyYellow:SupplyGreen,$"{data.Tokens} Ventures · {f.Time}"+(mode==""?"":" · "+mode));
        if(ImGui.IsItemHovered())ImGui.SetTooltip($"Last recorded balance · {f.Active} enabled assignments · {f.Rate:0.##} Ventures/h\n"+
            "Normal work · mixed plans weighted over 24 hours. Verified timers take precedence.\n"+
            $"Ready orders cost {f.DispatchCost} · reserve target {f.For(s.Reserve)}\n"+
            (flexible?"Enabled orders and eligible Quick helpers may use the reserve.\n":"")+
            (readyGap>0 && flexible?$"{readyGap} more to cover ready orders and restore the reserve\n":"")+
            (gap>0?$"Next return costs {f.NextReturn.Cost} · {gap} more needed to keep the reserve\n":"")+
            (s.Enabled && s.Buy?$"Buy below {s.Restock}h or when ready orders need more · "+
                (s.BuyMaximum?$"buy maximum · keep {s.KeepSeals:N0} seals\n":$"target {f.TargetTokens(s)} Ventures\n"):
                "Automatic Venture purchases off\n")+
            $"Assist below {s.Recover}h · resume at {s.Resume}h ({f.For(s.Resume)})\n"+
            (s.Enabled?"Adaptive management enabled":"Estimate only · Adaptive management off"));
    }
    private void SupplyLock(string id,VentureRetainer row,VentureOrder order)
    {
        bool locked=VS.Locked.Contains(id);
        if(ImGui.Checkbox("Lock assignment",ref locked))
        {
            if(locked)VS.Locked.Add(id);else VS.Locked.Remove(id);ventureDirty=true;
        }
        MarketHelp("Never borrow this retainer for recovery. An active venture always finishes.");
        if(VS.Overrides.GetValueOrDefault(id) is {} temp && row.Task==VenturePolicy.Quick && row.Return==temp.Timer)
        {
            ImGui.TextColored(SupplyOrange,"Temporary Quick Exploration · plan progress held");
            MarketHelp("Original · "+(VInfo(temp.Original)?.Name??"Unknown")+"\nResume · "+
                (NextVenture(id,row,order)?.Name??"Check assignment")+"\nYour latest saved settings take priority.");
        }
    }
    private void DrawSupplySettings(string? cid)
    {
        var s=cid==null?VS.Defaults:SupplyFor(cid);
        var next=s;
        bool Toggle(string label,bool b){ImGui.Checkbox(label,ref b);return b;}
        int Input(string label,int n,int max){ImGui.SetNextItemWidth(120);ImGui.InputInt(label,ref n);return Math.Clamp(n,0,max);}
        ImGui.BeginDisabled(VentureBusy);
        next=next with{Enabled=Toggle("Adaptive Venture management",s.Enabled),
            Buy=Toggle("Purchase Ventures with Company Seals",s.Buy),
            BuyMaximum=Toggle("Buy maximum above seal reserve",s.BuyMaximum),
            Deliver=Toggle("Allow native Expert Delivery",s.Deliver),
            Assist=Toggle("Borrow unlocked retainers for Quick Exploration",s.Assist)};
        ImGui.TextWrapped(next.BuyMaterials?
            "Once Ventures are covered, blocked deliveries wait if no material purchase is available.":
            next.BuyMaximum?
            "Buy the maximum at 200 seals each, keeping your seal reserve.":
            "Restock to target or cover ready orders and Venture reserve. A blocked Expert Delivery may spend all seals above reserve.");
        ImGui.TextWrapped("Seal reserve and per-purchase limits always apply. Materials have a separate daily cap.");
        SameLineIfFits(32);
        WorkshopInfoHint("Keep Company Seals sets the minimum balance. Each purchase is verified before the next one.");
        ImGui.TextWrapped("Temporary helpers require purchasing and Expert Delivery at Sergeant Second Class or higher.");
        SameLineIfFits(32);
        WorkshopInfoHint("Settings apply on this client. The bell shortcut stays at the bell.");
        next=next with{
            Target=next.BuyMaximum?s.Target:Input("Purchase target (hours)",s.Target,168),
            Restock=Input("Buy below (hours)",s.Restock,168),
            Recover=Input("Assist below (hours)",s.Recover,168),
            Resume=Input("Restore plans at (hours)",s.Resume,168),
            Reserve=Input("Emergency reserve (hours)",s.Reserve,168)};
        ImGui.BeginDisabled(!next.Enabled);
        next=next with{UseReserveForAssignments=Toggle("Use reserve for assignments and Quick helpers",s.UseReserveForAssignments)};
        ImGui.EndDisabled();
        SameLineIfFits(32);
        WorkshopInfoHint("Enabled assignments and eligible Quick Exploration helpers can spend the Ventures you have. Companion then tries to restock if purchases are enabled. Your Company Seal minimum and delivery protections still apply.");
        next=next with{
            Helpers=Input("Maximum helpers",s.Helpers,10),
            KeepSeals=Input("Keep Company Seals",s.KeepSeals,100000),
            Batch=Input("Maximum per purchase",s.Batch,999),
            Daily=Input("Maximum per day (UTC)",s.Daily,65000)};
        if(next.BuyMaximum)next=next with{Target=Math.Max(next.Target,Math.Max(next.Resume,next.Restock))};
        if(ImGui.TreeNode("Crafting materials with spare seals"))
        {
            next=next with{BuyMaterials=Toggle("Buy crafting materials when Ventures are covered",s.BuyMaterials)};
            ImGui.TextWrapped("Material runs can refresh stale FC chest tabs before shopping. Travel fees may apply.");
            SameLineIfFits(32);
            WorkshopInfoHint("Ready assignments and your Venture target come first. Advance shopping waits during gathering and crafting. Once the officer accepts gear or a hand-in needs seal space, Companion can spend available seals on eligible orders in batch order. It checks each receipt, your seal reserve and daily limit before buying more.");
            next=next with{
                MaterialHours=24*Math.Max(1,Input("Minimum Venture supply (days)",s.MaterialHours/24,30)),
                MaterialDailySeals=Input("Material seals per day (UTC)",s.MaterialDailySeals,1000000),
                WorkshopMaterials=Toggle("Use active FC workshop shortages and buffer",s.WorkshopMaterials)};
            DrawWorkshopHelpStatus(next);
            var amounts=s.MaterialTargets??new();
            ImGui.TextWrapped(next.WorkshopMaterials?"Active workshop list only. Personal targets apply when no list is active.":
                "Workshop orders off. Personal targets wait until there is no active list.");
            SameLineIfFits(32);
            WorkshopInfoHint("An unfinished local or shared workshop list reserves the seals even when fully stocked. With no list, targets count bags and recorded storage on this character. Set a target to zero to skip it.");
            next=next with{MaterialTargets=new(Input("Coke",amounts.Coke,99999),Input("Hardened Sap",amounts.Sap,99999),
                Input("Peacock Ore",amounts.Ore,99999),Input("Potash",amounts.Potash,99999),
                Input("Petrified Log",amounts.Log,99999),Input("Scheelite",amounts.Scheelite,99999))};
            ImGui.TextWrapped("Second Lieutenant required. Coke, Hardened Sap, Peacock Ore and Potash cost 200 seals each. Petrified Log and Scheelite cost 1,500 each.");
            if(cid!=null)ImGui.TextDisabled($"{MaterialSealsToday(cid):N0} seals spent automatically on materials today");
            ImGui.TreePop();
        }
        if(ImGui.TreeNode("Delivery permissions"))
        {
            ImGui.TextWrapped("Only verified venture rewards qualify for automatic cleanup. Saved gear sets stay protected.");
            SameLineIfFits(32);
            WorkshopInfoHint("Tracking follows confirmed moves between inventory and the Armoury Chest.");
            next=next with{KeepAppearances=Toggle("Keep first copy for Armoire or Glamour Dresser",s.KeepAppearances),
                StoreRewards=Toggle("Visit barracks for first copies during automatic cleanup",s.StoreRewards),
                ListRewards=Toggle("Auto-post above ceiling with Seller",s.ListRewards)};
            MarketHelp("Adaptive management only · fewer than 5 free bag slots or below the Venture restock threshold. Needs Market & Seller and a free sale slot on one of this character’s retainers.\n"+GearSaleHelp+"\n"+GearCleanupHelp);
            next=next with{ArmouryRewards=Toggle("Include verified venture gear in Armoury Chest",s.ArmouryRewards),
                BagGear=Toggle("Allow manual delivery of other inventory gear",s.BagGear),
                ManualArmoury=Toggle("Allow manual delivery of other Armoury Chest gear",s.ManualArmoury),
                SaleLimit=Input("Marketable gear ceiling (gil)",s.SaleLimit,99999999)};
            MarketHelp(GearSaleHelp+"\n"+GearCleanupHelp+"\nFor verified venture gear, the home listing and median must both be at or below the ceiling. Use NQ sales from the last 7 days. With fewer than 3 NQ sales, include HQ sales too. At least 3 sales are required. "+
                "With insufficient home data, Where Is Cheap compares single items on other worlds reviewed within the last hour. "+
                "For GC it uses HQ if NQ is missing or more expensive. The price must be below the ceiling.");
            if(next.ListRewards && (!next.Enabled || PostingBlock(next)!=""))
                ImGui.TextColored(SupplyOrange,!next.Enabled?"Enable Adaptive Venture management":PostingBlock(next));
            ImGui.TreePop();
        }
        if(next!=s)
        {
            if(next.Valid())
            {
                if(cid==null)VS.Defaults=next;else VS.Custom[cid]=next;
                foreach(var id in supplyEmpty.Where(id=>cid==null?!VS.Custom.ContainsKey(id):cid==id).ToArray())
                {
                    supplyRetry.Remove(id);supplyEmpty.Remove(id);
                }
                rewardPoll=default;
                ventureDirty=true;previewRefresh=0;
            }
            else ImGui.TextColored(SupplyRed,next.BuyMaximum?
                "Keep reserve < assist < resume, assist ≤ restock and nonzero limits.":
                "Keep reserve < assist < resume ≤ target, assist ≤ restock ≤ target and nonzero limits.");
        }
        ImGui.EndDisabled();
    }
    private void DrawSustainability(SharedPerson person)
    {
        ImGui.TextWrapped("Hourly estimate from saved assignments");
        SameLineIfFits(32);
        WorkshopInfoHint("Temporary Quick Exploration pauses plan progress. Eligible rewards can earn seals for Ventures through Expert Delivery. Locks and helper limits still apply.");
        var currentId=CurrentSharedCharacter()?.Id;
        if(ImGui.TreeNode("Settings · all characters on this client"))
        {DrawSupplySettings(null);ImGui.TreePop();}
        VentureCombo("History",ref supplyWindow,["24 hours","7 days","30 days"]);
        long start=SupplyNow/3600*3600-((supplyWindow==0?1:supplyWindow==1?7:30)*24-1)*3600;
        foreach(var c in OrderedSharedCharacters(person).OrderByDescending(x=>x.Id==currentId))
        {
            if(VSnapshot(c.Id) is not {} data)continue;
            ImGui.PushID(c.Id);
            bool open=ImGui.TreeNode(c.Name+" · "+c.World+"##forecast");
            SameLineIfFits(260);SupplyBadge(c.Id,data);
            if(open)
            {
                var f=DisplayForecast(c.Id,data);
                var s=SupplyFor(c.Id);
                var owner=VS.Owners.GetValueOrDefault(c.Id);
                int today=SupplyToday(c.Id);
                if(s.Enabled && f.DispatchGap(s)>0)
                    ImGui.TextWrapped(ReadyVentureFunding(f,s,owner));
                else if(VenturePlanReport.PreviewReturn(f,s,owner,today,SupplyNow,VS.Review.Contains(c.Id),
                    supplyRetry.GetValueOrDefault(c.Id).ToUnixTimeSeconds()) is {} funding)
                    ImGui.TextWrapped($"On return · {funding.Action}"+(funding.Check==""?"":" · "+funding.Check));
                if(s.Enabled && s.Buy && owner!=null)
                {
                    int total=f.PurchaseTotal(s,owner.Seals,today);
                    int first=f.Buy(s,owner.Seals,today);
                    ImGui.TextWrapped($"{owner.Seals:N0} seals · {s.KeepSeals:N0} protected · if restocking now, buy {total:N0} Ventures"+
                        (total>first?$" ({first:N0} first)":"")+$" · {owner.Seals-total*200:N0} seals left");
                }
                var history=(VS.Ledger.GetValueOrDefault(c.Id)??[]).Where(x=>x.At>=start).ToList();
                var spent=history.Sum(x=>x.Spent);int seals=history.Sum(x=>x.Seals),bought=history.Sum(x=>x.Bought);
                int q=history.Sum(x=>x.Quick),returns=history.Sum(x=>x.FromQuick);
                ImGui.TextWrapped($"Companion · {spent} spent · {bought} bought · net {bought-spent:+0;-0;0} · {history.Sum(x=>x.Gear)} deliveries · {seals:N0} seals");
                ImGui.TextWrapped($"{q} Quick results · {returns:N0} seals received from Quick gear · "+
                    (spent>0?$"{returns/(200d*spent):P0} of spending covered by Quick gear":"No recorded spending"));
                MarketHelp("Only confirmed Companion actions are counted. Other deliveries and manual activity do not inflate Quick returns.");
                var sample=VS.QuickSample(c.Id,SupplyNow);
                ImGui.TextWrapped("Quick helper estimate · 7 days · "+
                    (sample.Trial?$"trial {sample.Rated}/8 rated":$"{sample.Rated} rated")+
                    $" · {sample.Value:N0} seals offered · {sample.Unrated} unrated");
                MarketHelp("Based on verified officer offers and confirmed non-gear returns. Unpriced gear and old totals stay out of this estimate. Only confirmed deliveries earn seals.\nDuring the trial, aim for up to four Quick assignments below the assist threshold and two otherwise in Recovery. Each character’s reserve setting applies. Locked assignments are never borrowed.");
                if(f.Recovery(s,VS.Recovering.Contains(c.Id)))
                {
                    int gap=Math.Max(0,f.For(s.Resume)-data.Tokens);
                    ImGui.TextColored(SupplyOrange,$"End recovery at {s.Resume}h · need {gap} more Ventures");
                    if(!s.Buy || !s.Deliver)ImGui.TextWrapped("Helpers need both purchasing and delivery permissions.");
                    else if(owner?.Rank<6)ImGui.TextWrapped("This character needs Sergeant Second Class for delivery.");
                    else if(f.Tokens<=f.For(s.Reserve))
                        ImGui.TextWrapped(!s.UseReserveForAssignments || f.Tokens==0?
                            "Collecting only · need seals or eligible gear to restart.":
                            "Orders and eligible Quick helpers can spend the remaining Ventures.");
                    if(owner!=null)
                    {
                        var shortfall=Math.Max(0,gap*200+s.KeepSeals-owner.Seals);
                        if(s.Buy)ImGui.TextWrapped($"Additional seals to end recovery · {shortfall:N0}");
                        if(c.Id==currentId && s.Enabled && s.Deliver && s.Buy && owner.Rank>=6 && !VS.Review.Contains(c.Id))
                        {
                            int first=Math.Max(0,s.KeepSeals+200-owner.Seals);
                            if(first>0)ImGui.TextWrapped($"Need {first:N0} more seals for the first Venture.");
                            if(SupplyToday(c.Id)>=s.Daily)ImGui.TextWrapped("Daily purchase limit reached.");
                            else if(supplyRetry.GetValueOrDefault(c.Id)>DateTimeOffset.UtcNow && !supplyEmpty.Contains(c.Id))
                                ImGui.TextWrapped("Supply checks resume after "+supplyRetry[c.Id].ToLocalTime().ToString("HH:mm")+".");
                            else if(f.NeedsDeliveryForRestock(s,owner.Seals,SupplyToday(c.Id),VS.Recovering.Contains(c.Id)))
                            {
                                RefreshSupplyPreview(c);
                                int eligible=supplyView.Count(p=>p.Verified && CanSelectDelivery(p));
                                int blocked=supplyView.Count(p=>p.Block=="Armoury rewards off");
                                ImGui.TextWrapped(eligible>0?$"Next full run · check {eligible} verified pieces at Expert Delivery before buying Ventures.":
                                    first>0?"No eligible gear yet. See Expert Delivery for exclusions.":
                                    "No eligible gear yet. Companion can still buy Ventures with available seals.");
                                if(blocked>0)ImGui.TextColored(SupplyYellow,$"{blocked} verified drops · Armoury Chest permission off");
                            }
                        }
                    }
                }
                if(VS.Review.Contains(c.Id))ImGui.TextColored(SupplyOrange,"Check the last transaction in Expert Delivery.");
                foreach(var row in data.Rows)
                    if(VS.Overrides.GetValueOrDefault(VK(c.Id,row)) is {} active && row.Task==VenturePolicy.Quick && row.Return==active.Timer)
                        ImGui.TextWrapped(row.Name+" · temporary Quick Exploration · saved "+(VInfo(active.Original)?.Name??"assignment"));
                bool custom=VS.Custom.ContainsKey(c.Id);
                ImGui.BeginDisabled(VentureBusy);
                if(ImGui.Checkbox("Override defaults for "+c.Name,ref custom))
                {if(custom)VS.Custom[c.Id]=VS.Defaults;else VS.Custom.Remove(c.Id);ventureDirty=true;}
                ImGui.EndDisabled();
                if(custom)DrawSupplySettings(c.Id);
                ImGui.TreePop();
            }
            ImGui.PopID();
        }
    }
    private (string Key,int Job)[] StarterSuggestions(string cid,Dictionary<string,int> pairs) =>
        VS.Owners.TryGetValue(cid,out var owner) && VSnapshot(cid) is {} data
            ? VentureSupplyPolicy.SuggestStarters(VS,cid,owner,data.Rows,pairs.GetValueOrDefault(cid)).ToArray() : [];
    private void ApplyStarterSuggestions(IEnumerable<(string Key,int Job)> suggestions)
    {
        foreach(var (key,job) in suggestions)
        {
            if(!VS.Prepare.TryAdd(key,job))continue;
            VS.HeldStarters.Remove(key);
            ventureDirty=true;
        }
    }
    private const string StarterHelp="10 retainers · 3 combat, 3 MIN, 3 BTN, 1 FSH. Two retainers · 1 combat and 1 gatherer, balancing MIN and BTN across this person's pairs. Existing classes and pending choices count. Recommend classes leaves locked roles blank. Unlock & prepare can visit their guilds first.";
    private sealed class PreparationDraft
    {
        public string Person="";
        public int Scope,Include,Auto,Withdraw,Yield,Daily,Keep;
        public bool SetDaily,SetKeep,Recommend;
        private static bool? Change(int value)=>value switch{1=>true,2=>false,_=>null};
        public PreparationEdit Edit=>new(Change(Include),Change(Auto),Change(Withdraw),Change(Yield),
            SetDaily?Daily:null,SetKeep?Keep:null,Recommend);
    }
    private static readonly string[] PreparationChoices=["No change","Enable","Disable"];
    private void DrawPreparationBulk(SharedPerson person,bool own,SharedCharacter[] visible,int selectedCount,VentureDirectory directory,Dictionary<string,int> pairs)
    {
        SameLineIfFits(ButtonWidth("Bulk settings…"));
        ImGui.BeginDisabled(!own || VentureBusy);
        if(ImGui.SmallButton("Bulk settings…"))
        {
            prepDraft=new(){Person=person.Id,Scope=(int)(selectedCount>0?PreparationScope.Selected:PreparationScope.Visible)};
            ImGui.OpenPopup("Bulk preparation");
        }
        ImGui.EndDisabled();
        MarketHelp("Change individual settings for selected, visible or all characters belonging to "+person.Name+".");
        if(!BeginVenturePopup("Bulk preparation",36))return;
        try
        {
            var draft=prepDraft;
            if(!own || draft.Person!=person.Id || VentureBusy){ImGui.CloseCurrentPopup();return;}
            void Choice(string label,ref int value,string[] choices,float width)
            {
                float available=ImGui.GetContentRegionAvail().X;
                if(width+ImGui.CalcTextSize(label).X+ImGui.GetStyle().ItemInnerSpacing.X>available)
                {
                    ImGui.TextWrapped(label);
                    label="##"+label;
                }
                VentureCombo(label,ref value,choices,MathF.Min(width,available));
            }
            string name=person.Name.Replace("##","");
            ImGui.TextUnformatted("Bulk preparation · "+name);
            Choice("Characters",ref draft.Scope,[$"Selected ({selectedCount})",$"Visible ({visible.Length})",
                $"All {name} ({person.Characters.Length})"],210);
            var scope=(PreparationScope)draft.Scope;
            var targets=PreparationEdit.Targets(person,visible,prepMembers,scope);
            if(scope==PreparationScope.All)ImGui.TextColored(SupplyOrange,"All accounts and groups, including hidden characters.");
            else ImGui.TextDisabled("Only characters that match the current filters.");
            if(ImGui.TreeNode($"Review {targets.Length} characters###review-members"))
            {
                if(ImGui.BeginChild("##bulk-members",new Vector2(0,ImGui.GetFrameHeightWithSpacing()*4)))
                    foreach(var member in targets)
                    {
                        var settings=GearRules(member.Id);
                        var preview=draft.Edit.Valid?draft.Edit.Apply(settings):settings;
                        string access=!preview.Auto?"gear off":preview.Withdraw?"gear + retainer gil":"gear · inventory gil";
                        ImGui.TextWrapped(member.Name+" · "+member.World+" · "+member.Account+" · "+access);
                        if(ImGui.IsItemHovered())ImGui.SetTooltip($"Daily gear limit · {(preview.Daily==0?"No cap":preview.Daily.ToString("N0"))}\nKeep in inventory · {preview.Keep:N0} gil");
                    }
                ImGui.EndChild();
                ImGui.TreePop();
            }
            ImGui.Separator();
            Choice("Include in Auto Ventures",ref draft.Include,PreparationChoices,125);
            MarketHelp("Updates eligible retainers in the paired plans. Keeps assignments, plan progress and timers.");
            VenturePopupCheck("recommend","Recommend classes for empty slots",ref draft.Recommend);
            MarketHelp(StarterHelp);
            ImGui.Separator();
            ImGui.TextDisabled("Gear settings · per character on this client");
            Choice("Auto buy and equip basic NPC gear",ref draft.Auto,PreparationChoices,125);
            Choice("Use retainer gil for the shortfall",ref draft.Withdraw,PreparationChoices,125);
            MarketHelp("Only takes effect with automatic gear enabled. No change preserves each character's existing permission.");
            Choice("Also upgrade for better yields",ref draft.Yield,PreparationChoices,125);
            VenturePopupCheck("setDaily","Set daily gear limit (gil)",ref draft.SetDaily);
            if(draft.SetDaily)
            {
                SameLineIfFits(138);ImGui.SetNextItemWidth(138);ImGui.InputInt("##bulk-daily",ref draft.Daily);
                if(draft.Daily==0)ImGui.TextColored(SupplyOrange,"Zero removes the daily gear cap for every target.");
            }
            VenturePopupCheck("setKeep","Set gil to keep in inventory",ref draft.SetKeep);
            if(draft.SetKeep){SameLineIfFits(138);ImGui.SetNextItemWidth(138);ImGui.InputInt("##bulk-keep",ref draft.Keep);}
            var edit=draft.Edit;
            if(!edit.Valid)
            {
                ImGui.TextColored(SupplyOrange,"Enter amounts from 0 to 999,999,999 gil.");
                if(ImGui.Button("Cancel"))ImGui.CloseCurrentPopup();
                return;
            }
            var gear=new List<(string Id,VentureGearRules Rules)>();
            var orders=new List<(string Key,VentureOrder Order)>();
            var classes=new List<(string Key,int Job)>();
            int eligible=0,automatic=0,withdraw=0,uncapped=0;
            foreach(var c in targets)
            {
                var previous=GearRules(c.Id);
                var next=edit.Apply(previous);
                if(previous!=next)gear.Add((c.Id,next));
                if(next.Auto)
                {
                    automatic++;
                    if(next.Withdraw)withdraw++;
                    if(next.Daily==0)uncapped++;
                }
                if(edit.Recommend)classes.AddRange(StarterSuggestions(c.Id,pairs));
                if(edit.Include is not {} include)continue;
                var profiles=directory.For(c.Id);
                eligible+=profiles.Count(p=>p.CanConfigure);
                foreach(var (row,order) in VentureSelection.Toggle(profiles,r=>VOrder(VK(c.Id,r)),include))
                    orders.Add((VK(c.Id,row),order));
            }
            ImGui.Separator();
            ImGui.TextUnformatted($"After applying · {automatic} auto gear · {withdraw} can use retainer gil");
            if(uncapped>0)ImGui.TextColored(SupplyOrange,$"{uncapped} with auto gear and no daily cap.");
            if(edit.Include!=null)ImGui.TextUnformatted($"{eligible} eligible retainers · {orders.Count} will change");
            if(edit.Recommend)ImGui.TextWrapped($"{classes.Count} new class suggestions"+
                string.Concat(classes.GroupBy(x=>x.Job).Select(g=>$" · {g.Count()} {VentureJob(g.Key)}")));
            ImGui.TextDisabled("Gear settings also apply before a scan.");
            if(edit.Include==true)ImGui.TextDisabled("Retainers without a known class stay unchanged.");
            if(ventureWatcher==person.Id)ImGui.TextColored(SupplyOrange,"Always ON will use the updated settings.");
            bool changed=gear.Count+classes.Count+orders.Count>0;
            ImGui.BeginDisabled(!changed);
            if(ImGui.Button($"Apply to {targets.Length} characters") && changed)
            {
                foreach(var (cid,rules) in gear){VS.GearRules[cid]=rules;gearCooldown.Remove(cid);}
                ApplyStarterSuggestions(classes);
                foreach(var (key,order) in orders)VentureSet("o/"+key,order);
                ventureDirty=true;
                ventureStatus=$"{name} · gear settings updated for {gear.Count} characters · {orders.Count} retainers changed · {classes.Count} suggestions";
                ImGui.CloseCurrentPopup();
            }
            ImGui.EndDisabled();
            SameLineIfFits(ButtonWidth("Cancel"));if(ImGui.Button("Cancel"))ImGui.CloseCurrentPopup();
        }
        finally{EndVenturePopup();}
    }
    private void DrawVentureUnlock(SharedCharacter c)
    {
        ImGui.TextColored(SupplyOrange,"Retainer Ventures locked");
        ImGui.TextWrapped("Complete An Ill-conceived Venture in one starting city. Your class choices are saved. Preparation skips gear purchases until the quest is complete.");
        if(CurrentSharedCharacter()?.Id!=c.Id)
        {
            ImGui.TextDisabled("Log in on "+c.Name+" to check quest progress.");
            return;
        }
        if(ImGui.SmallButton("Open unlock quests"))OpenVentureQuestLibrary();
        MarketHelp("Choose your current city or the quest already accepted. Map marks the next location, Navigate travels there, and Helper runs supported steps. Combat is manual.");
    }
    private void OpenVentureQuestLibrary()
    {
        libraryJob=libraryType=libraryExpansion=libraryProgress="";
        questSearch=VentureBellPolicy.UnlockQuest;
        questPage=0;questShowSteps=0;questMapMessage="";questProgressRefresh=0;
        FilterQuestCatalogue();
        OpenQuestLibrary();
    }
    private void DrawUnlockBatch(SharedPerson person,SharedCharacter[] group,SharedCharacter[] selected,bool own)
    {
        var eligible=group.Where(UnlockCandidate).ToArray();
        if(eligible.Length==0)return;
        SameLineIfFits(185);
        ImGui.BeginDisabled(!own || VentureBusy);
        if(ImGui.SmallButton($"Unlock & prepare ({eligible.Length})###open-venture-unlocks"))
        {
            unlockMembers.Clear();
            unlockRecommendations=true;
            unlockRescueAttacks=unlockRainOfDeath=true;
            foreach(var c in eligible)
                if(selected.Length==0 || prepMembers.Contains(c.Id))unlockMembers.Add(c.Id);
            ImGui.OpenPopup("Unlock Retainer Ventures");
        }
        ImGui.EndDisabled();
        MarketHelp("Review the venture quest and missing gathering classes. Includes characters who already unlocked Ventures. A starter equipment check can return to the bell. Other transaction holds stay out.");
        if(!BeginVenturePopup("Unlock Retainer Ventures",36))return;
        ImGui.TextColored(SupplyBlue,"Ventures and retainer classes · "+person.Name);
        ImGui.TextWrapped("Quest Helper resumes unfinished quests. Navigator visits the required guilds, then returns to the bell. Normal teleport costs apply.");
        VenturePopupCheck("rescue","Use one ranged attack per rescue enemy",ref unlockRescueAttacks);
        MarketHelp("Only during An Ill-conceived Venture for this batch. Skips FATEs and other enemies. Finish any survivors manually. Helper talks to the rescued NPC when the fight ends.");
        if(unlockRescueAttacks)
        {
            VenturePopupCheck("rain","Bard · Rain of Death for grouped rescue enemies",ref unlockRainOfDeath);
            MarketHelp("Use one area attack only when at least two fresh quest enemies are together and the area is clear of other enemies. Otherwise use individual shots.");
        }
        VenturePopupCheck("recommend","Fill blank slots with the recommended classes",ref unlockRecommendations);
        MarketHelp(StarterHelp);
        ImGui.TextWrapped("Only listed choices are added. Existing choices, gear settings and gil limits apply.");
        SameLineIfFits(32);
        WorkshopInfoHint("Hover a character to review retainers. If a route is blocked, Navigator keeps the quest active and tries other paths, including unlocked flight for a rescue. You can take over movement at any time.");
        var pairs=VentureSupplyPolicy.PairGatherers(VS,person.Characters.Select(c=>c.Id),VSnapshot,true);
        var plans=eligible.ToDictionary(c=>c.Id,c=>CanCheckStarter(c)?Array.Empty<VentureClassChoice>():VentureSupplyPolicy.UnlockChoices(VS,c.Id,VSnapshot(c.Id)!.Rows,
            pairs.GetValueOrDefault(c.Id),unlockRecommendations));
        if(ImGui.SmallButton("All listed"))foreach(var c in eligible)unlockMembers.Add(c.Id);
        ImGui.SameLine();
        if(ImGui.SmallButton("Clear list"))unlockMembers.Clear();
        if(ImGui.BeginChild("##unlock-members",new Vector2(0,
            ImGui.GetFrameHeightWithSpacing()*Math.Min(10,2*eligible.Length)+6)))
        {
            ImGui.PushTextWrapPos(0);
            foreach(var c in eligible)
            {
                bool include=unlockMembers.Contains(c.Id);
                var rows=VSnapshot(c.Id)?.Rows??[];
                var plan=plans[c.Id];
                var owner=VS.Owners.GetValueOrDefault(c.Id);
                var tasks=plan.Select(x=>x.Job).Distinct().Where(job=>VentureUnlockPolicy.Guild(job).Join>0 &&
                    VentureSupplyPolicy.Cap(owner,job)==0).Select(VentureJob).ToList();
                if(VS.VentureQuestNeeded.Contains(c.Id))tasks.Insert(0,"Ventures");
                var recovery=StarterReviewFor(c);
                string work=recovery!=null?"Verify starter at bell":tasks.Count==0?"Check at bell":"Unlock "+string.Join(", ",tasks);
                if(VenturePopupCheck("unlock-"+c.Id,$"{c.Name} · {c.World} · {work}",ref include))
                {
                    if(include)unlockMembers.Add(c.Id);else unlockMembers.Remove(c.Id);
                }
                var rules=GearRules(c.Id);
                string roster=string.Join("\n",plan.Select(x=>rows.First(r=>VK(c.Id,r)==x.Key).Name+" · "+VentureJob(x.Job)+(x.Suggested?" · recommended":" · saved")));
                MarketHelp(recovery!=null?StarterReviewText(c):
                    (roster.Length==0?"":roster+"\n")+(!rules.Auto?"Automatic gear purchases off.":
                    "Basic NPC gear · "+(rules.Daily==0?"no daily cap":$"{rules.Daily:N0} gil daily")+
                    $" · keep {rules.Keep:N0} gil"+(rules.Withdraw?" · retainer gil allowed":" · inventory gil only")));
                ImGui.TextColored(SupplyBlue,recovery is {Remaining.Length:>0}?
                    $"    Then finish {recovery.Remaining.Length} saved choices · owned gear only":
                    plan.Length==0?"    No new assignments":"    "+
                    string.Join(" · ",plan.GroupBy(x=>x.Job).Select(g=>$"{g.Count()} {VentureJob(g.Key)}")));
            }
            ImGui.PopTextWrapPos();
        }
        ImGui.EndChild();
        var batch=eligible.Where(c=>unlockMembers.Contains(c.Id) &&
            (CanCheckStarter(c) || VS.VentureQuestNeeded.Contains(c.Id) || plans[c.Id].Length>0)).ToArray();
        if(batch.Any(c=>!CanCheckStarter(c) && GearRules(c.Id).Auto))
            ImGui.TextColored(SupplyOrange,"NPC gear purchases enabled · hover a row for limits");
        ImGui.BeginDisabled(!own || VentureBusy || batch.Length==0 || QuestActionBusy);
        if(ImGui.Button($"Start unlock & prepare ({batch.Length})"))
        {
            RequestVentures(person,batch,action:SupplyAction.Prepare,unlock:true,
                classPlans:batch.ToDictionary(c=>c.Id,c=>plans[c.Id]),
                rescueAttacks:unlockRescueAttacks,rainOfDeath:unlockRainOfDeath);
            ImGui.CloseCurrentPopup();
        }
        ImGui.EndDisabled();
        SameLineIfFits(ButtonWidth("Cancel"));
        if(ImGui.Button("Cancel"))ImGui.CloseCurrentPopup();
        EndVenturePopup();
    }
    private void DrawPreparation(SharedPerson person,bool own)
    {
        var current=CurrentSharedCharacter()?.Id;
        var all=OrderedSharedCharacters(person).OrderByDescending(x=>x.Id==current).ToArray();
        var accounts=all.Select(x=>x.Account).Distinct().ToArray();
        string AccountKey(SharedCharacter c)=>person.Id+"/"+(string.IsNullOrEmpty(c.AccountId)?c.Account:c.AccountId);
        int Hired(SharedCharacter c)
        {
            var roster=VSnapshot(c.Id);
            return VentureBellPolicy.HiredCount(VS.BellResults.GetValueOrDefault(c.Id),roster?.Rows.Length??0,roster?.Hired??0);
        }
        // Measure across each account before applying the search and regulars filters.
        var observed=all.GroupBy(AccountKey).ToDictionary(g=>g.Key,g=>g.Max(Hired));
        int Target(string key)=>VentureBellPolicy.RetainerTarget(VS.RetainerTargets.GetValueOrDefault(key),observed[key]);
        int Missing(SharedCharacter c)=>VentureBellPolicy.MissingRetainers(Hired(c),Target(AccountKey(c)));
        ImGui.SetNextItemWidth(136);
        if(ImGui.BeginCombo("##account",supplyAccount==""?"All accounts":supplyAccount))
        {
            foreach(var a in accounts.Prepend(""))if(ImGui.Selectable(a==""?"All accounts":a,supplyAccount==a))supplyAccount=a;
            ImGui.EndCombo();
        }
        SameLineIfFits(150);ImGui.SetNextItemWidth(150);ImGui.InputTextWithHint("##character","Character / World",ref supplyFilter,80);
        ImGui.Checkbox("Regulars only",ref supplyRegulars);SameLineIfFits(190);ImGui.Checkbox("Needs preparation",ref supplyOnlyMissing);
        SameLineIfFits(166);ImGui.Checkbox("Missing retainers",ref supplyMissingRetainers);
        SameLineIfFits(142);
        if(ImGui.SmallButton("Retainer targets"))ImGui.OpenPopup("Retainer targets##hire");
        if(BeginVenturePopup("Retainer targets##hire",32))
        {
            ImGui.TextUnformatted("Expected retainers per character");
            SameLineIfFits(32);
            WorkshopInfoHint("Targets are reminders. Hire new retainers at a Retainer Vocate.");
            ImGui.TextWrapped("Auto uses the largest known roster on this account, starting at 2.");
            ImGui.BeginDisabled(!own);
            foreach(var account in all.GroupBy(AccountKey))
            {
                var key=account.Key;
                ImGui.PushID(key);
                var configured=VS.RetainerTargets.GetValueOrDefault(key);
                ImGui.SetNextItemWidth(104);
                if(ImGui.BeginCombo("##expected",configured>0?Target(key).ToString():$"Auto ({Target(key)})"))
                {
                    for(int i=0;i<=10;i++)
                        if(ImGui.Selectable(i==0?"Auto":i.ToString(),configured==i)){
                            if(i==0)VS.RetainerTargets.Remove(key);else VS.RetainerTargets[key]=i;
                            ventureDirty=true;
                        }
                    ImGui.EndCombo();
                }
                ImGui.SameLine();ImGui.TextWrapped(account.First().Account);
                ImGui.PopID();
            }
            ImGui.EndDisabled();
            EndVenturePopup();
        }
        var group=all.Where(c=>(supplyAccount==""||c.Account==supplyAccount) &&
            (!supplyRegulars || SharedCharacterGrouping.Group(c)=="Regulars") &&
            (c.Name+" "+c.World).Contains(supplyFilter,StringComparison.OrdinalIgnoreCase) &&
            (!supplyMissingRetainers || Missing(c)>0) &&
            (!supplyOnlyMissing || Missing(c)>0 || VS.Review.Contains(c.Id) || VS.VentureQuestNeeded.Contains(c.Id) || VSnapshot(c.Id) is not {} d || d.Rows.Length==0 ||
                d.Rows.Any(r=>r.Job==0||r.Gear<0||VentureLevelPreparation.Candidate(VOrder(VK(c.Id,r))) ||
                    VentureLevelPreparation.NeedsQuickTraining(VOrder(VK(c.Id,r)),r.Level)))).ToArray();
        int toHire=group.Sum(Missing);
        if(toHire>0){
            int characters=group.Count(c=>Missing(c)>0);
            ImGui.TextColored(SupplyYellow,$"Create {toHire} more retainer{(toHire==1?"":"s")} for {characters} visible character{(characters==1?"":"s")}");
        }
        ImGui.BeginDisabled(!own||VentureBusy);
        if(ImGui.SmallButton("Select visible"))foreach(var c in group)prepMembers.Add(c.Id);
        ImGui.SameLine();if(ImGui.SmallButton("Clear"))prepMembers.Clear();
        var selected=group.Where(c=>prepMembers.Contains(c.Id)).ToArray();
        ImGui.BeginDisabled(selected.Length==0);
        SameLineIfFits(145);
        if(ImGui.SmallButton($"Scan selected ({selected.Length})"))RequestVentures(person,selected,action:SupplyAction.Scan);
        SameLineIfFits(152);if(ImGui.SmallButton("Prepare selected"))ImGui.OpenPopup("Apply starter classes");
        ImGui.EndDisabled();
        ImGui.EndDisabled();
        if(BeginVenturePopup("Apply starter classes",34))
        {
            ImGui.TextWrapped("Apply chosen starter classes and equip starter main hands? Existing classes stay intact. With automatic gear enabled, Companion fits eligible owned upgrades first, then buys missing pieces together. Retainers on a venture wait for collection.");
            var (ready,awaitingReview)=VS.SplitPreparation(selected,HasIdleGearTarget,CanCheckPreparation);
            if(awaitingReview.Length>0)
            {
                ImGui.TextColored(SupplyOrange,$"{awaitingReview.Length} skipped until verified");
                ImGui.TextWrapped(string.Join(", ",awaitingReview.Select(c=>c.Name+" · "+c.World)));
                ImGui.TextWrapped("Log in on each affected character and expand their row in Preparation to check the last transaction. Scanning is still available.");
            }
            foreach(var c in ready.Where(c=>VS.VentureQuestNeeded.Contains(c.Id)))
                ImGui.TextWrapped(c.Name+" · venture quest required · skipped if still locked");
            foreach(var c in ready.Where(CanCheckStarter))
                ImGui.TextWrapped(c.Name+" · "+StarterReviewText(c));
            if(ready.Any(c=>!CanCheckStarter(c) && PriorStarterChoices(c).Count>0))
                ImGui.TextWrapped("Previously confirmed level-one starters will be checked again. Empty main hands can use matching owned gear.");
            foreach(var c in ready.Where(c=>!CanCheckStarter(c) && GearRules(c.Id).Auto && !VS.VentureQuestNeeded.Contains(c.Id)))
                ImGui.TextWrapped(CanCheckPurchase(c)?c.Name+" · verify vendor purchase first":
                    VS.Review.Contains(c.Id)?c.Name+" · owned gear only · no purchases or class changes":
                    c.Name+" · NPC gear"+(GearRules(c.Id).Withdraw?" · retainer gil allowed":" · inventory gil only"));
            ImGui.BeginDisabled(!own || VentureBusy || ready.Length==0);
            if(ImGui.Button($"Prepare ({ready.Length})")){RequestVentures(person,selected,action:SupplyAction.Prepare);ImGui.CloseCurrentPopup();}
            ImGui.EndDisabled();
            SameLineIfFits(ButtonWidth("Cancel"));if(ImGui.Button("Cancel"))ImGui.CloseCurrentPopup();
            EndVenturePopup();
        }
        DrawUnlockBatch(person,group,selected,own);
        var directory=VentureProfiles();
        var pairs=VentureSupplyPolicy.PairGatherers(VS,person.Characters.Select(c=>c.Id),VSnapshot);
        DrawPreparationBulk(person,own,group,selected.Length,directory,pairs);
        DrawLevelToQuick(person,own,selected,directory);
        ImGui.TextWrapped("Scan retainers → review gear and classes → Prepare selected");
        SameLineIfFits(32);
        WorkshopInfoHint("Scan every retainer on the selected characters. With automatic gear enabled, Auto Ventures maintains enabled retainers.");
        foreach(var c in group)
        {
            ImGui.PushID(c.Id);
            var data=VSnapshot(c.Id);
            var owner=VS.Owners.GetValueOrDefault(c.Id);
            bool member=prepMembers.Contains(c.Id);
            ImGui.BeginDisabled(!own||VentureBusy);
            if(ImGui.Checkbox("Select character",ref member)){if(member)prepMembers.Add(c.Id);else prepMembers.Remove(c.Id);}
            ImGui.EndDisabled();
            MarketHelp("Include this character in Scan selected, Prepare selected, Level to 10 → Quick and the Selected group in Bulk settings.");
            SameLineIfFits(300);
            var rows=data?.Rows??[];
            var profiles=directory.For(c.Id);
            VentureOrder ReadOrder(VentureRetainer row)=>VOrder(VK(c.Id,row));
            var selection=VentureSelection.Count(profiles,ReadOrder);
            string bellResult=VentureBellPolicy.Label(VS.BellResults.GetValueOrDefault(c.Id));
            string label=bellResult!=""?bellResult:rows.Length==0?"Scan needed":$"{rows.Count(x=>x.Job>0)}/{rows.Length} assigned";
            bool locked=bellResult=="" && VS.VentureQuestNeeded.Contains(c.Id);
            if(locked)label="Unlock Ventures · "+label;
            int missing=Missing(c);
            if(missing>0)label=$"Create {missing} retainer{(missing==1?"":"s")} · "+label;
            if(VS.Review.Contains(c.Id))label="Review needed · "+label;
            if(ImGui.TreeNode($"{c.Name} · {c.World} · {label} · {selection.Enabled} enabled###character"))
            {
                if(missing>0)
                    ImGui.TextColored(SupplyYellow,$"{Hired(c)}/{Target(AccountKey(c))} hired · {c.Account} · Visit a Retainer Vocate, then scan again.");
                ImGui.BeginDisabled(!own||VentureBusy);
                bool include=selection.All;
                ImGui.BeginDisabled(selection.Eligible==0);
                if(selection.Partial)ImGuiP.PushItemFlag(ImGuiItemFlags.MixedValue,true);
                if(ImGui.Checkbox($"Include in Auto Ventures · {selection.Enabled}/{selection.Eligible} eligible###all-ventures",ref include))
                    foreach(var (row,order) in VentureSelection.Toggle(profiles,ReadOrder,include))
                        VentureSet("o/"+VK(c.Id,row),order);
                if(selection.Partial)ImGuiP.PopItemFlag();
                ImGui.EndDisabled();
                MarketHelp("Toggles all retainers with a known class. Uses the same checkboxes, assignments and progress as Retainers.");
                if(bellResult!="")ImGui.TextWrapped("Open the retainer list or scan again after hiring a retainer.");
                else if(locked)DrawVentureUnlock(c);
                else if(selection.Eligible==0)ImGui.TextWrapped("Scan at a bell and prepare a class before enabling retainers.");
                if(ImGui.SmallButton("Scan character"))RequestVentures(person,[c],action:SupplyAction.Scan);
                MarketHelp("Checks all available retainers and shows a combined report. Scanning never spends gil, changes classes or equips items.");
                if(owner!=null)
                {
                    SameLineIfFits(180);
                    var suggestions=StarterSuggestions(c.Id,pairs);
                    ImGui.BeginDisabled(suggestions.Length==0);
                    if(ImGui.SmallButton("Recommend classes"))ApplyStarterSuggestions(suggestions);
                    ImGui.EndDisabled();
                    MarketHelp(StarterHelp);
                    var emptyKeys=rows.Where(r=>r.Job==0).Select(r=>VK(c.Id,r)).ToArray();
                    int blanks=emptyKeys.Count(k=>!VS.Prepare.ContainsKey(k));
                    if(suggestions.Length>0 && blanks>0)
                        ImGui.TextWrapped("Suggested · "+string.Join(" · ",suggestions.GroupBy(x=>x.Job).Select(g=>$"{g.Count()} {VentureJob(g.Key)}"))+
                            (blanks>suggestions.Length?$" · {blanks-suggestions.Length} left blank":""));
                    else if(blanks>0)
                        ImGui.TextWrapped($"{blanks} left blank · unlock another planned class or choose manually.");
                    var held=emptyKeys.Where(VS.HeldStarters.ContainsKey).ToArray();
                    if(held.Length>0)
                    {
                        ImGui.TextWrapped($"{held.Length} previous {VentureJob(VS.HeldStarters[held[0]])} choices on hold · excluded from shopping and preparation.");
                        if(ImGui.SmallButton("Clear held choices"))
                        {
                            foreach(var key in held)VS.HeldStarters.Remove(key);
                            ventureDirty=true;
                        }
                        ImGui.SameLine();
                        if(ImGui.SmallButton("Restore held choices"))
                        {
                            foreach(var key in held)
                                if(VS.HeldStarters.Remove(key,out int job) && VentureSupplyPolicy.Cap(owner,job)>0)
                                    VS.Prepare.TryAdd(key,job);
                            ventureDirty=true;
                        }
                    }
                    if(emptyKeys.Any(VS.Prepare.ContainsKey) && ImGui.SmallButton("Clear pending classes"))
                    {
                        foreach(var key in emptyKeys)VS.Prepare.Remove(key);
                        ventureDirty=true;
                    }
                    ImGui.TextColored(owner.Rank>=6?SupplyGreen:SupplyOrange,$"GC rank {owner.Rank} · {(owner.Rank>=6?"Expert Delivery unlocked":"Need Sergeant Second Class")} · {owner.Seals:N0} seals");
                }
                else ImGui.TextDisabled("Log in to record character levels and Company Seals on this client.");
                DrawGearRules(c);
                foreach(var profile in profiles)DrawPreparationRow(c,profile,owner);
                if(c.Id==current && owner!=null && !locked)DrawStarterList(person,c);
                ImGui.EndDisabled();ImGui.TreePop();
            }
            ImGui.PopID();
        }
    }
    private void DrawPreparationRow(SharedCharacter c,VentureProfile profile,SupplyOwner? owner)
    {
        var r=profile.Row;
        string id=VK(c.Id,r);
        int cap=VentureSupplyPolicy.Cap(owner,r.Job);
        ImGui.PushID(id);
        var order=VOrder(id);
        bool included=order.Enabled;
        ImGui.BeginDisabled(!profile.CanConfigure && !included);
        if(ImGui.Checkbox("Include in Auto Ventures",ref included))
            VentureSet("o/"+id,order with{Enabled=included});
        ImGui.EndDisabled();
        if(ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
            ImGui.SetTooltip(!profile.CanConfigure?"Verify the class at a bell first.":
                "Shares this retainer's checkbox with Retainers. Keeps the current assignment and progress.");
        SameLineIfFits(185);
        if(!profile.Recorded)
        {
            ImGui.TextColored(SupplyYellow,VentureLabel(r)+(profile.CanConfigure?" · verify at bell":" · scan needed"));
            MarketHelp("Saved by "+profile.Source+". Auto Ventures visits the bell for enabled retainers and checks their current class, timer and balance.");
            ImGui.PopID();return;
        }
        bool cappedForQuick=r.Job>0 && cap is >0 and <10 && order.Mode==VentureMode.Level;
        string training=cappedForQuick?$" · owner needs {VentureJob(r.Job)} 10":
            order is {Mode:VentureMode.Level,QuickAtTen:true}?" · Quick at 10":"";
        ImGui.TextColored(r.Job==0 || cappedForQuick?SupplyOrange:cap>0 && r.Level>=cap?SupplyGreen:SupplyBlue,
            r.Name+(r.Job==0?" · No class":$" · {VentureJob(r.Job)} {r.Level}/"+(cap>0?cap.ToString():"?")+training));
        MarketHelp("Retainer / character level recorded at a bell. Level the matching class on this character to raise the cap.");
        if(owner!=null && (r.Job==0 || r.Gear<0 && StarterJobs.Contains(r.Job)))
        {
            int chosen=VS.Prepare.GetValueOrDefault(id);
            SameLineIfFits(165);ImGui.SetNextItemWidth(155);
            if(ImGui.BeginCombo("##starter",chosen==0?(r.Job==0?"Choose class":"Skip"):
                VentureJob(chosen)+(VentureSupplyPolicy.Cap(owner,chosen)==0?" · unlock":" · starter")))
            {
                if(ImGui.Selectable("Skip",chosen==0)){VS.Prepare.Remove(id);VS.HeldStarters.Remove(id);ventureDirty=true;}
                foreach(int job in StarterJobs)
                {
                    int maximum=VentureSupplyPolicy.Cap(owner,job);
                    bool guild=r.Job==0 && maximum==0 && VentureUnlockPolicy.Guild(job).Join>0;
                    if(!guild && maximum<=0 || r.Job>0 && r.Job!=job)continue;
                    if(ImGui.Selectable(VentureJob(job)+(guild?" · Unlock & prepare":$" · max {maximum}"),job==chosen)){VS.HeldStarters.Remove(id);VS.Prepare[id]=job;ventureDirty=true;}
                }
                ImGui.EndCombo();
            }
            MarketHelp("Only a verified classless retainer can be assigned a class. An assigned retainer can only receive a missing starter main hand.");
        }
        if(r.Job!=0)
        {
            var task=NextVenture(id,r,VOrder(id));
            string reason=task?.Block(r)??"";
            var hint=reason.StartsWith("Requires gathering")||reason.StartsWith("Requires item level")?"Upgrade required":
                r.Gear<0?"Check gear":task?.Item>0 && task.Yields.Length>0 && task.Yield(r)<task.Yields.Max()?"Upgrade available":"";
            if(hint!="")
            {
                SameLineIfFits(150);ImGui.TextColored(hint=="Upgrade required"?SupplyOrange:SupplyYellow,hint);
                MarketHelp($"iLvl {r.Gear} · Gathering {r.Gathering} · Perception {r.Perception}\n"+
                    (r.Gear<0?"Scan this character to read equipment.":$"{task?.Name} · {reason} · required iLvl {task?.Gear}, gathering {task?.Gathering}\nOnly basic gil vendor gear can be automated."));
            }
        }
        ImGui.PopID();
    }
    private void DrawSupplyReview(SharedCharacter c)
    {
        if(!VS.Review.Contains(c.Id))return;
        ImGui.TextColored(SupplyOrange,"Unverified transaction · "+c.Name);
        if(VS.ReviewDetails.TryGetValue(c.Id,out var detail))ImGui.TextWrapped(detail);
        else if(!CanCheckPurchase(c))ImGui.TextWrapped("No saved details. Check the last gear or supply action in the game.");
        if(detail?.StartsWith("Venture listing · ",StringComparison.Ordinal)==true ||
           detail?.StartsWith("Selected gear listing · ",StringComparison.Ordinal)==true)
            ImGui.TextWrapped("Check the retainer’s sale list and sale history, then check your bags and Armoury Chest. Clearing this hold does not confirm a sale or resubmit the listing.");
        bool starter=CanCheckStarter(c);
        if(starter)ImGui.TextWrapped("Prepare selected or Unlock & prepare · "+StarterReviewText(c));
        bool check=CanCheckPurchase(c);
        if(check)ImGui.TextWrapped(receiptRetry.GetValueOrDefault(c.Id)>DateTimeOffset.UtcNow?
            (receiptReasons.GetValueOrDefault(c.Id)??"Automatic check inconclusive.")+" Purchases stay on hold. Prepare selected retries the check.":
            "Companion checks the purchase automatically on this character or during the next selected run.");
        if(VS.PendingFits.TryGetValue(c.Id,out var fit))ImGui.TextWrapped("Check the gear move as well · "+fit);
        if(VS.CanFitOwned(c.Id))
            ImGui.TextWrapped("Owned gear only. Enabled retainers can use matching pieces from bags or the Armoury Chest once idle. Purchases, withdrawals and class changes stay on hold.");
        if(CurrentSharedCharacter()?.Id!=c.Id || !Player.IsLoaded || c.ContentId!=Player.ContentId.ToString())
        {
            if(!check && !starter)ImGui.TextWrapped("Log in on "+c.Name+" to verify items and balances here.");
            return;
        }
        ImGui.TextWrapped("Check your items and balances before allowing purchases and full preparation again.");
        if(!VentureBusy && ImGui.SmallButton("I verified my items and balances"))
        {
            SupplyVerified(c.Id);
            SaveConfiguration();
        }
    }
    private void DrawGearRules(SharedCharacter c)
    {
        string cid=c.Id;
        var s=GearRules(cid);
        bool auto=s.Auto,withdraw=s.Withdraw,yieldBonus=s.Yield;
        int limit=s.Daily,keep=s.Keep;
        ImGui.Separator();
        DrawSupplyReview(c);
        ImGui.Checkbox("Auto buy and equip basic NPC gear",ref auto);
        MarketHelp("On this character, Preparation checks idle retainers and fits eligible owned upgrades from bags and Armoury Chest before shopping. It buys missing basic gear and chosen starters together. Auto Ventures checks enabled assignments. Market Board and other currencies stay manual.");
        if(auto)
        {
            ImGui.Checkbox("Use retainer gil for the shortfall",ref withdraw);
            MarketHelp("Uses available retainers on this character, starting with the largest balance. Takes only the shortfall including estimated outward fares and any configured reserve. If the combined funds are short, nothing is withdrawn.");
            ImGui.Checkbox("Also upgrade for better yields",ref yieldBonus);
            MarketHelp("Aim for the next yield threshold. Otherwise only upgrade for the assignment or a higher unlocked level-up venture.");
            ImGui.SetNextItemWidth(120);ImGui.InputInt("Daily gear limit (gil)",ref limit);
            MarketHelp("Zero means no additional cap. Counts confirmed NPC gear purchases per character on this client, resetting at 00:00 UTC. Travel is separate.");
            ImGui.SetNextItemWidth(120);ImGui.InputInt("Keep in inventory (gil)",ref keep);
            ImGui.TextWrapped($"Gear today · {GearSpent(cid):N0} gil · basic NPC gear only. Protected, HQ, dyed, melded and glamoured gear stays untouched.");
        }
        var next=new VentureGearRules(auto,withdraw,Math.Clamp(limit,0,999999999),Math.Clamp(keep,0,999999999),yieldBonus);
        if(next!=s){VS.GearRules[cid]=next;gearCooldown.Remove(cid);ventureDirty=true;}
        if(VS.GearReports.TryGetValue(cid,out var report))
        {
            ImGui.TextWrapped(report.Outcome);
            if(ImGui.TreeNode($"Last gear check · {report.Price:N0} gil quoted###gear-report"))
            {
                ImGui.TextDisabled(DisplayTime.Local(DateTimeOffset.FromUnixTimeSeconds(report.At)));
                foreach(string line in report.Lines)ImGui.TextWrapped(line);
                ImGui.TreePop();
            }
        }
        ImGui.Separator();
    }
    private SupplyNeed[] starterList=[];
    private Dictionary<uint,int> starterQuote=[];
    private long starterCheck;
    private string starterOwner="";
    private void DrawStarterList(SharedPerson person,SharedCharacter c)
    {
        if(starterOwner!=c.Id || Environment.TickCount64>=starterCheck)
        {
            starterList=StarterNeeds(c.Id);starterOwner=c.Id;starterCheck=Environment.TickCount64+1000;
        }
        if(starterList.Length==0)return;
        ImGui.Separator();
        foreach(var n in starterList){
            DrawItemRowIcon(n.Item,compact:true);
            ImGui.TextColored(n.Missing>0?SupplyOrange:SupplyGreen,
                $"{SearchItemName(n.Item)} · need {n.Total} · have {n.Owned} · missing {n.Missing} · {n.Price*n.Missing} gil");
        }
        int cost=starterList.Sum(n=>n.Price*n.Missing);
        if(cost==0)return;
        if(GearRules(c.Id).Auto){ImGui.TextWrapped("Prepare selected handles missing starter gear in the same vendor round.");return;}
        ImGui.TextWrapped("Old Gridania · Admiranda (tools) / Geraint (arms) · excludes teleport fees.");
        ImGui.BeginDisabled(VS.Review.Contains(c.Id));
        if(ImGui.SmallButton($"Buy missing starter gear · {cost} gil"))
        {
            starterQuote=starterList.Where(n=>n.Missing>0).ToDictionary(n=>n.Item,n=>n.Missing);
            RequestVentures(person,[c],action:SupplyAction.Shop);
        }
        ImGui.EndDisabled();
    }
    private void RefreshSupplyPreview(SharedCharacter c)
    {
        string cid=c.Id;
        if(supplyPageOwner!=cid)
        {
            movedRewardOptions=movedRewardReview=null;
            previewRefresh=0;supplySelection.Clear();otherStorage.Clear();ResetOtherFilters();supplyPageOwner=cid;supplyView.Clear();supplyRelics.Clear();supplySource=supplyRarity=0;
        }
        if(VenturePostingActive || ResizingContent || Environment.TickCount64<previewRefresh)return;
        supplyRelics.Clear();
        supplyView=SupplyPreview(cid,supplyRelics,manualStorage:true);
        RefreshMovedRewards(c);
        previewRefresh=Environment.TickCount64+1500;
        blockedCopyDeliveries.Clear();
        // Identical rows at the officer cannot be distinguished by name.
        foreach(var p in supplyView)
            if(p.VerifiedLocations is {Length:>1} && !p.Automatic)blockedCopyDeliveries.Add(p.Id);
        supplySelection.RemoveWhere(p=>!CanSelectDelivery(p) || !supplyView.Contains(p));
        if(otherStorage.Count>0)otherStorage.IntersectWith(supplyView.Where(p=>p.CanStoreSelected).Select(StorageKey));
    }
    // Annotate the active cleanup without authorizing a future manual batch.
    private string? ActiveGcPrice(string cid,SupplyPiece piece,SupplySettings cfg)
    {
        if(!piece.Verified || !piece.PriceCandidate || piece.Rarity is not (2 or 3) ||
            ventureRun is not {} run || run.Target.Id!=cid || run.Owner!=Player.ContentId ||
            Player.HomeWorld.RowId!=Player.CurrentWorld.RowId || !CanUseWorldPrice(run,cfg) ||
            run.SaleHolds.Contains(piece.Receipt!) || !run.BellPrices.TryGetValue(piece.Receipt!,out var price))return null;
        var now=DateTimeOffset.UtcNow;
        uint home=Player.HomeWorld.RowId;
        if(!price.Matches(run.Owner,home,piece,now))return null;
        if(price.Reference is {} reference && ventureMarket.AllowsReference(price,run.Owner,home,piece.Receipt!,cfg,config.Seller,now))
            return "Check at GC this run · "+reference.SourceLabel;
        if(price.Quote is {} quote && ReferenceEquals(quote,ventureMarket.Get(home,piece.Id)) &&
            ventureMarket.Within(home,piece.Id,cfg.SaleLimit,now))
            return $"Check at GC this run · home {(quote.CheaperHq?"HQ reference":"NQ listing")} {quote.EffectiveAsk:N0} gil";
        return null;
    }

    private void DrawExpertDelivery(SharedPerson person,SharedCharacter c)
    {
        var cfg=SupplyFor(c.Id);
        var funds=SupplyFunds();
        ImGui.TextWrapped($"{c.Name} · {funds.Balance:N0}/{funds.Max:N0} seals · keep {cfg.KeepSeals:N0} · bought today {SupplyToday(c.Id)}/{cfg.Daily}");
        RefreshSupplyPreview(c);
        DrawDeliveryCredits(c);
        if(ulong.TryParse(c.ContentId,out var dresserOwner))DrawDresserUsage(dresserOwner);
        if(funds.Rank<6)ImGui.TextColored(SupplyOrange,"Expert Delivery needs Sergeant Second Class.");
        ImGui.TextWrapped("Only verified venture drops qualify for automatic cleanup.");
        SameLineIfFits(32);
        WorkshopInfoHint("Each verified copy has its own row, including duplicate gear.");
        ImGui.TextWrapped("Protect covers every copy of an item. Saved gear sets stay protected. Organizer destinations alone do not reserve gear.");
        if(!cfg.KeepAppearances)ImGui.TextWrapped("Keep first copy is off. Use Protect for any other keepsakes.");
        if(ImGui.TreeNode("Permissions for this character"))
        {
            if(!VS.Custom.ContainsKey(c.Id))
            {
                if(ImGui.Button("Use character override") && !VentureBusy){VS.Custom[c.Id]=cfg;ventureDirty=true;}
                ImGui.TextWrapped("Using shared defaults. Configure them in Sustainability.");
            }
            else DrawSupplySettings(c.Id);
            ImGui.TreePop();
        }
        ImGui.BeginDisabled(VentureBusy);
        DrawSupplyReview(c);
        if(ImGui.TreeNode($"Protected relics and purple gear ({supplyRelics.Count})###relicProtection"))
        {
            ImGui.TextWrapped("Always excluded from Companion sales and GC turn-ins, including manual selections.");
            SameLineIfFits(32);
            WorkshopInfoHint("Protection covers known upgrade stages, shields, armor, tools and all purple gear. Storage uses your normal settings.");
            foreach(var (id,bag,slot) in supplyRelics)
                DrawItemLine(id,$"{SearchItemName(id)} · {RelicGearPolicy.Series(id)??"Purple gear"} · {SupplyLocation(bag,slot)}");
            if(supplyRelics.Count==0)ImGui.TextDisabled("No matches in the current bag and Armoury Chest preview.");
            ImGui.TreePop();
        }
        if(VentureCombo("Source",ref supplySource,["Verified venture gear","Other gear · all bags"],205))
        {
            supplySelection.Clear();otherStorage.Clear();ResetOtherFilters();
            supplyApproved=[];movedRewardReview=null;supplyRarity=0;
        }
        SameLineIfFits(226);
        if(VentureCombo("Rarity",ref supplyRarity,["All rarities","Green + Blue","Green","Blue","White","Purple","Other rarities"],154))
        {
            supplySelection.Clear();otherStorage.Clear();otherMarketSelection.Clear();
            otherReview=null;otherStorageReview=null;supplyApproved=[];
        }
        MarketHelp("Filters the displayed gear and manual selections. Changing rarity clears selections. Always ON settings stay unchanged.");
        ImGui.EndDisabled();
        bool other=supplySource==1;
        var view=supplyView.Where(p=>p.Verified!=other && p.MatchesRarity(supplyRarity)).ToArray();
        if(other)
        {
            ImGui.TextWrapped($"Manual only · GC delivery from inventory {(cfg.BagGear?"on":"off")} · Armoury Chest {(cfg.ManualArmoury?"on":"off")}. Storage and price checks are separate. No automatic sales.");
            view=DrawOtherGearMarket(person,c,cfg,view);
        }
        DrawExpertStorage(person,c,view,other);
        if(!other)
        {
            DrawMovedRewards(c);
            var rewards=view.Where(p=>!otherStorage.Contains(StorageKey(p)) && (cfg.Deliver && CanSelectDelivery(p) || cfg.KeepAppearances && p.StoreReward ||
                VentureRewardPolicy.Candidate(p,cfg))).ToArray();
            bool buyOnly=rewards.Length==0 && !VentureBusy && cfg.Enabled && cfg.Buy && funds.Company!=0 &&
                VSnapshot(c.Id) is {} roster && (DisplayForecast(c.Id,roster) with{Tokens=VentureTokens()})
                    .RestockBatch(cfg,funds.Balance,SupplyToday(c.Id))>0;
            var action=buyOnly?"Restock Ventures":VentureRewardPolicy.CleanupLabel(cfg,config.Seller.Enabled);
            bool materials=cfg.BuyMaterials && cfg.Enabled && funds.Rank>=9 &&
                VSnapshot(c.Id) is {} stock && VentureMaterialPolicy.Covered(cfg,DisplayForecast(c.Id,stock) with{Tokens=VentureTokens()},VS.Recovering.Contains(c.Id));
            if(materials && !buyOnly)
            {
                if(rewards.Length==0 || action is "Cleanup disabled" or "Restock")action="Check GC materials";
                else if(action.EndsWith(" + restock",StringComparison.Ordinal))
                    action=action[..^"restock".Length]+"GC materials";
                else action+=" + GC materials";
            }
            ImGui.BeginDisabled(VentureBusy || rewards.Length==0 && !buyOnly && !materials || VS.Review.Contains(c.Id) || Player.CurrentWorld.RowId!=Player.HomeWorld.RowId);
            if(ImGui.Button($"{action} · {rewards.Length} verified###ventureCleanup"))
                RequestVentures(person,[c],action:SupplyAction.Cleanup,batch:rewards);
            ImGui.EndDisabled();
            MarketHelp("Only visible verified venture gear. Pieces checked for storage are excluded.\n"+
                (cfg.KeepAppearances?"Store first copies in the Armoire or Glamour Dresser. May use travel and glamour prisms. Missing appearances stay protected.\n":
                    "Keep first copy is off. Eligible first copies can be sold or delivered.\n")+
                "Check home prices and compare uncertain or valuable gear at a retainer. Manual cleanup can post with auto-post off. "+GearSaleHelp+"\n"+
                GearCleanupHelp+" Deliveries are permanent.\n"+
                (materials?(cfg.WorkshopMaterials?"Buy only missing workshop materials in batch order. Personal targets apply only without a list. ":
                    "Workshop purchases are off. An active list holds personal purchases. ")+
                    "Up to 99 materials per exchange. Each receipt is checked before the next order. Manual purchases reduce demand from your bags. Only Companion purchases count toward its daily limit. "+
                    "Stale FC tabs are rechecked at a company chest before shopping. Travel fees may apply. Purchases require verified stock, space, rank and budget.\n":"")+
                (cfg.Enabled && cfg.Buy?$"Restock below {cfg.Restock}h or when dispatch would use the reserve. "+
                    (cfg.UseReserveForAssignments?"Assignments and eligible Quick helpers may use the reserve first. ":"")+
                    (cfg.BuyMaterials?"Once covered, keep blocked gear if no material purchase is possible. ":
                     cfg.BuyMaximum?"Buy the maximum available. ":$"Aim for {cfg.Target}h or enough for ready orders plus the reserve. A blocked hand-in can buy more to make room. ")+
                    $"Keep at least {cfg.KeepSeals:N0} seals and respect batch and daily limits.":"Venture purchases are disabled."));
            if(cfg.Enabled && cfg.BuyMaterials)
            {
                var rate=VSnapshot(c.Id) is {} data?DisplayForecast(c.Id,data):default;
                var threshold=rate.Known?$"{VentureMaterialPolicy.Target(cfg,rate):N0} Ventures":"unknown rate";
                ImGui.TextWrapped($"GC materials · {cfg.MaterialHours/24} days · {threshold} · "+
                    (materials?(cfg.WorkshopMaterials?"list only · personal targets when idle":"personal targets only without a list"):funds.Rank<9?"requires Second Lieutenant":"Ventures first")+
                    $" · {MaterialSealsToday(c.Id):N0}/{cfg.MaterialDailySeals:N0} seals spent by Companion today");
                ImGui.BeginDisabled(VentureBusy || VS.Review.Contains(c.Id) || Player.CurrentWorld.RowId!=Player.HomeWorld.RowId);
                if(ImGui.SmallButton("Check GC stock"))PreviewGcStock(person,c);
                ImGui.EndDisabled();
                MarketHelp("Preview from recorded stock. Start cleanup to refresh stale FC tabs automatically. This check alone never travels, buys, lists or delivers gear.");
                if(!cfg.WorkshopMaterials)
                {
                    ImGui.SameLine();
                    ImGui.TextColored(SupplyOrange,"Workshop orders off");
                    MarketHelp((VS.Custom.ContainsKey(c.Id)?"Permissions for this character":"Sustainability → Settings")+
                        " → Crafting materials with spare seals → Use active FC workshop shortages and buffer.");
                    SameLineIfFits(180);
                    ImGui.BeginDisabled(VentureBusy || VS.Review.Contains(c.Id) || c.ContentId!=Player.ContentId.ToString());
                    if(ImGui.SmallButton("Enable for "+c.Name+"###enableWorkshopOrders") && !VentureBusy)
                    {
                        VS.Custom[c.Id]=cfg with{WorkshopMaterials=true};
                        ventureDirty=true;
                        lastGcStockCheck=null;
                        rewardPoll=default;
                        previewRefresh=0;
                    }
                    ImGui.EndDisabled();
                    MarketHelp("Use character-specific settings for this character. Let GC material purchases cover active local or shared workshop lists and their buffer. Other characters keep their own settings.");
                }
                if(lastGcStockCheck is {} check && check.Id==c.Id && check.Settings==cfg && Environment.TickCount64<check.Until)
                    ImGui.TextWrapped(check.Revision==Volatile.Read(ref workshopInventoryRevision) && check.Balance==funds.Balance
                        ?"Last GC check · "+check.Text:"Stock or seals changed · check GC stock again.");
            }
            if(view.Length==0)ImGui.TextWrapped(supplyRarity!=0?"No verified gear matches this rarity.":"No verified venture gear to show. Gear set items stay hidden.");
        }
        ImGui.BeginDisabled(VentureBusy || VS.Review.Contains(c.Id) || !cfg.Enabled || !cfg.Buy || funds.Company==0);
        if(ImGui.SmallButton(cfg.BuyMaximum?"Buy maximum Ventures":"Restock to target"))RequestVentures(person,[c],action:SupplyAction.Restock);
        ImGui.EndDisabled();
        MarketHelp($"Start a restock now. Keep at least {cfg.KeepSeals:N0} seals. Buy up to {cfg.Batch:N0} per exchange and {cfg.Daily:N0} per day.");
        int count=view.Count(CanSelectDelivery);
        var partialGroups=other || supplySelection.Count==0?null:supplySelection.Where(p=>p.VerifiedLocations is {Length:>1})
            .GroupBy(p=>p.Id).Where(g=>g.Count()!=g.First().VerifiedLocations!.Length).Select(g=>g.Key).ToHashSet();
        bool Selected(SupplyPiece p)=>supplySelection.Contains(p) && partialGroups?.Contains(p.Id)!=true;
        bool deliveryBlocked=VentureBusy || VS.Review.Contains(c.Id) || !cfg.Deliver || funds.Rank<6 || count==0;
        ImGui.BeginDisabled(deliveryBlocked);
        if(!other)
        {
            SameLineIfFits(175);
            if(ImGui.SmallButton($"Deliver eligible ({count})"))
            {
                supplyApproved=view.Where(x=>x.Verified && CanSelectDelivery(x)).ToArray();
                ImGui.OpenPopup("Confirm hand-in");
            }
        }
        SameLineIfFits(160);ImGui.BeginDisabled(supplySelection.Count==0 || !view.Any(Selected));
        if(ImGui.SmallButton("Deliver selected"))
        {
            supplyApproved=view.Where(x=>CanSelectDelivery(x) && Selected(x)).ToArray();
            if(other)ImGui.OpenPopup("Confirm hand-in");
            else RequestVentures(person,[c],action:SupplyAction.Delivery);
        }
        ImGui.EndDisabled();
        ImGui.EndDisabled();
        if(partialGroups is {Count:>0})
            ImGui.TextWrapped("Select every copy of the same item for GC delivery. Partially selected groups will be skipped.");
        if(BeginVenturePopup("Confirm hand-in"))
        {
            string source=other?"selected items without venture receipts":"verified venture rewards";
            ImGui.TextWrapped($"Submit up to {supplyApproved.Length} {source}? The game cannot undo Expert Delivery.");
            ImGui.BeginDisabled(deliveryBlocked || supplyApproved.Length==0);
            if(ImGui.Button("Deliver"))
            {
                RequestVentures(person,[c],action:SupplyAction.Delivery);ImGui.CloseCurrentPopup();
            }
            ImGui.EndDisabled();
            SameLineIfFits(ButtonWidth("Cancel"));if(ImGui.Button("Cancel"))ImGui.CloseCurrentPopup();
            EndVenturePopup();
        }
        ImGui.BeginDisabled(VentureBusy);
        var market=view.Where(p=>p.Market && (!other || p.PriceCandidate)).ToArray();
        if(market.Length>0)
        {
            uint home=Player.HomeWorld.RowId;
            var now=DateTimeOffset.UtcNow;
            if(cfg.SaleLimit==0)ImGui.TextWrapped("Marketable gear protected · set a positive ceiling in Delivery permissions for automatic checks.");
            else ImGui.TextWrapped(other?$"GC eligibility · home median and lowest listing up to {cfg.SaleLimit:N0} gil":
                $"GC checks up to {cfg.SaleLimit:N0} gil · Seller only above {cfg.SaleLimit:N0} gil");
            if(!VentureBusy && (cfg.Deliver || config.Seller.Enabled) && cfg.SaleLimit>0 && ventureMarket.Pending==null && now>=ventureMarket.Next){
                var missing=market.Where(p=>ventureMarket.Due(home,p,now)).ToArray();
                if(missing.Length>0)ventureMarket.Begin(Player.ContentId,home,missing,now);
            }
            ImGui.BeginDisabled(ventureMarket.Pending!=null || now<ventureMarket.Next);
            if(ImGui.SmallButton(other?$"Check GC home prices ({market.DistinctBy(p=>p.Id).Count()})":"Check home market"))
                ventureMarket.Begin(Player.ContentId,home,market,now);
            ImGui.EndDisabled();
            MarketHelp("Refresh prices for the displayed items. This does not change delivery permissions.");
            if(ventureMarket.Pending is {} query && query.Owner==Player.ContentId)
                ImGui.TextDisabled($"Checking {query.Offset}/{query.Items.Length} · {SearchItemName(query.Items[query.Offset])}");
        }
        if(!other)DrawRewardActions(c,cfg,view);
        if(ImGui.TreeNode($"Exclusions ({VS.Protect.Count})###protected"))
        {
            foreach(uint id in VS.Protect.ToArray()){
                DrawItemRowIcon(id);
                if(ImGui.SmallButton("Remove · "+SearchItemName(id)+"##"+id)){VS.Protect.Remove(id);ventureDirty=true;previewRefresh=0;}
            }
            ImGui.TreePop();
        }
        // During automation these rows are disabled. Preserve each exact
        // row's measured layout and avoid looking up icons, prices or history
        // for clipped copies. Manual rows always submit their controls.
        if(supplyRowHeights.Length!=view.Length)supplyRowHeights=new (SupplyPiece?,float)[view.Length];
        var listTop=ImGui.GetWindowPos().Y;
        var listBottom=listTop+ImGui.GetWindowSize().Y;
        var margin=ImGui.GetTextLineHeightWithSpacing()*4;
        var spacing=ImGui.GetStyle().ItemSpacing.Y;
        for(int rowIndex=0;rowIndex<view.Length;rowIndex++)
        {
            var p=view[rowIndex];
            var previous=supplyRowHeights[rowIndex];
            var rowY=ImGui.GetCursorScreenPos().Y;
            if(VentureBusy && !other && ReferenceEquals(previous.Row,p) && previous.Height>spacing &&
                WindowSizePolicy.SkipRow(rowY,previous.Height,listTop,listBottom,margin))
            {
                ImGui.Dummy(new(1,previous.Height-spacing));
                continue;
            }
            ImGui.PushID(p.Bag*100+p.Slot);
            // A sort can put another reward into this slot between press and release.
            ImGui.PushID(HashCode.Combine(p.Id,p.Receipt));
            if(other && p.OtherTradable)DrawOtherMarketSelection(p);
            bool select=supplySelection.Contains(p);
            ImGui.BeginDisabled(!CanSelectDelivery(p));
            if(ImGui.Checkbox(other?"Deliver":"GC",ref select)){
                if(select){otherStorage.Remove(StorageKey(p));supplySelection.Add(p);}
                else supplySelection.Remove(p);
            }
            ImGui.EndDisabled();
            if(p.CanStoreSelected)
            {
                ImGui.SameLine();
                bool store=otherStorage.Contains(StorageKey(p));
                if(ImGui.Checkbox(p.OtherStorage==GearStorageDestination.Armoire?"Armoire":"Dresser",ref store))
                {
                    if(store)MarkForStorage(p);
                    else otherStorage.Remove(StorageKey(p));
                }
            }
            SameLineIfFits(ButtonWidth("Protect"));
            if(ImGui.SmallButton("Protect")){VS.Protect.Add(p.Id);ventureDirty=true;previewRefresh=0;}
            if(!other && VentureRewardPolicy.CanCompare(p,cfg,ventureMarket,Player.HomeWorld.RowId,DateTimeOffset.UtcNow))
            {
                ImGui.SameLine();
                var reason=PostingBlock(cfg);
                ImGui.BeginDisabled(reason!="" || VS.Review.Contains(c.Id) || otherStorage.Contains(StorageKey(p)));
                bool above=ventureMarket.Above(Player.HomeWorld.RowId,p.Id,cfg.SaleLimit,DateTimeOffset.UtcNow);
                if(ImGui.SmallButton(above?"Post":"Check & post"))
                    RequestVentures(person,[c],atBell:VisibleFollowAddon("RetainerList"),action:SupplyAction.Post,postOnly:p);
                ImGui.EndDisabled();
                MarketHelp(reason!=""?reason:"Check the retainer first, then Where Is Cheap. No Expert Delivery from this button.\n"+GearSaleHelp);
            }
            SameLineIfFits(190);
            DrawItemRowIcon(p.Id);
            ImGui.PushTextWrapPos(0);
            string status=other?(p.OtherHq?"HQ":"NQ")+" · "+(p.OtherTradable?(OtherCanList(p)?"May post":"Price only"):"Untradable")+" · GC · ":"";
            string block=p.Block=="" && blockedCopyDeliveries.Contains(p.Id)?"GC needs every copy to qualify":p.Block;
            string? approved=ActiveGcPrice(c.Id,p,cfg);
            ImGui.TextColored(approved!=null?SupplyBlue:block==""?SupplyGreen:SupplyYellow,
                SearchItemName(p.Id)+" · "+p.RarityLabel+" · "+status+(approved??(block==""?"Check at GC":block))+
                (p.CollectionStored?" · Already stored":p.GearState.Repair && !p.GearState.Modified?" · Repair before storage":""));
            ImGui.PopTextWrapPos();
            var price=ventureMarket.Get(Player.HomeWorld.RowId,p.Id);
            MarketHelp((p.Bag>3?"Armoury Chest":$"Bag {p.Bag+1}")+$" · slot {p.Slot+1} · item {p.Id}"+
                (price==null?"":$" · checked {price.Checked.ToLocalTime():HH:mm}"));
            if(p.Market && price!=null && (!other || p.PriceCandidate)){
                if(!p.Verified || config.Seller.ExcludedItems.Contains(p.Id))price=price.NqOnly();
                string ask=price.EffectiveAsk is long gil?$"{gil:N0}":"—";
                string median=price.Sales>0 && price.Median>0?$"{price.Median:N0}":"—";
                ImGui.TextDisabled($"Home market · median {median} · {(price.CheaperHq?"HQ reference":"lowest NQ")} {ask} gil · {price.SaleMix} sales");
            }
            if(other)
            {
                if(p.OtherTradable)
                {
                    ImGui.BeginDisabled(OtherPricesBusy);
                    if(ImGui.SmallButton("Price"))CheckOtherPrices([p]);
                    ImGui.EndDisabled();
                    MarketHelp("Check matching listings on your home world first, then its data center.");
                    ImGui.SameLine();
                    if(ImGui.SmallButton("Where Is Cheap"))OpenMarketItem(p.Id);
                    ImGui.SameLine();
                }
                ImGui.TextDisabled(SupplyLocation(p.Bag,p.Slot));
                if(OtherPriceText(p) is {Length:>0} quote)
                    ImGui.TextColored(OtherAsk(p)!=null?SupplyBlue:SupplyYellow,quote);
            }
            if(p.Receipt is {} r)
            {
                string retainer=VentureReceiptPolicy.RewardRetainer(r,c.Name,ventureBook.History);
                string origin=(retainer==""?"":retainer+" · ")+(r.Quick?"Quick Exploration":"Venture");
                if(p.VerifiedLocations is {Length:>1} copies)
                {
                    int index=Array.IndexOf(copies,(p.Bag,p.Slot));
                    if(index>=0)origin=$"Verified copy {index+1}/{copies.Length} · "+origin;
                }
                ImGui.PushTextWrapPos(0);
                ImGui.TextDisabled(origin+" · "+DateTimeOffset.FromUnixTimeSeconds(r.At).ToLocalTime().ToString("dd MMM HH:mm:ss")+
                    " · "+SupplyLocation(p.Bag,p.Slot));
                ImGui.PopTextWrapPos();
            }
            ImGui.PopID();
            ImGui.PopID();
            supplyRowHeights[rowIndex]=(p,ImGui.GetCursorScreenPos().Y-rowY);
        }
        ImGui.EndDisabled();
    }
    private static string SupplyLocation(int bag,int slot)=>
        (bag>3?((FFXIVClientStructs.FFXIV.Client.Game.InventoryType)bag).ToString().Replace("Armory","Armoury · "):$"Bag {bag+1}")+$" · slot {slot+1}";
    private SupplyPiece[] supplyApproved=[];
    private Dictionary<uint,SupplyPiece>? ventureStorageSelection;
    private bool VentureStorageMatch(SupplyPiece p)
    {
        if(CurrentSharedCharacter() is not {} c || VS.Review.Contains(c.Id))return false;
        bool manual=ventureRun?.Request.Action==SupplyAction.StoreOther;
        return SingleStoragePieces(SupplyPreview(c.Id,onlyItem:p.Id,manualStorage:manual)).Any(x=>manual?
            VentureRewardPolicy.SelectedStorageMatch(x,[p]):x.Verified && x.StoreReward && p.SameDrop(x));
    }

    private void MarkForStorage(SupplyPiece p)
    {
        if(!p.CanStoreSelected)return;
        supplySelection.RemoveWhere(p.SameDrop);
        otherMarketSelection.Remove(OtherKey(p));
        otherStorage.Add(StorageKey(p));
    }

    private void DrawExpertStorage(SharedPerson person,SharedCharacter c,SupplyPiece[] view,bool other)
    {
        if(otherStorage.Count!=0)otherStorage.IntersectWith(view.Where(p=>p.CanStoreSelected).Select(StorageKey));
        void Select(string label,Func<SupplyPiece,bool> include,bool replace)
        {
            int count=view.Count(p=>p.CanStoreSelected && include(p));
            string button=$"{label} ({count})";
            SameLineIfFits(ButtonWidth(button));
            ImGui.BeginDisabled(count==0);
            if(ImGui.SmallButton(button+"###storage"+label))
            {
                if(replace)otherStorage.Clear();
                foreach(var piece in view)if(piece.CanStoreSelected && include(piece))MarkForStorage(piece);
            }
            ImGui.EndDisabled();
        }
        ImGui.BeginDisabled(VentureBusy);
        ImGui.TextUnformatted("Storage");
        Select("Select all",_=>true,true);
        MarketHelp("Select all visible pieces eligible for manual storage. Items already known to be stored are skipped. The destination is checked again on arrival.");
        Select("Select GC-blocked",p=>p.NonGcStorage,true);
        MarketHelp("Replace the storage selection with visible pieces blocked from Expert Delivery by rarity, HQ, spiritbond or dye. A price check alone does not qualify. Gear with materia or needing repair stays put.");
        SameLineIfFits(ButtonWidth("Clear storage"));
        if(ImGui.SmallButton("Clear storage"))otherStorage.Clear();
        ImGui.EndDisabled();
        var chosen=view.Where(p=>p.CanStoreSelected && otherStorage.Contains(StorageKey(p))).ToArray();
        string hold=!config.EnableRetriever?"Enable Organizer for storage.":
            Player.HomeWorld.RowId!=Player.CurrentWorld.RowId?"Return home for storage.":
            VS.Review.Contains(c.Id)?"Review pending actions before storage.":"";
        bool blocked=VentureBusy || chosen.Length==0 || hold!="" || gearRouting || armoireRunning || sellerRun.Running;
        ImGui.BeginDisabled(blocked);
        if(ImGui.SmallButton($"Store selected ({chosen.Length})###storeOther"))
        {
            otherStorageReview=new(Player.ContentId,Player.HomeWorld.RowId,chosen);
            ImGui.OpenPopup("Store selected gear");
        }
        ImGui.EndDisabled();
        MarketHelp("Review the checked Armoire and Dresser pieces. No GC delivery or sale.");
        ImGui.BeginDisabled(VentureBusy);
        Select("Select Armoire",p=>p.OtherStorage==GearStorageDestination.Armoire,false);
        Select("Select dresser",p=>p.OtherStorage==GearStorageDestination.Dresser,false);
        ImGui.EndDisabled();
        if(BeginVenturePopup("Store selected gear",30))
        {
            var review=otherStorageReview;
            if(review!=null)
            {
                int cabinet=review.Pieces.Count(p=>p.OtherStorage==GearStorageDestination.Armoire);
                ImGui.TextWrapped($"Armoire · {cabinet}     Glamour Dresser · {review.Pieces.Length-cabinet}");
                if(ImGui.BeginChild("##storageReviewGear",new Vector2(0,ImGui.GetTextLineHeightWithSpacing()*
                    Math.Clamp(review.Pieces.Length+1,2,7)),true))
                    foreach(var p in review.Pieces)
                        ImGui.TextWrapped($"{p.OtherStorage} · {SearchItemName(p.Id)} · {p.RarityLabel}"+
                            (p.GearState.Modified?" · "+p.GearState.Block():""));
                ImGui.EndChild();
            }
            ImGui.TextWrapped("Visit storage and add missing copies only? This may use teleport fees and glamour prisms. Dresser storage binds gear. No posting or GC delivery.");
            var home=Player.HomeWorld.RowId;
            bool unchanged=review!=null && review.Matches(Player.ContentId,home,chosen);
            if(!unchanged)ImGui.TextColored(SupplyOrange,"Gear or destinations changed. Cancel and review again.");
            else if(hold!="")ImGui.TextColored(SupplyOrange,hold);
            ImGui.BeginDisabled(blocked || !unchanged);
            if(ImGui.Button("Store gear") && !blocked && unchanged && review!=null)
            {
                // The displayed preview is cached. Only the confirmation click
                // needs another live inventory scan before queuing this batch.
                var query=otherGearSearch.Trim();
                int ceiling=SupplyFor(c.Id).SaleLimit;
                var live=SupplyPreview(c.Id,manualStorage:true).Where(p=>p.Verified!=other && p.MatchesRarity(supplyRarity) &&
                    p.CanStoreSelected && otherStorage.Contains(StorageKey(p)) && (!other || OtherVisible(p,query,home,ceiling))).ToArray();
                if(review.Matches(Player.ContentId,home,live))
                {
                    RequestVentures(person,[c],action:SupplyAction.StoreOther,batch:review.Pieces);
                    otherStorage.Clear();
                    ImGui.CloseCurrentPopup();
                }
                else {previewRefresh=0;ventureStatus="Storage selection changed. Review the current gear again.";}
                otherStorageReview=null;
            }
            ImGui.EndDisabled();
            SameLineIfFits(ButtonWidth("Cancel"));
            if(ImGui.Button("Cancel")){otherStorageReview=null;ImGui.CloseCurrentPopup();}
            EndVenturePopup();
        }
        else otherStorageReview=null;
        if(hold!="")ImGui.TextColored(SupplyOrange,hold);
    }

    private void DrawRewardActions(SharedCharacter c,SupplySettings cfg,SupplyPiece[] view)
    {
        var now=DateTimeOffset.UtcNow;
        var home=Player.HomeWorld.RowId;
        var checks=view.Where(p=>VentureRewardPolicy.CanCompare(p,cfg,ventureMarket,home,now)).ToArray();
        int count=checks.Count(p=>ventureMarket.Above(home,p.Id,cfg.SaleLimit,now));
        if(checks.Length>0 || cfg.ListRewards)
        {
            string state=cfg.ListRewards && cfg.Enabled?"auto when low on space or Ventures":"manual";
            var block=PostingBlock(cfg);
            ImGui.TextWrapped($"Seller · {count} above ceiling · {checks.Length-count} need a live check · "+(block==""?state:block));
            MarketHelp("Compare at a retainer first, then Where Is Cheap if needed. Check & post never turns in gear.\n"+GearSaleHelp+"\n"+GearCleanupHelp);
        }
        var keep=view.Where(p=>p.Verified && p.StoreReward && !otherStorage.Contains(StorageKey(p)) &&
            p.VerifiedLocations is not {Length:>1}).ToArray();
        if(keep.Length==0)return;
        ImGui.BeginDisabled(gearRouting || armoireRunning || VS.Review.Contains(c.Id) || sellerRun.Running);
        if(ImGui.SmallButton($"Store missing appearances ({keep.Length})"))
        {
            try
            {
                var ready=SingleStoragePieces(SupplyPreview(c.Id)).Where(x=>x.StoreReward && x.Verified && keep.Any(p=>p.SameDrop(x))).ToArray();
                StartVentureStorage(ready);
            }
            catch(Exception ex){ventureStatus="Reward storage · "+ex.Message;}
        }
        ImGui.EndDisabled();
        MarketHelp("Use near a glamour dresser. Storage waits until just one copy remains. Organizer checks live storage first, uses the Armoire where possible and spends prisms for missing dresser items. Existing storage filters apply.");
        ImGui.TextWrapped(gearRouting?gearStatus:"First copies protected · refresh this character’s dresser check every 24 hours. Reward receipts have no time limit.");
    }
}
