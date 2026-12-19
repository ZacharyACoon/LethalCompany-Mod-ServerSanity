using System;
using GameNetcodeStuff;
using HarmonyLib;

namespace ServerSanity
{
    /// <summary>
    /// Host only, in orbit only: every free player slot is put back to the state of a never-used slot, so whoever joins
    /// it next starts clean. During a mission nothing is touched.
    ///
    /// Game code (Assembly-CSharp of the installed game, checked):
    /// - Joining: StartOfRound.OnClientConnect (host) gives the joiner the first slot whose index isn't in ClientPlayerList.
    /// - Leaving: StartOfRound.OnPlayerDC removes the slot from ClientPlayerList, sets isPlayerControlled = false,
    ///   isPlayerDead = false and disconnectedMidGame = true, and teleports the player out of sight. It leaves:
    ///   - the body model hidden if the player died (PlayerControllerB.KillPlayer / KillPlayerClientRpc hide it; only
    ///     ReviveDeadPlayers shows it again, and only for slots still marked dead), so the next occupant is invisible;
    ///   - the voice link (voicePlayerState, currentVoiceChatAudioSource, currentVoiceChatIngameSettings). Only
    ///     StartOfRound.RefreshPlayerVoicePlaybackObjects sets it, and UpdatePlayerVoiceEffects calls that only when the
    ///     link is missing, so the next occupant keeps the previous player's voice: muting them when dead mutes the
    ///     old voice instead;
    ///   - disconnectedMidGame (nothing in the game sets it back; the end-of-round stats read it), and injury state.
    /// When: when the ship is back in orbit (StartOfRound.SetShipReadyToLand), when a player leaves in orbit
    /// (OnPlayerDC), and right before a joiner is given a slot (OnClientConnect).
    /// </summary>
    internal static class SlotReset
    {
        private static bool InOrbit(StartOfRound round) =>
            LobbyListing.IsHost && round != null && round.inShipPhase && !MissionState.InProgress;

        private static void ResetFreeSlots(StartOfRound round, string why)
        {
            if (!InOrbit(round) || round.allPlayerScripts == null) return;
            for (int i = 0; i < round.allPlayerScripts.Length; i++) ResetSlot(round, i, why);
        }

        private static void ResetSlot(StartOfRound round, int slot, string why)
        {
            if (!InOrbit(round) || round.allPlayerScripts == null || slot < 0 || slot >= round.allPlayerScripts.Length) return;
            PlayerControllerB p = round.allPlayerScripts[slot];
            if (p == null || p.isPlayerControlled) return;
            if (round.ClientPlayerList != null && round.ClientPlayerList.ContainsValue(slot)) return; // someone has it

            try
            {
                bool modelHidden = p.thisPlayerModel != null && !p.thisPlayerModel.enabled;
                bool voiceLinked = p.voicePlayerState != null || p.currentVoiceChatAudioSource != null || p.currentVoiceChatIngameSettings != null;
                bool stale = modelHidden || voiceLinked || p.isPlayerDead || p.disconnectedMidGame ||
                             p.health != 100 || p.criticallyInjured || p.bleedingHeavily;
                if (!stale) return;

                // Body shown, first-person arms off: what ReviveDeadPlayers does for a revived slot.
                if (round.allPlayerObjects != null && slot < round.allPlayerObjects.Length && round.allPlayerObjects[slot] != null)
                    p.DisablePlayerModel(round.allPlayerObjects[slot], true, true);
                p.isPlayerDead = false;
                p.disconnectedMidGame = false;

                // No voice link, like a never-used slot: the game links the next occupant's own voice when they join.
                p.voicePlayerState = null;
                p.currentVoiceChatAudioSource = null;
                p.currentVoiceChatIngameSettings = null;

                p.health = 100;
                p.criticallyInjured = false;
                p.hasBeenCriticallyInjured = false;
                p.bleedingHeavily = false;
                if (p.playerBodyAnimator != null) p.playerBodyAnimator.SetBool("Limp", false);

                Mod.Log.LogInfo($"Slot {slot} cleared ({why}): body hidden: {modelHidden}, old voice link: {voiceLinked}.");
            }
            catch (Exception e) { Mod.Log.LogError($"Could not clear slot {slot}: {e.Message}"); }
        }

        [HarmonyPatch(typeof(StartOfRound), "SetShipReadyToLand")]
        private static class BackInOrbit
        {
            [HarmonyPriority(Priority.Low)] // after MissionState.End has marked the mission over
            private static void Postfix(StartOfRound __instance) => ResetFreeSlots(__instance, "back in orbit");
        }

        [HarmonyPatch(typeof(StartOfRound), nameof(StartOfRound.OnPlayerDC))]
        private static class Left
        {
            private static void Postfix(StartOfRound __instance, int playerObjectNumber) =>
                ResetSlot(__instance, playerObjectNumber, "player left");
        }

        [HarmonyPatch(typeof(StartOfRound), nameof(StartOfRound.OnClientConnect))]
        private static class Joining
        {
            private static void Prefix(StartOfRound __instance) => ResetFreeSlots(__instance, "player joining");
        }
    }
}
