using X=EquinoxCompanion.SubmarineExchange;

namespace EquinoxCompanion;

public sealed partial class Plugin
{
    private sealed class SpareTransfer(bool returning,VoyageLoan[] parts,int mask,string stamp)
    {
        public readonly bool Returning=returning;
        public readonly List<VoyageLoan> Remaining=parts.ToList();
        public readonly int Mask=mask;
        public readonly string Stamp=stamp;
    }

    private List<VoyageLoan> Loans(string fc)=>config.VoyageSpareLoans.GetValueOrDefault(fc)??[];
    private static bool LoanSource(ChestStack s,uint item)=>s.Container is >=20000 and <=20004 &&
        s.Item==item && item!=0 && s.Quantity==1 && !s.Hq;
    private static int[] SpareOffers(IEnumerable<ChestStack> stock)
    {
        var result=new int[41];
        for(ushort id=1;id<=20;id++){
            uint item=WeeklyItem(id);
            foreach(var s in stock.Where(s=>LoanSource(s,item)))
                result[id]=Math.Max(result[id],s.CanDeposit?1:2);
        }
        return result;
    }

    private string SpareNames(IEnumerable<ushort> parts)=>string.Join(", ",parts.Select(i=>SearchItemName(WeeklyItem(i))));
    private string SpareRequest(ushort[] parts)=>"2+2 · No compatible spare in bags or accessible tabs. Craft 1 each in FC workshop · "+SpareNames(parts);
    private void SpareNeeds(FleetRun run,int mask,ushort[] parts)
    {
        run.MissingSparePairs[mask]=parts;
        var ids=run.MissingSparePairs.Values.SelectMany(p=>p).Distinct().Order().ToArray();
        if(ids.Length==0){
            if(config.MissingVoyageSpares.Remove(run.Fc))SaveConfiguration();
        }else if(!ids.SequenceEqual(config.MissingVoyageSpares.GetValueOrDefault(run.Fc)??[])){
            config.MissingVoyageSpares[run.Fc]=ids;
            LogVoyage("",SpareRequest(ids));SaveConfiguration();
        }
    }

    private void StartSpareTrip(FleetRun run,DateTimeOffset now,SpareTransfer trip)
    {
        run.SpareTrip=trip;
        run.RestockGoals=[];
        run.RestockStarted=run.RestockOpened=false;
        run.Step=FleetStep.Restock;run.Deadline=now.AddMinutes(5);
        fleetMessage="2+2 · "+(trip.Returning?"Returning to":"Borrowing from")+" FC chest · "+
            SpareNames(trip.Remaining.Select(p=>p.Part));
        LogVoyage("",fleetMessage);
    }

    // A borrowed item is reserved only for this frozen exchange. Do not send it
    // through the general upgrade optimizer after bringing it to the panel.
    private bool BorrowForExchange(FleetRun run,DateTimeOffset now,string stamp,int mask)
    {
        var plan=run.ProposedExchange!;
        var temporary=X.Temporary(plan.Moves);
        if(temporary.Length==0)return false;
        var needed=temporary.Where(id=>plan.Stock[id]==0).ToArray();
        var bags=FrameBags();
        int room=bags.Count(s=>s.Item==0);
        var sources=new List<VoyageLoan>();
        foreach(var id in needed){
            if(id>20 || !config.RestockSubmarinesFromChest || Loans(run.Fc).Count>0 || WeeklyHeld(id)!=0)break;
            var item=WeeklyItem(id);
            var src=run.Jobs.Available?.Where(s=>LoanSource(s,item)).OrderBy(s=>s.CanDeposit).FirstOrDefault();
            if(src==null)break;
            sources.Add(new(run.Owner,Player.HomeWorld.RowId,id,item,src.Container,src.Slot,!src.CanDeposit,"planned"));
        }
        if(sources.Count!=needed.Length || room<sources.Count){
            run.ProposedExchange=null;run.SpareFailed|=mask;
            weeklyPartNotes[run.Fc]="2+2 · Check spare stock and free bag slots before the next rotation.";
            LogVoyage("",weeklyPartNotes[run.Fc]);return true;
        }
        // Reserve room for mandatory loans first. An optional loan may
        // coexist only with a verified, unchanged set of tradable copies.
        if(config.RestockSubmarinesFromChest && Loans(run.Fc).Count==0 && run.Jobs.Available is {} available)
            foreach(var id in temporary.Where(id=>id<=40 && plan.Stock[id]>0)){
                if(sources.Count>=room)break;
                uint item=WeeklyItem(id);
                var held=bags.Where(s=>s.Item==item).ToArray();
                if(held.Length!=plan.Stock[id] || held.Any(s=>!s.CanDeposit || !SubmarinePartCopies.Single(s)))continue;
                if(available.FirstOrDefault(s=>LoanSource(s,item) && !s.CanDeposit) is {} src)
                    sources.Add(new(run.Owner,Player.HomeWorld.RowId,id,item,src.Container,src.Slot,true,"planned")
                        {TradableBefore=held.Length});
            }
        if(sources.Count==0)return false;
        foreach(var source in sources)plan.Stock[source.Part]++;
        StartSpareTrip(run,now,new(false,sources.ToArray(),mask,stamp));
        return true;
    }

