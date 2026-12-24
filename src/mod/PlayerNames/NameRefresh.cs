using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using GameNetcodeStuff;
using HarmonyLib;
using Steamworks;

namespace ServerSanity
{
    /// <summary>
    /// Host only: makes every player's game look up everyone's name again, also unmodded games, against players called "unknown".
    ///
    /// Game code (Assembly-CSharp of the installed game, checked):
    /// - The host never sends names, only everyone's Steam IDs, as soon as it receives a joiner's Steam ID
    ///   (PlayerControllerB.SendNewPlayerValuesServerRpc, then SendNewPlayerValuesClientRpc). Each game then asks its own Steam
    ///   for the names, and Steam says "[unknown]" for someone it knows nothing about.
    /// - Unmodded players leave the Steam lobby at the first landing (StartOfRound.openingDoorsSequence), so their Steam isn't
    ///   told about anyone who joins later, and the other way around.
    /// The same message is sent again when something has happened, never on a timer (Zac):
    /// - the host's Steam receives a player's name, other than the one the game last read;
    /// - a joiner's game reports their level (HUDManager.SyncAllPlayerLevelsServerRpc). That is the last thing it does to join: it waits
    ///   until it has sent its Steam ID (StartOfRound.StartSpatialVoiceChat). Names that Steam delivered since then are picked up;
    /// - the ship is back in orbit: the spectators' pictures of dead players make a game's Steam fetch those players.
    /// Not when the Steam ID is received: the game itself sends the message then. The host can't see when another player's Steam
    /// receives a name, and this can't help a game whose Steam still doesn't know the player.
    /// </summary>
    internal static class NameRefresh
    {
        private static readonly MethodInfo SendIds = AccessTools.Method(typeof(PlayerControllerB), "SendNewPlayerValuesClientRpc"); // private in the game
        private static readonly Dictionary<ulong, string> read = new Dictionary<ulong, string>(); // Steam ID -> Steam's name for them when the IDs were last sent
        private static int idCount = 4; // how many the game itself sends: 4, or more with a player-count mod

        private static bool Hosting => LobbyListing.IsHost && !PlayerKey.Lan && StartOfRound.Instance != null;

        private static bool Present(PlayerControllerB p) => p != null && (p.isPlayerControlled || p.isPlayerDead);

        private static void Send(string why)
        {
            StartOfRound round = StartOfRound.Instance;
            PlayerControllerB[] all = round.allPlayerScripts;
            if (round.connectedPlayersAmount < 1) return;
            // Someone is still joining: their slot has its last player's Steam ID. The game sends the IDs itself once theirs arrives.
            for (int slot = 0; slot < all.Length; slot++)
                if (Present(all[slot]) && Presence.KeyIn(slot) == 0) return;

            ulong[] ids = all.Take(idCount).Select(p => p.playerSteamId).ToArray();
            SendIds.Invoke(all[0], new object[] { ids }); // all[0] is the host
            Mod.Log.LogInfo($"Sent the Steam IDs again so names are looked up again ({why}). Names here: {string.Join(", ", all.Where(Present).Select(p => p.playerUsername))}.");
        }

        /// <summary>Steam also calls this for changes other than the name, and for people who aren't in the game.</summary>
        private static void SteamHasNews(Friend friend)
        {
            try
            {
                if (!Hosting || !read.TryGetValue(friend.Id, out string before)) return;
                string name = friend.Name;
                if (name == before || !StartOfRound.Instance.allPlayerScripts.Any(p => Present(p) && p.playerSteamId == friend.Id)) return;
                read[friend.Id] = name;
                Send("Steam sent a name");
            }
            catch (Exception e) { Mod.Log.LogError($"NameRefresh: {e}"); }
        }

        /// <summary>The IDs are sent, by the game or by this. For the host's own screen, Steam is asked for the names it doesn't have.</summary>
        [HarmonyPatch(typeof(PlayerControllerB), "SendNewPlayerValuesClientRpc")]
        private static class IdsSent
        {
            private static void Postfix(ulong[] playerSteamIds)
            {
                try
                {
                    if (!Hosting || playerSteamIds == null) return;
                    idCount = playerSteamIds.Length;
                    foreach (ulong id in playerSteamIds.Where(PlayerKey.IsSteam))
                    {
                        string name = new Friend(id).Name;
                        read[id] = name;
                        if (string.IsNullOrEmpty(name) || name == "[unknown]") SteamFriends.RequestUserInformation(id, true); // answered with SteamHasNews
                    }
                }
                catch (Exception e) { Mod.Log.LogError($"NameRefresh: {e}"); }
            }
        }

        [HarmonyPatch(typeof(HUDManager), nameof(HUDManager.SyncAllPlayerLevelsServerRpc), typeof(int), typeof(int))]
        private static class FinishedJoining
        {
            private static void Postfix()
            {
                try { if (Hosting) Send("player finished joining"); }
                catch (Exception e) { Mod.Log.LogError($"NameRefresh: {e}"); }
            }
        }

        [HarmonyPatch(typeof(StartOfRound), "SetShipReadyToLand")]
        private static class BackInOrbit
        {
            private static void Postfix()
            {
                try { if (Hosting) Send("back in orbit"); }
                catch (Exception e) { Mod.Log.LogError($"NameRefresh: {e}"); }
            }
        }

        [HarmonyPatch(typeof(StartOfRound), "Start")]
        private static class NewShip
        {
            private static void Prefix()
            {
                read.Clear();
                SteamFriends.OnPersonaStateChange -= SteamHasNews; // once, however many ships there have been
                SteamFriends.OnPersonaStateChange += SteamHasNews;
            }
        }
    }
}
