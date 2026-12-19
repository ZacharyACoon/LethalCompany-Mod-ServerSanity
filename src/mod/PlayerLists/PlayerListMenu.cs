using System;
using System.Collections.Generic;
using System.Linq;

namespace ServerSanity
{
    /// <summary>
    /// A submenu to put recent players on a list and take them off it again, such as the furniture allow list:
    ///
    ///   Recent Players        Seen        Add Permission
    ///   > Name                now         ✓
    ///
    ///   Allowed Players       Seen        Remove Permission
    ///   > Name                5 minutes   X
    ///
    /// Clicking a line moves the player to the other list.
    /// </summary>
    internal class PlayerListMenu
    {
        private const int MostRecent = 6; // how many recent players are listed

        // What a click is called: one of these and the player's Steam ID.
        private const string AddId = "add:";
        private const string RemoveId = "remove:";

        private readonly PlayerList list;
        private readonly string listTitle;
        private readonly (string title, string symbol) add, remove;

        private PlayerListMenu(PlayerList list, string listTitle, (string, string) add, (string, string) remove)
        {
            this.list = list;
            this.listTitle = listTitle;
            this.add = add;
            this.remove = remove;
        }

        public static void OpenFurnitureAllowList() =>
            new PlayerListMenu(PlayerList.FurnitureAllowed, "Allowed Players", ("Add Permission", "✓"), ("Remove Permission", "X"))
                .Open("Furniture Allow List", "Manage which players can move furniture.");

        private void Open(string title, string subtitle) => MenuFramework.Menus.Open(title, subtitle, Content, Click);

        private string Content()
        {
            HashSet<ulong> present = Presence.Current();
            var recent = Mod.RecentPlayers.Players.Where(p => !list.Contains(ulong.Parse(p.steamId)));
            return Table("Recent Players", add, RecentPlayersMenu.InOrder(recent, present).Take(MostRecent), AddId) + "\n\n" +
                   Table(listTitle, remove, RecentPlayersMenu.InOrder(list.Players, present), RemoveId);

            string Table(string title, (string title, string symbol) action, IEnumerable<RecentPlayer> players, string actionId)
            {
                // The framework would add the "> ", but takes it from a name that starts with ">" itself.
                var lines = players.Select(p => $"<link=\"{actionId}{p.steamId}\">" + MenuFramework.Menus.Row(
                    "> " + RecentPlayersMenu.Literal(p.username), RecentPlayersMenu.LastSeen(p, present), action.symbol) + "</link>");
                return $"{MenuFramework.Menus.Header(title, "Seen", action.title)}\n{string.Join("\n", lines.DefaultIfEmpty(RecentPlayersMenu.None))}";
            }
        }

        private void Click(string id)
        {
            string steamId = id.Substring(id.IndexOf(':') + 1);
            if (!ulong.TryParse(steamId, out ulong player)) return;

            if (id.StartsWith(RemoveId, StringComparison.Ordinal)) list.Remove(player);
            else if (id.StartsWith(AddId, StringComparison.Ordinal))
            {
                RecentPlayer recent = Mod.RecentPlayers.Players.FirstOrDefault(p => p.steamId == steamId);
                if (recent == null) return;
                list.Add(recent);
            }
        }
    }
}
