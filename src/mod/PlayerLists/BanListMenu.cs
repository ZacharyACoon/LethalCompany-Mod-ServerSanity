using System;
using System.Collections.Generic;
using System.Linq;

namespace ServerSanity
{
    /// <summary>
    /// The [Ban List] submenu, last seen first:
    ///
    ///   User          Seen        Action    Note
    ///   Name          5 minutes   [Unban]   [text box]
    ///   Other name    3 days      [Ban]     [text box]
    ///
    /// Someone unbanned here stays listed, in the same place and with [Ban] to undo it, until you leave the menu.
    /// </summary>
    internal class BanListMenu
    {
        private const int LongestName = 26; // characters

        // Who was banned when the menu was opened.
        private readonly List<RecentPlayer> players = RecentPlayersMenu.InOrder(PlayerList.Banned.Players, Presence.Current()).ToList();

        public static void Open()
        {
            var menu = new BanListMenu();
            MenuFramework.Menus.Open("Ban List", "These players will not be allowed to join your lobbies.", menu.Content, menu.Click);
        }

        private string Content()
        {
            HashSet<ulong> present = Presence.Current();
            var lines = players.Select(p => RecentPlayersMenu.NoMark + Columns(
                RecentPlayersMenu.Literal(RecentPlayersMenu.Cut(p.username, LongestName)),
                RecentPlayersMenu.LastSeen(p, present),
                RecentPlayersMenu.BanLink(p.steamId),
                PlayerNotes.Box(p.steamId))).DefaultIfEmpty(RecentPlayersMenu.None);
            return MenuFramework.Menus.Header(Columns("User", "Seen", "Action", "Note")) + "\n" + string.Join("\n", lines);
        }

        /// <summary>One row. A letter is about 1.3% of the menu's width.</summary>
        private static string Columns(string user, string lastSeen, string action, string note) =>
            $"{user}<pos=36%>{lastSeen}<pos=50%>{action}<pos=61%>{note}";

        private void Click(string id) => RecentPlayersMenu.ClickBan(id, players);
    }
}
