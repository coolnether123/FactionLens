using HarmonyLib;
using RimWorld.Planet;
using Spine.Api;

namespace FactionLens.Patches
{
    internal static class WorldLabelPatch
    {
        internal const string HarmonyId =
            "CoolNether123.FactionLens";
        private static readonly Spine.Harmony.IHarmonyPatchInstaller Installer =
            SpineApi.Patching.CreateInstaller(HarmonyId, "[Faction Lens]");

        internal static void Install()
        {
            Installer.TryPatch(
                "world-label overlay",
                AccessTools.Method(typeof(ExpandableWorldObjectsUtility),
                    nameof(ExpandableWorldObjectsUtility.ExpandableWorldObjectsOnGUI)),
                postfix: new HarmonyMethod(typeof(WorldLabelPatch), nameof(DrawOverlay)));
            Installer.TryPatch(
                "world-label input",
                AccessTools.Method(typeof(WorldSelector), nameof(WorldSelector.WorldSelectorOnGUI)),
                prefix: new HarmonyMethod(typeof(WorldLabelPatch), nameof(BeforeWorldSelectorOnGui)),
                postfix: new HarmonyMethod(typeof(WorldLabelPatch), nameof(AfterWorldSelectorOnGui)));
        }

        private static void BeforeWorldSelectorOnGui() => Presentation.WorldLabelOverlay.HandleInput();

        private static void AfterWorldSelectorOnGui() => Presentation.WorldLabelOverlay.ApplyPendingSelection();

        private static void DrawOverlay() => Presentation.WorldLabelOverlay.Draw();
    }
}
