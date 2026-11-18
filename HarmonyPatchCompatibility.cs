using HarmonyLib;

namespace BlastedSwimmingTarredBugFix;

internal static class HarmonyPatchCompatibility
{
    // The first record is the rewrite target. HarmonyX updates these live arrays
    // on patch/unpatch, so late hooks are visible without a registry lookup.
    internal static bool AllowsOnlyTargetTranspiler(PatchInfo[] states, Patch? ownTranspiler)
    {
        for (int i = 0; i < states.Length; i++)
        {
            PatchInfo info = states[i];
            if (info.prefixes.Length != 0 || info.postfixes.Length != 0 ||
                info.finalizers.Length != 0 || info.ilmanipulators.Length != 0)
                return false;
            foreach (Patch patch in info.transpilers)
                if (i != 0 || !ReferenceEquals(patch, ownTranspiler)) return false;
        }
        return true;
    }
}
