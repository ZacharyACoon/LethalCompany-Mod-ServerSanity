using System;
using HarmonyLib;

namespace ServerSanity
{
    [HarmonyPatch(typeof(StartOfRound), nameof(StartOfRound.StartGame))]
    internal static class ResetDayLeverPatch
    {
        private static void Prefix(StartOfRound __instance)
        {
            if (!__instance.IsServer || !__instance.inShipPhase || __instance.isChallengeFile) return;
            try { ResetDay.Remember(__instance); }
            catch (Exception e) { Mod.Log.LogError($"Could not remember the start of the day: {e}"); }
        }
    }

    [HarmonyPatch(typeof(StartOfRound), "EndOfGame")]
    internal static class ResetDayEndPatch
    {
        private static void Prefix(StartOfRound __instance)
        {
            try { ResetDay.Begin(__instance); }
            catch (Exception e) { Mod.Log.LogError($"Could not restart the day: {e}"); }
        }
    }

    /// <summary>Clears out every item, since the ones from the start of the day are loaded again.</summary>
    [HarmonyPatch(typeof(RoundManager), nameof(RoundManager.DespawnPropsAtEndOfRound))]
    internal static class ResetDayItemsPatch
    {
        private static void Prefix(ref bool despawnAllItems)
        {
            if (ResetDay.Rewinding) despawnAllItems = true;
        }
    }

    /// <summary>The game starts a new quota after any day that ends with the quota met.</summary>
    [HarmonyPatch(typeof(TimeOfDay), nameof(TimeOfDay.SetNewProfitQuota))]
    internal static class ResetDayQuotaPatch
    {
        private static bool Prefix() => !ResetDay.Rewinding;
    }

    [HarmonyPatch(typeof(StartOfRound), nameof(StartOfRound.AllPlayersHaveRevivedClientRpc))]
    internal static class ResetDayRevivedPatch
    {
        private static void Prefix(StartOfRound __instance)
        {
            if (!ResetDay.Rewinding) return;
            try { ResetDay.Finish(__instance); }
            catch (Exception e) { Mod.Log.LogError($"Could not finish restarting the day: {e}"); }
        }
    }
}
