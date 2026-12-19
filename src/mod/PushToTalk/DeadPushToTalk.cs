using System.Collections.Generic;
using GameNetcodeStuff;
using HarmonyLib;
using UnityEngine;

namespace ServerSanity
{
    /// <summary>
    /// Push to talk while you are dead. Only for your own game, hosting or not: whether a microphone is open is decided in
    /// each player's own game, which never tells the host about the setting or the key.
    ///
    /// Game code (the installed game, checked):
    /// - StartOfRound.Update mutes the microphone every frame, dead or alive, unless the push to talk key is held or
    ///   speakingToWalkieTalkie is set. So the setting does work while dead, except for the two problems below.
    /// - HUDManager.UpdateSpectateBoxSpeakerIcons lights up your own picture by how loud the microphone is, without looking
    ///   at whether it's muted. So it looks like you are heard when you aren't.
    /// - WalkieTalkie clears speakingToWalkieTalkie from a coroutine on the walkie-talkie. A death without a body, such as a
    ///   fall, destroys the walkie-talkie. If that comes first, it stays set, and the microphone open, until the revive.
    /// </summary>
    internal static class DeadPushToTalk
    {
        /// <summary>Your own picture among the dead players only lights up when others can hear you.</summary>
        [HarmonyPatch(typeof(HUDManager), "UpdateSpectateBoxSpeakerIcons")]
        private static class OwnSpeakerIcon
        {
            private static void Postfix(Dictionary<Animator, PlayerControllerB> ___spectatingPlayerBoxes) // a private field of HUDManager
            {
                StartOfRound round = StartOfRound.Instance;
                if (round == null || round.voiceChatModule == null || !round.voiceChatModule.IsMuted) return;
                PlayerControllerB you = GameNetworkManager.Instance.localPlayerController;
                foreach (var box in ___spectatingPlayerBoxes)
                    if (box.Value == you && box.Key != null) box.Key.SetBool("speaking", false);
            }
        }

        /// <summary>
        /// A walkie-talkie doesn't keep a dead player's microphone open. The flag is only hidden from this one method: the
        /// walkie-talkie still needs it to tell the other players that the transmission ended.
        /// </summary>
        [HarmonyPatch(typeof(StartOfRound), "Update")]
        private static class WalkieTalkieAfterDeath
        {
            private static void Prefix(out PlayerControllerB __state)
            {
                PlayerControllerB you = GameNetworkManager.Instance != null ? GameNetworkManager.Instance.localPlayerController : null;
                __state = you != null && you.isPlayerDead && you.speakingToWalkieTalkie ? you : null;
                if (__state != null) __state.speakingToWalkieTalkie = false;
            }

            // A finalizer also runs when the game's method fails.
            private static void Finalizer(PlayerControllerB __state)
            {
                if (__state != null) __state.speakingToWalkieTalkie = true;
            }
        }
    }
}
