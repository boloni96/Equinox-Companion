using EquinoxCompanion;
using System.Runtime.CompilerServices;
using D=EquinoxCompanion.SubmarineDelivery;
using K=EquinoxCompanion.SubmarineKits;

internal static class Workshop889Tests
{
    private static void Check(bool ok,string reason)
    {
        if(!ok)throw new Exception("Workshop 889 · "+reason);
    }

    [ModuleInitializer] internal static void Run()
    {
        var queue=new WorkshopQueueSave{Character=10,World=42,House="estate",Completed=88,
            Items=new[]{9,5,8}.SelectMany(n=>K.Basic.Select(id=>new RetrievalEntry(
                n==8 && id==K.Shark?K.Unkiu:id,"Part",n))).ToArray()};
        Check(WorkshopPolicy.ClearCompleted(queue)==88 && queue.Completed==0 && queue.Items.Length==0 &&
            queue.Character==10 && queue.World==0 && queue.House=="" && WorkshopPolicy.ClearCompleted(queue)==0,
            "Clear all 12 completed rows once and keep the owner.");
        var partial=new RetrievalEntry(K.Bow,"Bow",5,772,true);
        var later=new RetrievalEntry(K.Hull,"Hull",4);
        queue=new(){Character=10,World=42,House="estate",Completed=10,
            Items=[new(K.Hull,"Hull",5),new(K.Stern,"Stern",3),partial,later],
            ReadyToCollect=K.Bow,PendingCollection=K.Bow,CollectionBefore=2};
        var next=WorkshopPolicy.Next(queue);
        Check(WorkshopPolicy.ClearCompleted(queue,3)==0 && WorkshopPolicy.ClearCompleted(queue,1)==3 &&
            queue.Completed==7 && queue.Items.Length==3 && WorkshopPolicy.Next(queue)==next,
            "Removing one finished row preserves progress on later copies.");
        Check(WorkshopPolicy.ClearCompleted(queue)==7 && queue.Items.SequenceEqual(new[]{partial with{Quantity=3},later}) &&
            queue.Completed==0 && WorkshopPolicy.Next(queue)==next && queue.House=="estate" && queue.World==42 &&
            queue.CollectionBefore==2 && queue.PendingCollection==K.Bow && WorkshopPolicy.MinimumRemaining(queue,0)==1,
            "Keep partial recipe metadata, repeated projects and unconfirmed collection.");
        queue=new(){Completed=1,Items=[later with{Quantity=1}],PendingDeposit=K.Hull,World=42,House="estate"};
        Check(WorkshopPolicy.ClearCompleted(queue)==1 && queue.PendingDeposit==K.Hull && queue.House=="estate" &&
            WorkshopPolicy.Next(queue)==null,"Preserve the pending FC chest handoff.");

        var open=SubmarineAttention.Evaluate([120],[false],null,2,100);
        foreach(bool? registration in new bool?[]{true,false,null}){
            var rights=SubmarineOperatorRights.Resolve(true,true,registration);
            var status=open.ForOperator(rights);
            Check(status.Level==2 && status.OpenSlots==1 && rights.Registration==(registration==true) &&
                status.Text.Contains(registration switch {true=>"Register yes",false=>"Register no",null=>"Register unverified"}),
                "The open slot stays yellow independently of the floater's permission.");
        }
        var limited=SubmarineOperatorRights.Resolve(true,true,false);
        Check(SubmarineAttention.Evaluate([120],[true],null,2,100).ForOperator(limited).Level==3 &&
            SubmarineAttention.Evaluate([120],[false],null,1,100).ForOperator(limited).Level==1 &&
            SubmarineAttention.Evaluate([99],[false],null,1,100).ForOperator(limited).VoyageComplete,
            "Preserve maintenance priority and full fleet voyage colors.");

        SharedCharacter Character(string id,string account,string fc,bool master=false,string world="Famfrit")=>
            new(id,"Same Name",world,"DC","Region",account,[],AccountId:account,FcMember:true,FcId:fc,
                FcMaster:master,GameAccountKey:account,ContentId:id);
        var owner=Character("1","main","fc",true);
        var floater=Character("2","alt","fc");
        var carrier=Character("3","craft","else");
        var other=Character("4","alt","other",world:"Raiden");
        var roster=new SharedRoster(1,default,[new("a","Owner",[owner]),new("b","Supplier",[floater,carrier,other])]);
        var contacts=D.Contacts(roster);
        D.Contact Who(string id)=>contacts.Single(c=>c.Id==id);
        var bag=new Dictionary<uint,int>{[K.Hull]=1,[K.Bow]=1,[K.Credit]=4};
        var company=new K.Company("fc","Company",1,3,[new("Old",true,true)],
            [new("1","Master",true,false,new(){[K.Hull]=2,[K.Bow]=2,[K.Stern]=2,[K.Shark]=2,[K.Credit]=8}),
             new("2","Floater",false,false,bag)]);
        var picks=new Dictionary<(string Fc,int Number),D.Recipient>{[("fc",3)]=Who("2").Pick};
        List<K.Slot> Slots(D.Contact[] paired)=>K.Plan([company],true,D.ResolveRecipients(picks,paired));
        var slots=Slots(contacts);
        Check(slots[0].Supplied && slots[0].Holder?.Owner=="1" && slots[1].Holder?.Owner=="2" &&
            slots[1].Upgrade && slots[1].CreditsMissing==1 && slots[1].Missing.SequenceEqual(new[]{K.Stern,K.Unkiu}),
            "Reserve slot 2 on the master. Recompute slot 3 using only the selected floater's stock.");
        var rows=D.Targets(slots,contacts,[]);
        var recipient=rows.Single(t=>t.NeedsVisit);
        var stops=D.Plan(Who("3"),[recipient],null,rows,true,(_,key)=>bag.GetValueOrDefault(key.Item));
        Check(recipient.Receiver?.Account=="b/alt" && !recipient.Registration && stops.Length==1 &&
            stops[0].Recipient=="2" && stops[0].CheckEstate && stops[0].Items.Single(i=>i.ItemId==K.Credit).Quantity==5 &&
            D.Shortages(stops,(_,key)=>bag.GetValueOrDefault(key.Item),new(),[]).SequenceEqual(recipient.Missing),
            "Use the floater's account, teleport check and live top-up goals without granting registration.");
        Check(!D.Targets(slots,contacts,[("fc",3)]).Any(t=>t.NeedsVisit),"Respect workshop exclusions.");
        foreach(var changed in new[]{floater with{FcId="other"},floater with{FcMember=false},floater with{ContentId="5"},
            floater with{World="Raiden"},floater with{AccountId="main"},floater with{GameAccountKey="changed"}}){
            var updated=D.Contacts(new(2,default,[new("a","Owner",[owner]),new("b","Supplier",[changed])]));
            Check(Slots(updated)[1].Holder==null && !D.Targets(Slots(updated),updated,[]).Any(t=>t.NeedsVisit && t.Available),
                "An invalid choice cannot fall back to the master or another account.");
        }
        Check(Slots([Who("1"),Who("4")])[1].Holder==null,"A same-name character on another World cannot replace a missing recipient.");
        bag[K.Stern]=bag[K.Unkiu]=1;bag[K.Credit]=5;
        Check(!D.Targets(Slots(contacts),contacts,[]).Any(t=>t.NeedsVisit),"A newly stocked floater is skipped.");
        picks.Clear();
        Check(Slots(contacts).All(s=>s.Supplied && s.Holder?.Owner=="1"),"Reset to automatic allocation.");
        Console.WriteLine("PASS workshop 889 · completed rows, FC slot colors, registration and per-slot delivery recipients");
    }
}
