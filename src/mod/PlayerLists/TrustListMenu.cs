using System.Collections.Generic;
using System.Linq;

namespace ServerSanity
{
    /// <summary>
    /// The Trust List: the players whose actions don't wait for the host's approval (see HostApproval).
    ///
    ///   All Trusted Players   Seen        Trust
    ///   Name                  5m          ( ) Untrusted ( ) This Lobby (*) Trusted
    ///
    /// Only the trusted players, for this lobby or always (Zac). Trusted is saved; This Lobby lasts until you leave the game.
    /// </summary>
    internal static class TrustListMenu
    {
        private const int LongestName = 20; // characters
        private const string PermanentId = "trust:permanent:"; // and the player's Steam ID
        private const string SessionId = "trust:session:";
        private const string UntrustedId = "trust:none:";

        public static void Open() => MenuFramework.Menus.Open("Trust List", "Manage trust to perform actions.", Content, Click);

        private static string Content()
        {
            HashSet<ulong> present = Presence.Current();
            return Table("All Trusted Players", RecentPlayersMenu.InOrder(PlayerList.Trusted.PlayersWithSession, present));

            string Table(string title, IEnumerable<RecentPlayer> players)
            {
                var lines = players.Select(p => RecentPlayersMenu.NoMark + Columns(
                    RecentPlayersMenu.Literal(RecentPlayersMenu.Cut(p.username, LongestName)), RecentPlayersMenu.LastSeen(p, present), Options(p.steamId)));
                return MenuFramework.Menus.Header(Columns(title, "Seen", "Trust")) + "\n" + string.Join("\n", lines.DefaultIfEmpty(RecentPlayersMenu.None));
            }
        }

        private static string Options(string steamId)
        {
            ulong player = ulong.Parse(steamId);
            bool permanent = PlayerList.Trusted.Contains(player), session = !permanent && PlayerList.Trusted.ContainsForSession(player);
            // A player without a Steam ID is only known by their place in the game, which someone else has next time.
            string always = PlayerKey.IsSteam(player) ? " " + Radio(PermanentId + steamId, permanent, "Trusted") : "";
            return $"{Radio(UntrustedId + steamId, !permanent && !session, "Untrusted")} {Radio(SessionId + steamId, session, "This Lobby")}{always}";
        }

        private static string Radio(string id, bool on, string label) => $"<link=\"{id}\">({(on ? "*" : " ")}) {label}</link>";

        /// <summary>One row. A letter is about 1.3% of the menu's width.</summary>
        private static string Columns(string user, string lastSeen, string trust) => $"{user}<pos=28%>{lastSeen}<pos=42%>{trust}";

        private static void Click(string id)
        {
            string prefix = new[] { PermanentId, SessionId, UntrustedId }.FirstOrDefault(id.StartsWith);
            if (prefix == null || !ulong.TryParse(id.Substring(prefix.Length), out ulong steam)) return;
            string steamId = steam.ToString();
            RecentPlayer player = Mod.RecentPlayers.Players.Concat(PlayerList.Trusted.PlayersWithSession).Concat(Presence.OtherPlayers()).FirstOrDefault(p => p.steamId == steamId);
            if (player == null || prefix == PermanentId && !PlayerKey.IsSteam(steam)) return;
            if (prefix == PermanentId) PlayerList.Trusted.Add(player);
            else if (prefix == SessionId) PlayerList.Trusted.AddForSession(player);
            else PlayerList.Trusted.Remove(steam);
        }
    }
}
