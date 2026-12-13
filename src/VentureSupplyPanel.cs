using Dalamud.Bindings.ImGui;
using System.Numerics;

namespace EquinoxCompanion;
public sealed partial class Plugin
{
    private static readonly Vector4 SupplyBlue=new(.4f,.78f,1,1), SupplyGreen=new(.38f,.91f,.57f,1),
        SupplyRed=new(1,.42f,.42f,1), SupplyOrange=new(1,.64f,.3f,1), SupplyYellow=new(1,.86f,.38f,1);
    private readonly Dictionary<string,(long Revision,long Until,SupplyForecast Value)> supplyDisplay=[];
    private readonly HashSet<string> prepMembers=[];
    private readonly HashSet<uint> supplySelection=[];
    private List<SupplyPiece> supplyView=[];
    private string supplyPageOwner="",supplyAccount="",supplyFilter="";
    private bool supplyRegulars=true,supplyOnlyMissing;
    private int supplyWindow=1;
    private long previewRefresh;
    private void ClearSupplyView()
    {
        supplyDisplay.Clear();prepMembers.Clear();supplySelection.Clear();supplyView.Clear();
        supplyPageOwner=supplyFilter=supplyAccount="";
        starterOwner="";starterQuote.Clear();supplyApproved=[];supplyPrices.Clear();supplyPriceRequest=null;previewRefresh=0;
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
        string mode=!f.Known?"":f.Tokens<=f.For(s.Reserve)?"Reserve":recovering?"Recovery":
            f.Below(s.Restock)?"Restock":"Healthy";
        ImGui.TextColored(!f.Known?SupplyBlue:mode=="Reserve"?SupplyRed:recovering?SupplyOrange:
            f.Below(s.Restock)?SupplyYellow:SupplyGreen,$"{data.Tokens} Ventures · {f.Time}"+(mode==""?"":" · "+mode));
        if(ImGui.IsItemHovered())ImGui.SetTooltip($"Last recorded balance · {f.Active} enabled assignments · {f.Rate:0.##} Ventures/h\n"+
            "Normal work · mixed plans weighted over 24 hours. Verified timers take precedence.\n"+
            $"Buy below {s.Restock}h ({f.For(s.Restock)}) up to {s.Target}h ({f.For(s.Target)}) · protected {f.For(s.Reserve)}\n"+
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
            Deliver=Toggle("Allow native Expert Delivery",s.Deliver),
            Assist=Toggle("Borrow unlocked retainers for Quick Exploration",s.Assist)};
        ImGui.TextWrapped("Automatic recovery needs all four options and Sergeant Second Class. The bell shortcut never leaves the bell. Settings apply on this client.");
        next=next with{
            Target=Input("Purchase target (hours)",s.Target,168),
            Restock=Input("Buy below (hours)",s.Restock,168),
            Recover=Input("Assist below (hours)",s.Recover,168),
            Resume=Input("Restore plans at (hours)",s.Resume,168),
            Reserve=Input("Emergency reserve (hours)",s.Reserve,168),
            Helpers=Input("Maximum helpers",s.Helpers,10),
            KeepSeals=Input("Keep Company Seals",s.KeepSeals,100000),
            Batch=Input("Maximum per purchase",s.Batch,999),
            Daily=Input("Maximum per day (UTC)",s.Daily,65000)};
        if(ImGui.TreeNode("Delivery permissions"))
        {
            ImGui.TextWrapped("Default · only new, uniquely identified venture equipment in its original bag slot. Marketable items are protected at zero.");
            next=next with{BagGear=Toggle("Include eligible non-venture gear in bags",s.BagGear),
                SaleLimit=Input("Marketable gear ceiling (gil)",s.SaleLimit,99999999)};
            MarketHelp("Both recent median and asking price must be within the limit. Missing, stale or insufficient price data always protects the item.");
            ImGui.TreePop();
        }
        if(next!=s)
        {
            if(next.Valid())
            {
                if(cid==null)VS.Defaults=next;else VS.Custom[cid]=next;
                ventureDirty=true;previewRefresh=0;
            }
            else ImGui.TextColored(SupplyRed,"Keep reserve < assist < resume ≤ target, assist ≤ restock ≤ target and nonzero limits.");
        }
        ImGui.EndDisabled();
    }
    private void DrawSustainability(SharedPerson person)
    {
        ImGui.TextWrapped("Saved assignments determine the hourly estimate. Recovery pauses plan progress and ends at the restore threshold.");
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
                if(owner!=null)
                {
                    int n=f.Buy(s,owner.Seals,SupplyToday(c.Id));
                    ImGui.TextWrapped($"{owner.Seals:N0} seals · {s.KeepSeals:N0} protected · next batch if needed {n} Ventures for {n*200:N0} seals");
                }
                var history=(VS.Ledger.GetValueOrDefault(c.Id)??[]).Where(x=>x.At>=start).ToList();
                var spent=history.Sum(x=>x.Spent);int seals=history.Sum(x=>x.Seals),bought=history.Sum(x=>x.Bought);
                int q=history.Sum(x=>x.Quick),returns=history.Sum(x=>x.FromQuick);
                ImGui.TextWrapped($"Companion · {spent} spent · {bought} bought · net {bought-spent:+0;-0;0} · {history.Sum(x=>x.Gear)} deliveries · {seals:N0} seals");
                ImGui.TextWrapped($"{q} Quick results · {returns:N0} seals from Quick gear · "+
                    (spent>0?$"{returns/(200d*spent):P0} of spending covered by Quick gear":"No recorded spending"));
                MarketHelp("Only confirmed Companion actions are counted. Other deliveries and manual activity do not inflate Quick returns.");
                if(f.Recovery(s,VS.Recovering.Contains(c.Id)))
                {
                    int gap=Math.Max(0,f.For(s.Resume)-data.Tokens);
                    ImGui.TextColored(SupplyOrange,$"Resume at {s.Resume}h · need {gap} more Ventures");
                    if(!s.Buy || !s.Deliver)ImGui.TextWrapped("Helpers need both purchasing and delivery permissions.");
                    else if(owner?.Rank<6)ImGui.TextWrapped("This character needs Sergeant Second Class for delivery.");
                    else if(f.Tokens<=f.For(s.Reserve))ImGui.TextWrapped("Collecting only · need seals or eligible gear to restart.");
                    if(owner!=null)
                    {
                        var shortfall=Math.Max(0,gap*200+s.KeepSeals-owner.Seals);
                        ImGui.TextWrapped($"Additional seals to restore saved plans · {shortfall:N0}");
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
    private static int RecommendStarter(SupplyOwner owner,VentureRetainer[] rows,List<int> assigned)
    {
        var combat=StarterJobs.Where(j=>VJobGroup(j)==4).MaxBy(j=>VentureSupplyPolicy.Cap(owner,j));
        int[] desired=rows.Length<=2?[combat,16,17,combat]:[combat,16,17,combat,16,17,18,combat,16,17];
        var counts=assigned.CountBy(VJobGroup).ToDictionary(x=>x.Key,x=>x.Value);
        foreach(int j in desired)
        {
            if(VentureSupplyPolicy.Cap(owner,j)<1)continue;
            int group=VJobGroup(j);
            if(counts.GetValueOrDefault(group)==0)return j;
            counts[group]--;
        }
        return StarterJobs.MaxBy(j=>VentureSupplyPolicy.Cap(owner,j));
    }
    private void DrawPreparation(SharedPerson person,bool own)
    {
        var current=CurrentSharedCharacter()?.Id;
        var all=OrderedSharedCharacters(person).OrderByDescending(x=>x.Id==current).ToArray();
        var accounts=all.Select(x=>x.Account).Distinct().ToArray();
        ImGui.SetNextItemWidth(136);
        if(ImGui.BeginCombo("##account",supplyAccount==""?"All accounts":supplyAccount))
        {
            foreach(var a in accounts.Prepend(""))if(ImGui.Selectable(a==""?"All accounts":a,supplyAccount==a))supplyAccount=a;
            ImGui.EndCombo();
        }
        SameLineIfFits(150);ImGui.SetNextItemWidth(150);ImGui.InputTextWithHint("##character","Character / World",ref supplyFilter,80);
        ImGui.Checkbox("Regulars only",ref supplyRegulars);SameLineIfFits(190);ImGui.Checkbox("Needs preparation",ref supplyOnlyMissing);
        var group=all.Where(c=>(supplyAccount==""||c.Account==supplyAccount) &&
            (!supplyRegulars || SharedCharacterGrouping.Group(c)=="Regulars") &&
            (c.Name+" "+c.World).Contains(supplyFilter,StringComparison.OrdinalIgnoreCase) &&
            (!supplyOnlyMissing || VSnapshot(c.Id) is not {} d || d.Rows.Length==0 || d.Rows.Any(r=>r.Job==0||r.Gear<0))).ToArray();
        ImGui.BeginDisabled(!own||VentureBusy);
        if(ImGui.SmallButton("Select visible"))foreach(var c in group)prepMembers.Add(c.Id);
        ImGui.SameLine();if(ImGui.SmallButton("Clear"))prepMembers.Clear();
        var selected=group.Where(c=>prepMembers.Contains(c.Id)).ToArray();
        ImGui.BeginDisabled(selected.Length==0);
        SameLineIfFits(145);
        if(ImGui.SmallButton($"Scan selected ({selected.Length})"))RequestVentures(person,selected,action:SupplyAction.Scan);
        SameLineIfFits(152);if(ImGui.SmallButton("Prepare selected"))ImGui.OpenPopup("Apply starter classes");
        if(ImGui.BeginPopup("Apply starter classes"))
        {
            ImGui.TextWrapped("Apply chosen starter classes and equip starter main hands? Existing classes stay intact. Characters with automatic vendor gear enabled can also buy missing pieces and equip approved upgrades.");
            foreach(var c in selected.Where(c=>GearRules(c.Id).Auto))
                ImGui.TextWrapped(c.Name+" · NPC gear"+(GearRules(c.Id).Withdraw?" · retainer gil allowed":" · inventory gil only"));
            if(ImGui.Button("Prepare")){RequestVentures(person,selected,action:SupplyAction.Prepare);ImGui.CloseCurrentPopup();}
            ImGui.SameLine();if(ImGui.Button("Cancel"))ImGui.CloseCurrentPopup();
            ImGui.EndPopup();
        }
        ImGui.EndDisabled();ImGui.EndDisabled();
        ImGui.TextWrapped("1. Scan every retainer on selected characters.  2. Review gear and choose classes.  3. Prepare selected. Auto Ventures maintains enabled retainers when automatic gear is on.");
        var directory=VentureProfiles();
        foreach(var c in group)
        {
            ImGui.PushID(c.Id);
            var data=VSnapshot(c.Id);
            var owner=VS.Owners.GetValueOrDefault(c.Id);
            bool member=prepMembers.Contains(c.Id);
            ImGui.BeginDisabled(!own||VentureBusy);
            if(ImGui.Checkbox("Select character",ref member)){if(member)prepMembers.Add(c.Id);else prepMembers.Remove(c.Id);}
            ImGui.EndDisabled();
            MarketHelp("Only selects this character for the Scan selected and Prepare selected buttons.");
            SameLineIfFits(300);
            var rows=data?.Rows??[];
            var profiles=directory.For(c.Id);
            VentureOrder ReadOrder(VentureRetainer row)=>VOrder(VK(c.Id,row));
            var selection=VentureSelection.Count(profiles,ReadOrder);
            string label=rows.Length==0?"Scan needed":$"{rows.Count(x=>x.Job>0)}/{rows.Length} assigned";
            if(ImGui.TreeNode($"{c.Name} · {c.World} · {label} · {selection.Enabled} enabled###character"))
            {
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
                if(selection.Eligible==0)ImGui.TextWrapped("Scan at a bell and prepare a class before enabling retainers.");
                if(ImGui.SmallButton("Scan character"))RequestVentures(person,[c],action:SupplyAction.Scan);
                MarketHelp("Checks all available retainers and shows a combined report. Scanning never spends gil, changes classes or equips items.");
                if(owner!=null)
                {
                    SameLineIfFits(180);
                    if(ImGui.SmallButton("Recommend classes"))
                    {
                        var assigned=rows.Select(r=>r.Job>0?r.Job:VS.Prepare.GetValueOrDefault(VK(c.Id,r))).Where(j=>j>0).ToList();
                        foreach(var r in rows.Where(x=>x.Job==0 && !VS.Prepare.ContainsKey(VK(c.Id,x))))
                        {
                            int job=RecommendStarter(owner,rows,assigned);
                            if(VentureSupplyPolicy.Cap(owner,job)<1)continue;
                            VS.Prepare[VK(c.Id,r)]=job;assigned.Add(job);ventureDirty=true;
                        }
                    }
                    MarketHelp("Fills blank suggestions only. Check the proposed classes before starting. A short roster may still have unrecorded retainers.");
                    ImGui.TextColored(owner.Rank>=6?SupplyGreen:SupplyOrange,$"GC rank {owner.Rank} · {(owner.Rank>=6?"Expert Delivery unlocked":"Need Sergeant Second Class")} · {owner.Seals:N0} seals");
                }
                else ImGui.TextDisabled("Log in to record character levels and Company Seals on this client.");
                DrawGearRules(c);
                foreach(var profile in profiles)DrawPreparationRow(c,profile,owner);
                if(c.Id==current && owner!=null)DrawStarterList(person,c);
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
        ImGui.TextColored(r.Job==0?SupplyOrange:cap>0 && r.Level>=cap?SupplyGreen:SupplyBlue,
            r.Name+(r.Job==0?" · No class":$" · {VentureJob(r.Job)} {r.Level}/"+(cap>0?cap.ToString():"?")));
        MarketHelp("Retainer / character level · recorded at a bell. Green means at the character’s current cap.");
        if(owner!=null && (r.Job==0 || r.Gear<0 && StarterJobs.Contains(r.Job)))
        {
            int chosen=VS.Prepare.GetValueOrDefault(id);
            SameLineIfFits(165);ImGui.SetNextItemWidth(155);
            if(ImGui.BeginCombo("##starter",chosen==0?"Skip":VentureJob(chosen)+" · starter"))
            {
                if(ImGui.Selectable("Skip",chosen==0)){VS.Prepare.Remove(id);ventureDirty=true;}
                foreach(int job in StarterJobs)
                {
                    int maximum=VentureSupplyPolicy.Cap(owner,job);
                    if(maximum<=0 || r.Job>0 && r.Job!=job)continue;
                    if(ImGui.Selectable($"{VentureJob(job)} · max {maximum}",job==chosen)){VS.Prepare[id]=job;ventureDirty=true;}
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
    private void DrawGearRules(SharedCharacter c)
    {
        string cid=c.Id;
        var s=GearRules(cid);
        bool auto=s.Auto,withdraw=s.Withdraw,yieldBonus=s.Yield;
        int limit=s.Daily,keep=s.Keep;
        ImGui.Separator();
        ImGui.Checkbox("Auto buy and equip basic NPC gear",ref auto);
        MarketHelp("This character on this client only. Prepare can buy chosen starter gear. Auto Ventures checks enabled assignments, uses plain matching gear first, then shops at ordinary gil vendors. Market Board and other currencies stay manual.");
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
        if(VS.Review.Contains(cid))
        {
            ImGui.TextColored(SupplyOrange,"Check the previous transaction before continuing.");
            if(CurrentSharedCharacter()?.Id==cid && ImGui.SmallButton("I verified my items and balances"))SupplyPending(cid,false);
        }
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
        foreach(var n in starterList)
            ImGui.TextColored(n.Missing>0?SupplyOrange:SupplyGreen,
                $"{SearchItemName(n.Item)} · need {n.Total} · have {n.Owned} · missing {n.Missing} · {n.Price*n.Missing} gil");
        int cost=starterList.Sum(n=>n.Price*n.Missing);
        if(cost==0)return;
        if(GearRules(c.Id).Auto){ImGui.TextWrapped("Prepare selected handles missing starter gear in the same vendor round.");return;}
        ImGui.TextWrapped("Old Gridania · Admiranda (tools) / Geraint (arms) · excludes teleport fees.");
        if(ImGui.SmallButton($"Buy missing starter gear · {cost} gil"))
        {
            starterQuote=starterList.Where(n=>n.Missing>0).ToDictionary(n=>n.Item,n=>n.Missing);
            RequestVentures(person,[c],action:SupplyAction.Shop);
        }
    }
    private void DrawExpertDelivery(SharedPerson person,SharedCharacter c)
    {
        if(supplyPageOwner!=c.Id){previewRefresh=0;supplySelection.Clear();supplyPageOwner=c.Id;}
        var cfg=SupplyFor(c.Id);
        var funds=SupplyFunds();
        ImGui.TextWrapped($"{c.Name} · {funds.Balance:N0}/{funds.Max:N0} seals · keep {cfg.KeepSeals:N0} · bought today {SupplyToday(c.Id)}/{cfg.Daily}");
        if(funds.Rank<6)ImGui.TextColored(SupplyOrange,"Expert Delivery needs Sergeant Second Class.");
        ImGui.TextWrapped("Preview only until the personnel officer verifies eligibility. Protect gear by item ID across this pairing. Armoury and equipped gear never enter the delivery list.");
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
        if(VS.Review.Contains(c.Id))
        {
            ImGui.TextColored(SupplyOrange,"Unverified transaction · check the game and balances before continuing");
            if(ImGui.SmallButton("I checked the last transaction"))SupplyPending(c.Id,false);
        }
        if(Environment.TickCount64>=previewRefresh)
        {
            supplyView=SupplyPreview(c.Id);previewRefresh=Environment.TickCount64+1500;
            supplySelection.RemoveWhere(id=>!supplyView.Any(p=>p.Id==id && p.Block==""));
        }
        ImGui.BeginDisabled(!cfg.Enabled || !cfg.Buy || funds.Company==0);
        if(ImGui.SmallButton("Restock to target"))RequestVentures(person,[c],action:SupplyAction.Restock);
        ImGui.EndDisabled();
        MarketHelp("Requires Adaptive and purchase permissions. Uses the configured daily limit and seal reserve.");
        int count=supplyView.Count(x=>x.Block=="");
        ImGui.BeginDisabled(!cfg.Deliver || funds.Rank<6 || count==0);
        SameLineIfFits(170);if(ImGui.SmallButton($"Deliver eligible ({count})"))ImGui.OpenPopup("Confirm hand-in");
        if(ImGui.BeginPopup("Confirm hand-in"))
        {
            ImGui.TextWrapped($"Submit up to {count} eligible items from this preview? The game cannot undo Expert Delivery.");
            if(ImGui.Button("Deliver"))
            {
                supplyApproved=supplyView.Where(x=>x.Block=="").ToArray();
                RequestVentures(person,[c],action:SupplyAction.Delivery);ImGui.CloseCurrentPopup();
            }
            ImGui.SameLine();if(ImGui.Button("Cancel"))ImGui.CloseCurrentPopup();ImGui.EndPopup();
        }
        SameLineIfFits(150);ImGui.BeginDisabled(supplySelection.Count==0);
        if(ImGui.SmallButton("Deliver selected"))
        {
            supplyApproved=supplyView.Where(x=>x.Block=="" && supplySelection.Contains(x.Id)).ToArray();
            RequestVentures(person,[c],action:SupplyAction.Delivery);
        }
        ImGui.EndDisabled();ImGui.EndDisabled();
        if(supplyPriceRequest is {IsCompleted:true} query)
        {
            if(query.IsCompletedSuccessfully)
            {
                foreach(var price in query.Result.Prices)supplyPrices[(supplyPriceWorld,price.Item)]=price;
                supplyPriceNext=DateTimeOffset.UtcNow+query.Result.Delay;
            }
            else supplyPriceNext=DateTimeOffset.UtcNow.AddMinutes(1);
            supplyPriceRequest=null;previewRefresh=0;
        }
        var market=supplyView.Where(x=>x.Market).Select(x=>x.Id).Distinct().Take(40).ToArray();
        if(market.Length>0)
        {
            ImGui.BeginDisabled(supplyPriceRequest!=null || DateTimeOffset.UtcNow<supplyPriceNext);
            if(ImGui.SmallButton("Check home market"))
            {
                supplyPriceWorld=Player.HomeWorld.RowId;
                supplyPriceRequest=marketSearch.ReadLootPrices([supplyPriceWorld.ToString()],market,CancellationToken.None);
            }
            ImGui.EndDisabled();
            MarketHelp("Checks up to 40 items. Without an explicit marketable gear ceiling all marketable pieces stay protected.");
        }
        if(ImGui.TreeNode($"Exclusions ({VS.Protect.Count})###protected"))
        {
            foreach(uint id in VS.Protect.ToArray())
                if(ImGui.SmallButton("Remove · "+SearchItemName(id)+"##"+id)){VS.Protect.Remove(id);ventureDirty=true;previewRefresh=0;}
            ImGui.TreePop();
        }
        foreach(var p in supplyView)
        {
            ImGui.PushID(p.Bag*35+p.Slot);
            bool select=supplySelection.Contains(p.Id);
            ImGui.BeginDisabled(p.Block!="");
            if(ImGui.Checkbox("##include",ref select)){if(select)supplySelection.Add(p.Id);else supplySelection.Remove(p.Id);}
            ImGui.EndDisabled();ImGui.SameLine();
            if(ImGui.SmallButton("Protect")){VS.Protect.Add(p.Id);ventureDirty=true;previewRefresh=0;}
            ImGui.SameLine();ImGui.TextColored(p.Block==""?SupplyGreen:SupplyYellow,SearchItemName(p.Id)+" · "+(p.Block==""?"Check at GC":p.Block));
            var price=supplyPrices.GetValueOrDefault((Player.HomeWorld.RowId,p.Id));
            MarketHelp($"Bag {p.Bag+1} · slot {p.Slot+1}\n"+(price==null?"No price checked":$"Median {price.Median:N0} gil · asking {price.Asking:N0} gil"));
            ImGui.PopID();
        }
        ImGui.EndDisabled();
    }
    private SupplyPiece[] supplyApproved=[];
}
