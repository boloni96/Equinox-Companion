using Dalamud.Bindings.ImGui;
using Credit=EquinoxCompanion.VentureCreditPolicy;

namespace EquinoxCompanion;

public sealed partial class Plugin
{
    private static string DeliveryCreditCompany(ulong owner)
    {
        if(!Player.IsLoaded || owner==0 || Player.ContentId!=owner || Player.HomeWorld.RowId==0 ||
            Player.CurrentWorld.RowId!=Player.HomeWorld.RowId)return "";
        ulong company=FrameCompany();
        return company==0?"":company.ToString();
    }

    private int DeliveryItemCredits(uint item)
    {
        // Expert Delivery currently admits plain NQ items only. An HQ hint
        // on the officer's row is not evidence that the actual copy was HQ.
        try{return Credit.Credits(DataManager.GetExcelSheet<Lumina.Excel.Sheets.Item>().GetRowOrDefault(item)?.LevelItem.RowId??0);}
        catch{return 0;}
    }

    private int RecordDeliveryCredits(ulong owner,string cid,SupplyPiece sent,long at)
    {
        // Estimation never controls confirmation, retries or item eligibility.
        try
        {
            string fc=DeliveryCreditCompany(owner);
            if(fc.Length==0)return 0;
            int credits=DeliveryItemCredits(sent.Id);
            VS.Credits.Record(fc,cid,at,sent,credits,VS.QuickReturns.GetValueOrDefault(cid));
            creditRefresh=0;
            return credits;
        }
        catch(Exception ex){Log.Warning("Could not estimate delivery credits · "+ex.Message);return 0;}
    }

    private VentureCreditBook? creditBook;
    private string creditCompany="",creditCharacter="";
    private int creditQuick,creditEligible;
    private long creditRefresh,creditPotential;
    private VentureCreditSample creditSample;
    private (int Gear,long Credits,int Unknown) creditToday,creditWeek,creditMonth;

    private void ReadDeliveryCredits(SharedCharacter c,string fc,long now)
    {
        var book=VS.Credits;
        if(creditBook!=book || creditCompany!=fc || creditCharacter!=c.Id)
        {
            creditCompany=fc;
            creditCharacter=c.Id;
            creditBook=book;
            creditRefresh=0;
        }
        if(now<creditRefresh)return;
        creditToday=book.Totals(fc,c.Id,now,1);
        creditWeek=book.Totals(fc,c.Id,now,7);
        creditMonth=book.Totals(fc,c.Id,now,30);
        creditRefresh=now+3;
    }

    private void ReadCreditScenario(SharedCharacter c,string fc,long now)
    {
        creditSample=Credit.Sample(VS.QuickReturns.GetValueOrDefault(c.Id)??[],fc,now,DeliveryItemCredits);
        creditEligible=0;
        creditPotential=0;
        foreach(var piece in supplyView.Where(CanSelectDelivery))
        {
            var amount=DeliveryItemCredits(piece.Id);
            if(amount<=0)continue;
            creditEligible++;
            creditPotential+=amount;
        }
        creditQuick=VSnapshot(c.Id)?.Rows.Count(row=>row.Task==VenturePolicy.Quick)??0;
    }

