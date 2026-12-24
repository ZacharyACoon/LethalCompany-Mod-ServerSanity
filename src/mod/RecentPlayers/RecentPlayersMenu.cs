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
    ///   Recent Players            Action               Note         Seen
    ///   Name             [slider] (Steam) Kick Ban     [text box]   now
    ///   Other name                (Steam) Kick Unban   [text box]   5m
    ///
    /// The slider is their volume, and only there for players in your game. It has a speaker behind it, and lights up while they talk. The Steam logo opens their profile. Kick and Ban
    /// kick them, and only those buttons do (Zac: a click on the rest of the line does nothing). Kick only works while you host
    /// and the player is in your game.
    ///
    /// It's two lists, one after the other: the players in your game now, from the game's own slots (Presence), and below them
    /// the players from before, from the saved list (RecentPlayersStore).
    /// </summary>
    internal static class RecentPlayersMenu
    {
        private const int MostRecent = 8; // how many players are listed, or everyone in your game if that's more
        private const int LongestName = 22; // characters

        // What a click is called: one of these and the player's Steam ID (or PlayerKey). Kick has their slot before it.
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

            // An empty list has the mark of a voice too, so that PlayerIcons is there to refresh it.
            var lines = CurrentLines().Concat(RecentLines()).DefaultIfEmpty(NoMark + None + PlayerIcons.Voice("0"));
            return MenuFramework.Menus.Header(Columns("Recent Players", "", "Action", "Note", "Seen")) + "\n" + string.Join("\n", lines);
        }

        /// <summary>The players in your game now, straight from their slots. The slider and Kick are for the slot.</summary>
        private static IEnumerable<string> CurrentLines() => Presence.Others().Select(slot =>
        {
            ulong key = Presence.KeyIn(slot);
            string kick = Link(KickId, $"{slot}:{key}", "Kick");
            return Line(key.ToString(), Presence.NameIn(slot), PlayerVolume.Slider(slot, key),
                MenuFramework.Menus.Disabled(kick, !LobbyListing.IsHost || slot == 0), Small(Now));
        });

        /// <summary>The players from before, from the saved list. There is nothing to turn down or kick.</summary>
        private static IEnumerable<string> RecentLines() => Recent().Select(p =>
            Line(p.steamId, p.username, PlayerVolume.None(), MenuFramework.Menus.Disabled(Link(KickId, p.steamId, "Kick")), LastSeen(p, NoOne)));

        private static readonly HashSet<ulong> NoOne = new HashSet<ulong>();

        /// <summary>The saved players who aren't in your game, last seen first: as many as there's room for after those who are.</summary>
        internal static IEnumerable<RecentPlayer> Recent()
        {
            HashSet<ulong> present = Presence.Current();
            return InOrder(Mod.RecentPlayers.Players.Where(p => !IsIn(present, p)), NoOne).Take(Math.Max(0, MostRecent - Presence.Others().Count));
        }

        /// <summary>Who is listed, in order, in which slot, and whether you can kick.</summary>
        private static string State() =>
            LobbyListing.IsHost + string.Concat(Presence.Others().Select(slot => $"\n{slot} {Presence.KeyIn(slot)} {Presence.NameIn(slot)}")) +
            "\n" + string.Concat(Recent().Select(p => $"\n{p.steamId} {p.username}"));

        /// <summary>What the last seen column says.</summary>
        private static string Times() => string.Join("\n", Recent().Select(p => LastSeen(p, NoOne)));

        /// <summary>Shows the section again if someone joined or left since it was read, or a time changed. Called while it's open.</summary>
        internal static void RefreshIfChanged()
        {
            if (State() != shown || Times() != shownTimes) MenuFramework.Menus.Refresh();
        }

        private static string Line(string id, string name, string volume, string kick, string seen) => NoMark + Columns(
            Literal(Cut(name, LongestName)),
            PlayerIcons.Voice(id) + VolumeColumn + volume,
            $"{PlayerIcons.ProfileButton(id)} {kick} {BanLink(id)}",
            PlayerNotes.Box(id),
            seen);

        private const string VolumeColumn = "<pos=29.5%>";

        private static string Columns(string user, string volume, string buttons, string note, string lastSeen) =>
            // The slider is a column of its own, with no header, just before Action (Zac). It reaches up to a space before the
            // next thing that is drawn, so where Action starts sets its width.
            $"{user}{VolumeColumn}{volume}<pos=37%>{buttons}<pos=60%>{note}<pos=87%>{lastSeen}";

        /// <summary>
        /// Ban, or Unban for a banned player. <see cref="ClickBan"/> does what it says. Nothing for a player without a Steam ID
        /// (<see cref="PlayerKey"/>): the game would let them back in, and someone else has their place next time.
        /// </summary>
        internal static string BanLink(string steamId) =>
            !PlayerKey.IsSteam(steamId) ? "" : PlayerList.Banned.Contains(ulong.Parse(steamId)) ? Link(UnbanId, steamId, "Unban") : Link(BanId, steamId, "Ban");

        private static string Link(string action, string steamId, string label) => $"<link=\"{action}{steamId}\">{label}</link>";

        public static void Click(string id)
        {
            if (id.StartsWith(PlayerIcons.ProfileId, StringComparison.Ordinal))
            {
                if (TryRead(id, out _, out ulong player)) OpenProfile(player);
                return;
            }
            if (Time.unscaledTime - changedAt < SecondsWithoutClicks) return;
            changedAt = Time.unscaledTime;
            if (id.StartsWith(KickId, StringComparison.Ordinal)) ClickKick(id);
            else ClickBan(id, Presence.OtherPlayers().Concat(Mod.RecentPlayers.Players));
        }

        /// <summary>Kicks the player in the slot, if it's still the one who was clicked.</summary>
        private static void ClickKick(string id)
        {
            string[] who = id.Substring(KickId.Length).Split(':');
            if (who.Length == 2 && int.TryParse(who[0], out int slot) && ulong.TryParse(who[1], out ulong key) && key != 0 && Presence.KeyIn(slot) == key)
                PlayerFilter.Kick(StartOfRound.Instance.allPlayerScripts[slot], banned: false);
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
            string ago = IsIn(present, player) ? Now : TimeAgo(player.lastSeenUtc);
            return ago == null ? "" : Small(ago);
        }

        private const string Now = "now";

        /// <summary>75% of the username's size. The game's style sets the username to 1.17em, so 75% is 0.8775em.</summary>
        private static string Small(string text) => $"<size=0.8775em>{text}</size>";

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

        /// <summary>"seconds", "5m", "1h" ("3d" past 24 hours), short as Zac asked; null if unknown.</summary>
        internal static string TimeAgo(string isoUtc)
        {
            if (!DateTime.TryParse(isoUtc, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out DateTime seen))
                return null;

            TimeSpan ago = DateTime.UtcNow - seen.ToUniversalTime();
            if (ago.TotalMinutes < 1) return "seconds"; // no number, so an open menu needn't change every second
            if (ago.TotalHours < 1) return $"{(int)ago.TotalMinutes}m";
            if (ago.TotalDays < 1) return $"{(int)ago.TotalHours}h";
            return $"{(int)ago.TotalDays}d";
        }
    }
}
