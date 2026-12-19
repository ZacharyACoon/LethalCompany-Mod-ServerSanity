using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using GameNetcodeStuff;
using HarmonyLib;

namespace ServerSanity
{
    /// <summary>
    /// What happens when a player is caught cheating: it's in the BepInEx log, with cheat_detection_log_to_chat on also in
    /// your own chat, and with cheat_detection_auto_ban on they're banned, with the cheat added to your note about them. In
    /// someone else's game, nobody is banned or kicked.
    /// </summary>
    internal static class Detections
    {
        private const string Between = ", "; // notes are a single line

        private static readonly MethodInfo AddChatMessage = AccessTools.Method(typeof(HUDManager), "AddChatMessage");

        private static StartOfRound round; // the game these players are in
        private static readonly HashSet<PlayerControllerB> toKick = new HashSet<PlayerControllerB>();

        /// <param name="player">Null: in someone else's game, where it isn't always known who it was.</param>
        /// <param name="cheat">For the note, such as "cheat remote rpc.turret.disable".</param>
        /// <param name="what">What they did, for you to read.</param>
        /// <param name="away">How far away that was. Not always the same, so it doesn't count as something else they did.</param>
        /// <param name="detail">Shown after the cheat in the detection log, such as "27 m/s".</param>
        /// <param name="blocked">Whether it can be stopped, for a host.</param>
        /// <param name="acts">False: only told and logged, never a kick or ban, such as item sorting that is allowed.</param>
        internal static void Add(PlayerControllerB player, string cheat, string what, string away = "", bool blocked = true, string detail = null,
            bool acts = true)
        {
            // Every time, also when a cheat sends the same thing all the time.
            {
                string did = blocked && LobbyListing.IsHost ? "Blocked" : "Detected";
                string name = player != null ? player.playerUsername : "someone";
                // Where the ship is, as item sorting and teleporting mods are used there.
                StartOfRound round = StartOfRound.Instance;
                string where = round != null && round.inShipPhase ? "in orbit" : Reach.AtCompany ? "at company" : null;
                if (where != null) detail = detail != null ? $"{detail} {where}" : where;
                string at = where != null ? $" ({where})" : "";
                Mod.Log.LogWarning($"{did} {name}{(player != null ? $" ({player.playerSteamId})" : "")}: {what}{away}{at} ({cheat}).");
                Chat($"{did} {name}: {what}{away}{at}.");
                string id = player != null ? SteamId(player) : null;
                bool bans = acts && Mod.Settings.CheatDetectionAutoBan && LobbyListing.IsHost && id != null;
                bool kicks = acts && Mod.Settings.CheatDetectionAutoKick && LobbyListing.IsHost && id != null;
                DetectionLog.Add(id, name, cheat, detail, bans ? "banned" : kicks ? "kicked" : did == "Blocked" ? "blocked" : "none");
            }
            if (!acts || !LobbyListing.IsHost || player == null) return;
            if (Mod.Settings.CheatDetectionAutoBan) Ban(player, cheat);
            else if (Mod.Settings.CheatDetectionAutoKick && SteamId(player) != null && toKick.Add(player))
            {
                Mod.Log.LogWarning($"Kicking {player.playerUsername} ({player.playerSteamId}): {cheat}.");
                Chat($"Kicked {player.playerUsername}: {cheat}.");
            }
        }

        /// <summary>Only in your own chat.</summary>
        private static void Chat(string message)
        {
            if (Mod.Settings.CheatDetectionLogToChat) AddChatMessage?.Invoke(HUDManager.Instance, new object[] { message, "", -1, false });
        }

        /// <summary>
        /// Null if it isn't known. Someone who just joined has the Steam ID of the slot's last player until their own arrives,
        /// so that player must still be in the game.
        /// </summary>
        private static string SteamId(PlayerControllerB player) =>
            player.playerSteamId != 0 && Presence.Current().Contains(player.playerSteamId) ? player.playerSteamId.ToString() : null;

        private static void Ban(PlayerControllerB player, string cheat)
        {
            string id = SteamId(player);
            if (id == null)
            {
                Mod.Log.LogWarning($"Can't ban {player.playerUsername}: their Steam ID isn't known.");
                return;
            }

            string note = PlayerNotes.Get(id);
            if (string.IsNullOrWhiteSpace(note)) PlayerNotes.Set(id, cheat);
            else if (!note.Split(new[] { Between }, StringSplitOptions.None).Contains(cheat)) PlayerNotes.Set(id, note + Between + cheat);

            PlayerList.Banned.Add(new RecentPlayer { steamId = id, username = player.playerUsername, lastSeenUtc = DateTime.UtcNow.ToString("o") });
            if (!toKick.Add(player)) return;
            Mod.Log.LogWarning($"Banned {player.playerUsername} ({id}): {cheat}.");
            Chat($"Banned {player.playerUsername}: {cheat}.");
        }

        /// <summary>Kicks later than the ban: not while the game is still handling what the player sent.</summary>
        [HarmonyPatch(typeof(StartOfRound), "Update")]
        private static class Tick
        {
            private static void Postfix(StartOfRound __instance)
            {
                if (round != __instance)
                {
                    round = __instance;
                    toKick.Clear();
                }
                if (toKick.Count == 0) return;
                PlayerControllerB[] players = toKick.ToArray();
                toKick.Clear();
                foreach (PlayerControllerB player in players)
                    PlayerFilter.Kick(player.playerSteamId, banned: PlayerList.Banned.Contains(player.playerSteamId));
            }
        }
    }
}
