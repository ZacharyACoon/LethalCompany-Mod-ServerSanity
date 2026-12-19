using System;
using System.Collections.Generic;

namespace ServerSanity
{
    /// <summary>A list of players picked in a <see cref="PlayerListMenu"/>, saved with the settings.</summary>
    internal class PlayerList
    {
        /// <summary>The players who may move furniture while it's locked.</summary>
        public static PlayerList FurnitureAllowed { get; private set; }

        /// <summary>The players who can't join while the player filter is on.</summary>
        public static PlayerList Banned { get; private set; }

        private readonly List<RecentPlayer> players; // the one in the settings

        public static void Init()
        {
            FurnitureAllowed = new PlayerList(Mod.Settings.FurnitureAllowedPlayers);
            Banned = new PlayerList(Mod.Settings.BannedPlayers);
        }

        /// <summary>A player joined or left: keeps last seen, and their name if it's known, up to date in every list.</summary>
        public static void Seen(ulong steamId, string username = null)
        {
            foreach (PlayerList list in new[] { FurnitureAllowed, Banned })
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

        public void Add(RecentPlayer player)
        {
            if (Contains(ulong.Parse(player.steamId))) return;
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
            if (players.RemoveAll(p => p.steamId == steamId.ToString()) > 0) Mod.Settings.Save();
        }

        private RecentPlayer Find(ulong steamId) => players.Find(p => p.steamId == steamId.ToString());
    }
}
