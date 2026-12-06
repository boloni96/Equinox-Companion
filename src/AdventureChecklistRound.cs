namespace EquinoxCompanion;

public sealed partial class Plugin
{
    private void DiscardLegacyAdventureRounds()
    {
        if (config.AdventureRounds.Count==0) return;
        config.AdventureRounds.Clear();
        config.CachedAdventures=[];
        SaveConfiguration();
    }
}
