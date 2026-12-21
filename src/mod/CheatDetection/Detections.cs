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
    /// your own chat. With cheat_detection_auto_ban on they are banned once they are detected 3 times in 60 seconds (see the
    /// settings), with the cheat added to your note about them. In
    /// someone else's game, nobody is banned or kicked.
    /// </summary>
    internal static class Detections
    {
        private const string Between = ", "; // notes are a single line

        private static readonly MethodInfo AddChatMessage = AccessTools.Method(typeof(HUDManager), "AddChatMessage");

        /// <summary>
        /// "Disable" (Zac): off for this lobby only (the clock), never saved and on again in the next game; or off for good
        /// (cheat_detection_disabled).
        /// </summary>
        internal static bool OffThisLobby;

        internal static bool Off => OffThisLobby || Mod.Settings.CheatDetectionDisabled;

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
            if (Off) return;
            bool enough;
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
                enough = acts && LobbyListing.IsHost && player != null && Counted(player);
                // Also players without a Steam ID (Zac): they're kicked, and only can't be put on the ban list.
                bool bans = enough && Mod.Settings.CheatDetectionAutoBan && id != null;
                bool kicks = enough && (Mod.Settings.CheatDetectionAutoKick || Mod.Settings.CheatDetectionAutoBan);
                DetectionLog.Add(id, name, cheat, detail, bans ? "banned" : kicks ? "kicked" : did == "Blocked" ? "blocked" : "none");
            }
            if (!enough) return;
            if (Mod.Settings.CheatDetectionAutoBan) Ban(player, cheat);
            else if (Mod.Settings.CheatDetectionAutoKick && toKick.Add(player))
            {
                Mod.Log.LogWarning($"Kicking {player.playerUsername} ({player.playerSteamId}): {cheat}.");
                Chat($"Kicked {player.playerUsername}: {cheat}.");
            }
        }

        // When each player was detected lately, for kicks and bans: only after several detections in a short time (Zac).
        private static readonly Dictionary<PlayerControllerB, Queue<float>> recent = new Dictionary<PlayerControllerB, Queue<float>>();

        /// <summary>Counts this detection; whether there were enough lately to kick or ban.</summary>
        private static bool Counted(PlayerControllerB player)
        {
            float now = UnityEngine.Time.realtimeSinceStartup;
            if (!recent.TryGetValue(player, out Queue<float> times)) recent[player] = times = new Queue<float>();
            times.Enqueue(now);
            while (times.Count > 0 && now - times.Peek() > Mod.Settings.CheatDetectionKickBanSeconds) times.Dequeue();
            return times.Count >= Math.Max(1, Mod.Settings.CheatDetectionKickBanDetections);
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
                // A LAN player, or one whose Steam ID hasn't arrived yet: nothing lasting to ban, so only kicked.
                Mod.Log.LogWarning($"Can't ban {player.playerUsername}: their Steam ID isn't known. Kicking them instead.");
                if (toKick.Add(player)) Chat($"Kicked {player.playerUsername}: {cheat}.");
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
                    OffThisLobby = false;
                    toKick.Clear();
                    recent.Clear();
                }
                if (toKick.Count == 0) return;
                PlayerControllerB[] players = toKick.ToArray();
                toKick.Clear();
                foreach (PlayerControllerB player in players)
                    PlayerFilter.Kick(player, banned: player.playerSteamId != 0 && PlayerList.Banned.Contains(player.playerSteamId));
            }
        }
    }
}
