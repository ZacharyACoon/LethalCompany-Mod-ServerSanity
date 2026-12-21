using System;
using System.Collections.Generic;
using System.Linq;

namespace ServerSanity
{
    /// <summary>A list of players, saved with the settings, and players added only until you leave the game.</summary>
    internal class PlayerList
    {
        /// <summary>The players who don't need the host's approval (see HostApproval), picked in the Trust List.</summary>
        public static PlayerList Trusted { get; private set; }

        private static PlayerList[] All => new[] { Trusted, Banned };

        /// <summary>The players who can't join while the player filter is on.</summary>
        public static PlayerList Banned { get; private set; }

        private readonly List<RecentPlayer> players; // the one in the settings
        private readonly List<RecentPlayer> session = new List<RecentPlayer>(); // only until you leave the game, never saved

        public static void Init()
        {
            Trusted = new PlayerList(Mod.Settings.TrustedPlayers);
            Banned = new PlayerList(Mod.Settings.BannedPlayers);
        }

        /// <summary>A player joined or left: keeps last seen, and their name if it's known, up to date in every list.</summary>
        public static void Seen(ulong steamId, string username = null)
        {
            foreach (PlayerList list in All)
            {
                RecentPlayer player = list.Find(steamId);
                if (player == null) continue;
                player.lastSeenUtc = DateTime.UtcNow.ToString("o");
                if (!string.IsNullOrEmpty(username)) player.username = username;
                Mod.Settings.Save();
            }
        }

        private PlayerList(List<RecentPlayer> players) => this.players = players;

        public IEnumerable<RecentPlayer> Players => players;

        public bool Contains(ulong steamId) => Find(steamId) != null;

        /// <summary>Allowed only until you leave the game.</summary>
        public bool ContainsForSession(ulong steamId) => session.Exists(p => p.steamId == steamId.ToString());

        public IEnumerable<RecentPlayer> PlayersWithSession => players.Concat(session);

        public void AddForSession(RecentPlayer player)
        {
            ulong steamId = ulong.Parse(player.steamId);
            if (ContainsForSession(steamId)) return;
            Remove(steamId);
            session.Add(player);
        }

        /// <summary>You left the game.</summary>
        public static void EndSession()
        {
            foreach (PlayerList list in All) list.session.Clear();
        }

        /// <summary>Host only: whether the player with this connection is on the list.</summary>
        public bool ContainsClient(ulong clientId)
        {
            StartOfRound round = StartOfRound.Instance;
            if (round == null || !round.ClientPlayerList.TryGetValue(clientId, out int player)) return false;
            // Someone who just joined has the Steam ID of the slot's last player until their own arrives, so that
            // player must still be in the game.
            ulong steamId = PlayerKey.Of(round.allPlayerScripts[player], player);
            if (steamId == 0) return false;
            return (Contains(steamId) || ContainsForSession(steamId)) && Presence.Current().Contains(steamId);
        }

        public void Add(RecentPlayer player)
        {
            if (Contains(ulong.Parse(player.steamId))) return;
            session.RemoveAll(p => p.steamId == player.steamId);
            players.Add(new RecentPlayer
            {
                steamId = player.steamId,
                username = player.username,
                lastSeenUtc = player.lastSeenUtc,
            });
            Mod.Settings.Save();
        }

        public void Remove(ulong steamId)
        {
            session.RemoveAll(p => p.steamId == steamId.ToString());
            if (players.RemoveAll(p => p.steamId == steamId.ToString()) > 0) Mod.Settings.Save();
        }

        private RecentPlayer Find(ulong steamId) => players.Find(p => p.steamId == steamId.ToString());
    }
}
