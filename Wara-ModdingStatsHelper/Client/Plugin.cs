using BepInEx;
using BepInEx.Unity.IL2CPP;

namespace ModdingStats
{
    [BepInPlugin(StatsTooltip.HelperGuid, "Modding Stats Helper", "2.0.0")]
    [BepInDependency("com.sptushonka.core")]
    public class ModdingStatsHelperPlugin : BasePlugin
    {
        bool saidIt;

        public override void Load()
        {
            StatsTooltip.Init(Config, "Stats Tooltip", Log.LogError, TraderModdingDoesIt);
        }

        // Trader Modding has the same tooltip built in since 3.0
        bool TraderModdingDoesIt()
        {
            if (!StatsTooltip.IsInstalled(StatsTooltip.TraderModdingGuid, 3)) return false;
            if (!saidIt) Log.LogInfo("Trader Modding already shows the stats, nothing to do here. You can remove Modding Stats Helper");
            return saidIt = true;
        }
    }
}
