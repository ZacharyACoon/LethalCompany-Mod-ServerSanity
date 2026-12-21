using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;
using UnityEngine;

namespace ServerSanity
{
    /// <summary>
    /// The Recent Players section, straight in the framework's menu:
    ///
    ///   Recent Players   Action                                Note         Seen
    ///   Name             [slider] (Steam) Kick Ban         [text box]   now
    ///   Other name       [slider] (Steam) Kick Unban       [text box]   5 minutes
    ///
    /// The slider is their volume. It has a speaker behind it, and lights up while they talk. The Steam logo opens their profile. Kick and Ban
    /// kick them, and only those buttons do (Zac: a click on the rest of the line does nothing). Kick only works while you host
    /// and the player is in your game.
    /// </summary>
    internal static class RecentPlayersMenu
    {
        private const int MostRecent = 8; // how many players are listed, or everyone in your game if that's more
        private const int LongestName = 22; // characters

        // What a click is called: one of these and the player's Steam ID (or PlayerKey).
        private const string KickId = "kick:";
        private const string BanId = "ban:";
        private const string UnbanId = "unban:";

        // The framework puts "> " in front of every line with something to click, unless the line starts with one. This is
        // one that can't be seen and takes no room.
        internal const string NoMark = "<alpha=#00><size=1%>> </size><alpha=#FF>";

        // Clicks don't count right after another click, or after players moved because someone joined or left: the mouse
        // may then be on a different player than the one that was meant.
        private const float SecondsWithoutClicks = 0.5f;
        private static float changedAt = -SecondsWithoutClicks;

        private static string shown, shownTimes; // the State and Times when the section was last read

        /// <summary>The section, read each time it's shown.</summary>
        public static string Content()
        {
            string state = State();
            if (state != shown) changedAt = Time.unscaledTime;
            shown = state;
            shownTimes = Times();

            HashSet<ulong> present = Presence.Current();
            // An empty list has the mark of a voice too, so that PlayerIcons is there to refresh it.
            var lines = Listed(present).Select(p => Line(p, present)).DefaultIfEmpty(NoMark + None + PlayerIcons.Voice("0"));
            return MenuFramework.Menus.Header(Columns("Recent Players", "Action", "", "Note", "Seen")) + "\n" + string.Join("\n", lines);
        }

        internal static IEnumerable<RecentPlayer> Listed(HashSet<ulong> present) =>
            InOrder(Mod.RecentPlayers.Players, present).Take(Math.Max(MostRecent, Mod.RecentPlayers.Players.Count(p => IsIn(present, p))));

        /// <summary>Who is listed, in order, and who of them is in your game, can be kicked, and has a volume.</summary>
        private static string State()
        {
            HashSet<ulong> present = Presence.Current();
            return LobbyListing.IsHost + string.Concat(Listed(present).Select(p => $"\n{p.steamId} {IsIn(present, p)} {PlayerVolume.CanChange(p.steamId)} {p.username}"));
        }

        /// <summary>What the last seen column says.</summary>
        private static string Times()
        {
            HashSet<ulong> present = Presence.Current();
            return string.Join("\n", Listed(present).Select(p => LastSeen(p, present)));
        }

        /// <summary>Shows the section again if someone joined or left since it was read, or a time changed. Called while it's open.</summary>
        internal static void RefreshIfChanged()
        {
            if (State() != shown || Times() != shownTimes) MenuFramework.Menus.Refresh();
        }

        private static string Line(RecentPlayer player, HashSet<ulong> present)
        {
            string id = player.steamId;
            return NoMark + Columns(
                Literal(Cut(player.username, LongestName)),
                PlayerIcons.Voice(id) + VolumeColumn + PlayerVolume.Slider(id),
                $"{PlayerIcons.ProfileButton(id)} {KickButton(id, present)} {BanLink(id)}",
                PlayerNotes.Box(id),
                LastSeen(player, present));
        }

        private const string VolumeColumn = "<pos=29.5%>";

        private static string Columns(string user, string volume, string buttons, string note, string lastSeen) =>
            // The buttons follow the slider in the same column, a space after it (Zac). The slider reaches up to a space before
            // the next thing that is drawn, so the gap before the buttons sets its width.
            $"{user}{VolumeColumn}{volume}<space=4em>{buttons}<pos=60%>{note}<pos=87%>{lastSeen}";

        private static bool CanKick(string steamId, HashSet<ulong> present) => LobbyListing.IsHost && present.Contains(ulong.Parse(steamId));

        /// <summary>Kick, dimmed unless you host and the player is in your game. <see cref="ClickKickOrBan"/> does it.</summary>
        internal static string KickButton(string steamId, HashSet<ulong> present) =>
            MenuFramework.Menus.Disabled(Link(KickId, steamId, "Kick"), !CanKick(steamId, present));

