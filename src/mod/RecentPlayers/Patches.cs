using System;
using GameNetcodeStuff;
using HarmonyLib;

namespace ServerSanity
{
    // The game's events of players joining and leaving, checked in the installed game. Each runs on the host and on every other
    // player's PC. On the host the methods named ClientRpc run twice for one event: to send it, and to handle it.

    /// <summary>
    /// A player got into the game, and into this slot. In a Steam game their Steam ID comes later, with
    /// <see cref="PlayerIdsPatch"/>. In a LAN game there is none, and this is all there is; on your own PC when you join,
    /// it's also when the players who were already there are known.
    /// </summary>
    [HarmonyPatch(typeof(StartOfRound), "OnPlayerConnectedClientRpc")]
    internal static class PlayerConnectedPatch
    {
        private static void Postfix(StartOfRound __instance, int assignedPlayerObjectId)
        {
            try
            {
                if (!PlayerKey.Lan)
                {
                    Presence.Left(assignedPlayerObjectId); // whoever had the slot before, if the game never said they left
                    return;
                }
                for (int slot = 0; slot < __instance.allPlayerScripts.Length; slot++)
                {
                    PlayerControllerB p = __instance.allPlayerScripts[slot];
                    if (p != null && (p.isPlayerControlled || p.isPlayerDead)) Presence.Joined(slot, PlayerKey.Of(0, slot));
                }
            }
            catch (Exception e) { Mod.Log.LogError($"PlayerConnectedPatch: {e}"); }
        }
    }

    /// <summary>
    /// Steam only: a player who just joined told the host their Steam ID, and the host sends everyone the Steam IDs of all slots.
    /// It runs on the player who joined. When that is you, the others are the players who were already in the game.
    /// </summary>
    [HarmonyPatch(typeof(PlayerControllerB), "SendNewPlayerValuesClientRpc")]
    internal static class PlayerIdsPatch
    {
        private static void Postfix(PlayerControllerB __instance, ulong[] playerSteamIds)
        {
            try
            {
                StartOfRound round = StartOfRound.Instance;
                if (PlayerKey.Lan || round == null || playerSteamIds == null) return;
                int joined = Array.IndexOf(round.allPlayerScripts, __instance);
                // Otherwise only theirs: for another player who is still joining, the host sends the slot's last Steam ID.
                bool all = PlayerKey.IsYou(joined) && !round.IsServer;
                for (int slot = 0; slot < playerSteamIds.Length && slot < round.allPlayerScripts.Length; slot++)
                {
                    PlayerControllerB p = round.allPlayerScripts[slot];
                    if ((slot == joined || all) && p != null && (p.isPlayerControlled || p.isPlayerDead)) Presence.Joined(slot, playerSteamIds[slot]);
                }
            }
            catch (Exception e) { Mod.Log.LogError($"PlayerIdsPatch: {e}"); }
        }
    }

    /// <summary>
    /// Another player left, was kicked or lost their connection. The game can call it twice for one player, and does nothing the
    /// second time; the slot may already be someone else's then. It's done if the player's connection was taken off its list.
    /// </summary>
    [HarmonyPatch(typeof(StartOfRound), nameof(StartOfRound.OnPlayerDC))]
    internal static class PlayerExitPatch
    {
        private static void Prefix(StartOfRound __instance, ulong clientId, out bool __state) =>
            __state = __instance.ClientPlayerList.ContainsKey(clientId);

        private static void Postfix(StartOfRound __instance, int playerObjectNumber, ulong clientId, bool __state)
        {
            try
            {
                if (__state && !__instance.ClientPlayerList.ContainsKey(clientId)) Presence.Left(playerObjectNumber);
            }
            catch (Exception e) { Mod.Log.LogError($"PlayerExitPatch: {e}"); }
        }
    }

    /// <summary>You leave the game: you quit to the menu, were kicked, or the host is gone.</summary>
    [HarmonyPatch(typeof(GameNetworkManager), "Disconnect")]
    internal static class YouExitPatch
    {
        private static void Prefix()
        {
            try { Presence.YouLeft(); }
            catch (Exception e) { Mod.Log.LogError($"YouExitPatch: {e}"); }
        }
    }
}
