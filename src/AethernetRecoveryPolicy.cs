namespace EquinoxCompanion;
public static class AethernetRecoveryPolicy
{
    // Menu flags can identify the previous destination. The interacted
    // crystal and physical territory are independent evidence of location.
    internal static bool AtSourceDestination(uint source,uint destination,uint territory,uint expected,bool inRange)=>
        source!=0 && source==destination && territory!=0 && territory==expected && inRange;

    internal static bool CanSelect(uint source,uint destination,uint entry,bool locked,bool unusable,
        bool flaggedCurrent,bool sourceVerified,bool unlocked)=>
        source!=0 && source!=destination && destination!=0 && entry==destination && !locked && !unusable &&
        (!flaggedCurrent || sourceVerified && unlocked);

    internal static bool Arrival(uint territory,uint expected,float distance,bool changedZone,float moved)=>
        territory!=0 && territory==expected && distance is >=0 and <30 && (changedZone || moved>8);

    public static bool ReturnToMain(bool alreadyTeleported,int stage,string failure)=>
        !alreadyTeleported&&stage==0&&failure=="No connected walkable route found.";
}