        /// <summary>
        /// Ban, or Unban for a banned player. <see cref="ClickBan"/> does what it says. Nothing for a player without a Steam ID
        /// (<see cref="PlayerKey"/>): the game would let them back in, and someone else has their place next time.
        /// </summary>
        internal static string BanLink(string steamId) =>
            !PlayerKey.IsSteam(steamId) ? "" : PlayerList.Banned.Contains(ulong.Parse(steamId)) ? Link(UnbanId, steamId, "Unban") : Link(BanId, steamId, "Ban");

        private static string Link(string action, string steamId, string label) => $"<link=\"{action}{steamId}\">{label}</link>";

        public static void Click(string id)
        {
            if (!TryRead(id, out string action, out ulong player)) return;
            if (action == PlayerIcons.ProfileId)
            {
                OpenProfile(player);
                return;
            }
            if (Time.unscaledTime - changedAt < SecondsWithoutClicks) return;
            changedAt = Time.unscaledTime;
            ClickKickOrBan(id, Mod.RecentPlayers.Players);
        }

        internal static void ClickKickOrBan(string id, IEnumerable<RecentPlayer> players)
        {
            if (!TryRead(id, out string action, out ulong player)) return;
            if (action == KickId) PlayerFilter.Kick(player, banned: false);
            else ClickBan(id, players);
        }

        /// <summary>Bans or unbans one of these players, if that is what was clicked.</summary>
        internal static void ClickBan(string id, IEnumerable<RecentPlayer> players)
        {
            if (!TryRead(id, out string action, out ulong player)) return;
            if (action == UnbanId) PlayerList.Banned.Remove(player);
            else if (action == BanId && PlayerKey.IsSteam(player))
            {
                RecentPlayer banned = players.FirstOrDefault(p => p.steamId == player.ToString());
                if (banned == null) return;
                PlayerList.Banned.Add(banned);
                PlayerFilter.Kick(player, banned: true);
            }
        }

        /// <summary>Splits what a click is called.</summary>
        private static bool TryRead(string id, out string action, out ulong player)
        {
            int end = id.IndexOf(':') + 1;
            action = id.Substring(0, end);
            return ulong.TryParse(id.Substring(end), out player);
        }

        /// <summary>A username short enough for its column.</summary>
        internal static string Cut(string username, int longest) =>
            username == null || username.Length <= longest ? username : username.Substring(0, longest - 3) + "...";

        /// <summary>What an empty list shows.</summary>
        internal static string None => MenuFramework.Menus.Disabled("...");

        /// <summary>The players in your current game first, then the rest; each group last seen first.</summary>
        internal static IEnumerable<RecentPlayer> InOrder(IEnumerable<RecentPlayer> players, HashSet<ulong> present) =>
            players.OrderByDescending(p => IsIn(present, p)).ThenByDescending(p => p.lastSeenUtc, StringComparer.Ordinal);

        private static bool IsIn(HashSet<ulong> present, RecentPlayer p) => ulong.TryParse(p.steamId, out ulong id) && present.Contains(id);

        /// <summary>"now" for a player in your current game, else how long ago; empty if unknown.</summary>
        internal static string LastSeen(RecentPlayer player, HashSet<ulong> present)
        {
            string ago = IsIn(present, player) ? "now" : TimeAgo(player.lastSeenUtc);
            // 75% of the username's size. The game's style sets the username to 1.17em, so 75% is 0.8775em.
            return ago == null ? "" : $"<size=0.8775em>{ago}</size>";
        }

        /// <summary>Shows a username literally, even if it contains rich-text tags.</summary>
        internal static string Literal(string s) =>
            "<noparse>" + Regex.Replace(s ?? "", "</?noparse>", "", RegexOptions.IgnoreCase) + "</noparse>";

        /// <summary>Opens a player's Steam profile: in the Steam overlay, or if that's off, in Steam's own window. Never in a web browser.</summary>
        private static void OpenProfile(ulong id)
        {
            if (!PlayerKey.IsSteam(id)) return;
            try
            {
                if (Steamworks.SteamClient.IsValid && Steamworks.SteamUtils.IsOverlayEnabled)
                {
                    Steamworks.SteamFriends.OpenUserOverlay(id, "steamid");
                    return;
                }
            }
            catch (Exception e)
            {
                Mod.Log.LogWarning($"Steam overlay unavailable: {e.Message}");
            }
            Application.OpenURL("steam://url/SteamIDPage/" + id);
        }

        /// <summary>"seconds", "5 minutes", "1 hour" ("3 days" past 24 hours); null if unknown.</summary>
        internal static string TimeAgo(string isoUtc)
        {
            if (!DateTime.TryParse(isoUtc, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out DateTime seen))
                return null;

            TimeSpan ago = DateTime.UtcNow - seen.ToUniversalTime();
            if (ago.TotalMinutes < 1) return "seconds"; // no number, so an open menu needn't change every second
            if (ago.TotalHours < 1) return Plural((int)ago.TotalMinutes, "minute");
            if (ago.TotalDays < 1) return Plural((int)ago.TotalHours, "hour");
            return Plural((int)ago.TotalDays, "day");
        }

        private static string Plural(int n, string unit) => $"{n} {unit}{(n == 1 ? "" : "s")}";
    }
}
