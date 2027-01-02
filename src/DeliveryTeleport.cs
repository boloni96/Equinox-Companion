namespace EquinoxCompanion;

// This is the character's own Teleport unlock. FC ownership, rank and
// progression do not establish whether Teleport or an estate stop is usable.
internal static class DeliveryTeleport
{
    internal static bool Blocked(SharedCharacter c) =>
        c.TeleportUnlocked == false && SharedCharacterGrouping.Group(c) == "Floaters";

    internal static string Note(SharedCharacter c) =>
        c.TeleportUnlocked == true || SharedCharacterGrouping.Group(c) != "Floaters"
            ? "" : c.TeleportUnlocked == false ? "Teleport locked" : "Teleport unverified";

    internal static IEnumerable<SharedCharacter> Eligible(IEnumerable<SharedCharacter> characters) =>
        characters.Where(c => !Blocked(c));
}
