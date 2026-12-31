using FFXIVClientStructs.FFXIV.Client.UI;
using FFXIVClientStructs.FFXIV.Component.GUI;

namespace EquinoxCompanion;

public sealed partial class Plugin
{
    private SharedRoster? operatorRoster;
    private int operatorRevision;
    private ILookup<string,FcAccessSnapshot?>? operatorObservations;
    private readonly Dictionary<string,FcAccessSnapshot?> operatorCompanyAccess=[];
    private readonly Dictionary<string,SubmarineOperatorRights> operatorRights = new();
    private SubmarineOperatorRights FleetOperator(SharedCharacter character)
    {
        var roster = config.SharedRoster;
        if (!ReferenceEquals(operatorRoster, roster) || operatorRevision != fcAccessRevision)
        {
            operatorRights.Clear();
            operatorObservations=null;
            operatorCompanyAccess.Clear();
            operatorRoster = roster;
            operatorRevision = fcAccessRevision;
        }
        if (operatorRights.TryGetValue(character.Id, out var rights)) return rights;
        // Merge observed FC ranks once per company and permission revision.
        // Registration and launch permissions still belong to each character.
        if(!operatorCompanyAccess.TryGetValue(character.FcId,out var access)){
            operatorObservations??=(roster?.People??[]).SelectMany(p=>p.Characters)
                .Where(c=>c.FcMember!=false).ToLookup(c=>c.FcId,c=>c.FcAccess);
            operatorCompanyAccess[character.FcId]=access=LatestFcAccess(operatorObservations[character.FcId],character.FcId);
        }
        rights = SubmarineOperatorRights.Resolve(SharedCharacterGrouping.Group(character) == "Floaters",
            FcTaskAccess(character, access, "Voyage deployment/recall", "Voyage finalization"),
            FcTaskAccess(character, access, "Registration & dismantling")) with {
                RegistrationRight=character.FcMaster ? true : ObservedRight(MemberRank(character,access),"Registration & dismantling")
            };
        operatorRights[character.Id] = rights;
        return rights;
    }

    private FleetAccess KnownFleetAccess(SharedCharacter c) =>
        config.FleetAccessRecords.GetValueOrDefault(c.FcId + "/" + c.Id) ?? new();

    private FleetAccess DisplayFleetAccess(SharedCharacter c) =>
        KnownFleetAccess(c).ForDisplay(c.FcId,config.SharedRoster?.ChestWithdrawals?.GetValueOrDefault(c.Id));

    private void RecordFleetAccess(string fc, bool? launch = null, int? chestMask = null, DateTimeOffset? chestAt = null,
        int? unavailable=null, int visible=0)
    {
        var c = CurrentSharedCharacter();
        if (c == null || c.FcId != fc || c.FcMember == false) return;
        var previous = KnownFleetAccess(c);
        var next = previous with {Launch=launch??previous.Launch};
        if(chestMask is int mask && chestAt is {} at){
            next=next.WithRights(mask,at);
            if(unavailable is int hidden)next=next with{Unavailable=hidden&mask,SurveyedAt=at};
            else if((visible&next.Unavailable)!=0)next=next with{Unavailable=next.Unavailable&~visible};
        }
        if (next == previous) return;
        config.FleetAccessRecords[fc + "/" + c.Id] = next;
        fcAccessRevision++;
        voyageBudgetText.Clear();
        SaveConfiguration();
    }

    private static unsafe bool? FleetChoiceEnabled(AtkUnitBase* menu, int index)
    {
        if (menu == null || !menu->IsReady || index < 0) return null;
        var list = ((AddonSelectString*)menu)->PopupMenu.PopupMenu.List;
        if (list == null || !list->IsItemInteractionEnabled || index >= list->ListLength) return null;
        return !list->GetItemDisabledState(index);
    }
}