    // Called at the roster before any upgrade, registration or dispatch.
    // A persisted exchange always resumes first, even after a plugin restart.
    private bool SettleSpareLoans(FleetRun run,DateTimeOffset now,Action<FleetStep,string> step)
    {
        var loans=Loans(run.Fc);
        if(loans.Count==0)return false;
        if(!FleetBagsLoaded() || StorageOperationsPending())return true;
        if(loans.Any(l=>l.Operator!=run.Owner || l.World!=Player.HomeWorld.RowId || l.State!="held" ||
            l.Part is 0 or >40 || l.Part>20 && (l.TradableBefore<=0 || !l.Bound) ||
            l.Item!=WeeklyItem(l.Part) || WeeklyHeld(l.Part)!=1+l.TradableBefore)){
            EndFleet("2+2 · Verify temporary parts and the original operator in FC strategies.");return true;
        }
        if(run.BorrowedForProposal && run.ProposedExchange is {} plan &&
            plan.Stock.All(p=>WeeklyHeld(p.Key)==p.Value) && config.RestockSubmarinesFromChest){
            run.BorrowedForProposal=false;
            step(FleetStep.RotateParts,"2+2 · Verified borrowed spares. Checking both builds.");return true;
        }
        run.BorrowedForProposal=false;run.ProposedExchange=null;
        if(!config.RestockSubmarinesFromChest){
            EndFleet("2+2 · Re-enable FC chest restocking to return the borrowed parts.");return true;
        }
        StartSpareTrip(run,now,new(true,loans.ToArray(),0,""));
        return true;
    }

    private void FinishSpareTrip(FleetRun run,DateTimeOffset now,SpareTransfer trip,string reason)
    {
        ReleaseFleetChest(run);
        run.SpareTrip=null;
        bool done=trip.Remaining.Count==0;
        if(!done){
            run.SpareFailed|=trip.Mask;
            run.ProposedExchange=null;
            weeklyPartNotes[run.Fc]="2+2 · "+(trip.Returning?"Return pending":"Loan incomplete")+" · "+reason;
            LogVoyage("",weeklyPartNotes[run.Fc]);
            if(trip.Returning || Loans(run.Fc).Any(l=>l.State!="held")){
                EndFleet(weeklyPartNotes[run.Fc]);return;
            }
        }else if(!trip.Returning)run.BorrowedForProposal=true;
        run.Step=FleetStep.Panel;run.Deadline=now.AddSeconds(50);fleetNext=now.AddSeconds(1);
        fleetMessage="2+2 · Returning to the voyage panel";
    }

    // Use the chest's existing tab, identity, pending-operation and two-sided
    // receipt checks. Never enable bound deposits for normal Organizer actions.
    private ChestMove? NextSpareMove(FleetRun run,SpareTransfer trip,uint page,ChestStack[] chest,ChestStack[] bags)
    {
        var loan=trip.Remaining.FirstOrDefault(l=>l.Page==page);
        if(loan==null)return null;
        if(loan.Operator!=Player.ContentId || loan.World!=Player.CurrentWorld.RowId || loan.Item!=WeeklyItem(loan.Part) ||
            CurrentSharedCharacter()?.FcId!=run.Fc || chestCompany.ToString()!=run.Fc || ChestAccess(page)!=3 ||
            (!trip.Returning && !SameSpareShift(run.Fc,trip.Stamp)))
            throw new InvalidOperationException("The FC, operator, permissions or shift changed.");
        var move=X.LoanMove(loan,trip.Returning,page,chest,bags)
            ??throw new InvalidOperationException("Verify the spare, its binding and space on FC tab "+(page-19999)+".");
        var ledger=Loans(run.Fc);
        if(trip.Returning){
            if(!ledger.Remove(loan))throw new InvalidOperationException("Spare receipt changed.");
        }else if(ledger.Any(l=>l.Item==loan.Item))throw new InvalidOperationException("A spare is already checked out.");
        ledger.Add(loan with{State=trip.Returning?"returning":"taking"});
        config.VoyageSpareLoans[run.Fc]=ledger;
        SaveConfiguration();
        return move;
    }

    private void ConfirmSpare(FleetRun run,SpareTransfer trip,ChestMove move,ChestStack dst)
    {
        var pending=trip.Remaining.Single(l=>l.Item==move.Source.Item);
        var ledger=Loans(run.Fc);
        var saved=ledger.Single(l=>l.Item==pending.Item);
        if(saved!=(pending with{State=trip.Returning?"returning":"taking"}) ||
            (!trip.Returning && dst.CanDeposit==pending.Bound))
            throw new InvalidOperationException("Check the last FC chest loan and binding.");
        ledger.Remove(saved);
        if(!trip.Returning)ledger.Add(pending with{State="held"});
        if(ledger.Count==0)config.VoyageSpareLoans.Remove(run.Fc);
        trip.Remaining.Remove(pending);
        SaveConfiguration();
        LogVoyage("","2+2 · "+(trip.Returning?"Returned":"Borrowed")+" "+SearchItemName(pending.Item)+
            " · FC tab "+(pending.Page-19999)+" · verified");
        if(trip.Returning && run.Jobs.Available is {} stock){
            run.Jobs.Available=stock.Where(s=>s.Container!=pending.Page || s.Slot!=pending.Slot && s.Slot!=dst.Slot)
                .Append(dst).ToArray();
        }
    }
}
