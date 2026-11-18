using BepInEx.Logging;

namespace BlastedSwimmingTarredBugFix;

// The candidate stays independently reproducible without installing a BepInEx
// plugin or linking it into the production Blasted assembly.
internal static class LiquidStuckFixPlugin
{
    internal static ManualLogSource Log { get; set; } = Logger.CreateLogSource("WaterInputsExperiment");
}