    private long creditScenarioRefresh;
    private void DrawDeliveryCredits(SharedCharacter c)
    {
        string fc=DeliveryCreditCompany(Player.ContentId);
        if(fc.Length==0 || c.ContentId!=Player.ContentId.ToString())
        {
            ImGui.TextDisabled("FC credits · available in your FC on your home world");
            return;
        }
        long now=SupplyNow;
        bool refresh=creditBook!=VS.Credits || creditCharacter!=c.Id || creditCompany!=fc || creditRefresh==0;
        ReadDeliveryCredits(c,fc,now);
        if(refresh)creditScenarioRefresh=0;
        if(!ImGui.CollapsingHeader($"FC credits · ~{creditToday.Credits:N0} today · ~{creditWeek.Credits:N0} in 7 days###expertCredits"))return;
        if(now>=creditScenarioRefresh)
        {
            ReadCreditScenario(c,fc,now);
            creditScenarioRefresh=now+3;
        }

        ImGui.PushID(fc);
        try
        {
            ImGui.TextWrapped($"{c.Name} · {creditToday.Gear} delivered today · {creditWeek.Gear} in 7 days · {creditMonth.Gear} in 30 days (~{creditMonth.Credits:N0} credits)");
            MarketHelp("Estimated by item level for confirmed Companion hand-ins on this client in the current FC. Windows include today (UTC). GC seals do not convert into FC credits.");
            if(creditMonth.Unknown>0)ImGui.TextColored(SupplyOrange,$"{creditMonth.Unknown} deliveries without item levels excluded from credits.");
            if(creditEligible>0)ImGui.TextWrapped($"Eligible gear in bags and Armoury · {creditEligible} pieces · ~{creditPotential:N0} more if accepted");
            var book=VS.Credits;
            var saved=book.Budgets.GetValueOrDefault(fc)??new VentureCreditBudget();
            var b=saved;
            long funds=b.Balance<0?-1:b.Balance+b.Since;
            if(funds<0)ImGui.TextWrapped("Balance unknown · Open Free Company or the FC credit shop to read it automatically.");
            else
            {
                var source=b.Source switch {FcBalanceSource.Company=>"Free Company",FcBalanceSource.Shop=>"FC credit shop",_=>"Previous manual entry"};
                var stamp=b.SavedAt>0?DateTimeOffset.FromUnixTimeSeconds(b.SavedAt).ToLocalTime().ToString("dd MMM HH:mm"):"";
                ImGui.TextWrapped($"FC balance · {b.Balance:N0} credits · {source} · {stamp}");
                if(b.Since>0)ImGui.TextWrapped($"~{funds:N0} available with ~{b.Since:N0} from later hand-ins");
                ImGui.TextWrapped($"{Credit.Tanks(funds,b.Price):N0} tanks before spending");
            }
            DrawFcBalanceRefresh();
            MarketHelp("The forecast uses the last balance read for this FC plus estimated credits from later confirmed deliveries on this client. Open Free Company again to include purchases and other members' activity.");

            int scope=Math.Clamp(b.Scope,0,2);
            VentureCombo("Tank demand",ref scope,["This FC","All tracked FCs","Custom tanks / day"],180);
            b=b with{Scope=scope};
            double demand;
            bool partial=false;
            if(scope==2)
            {
                b=b with{DailyTanks=CreditField("Tanks per day",b.DailyTanks,0,1_000_000)};
                demand=b.DailyTanks;
            }
            else
            {
                var need=VentureTankDemand(fc,scope==1);
                demand=need.Daily;
                partial=need.Unknown>0;
                if(need.Ships>0)
                    ImGui.TextWrapped($"{need.Ships}/{need.Ships+need.Unknown} submarines · {need.Ships-need.Estimated} recorded routes · {need.Estimated} estimated");
                else if(VentureTankDemandPending)ImGui.TextDisabled("Calculating voyages from builds and saved orders…");
                else ImGui.TextWrapped("No usable routes yet. Check the fleet or choose Custom tanks / day.");
                if(partial)ImGui.TextColored(SupplyOrange,$"Partial estimate · {need.Unknown} submarines lack usable route or part data.");
                MarketHelp("Uses fitted parts, rank, saved orders and unlocked sectors. If the plan cannot run, a feasible recorded trip can stand in. Assumes immediate redispatch and excludes stocked tanks. All tracked FCs charges all fuel to this FC.");
            }
            if(ImGui.TreeNode("Forecast settings"))
            {
                int total=CreditField("Retainers across characters",b.Total,1,20);
                int garden=CreditField("Reserved for soil, seeds or other tasks",b.Garden,0,total);
                int price=CreditField("FC credits per tank",b.Price,1,100000);
                int source=b.DailyOverride?1:b.Manual?2:0;
                VentureCombo("Income",ref source,["Quick history","Daily credits","Gear estimate"],180);
                b=b with{Total=total,Garden=garden,Price=price,DailyOverride=source==1,Manual=source==2};
                if(b.DailyOverride)
                {
                    b=b with{
                        DailyIncome=CreditField("FC credits earned per day",b.DailyIncome,0,100_000_000),
                        IncomeTeam=CreditField("Quick retainers who earned them",b.IncomeTeam,1,20)};
                    MarketHelp("Use a typical day's Expert Delivery income before buying tanks. The forecast scales this rate to the Quick retainers in your scenario. This does not change your balance.");
                }
                else b=b with{Runs=CreditField("Quick returns per retainer/day (0 = observed)",b.Runs,0,24)};
                if(b.Manual)b=b with{
                    Percent=CreditField("Gear delivered per 100 Quick returns",b.Percent,0,100),
                    ItemLevel=CreditField("Average item level (NQ)",b.ItemLevel,0,2000)};
                ImGui.TextWrapped("Forecast only · assignments stay unchanged");
                SameLineIfFits(32);
                WorkshopInfoHint("The forecast assumes additional retainers belong to the same FC and achieve the same results.");
                ImGui.TreePop();
            }
            if(b!=saved){book.Budgets[fc]=b;ventureDirty=true;}
            DrawCreditProjection(b,funds,demand,partial);
        }
        finally{ImGui.PopID();}
    }

