using System.Collections.Generic;
using HarmonyLib;
using UnityEngine;

namespace ServerSanity
{
    // The unmodded game: if everybody died, all scrap in the ship is removed at the end of the day. RoundManager
    // .DespawnPropsAtEndOfRound does that, on the host only. "Reset the day entirely." is in ResetDay.cs.

    /// <summary>At every lever pull: what's in the ship before the day's scrap exists. Anything else is new.</summary>
    [HarmonyPatch(typeof(StartOfRound), nameof(StartOfRound.StartGame))]
    internal static class OldItemsPatch
    {
        internal static readonly HashSet<GrabbableObject> Old = new HashSet<GrabbableObject>();

        private static void Prefix(StartOfRound __instance)
        {
            if (!__instance.IsServer || !__instance.inShipPhase) return;
            Old.Clear();
            Old.UnionWith(Object.FindObjectsOfType<GrabbableObject>());
        }
    }

    /// <summary>The two "Keep" options: hides from the game that everybody died, so it keeps the ship's scrap.</summary>
    [HarmonyPatch(typeof(RoundManager), nameof(RoundManager.DespawnPropsAtEndOfRound))]
    internal static class KeepShipScrapPatch
    {
        private static void Prefix(out bool __state)
        {
            StartOfRound round = StartOfRound.Instance;
            bool loseNew = Mod.Settings.IfEverybodyDies(EverybodyDies.LoseNewScrap);
            __state = round.IsServer && round.allPlayersDead && !ResetDay.Rewinding && (loseNew || Mod.Settings.IfEverybodyDies(EverybodyDies.KeepNewScrap));
            if (!__state) return;

            round.allPlayersDead = false;
            if (!loseNew) return;
            foreach (GrabbableObject item in Object.FindObjectsOfType<GrabbableObject>())
                if (item.itemProperties.isScrap && !OldItemsPatch.Old.Contains(item)) item.deactivated = true; // the game removes used-up items
        }

        // A finalizer, so it's put back even if the game's method fails.
        private static void Finalizer(bool __state)
        {
            if (__state) StartOfRound.Instance.allPlayersDead = true;
        }
    }
}
