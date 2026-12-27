using System.Runtime.CompilerServices;
using EquinoxCompanion;
using D=EquinoxCompanion.SubmarineDelivery;

internal static class WorkshopRelay961Tests
{
    [ModuleInitializer] internal static void Run()
    {
        int checks=0;
        void Check(bool ok,string label){
            if(!ok)throw new InvalidOperationException("Workshop relay · "+label);
            checks++;
        }
        SharedCharacter Character(string id,string account,string service,string fc,bool master=false)=>
            new(id,"Operator "+id,"World","DC","Region",account,[],AccountId:account,FcMember:true,
                FcId:fc,FcMaster:master,GameAccountKey:service,ContentId:id);
        var roster=new SharedRoster(1,default,[
            new("owner","Other",[Character("501","main","external","shared",true)]),
            new("crafter","Crafter",[Character("100","main","main-game","home",true),
                Character("101","main","main-game","shared"),Character("200","alt","alt-game","relay",true),
                Character("201","alt","alt-game","away",true)])]);
        var contacts=D.Contacts(roster);
        D.Contact Who(string id)=>contacts.Single(c=>c.Id==id);
        var main=Who("100");var alt=Who("200");var floater=Who("101");var external=Who("501");var away=Who("201");
        Check(!main.SamePerson(external) && main.SamePerson(alt) && main.SameService(floater) &&
            !main.SameService(alt) && floater.Floater,"same account title on different people");
        var chosen=D.UpgradeOperator(main,"shared",contacts,external.Id);
        Check(chosen==floater && D.UpgradeOperator(main,"shared",contacts,null)==floater &&
            D.UpgradeOperator(main,"shared",contacts,external.Id,false)==external,
            "use own operator for a new or saved master assignment and allow the saved recipient");
        Check(D.UpgradeOperator(main,"home",contacts,null)==main &&
            D.UpgradeOperator(main,"away",contacts,away.Id)==away,"keep local stock and a valid Alt recipient");
        var lost=floater with{Character=floater.Character with{FcMember=false}};
        var unsynced=floater with{Character=floater.Character with{GameAccountKey=""}};
        Check(D.UpgradeOperator(main,"shared",[lost,unsynced,external],external.Id)==external &&
            D.UpgradeOperator(main,"shared",[lost,unsynced,external],floater.Id)==null &&
            D.UpgradeOperator(main,"shared",[external],external.Id)==external,
            "no unsynced, departed or unapproved operator substitution");
        Check(D.PreferredRelay(main,[alt,away],"",alt.Id,[])==alt.Id &&
            D.PreferredRelay(main,[alt,away],"","",[alt.Id,alt.Id])==alt.Id &&
            D.PreferredRelay(main,[alt,away],alt.Id,"",[away.Id])==alt.Id,"reuse a valid selected carrier");
        Check(D.PreferredRelay(main,[alt,away],"","",[away.Id,alt.Id])=="" &&
            D.PreferredRelay(main,[external,floater],external.Id,"",[floater.Id])=="",
            "never guess between carriers or select another person's character");
        const uint part=21796;
        DeliveryItem[] Goal(int quantity)=>[new(part,false,quantity)];
        var visit=new DeliveryRoundStop(away.Id,Goal(10),false);
        var back=new DeliveryRoundStop(chosen!.Id,Goal(7),chosen.Floater);
        int? Held(string id,TradeItemKey key)=>id==floater.Id?2:0;
        var plan=DeliveryRelayPlan.Build(main.Id,alt.Id,[visit],[back],true,Held,Goal(14));
        Check(plan.Stops.Length==2 && plan.Stops[0].Recipient==away.Id && plan.Stops[1].Recipient==alt.Id &&
            plan.Stops[1].Items.Single().Quantity==5 && plan.Returns is [{Recipient:"101",CheckEstate:true}] &&
            plan.SourceReserve.Single().Quantity==14,"outbound, handoff and return use the floater's own bags");
        Console.WriteLine($"PASS 961 Workshop delivery · {checks} checks · local operators, account handoff and reserves");
    }
}