    private static int CreditField(string label,int value,int min,int max)
    {
        ImGui.SetNextItemWidth(124);
        ImGui.InputInt(label,ref value);
        return Math.Clamp(value,min,max);
    }

    private void DrawCreditProjection(VentureCreditBudget b,long funds,double demand,bool partial)
    {
        var s=creditSample;
        int quick=b.Total-b.Garden;
        double runs=b.Runs>0?b.Runs:s.Runs;
        bool demandKnown=demand>0 || b.Scope==2;
        if(demandKnown)
            ImGui.TextWrapped($"~{demand:N1} tanks/day · {Credit.Demand(demand,7):N0} tanks/week · ~{demand*b.Price:N0} FC credits/day");
        if(b.DailyOverride)
            ImGui.TextWrapped($"Daily estimate · {b.DailyIncome:N0} credits from {b.IncomeTeam} Quick retainers");
        else if(b.Manual)ImGui.TextDisabled("Using your gear estimate");
        else if(s.Offers)
            ImGui.TextColored(SupplyYellow,$"What if all {s.Delivered} earlier GC offers were delivered? · {s.Returns} Quick returns");
        else if(s.Returns>0)
            ImGui.TextWrapped($"{s.Delivered}/{s.Returns} Quick returns delivered · ~{s.PerReturn:N1} credits per return · last 7 days"+(s.Early?" · early sample":""));
        string activity=b.DailyOverride?"":$" · {runs:N1} returns each/day";
        ImGui.TextWrapped($"Model · {quick} Quick · {b.Garden} reserved{activity} · {creditQuick} last recorded on Quick");
        if(quick>0 && !b.DailyOverride && (runs<=0 || !b.Manual && s.Returns==0 || b.Manual && b.ItemLevel<=0))
        {
            if(demandKnown && demand>0)
                ImGui.TextWrapped($"To cover fuel · ~{demand*b.Price/quick:N0} credits per Quick retainer/day");
            ImGui.TextWrapped("Waiting for Quick returns. To forecast now, choose Daily credits under Forecast settings.");
            return;
        }
        double perRetainer=Credit.PerQuick(b,s);
        double daily=quick*perRetainer;
        ImGui.TextWrapped($"~{daily:N0} FC credits/day · {Credit.Tanks((long)daily,b.Price):N0} tanks/day at {b.Price:N0} credits each");
        if(demandKnown && demand>0)
        {
            var required=Credit.RequiredQuick(demand,b.Price,perRetainer);
            if(required is {} n)
            {
                string result=partial?"Known routes only":quick<n?$"Short by {n-quick:N0} Quick retainers":$"{Math.Max(0,b.Total-n):N0} of {b.Total} could do other jobs";
                ImGui.TextColored(partial || !b.DailyOverride && !b.Manual && (s.Offers || s.Early)?SupplyYellow:quick<n?SupplyOrange:SupplyGreen,
                    $"Break-even · {(partial?"at least ":"")}{n:N0} Quick · {result}");
            }
            else ImGui.TextWrapped("No Quick gear income in this estimate.");
            if(!partial)
            {
                string reserve=Credit.ReserveDays(funds,daily,demand,b.Price) is {} daysLeft
                    ?$" · ~{daysLeft:N1} days before credits run out":"";
                ImGui.TextWrapped($"After fuel · {daily-demand*b.Price:+#,0;-#,0;0} FC credits/day{reserve}");
            }
            else ImGui.TextWrapped("Net and balance omitted until all routes are covered.");
        }
        if(ImGui.BeginTable("CreditProjection",5,ImGuiTableFlags.SizingStretchSame|ImGuiTableFlags.RowBg))
        {
            foreach(var title in new[]{"Days","Earned","Tanks used","Net credits","Balance"})ImGui.TableSetupColumn(title);
            ImGui.TableHeadersRow();
            foreach(int days in new[]{1,7,30})
            {
                var (earned,tanks,net,balance)=Credit.Project(days,daily,demand,b.Price,funds);
                ImGui.TableNextRow();
                ImGui.TableNextColumn();ImGui.TextUnformatted(days.ToString());
                ImGui.TableNextColumn();ImGui.TextUnformatted(earned.ToString("N0"));
                ImGui.TableNextColumn();ImGui.TextUnformatted(demandKnown?tanks.ToString("N0"):"—");
                ImGui.TableNextColumn();ImGui.TextUnformatted(demandKnown && !partial?net.ToString("+#,0;-#,0;0"):"—");
                ImGui.TableNextColumn();ImGui.TextUnformatted(demandKnown && !partial && balance is {} value?value.ToString("N0"):"—");
            }
            ImGui.EndTable();
        }
        ImGui.TextDisabled("Quick gear only · negative balance shows the funding gap");
    }
}
