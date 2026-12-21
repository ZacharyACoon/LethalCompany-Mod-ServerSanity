using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json;

namespace ServerSanity
{
    public class RecentPlayer
    {
        public string steamId;   // stored as string so JSON readers don't lose 64-bit precision
        public string username;
        public string lastSeenUtc;
    }

    /// <summary>
    /// Most-recent-first list of players, saved in its own file:
    /// BepInEx\config\mod_zacharyacoon_server-sanity_recent-players.json. Players without a Steam ID (LAN, see PlayerKey) are
    /// only kept until the game closes (Zac: they are not saved).
    /// </summary>
    internal class RecentPlayersStore
    {
        private const int Capacity = 20; // or everyone in the current lobby, if that's more

        private readonly List<RecentPlayer> players;
        private readonly string path;
        private readonly bool unreadable; // the file is there but couldn't be read: it isn't written over

        // The game re-announces every player each time someone joins; only count
        // each player once per lobby so the order isn't reshuffled.
        private readonly HashSet<ulong> seenThisSession = new HashSet<ulong>();
        private ulong sessionKey;

        public RecentPlayersStore(string folder)
        {
            path = DataFile.PathOf(folder, "recent-players.json");
            List<RecentPlayer> read = null;
            try
            {
                string text = DataFile.Read(path);
                if (text != null) read = JsonConvert.DeserializeObject<List<RecentPlayer>>(text);
            }
            catch (Exception e)
            {
                unreadable = true;
                Mod.Log.LogError($"Could not read {path}, saving no recent players until it's fixed: {e.Message}");
            }
            players = Settings.Valid(read);
            players.RemoveAll(p => !PlayerKey.IsSteam(p.steamId)); // saved by an earlier version
            if (players.Count > Capacity) players.RemoveRange(Capacity, players.Count - Capacity);
        }

        private void Save()
        {
            if (!unreadable) DataFile.Write(path, JsonConvert.SerializeObject(players.Where(p => PlayerKey.IsSteam(p.steamId)).ToList(), Formatting.Indented));
        }

        public IReadOnlyList<RecentPlayer> Players => players;

        /// <summary>Records a player. Returns true if the list changed.</summary>
        public bool Encounter(ulong steamId, string username, ulong session)
        {
            if (steamId == 0) return false; // LAN / no Steam

            if (session != sessionKey)
            {
                sessionKey = session;
                seenThisSession.Clear();
            }
            if (!seenThisSession.Add(steamId)) return false;

            string id = steamId.ToString();
            players.RemoveAll(p => p.steamId == id);
            players.Insert(0, new RecentPlayer
            {
                steamId = id,
                username = string.IsNullOrEmpty(username) ? "Unknown" : username,
                lastSeenUtc = DateTime.UtcNow.ToString("o"),
            });
            // The oldest go first, but nobody who is still in this lobby: there can be more of them than the capacity, and others
            // who came and went since are ahead of them.
            for (int i = players.Count - 1; i >= 0 && players.Count > Capacity; i--)
                if (!ulong.TryParse(players[i].steamId, out ulong old) || !seenThisSession.Contains(old)) players.RemoveAt(i);

            Save();
            return true;
        }

        /// <summary>
        /// Records that these players just left (or that you left them): last seen becomes now and
        /// they move to the front, keeping their order. They count as new again if they rejoin this lobby.
        /// Returns true if the list changed.
        /// </summary>
        public bool Left(ICollection<ulong> steamIds)
        {
            var moved = new List<RecentPlayer>();
            string now = DateTime.UtcNow.ToString("o");
            foreach (RecentPlayer p in players)
            {
                if (!ulong.TryParse(p.steamId, out ulong id) || !steamIds.Contains(id)) continue;
                p.lastSeenUtc = now;
                moved.Add(p);
            }
            foreach (ulong id in steamIds) seenThisSession.Remove(id);
            if (moved.Count == 0) return false;

            players.RemoveAll(moved.Contains);
            players.InsertRange(0, moved);
            Save();
            return true;
        }
    }
}
