using HarmonyLib;

namespace ServerSanity
{
    /// <summary>
    /// Host only: makes the spray paint cans delivered on the next moon have the chosen color.
    ///
    /// Game code (of the installed game, checked):
    /// - SprayPaintItem.Start, in every player's game, takes the color from randomMapSeed and nothing else, so all cans
    ///   of a day have the same one. The host sends the seed to everyone, never the color.
    /// - At the lever pull to land, the host picks the seed at random (ChooseNewRandomMapSeed, only called there).
    ///   Picking again until the color is right changes nothing else: it's still a random moon.
    /// - The weekly challenge moon doesn't call it. Its seed is the same for everyone, so it's left alone.
    /// </summary>
    internal static class SprayPaint
    {
        private const int Colors = 4;

        internal static bool ChallengeMoon => StartOfRound.Instance != null && StartOfRound.Instance.isChallengeFile;

        /// <summary>The same sum as in SprayPaintItem.Start.</summary>
        internal static SprayPaintColor ColorOf(int seed) => (SprayPaintColor)new System.Random(seed + 151).Next(0, Colors);
    }

    [HarmonyPatch(typeof(StartOfRound), nameof(StartOfRound.ChooseNewRandomMapSeed))]
    internal static class SprayPaintSeedPatch
    {
        private static void Postfix(StartOfRound __instance)
        {
            if (!Mod.Settings.SprayPaintColorEnabled || !__instance.IsServer || __instance.isChallengeFile) return;
            SprayPaintColor wanted = Mod.Settings.SprayPaintColor;
            // About 4 tries. The limit is only there so that nothing can ever hang the game.
            for (int i = 0; i < 1000 && SprayPaint.ColorOf(__instance.randomMapSeed) != wanted; i++)
                __instance.randomMapSeed = UnityEngine.Random.Range(1, 100000000); // like the game does
            Mod.Log.LogInfo($"Spray paint color {SprayPaint.ColorOf(__instance.randomMapSeed)}: map seed {__instance.randomMapSeed}.");
        }
    }
}
