using BepInEx;

namespace ModdingStats
{
    [BepInPlugin(StatsTooltip.HelperGuid, "Modding Stats Helper", "2.0.0")]
    public class ModdingStatsHelperPlugin : BaseUnityPlugin
    {
        bool saidIt;

        void Awake()
        {
            StatsTooltip.Init(Config, "Stats Tooltip", Logger.LogError, TraderModdingDoesIt);
        }

        // Trader Modding has the same tooltip built in since 3.0
        bool TraderModdingDoesIt()
        {
            if (!StatsTooltip.IsInstalled(StatsTooltip.TraderModdingGuid, 3)) return false;
            if (!saidIt) Logger.LogInfo("Trader Modding already shows the stats, nothing to do here. You can remove Modding Stats Helper");
            return saidIt = true;
        }
    }
}
