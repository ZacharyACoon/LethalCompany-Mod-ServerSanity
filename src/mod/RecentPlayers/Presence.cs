using System;
using System.Collections.Generic;
using GameNetcodeStuff;
using HarmonyLib;

namespace ServerSanity
{
    /// <summary>
    /// Who is in your current game right now, and keeping "last seen" right when people leave:
    /// a player who leaves or is kicked gets last seen = the moment they left, and when you leave,
    /// everyone you were playing with does.
    /// </summary>
    internal static class Presence
    {
        // Left (or kicked) this lobby; the Steam lobby member list can lag behind, so these are
        // treated as gone until they rejoin.
        private static readonly HashSet<ulong> left = new HashSet<ulong>();

        /// <summary>
        /// Steam IDs (or, in a LAN game, <see cref="PlayerKey"/>s) of everyone in your current game: the players on the ship (alive or dead) plus
        /// the Steam lobby's members (the lobby closes once you land, so both are checked).
        /// </summary>
        public static HashSet<ulong> Current()
        {
            var ids = new HashSet<ulong>();
            try
            {
                StartOfRound round = StartOfRound.Instance;
                if (round != null && round.allPlayerScripts != null)
                    for (int i = 0; i < round.allPlayerScripts.Length; i++)
                    {
                        PlayerControllerB p = round.allPlayerScripts[i];
                        ulong key = p != null ? PlayerKey.Of(p, i) : 0;
                        if (key != 0 && (p.isPlayerControlled || p.isPlayerDead) && !p.disconnectedMidGame) ids.Add(key);
                    }

                GameNetworkManager gnm = GameNetworkManager.Instance;
                if (gnm != null && gnm.currentLobby.HasValue)
                    foreach (Steamworks.Friend member in gnm.currentLobby.Value.Members)
                        ids.Add(member.Id.Value);
            }
            catch (Exception e)
            {
                Mod.Log.LogWarning($"Could not read who is in the lobby: {e.Message}");
            }
            ids.ExceptWith(left);
            return ids;
        }

        public static void Joined(ulong steamId) => left.Remove(steamId);

        public static void PlayerLeft(ulong steamId)
        {
            if (steamId == 0) return;
            left.Add(steamId);
            Mod.RecentPlayers.Left(new[] { steamId });
            PlayerList.Seen(steamId);
        }

        public static void YouLeft()
        {
            HashSet<ulong> ids = Current();
            left.Clear();
            Mod.RecentPlayers.Left(ids);
            foreach (ulong id in ids) PlayerList.Seen(id);
            PlayerList.EndSession();
        }
    }

    /// <summary>Runs on the host and every client when another player disconnects or is kicked.</summary>
    [HarmonyPatch(typeof(StartOfRound), "OnPlayerDC")]
    internal static class RecentPlayerLeftPatch
    {
        // Read the Steam ID (or key, in a LAN game) before the game clears the player's slot.
        private static void Prefix(StartOfRound __instance, int playerObjectNumber, out ulong __state)
        {
            __state = 0;
            try
            {
                PlayerControllerB[] all = __instance.allPlayerScripts;
                if (all != null && playerObjectNumber >= 0 && playerObjectNumber < all.Length && all[playerObjectNumber] != null)
                {
                    ulong steamId = all[playerObjectNumber].playerSteamId;
                    if (!PlayerKey.IsYou(steamId, playerObjectNumber)) __state = PlayerKey.Of(steamId, playerObjectNumber);
                }
            }
            catch (Exception e)
            {
                Mod.Log.LogError($"RecentPlayerLeftPatch: {e}");
            }
        }

        private static void Postfix(ulong __state)
        {
            try
            {
                Presence.PlayerLeft(__state);
            }
            catch (Exception e)
            {
                Mod.Log.LogError($"RecentPlayerLeftPatch: {e}");
            }
        }
    }

    /// <summary>You leave the game (quit to menu, or kicked).</summary>
    [HarmonyPatch(typeof(GameNetworkManager), "Disconnect")]
    internal static class RecentPlayersYouLeftPatch
    {
        private static void Prefix()
        {
            try { Presence.YouLeft(); }
            catch (Exception e) { Mod.Log.LogError($"RecentPlayersYouLeftPatch: {e}"); }
        }
    }
}
