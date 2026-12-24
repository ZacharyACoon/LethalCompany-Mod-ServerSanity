using System;
using System.Collections.Generic;
using System.Linq;
using GameNetcodeStuff;

namespace ServerSanity
{
    /// <summary>
    /// Who is in your current game right now, by their slot (their index in StartOfRound.allPlayerScripts, which is also what
    /// the game goes by for their voice). Kept by the game's own events of players joining and leaving (see Patches.cs), which
    /// run on the host and on every other player's PC.
    ///
    /// Not by the game's list of players in the Esc menu (Zac): the game writes everyone who enters the Steam lobby over the
    /// last player in it, also if they never get into the game. The Steam lobby's members aren't players in the game either.
    /// </summary>
    internal static class Presence
    {
        // The key (PlayerKey) of the player in each slot. A slot whose player has just joined isn't here until their Steam ID
        // arrives: until then the game still has the Steam ID of the slot's last player.
        private static readonly SortedDictionary<int, ulong> slots = new SortedDictionary<int, ulong>();
        private static StartOfRound game; // the one the slots are of

        private static void ForgetOtherGame()
        {
            if (ReferenceEquals(game, StartOfRound.Instance)) return;
            game = StartOfRound.Instance;
            slots.Clear();
        }

        private static PlayerControllerB PlayerIn(int slot)
        {
            PlayerControllerB[] all = StartOfRound.Instance != null ? StartOfRound.Instance.allPlayerScripts : null;
            return all != null && slot >= 0 && slot < all.Length ? all[slot] : null;
        }

        /// <summary>The key of the player in this slot; 0 if there is none, or their Steam ID isn't known yet.</summary>
        public static ulong KeyIn(int slot)
        {
            ForgetOtherGame();
            PlayerControllerB p = PlayerIn(slot);
            return p != null && (p.isPlayerControlled || p.isPlayerDead) && slots.TryGetValue(slot, out ulong key) ? key : 0;
        }

        /// <summary>The slots of the other players in your game, in order.</summary>
        public static List<int> Others()
        {
            ForgetOtherGame();
            return slots.Keys.Where(slot => KeyIn(slot) != 0 && !PlayerKey.IsYou(slot)).ToList();
        }

        /// <summary>The other players in your game, in the order of their slots.</summary>
        public static List<RecentPlayer> OtherPlayers()
        {
            string now = DateTime.UtcNow.ToString("o");
            return Others().Select(slot => new RecentPlayer { steamId = KeyIn(slot).ToString(), username = NameIn(slot), lastSeenUtc = now }).ToList();
        }

        public static string NameIn(int slot) => PlayerIn(slot)?.playerUsername;

        /// <summary>The keys of everyone in your current game, alive or dead, with you.</summary>
        public static HashSet<ulong> Current()
        {
            ForgetOtherGame();
            return new HashSet<ulong>(slots.Keys.Select(KeyIn).Where(key => key != 0));
        }

        /// <summary>It's now known who is in this slot. Can be told more than once.</summary>
        public static void Joined(int slot, ulong key)
        {
            ForgetOtherGame();
            if (key == 0 || PlayerIn(slot) == null) return;
            if (slots.TryGetValue(slot, out ulong before) && before != key) Left(slot);
            slots[slot] = key;
            if (PlayerKey.IsYou(slot) || PlayerKey.IsYourSteamId(key)) return; // you aren't in your own recent players

            GameNetworkManager gnm = GameNetworkManager.Instance;
            ulong session = gnm != null && gnm.currentLobby.HasValue ? gnm.currentLobby.Value.Id.Value : 0;
            string name = NameIn(slot);
            if (Mod.RecentPlayers.Encounter(key, name, session)) PlayerList.Seen(key, name);
        }

        /// <summary>The player in this slot left, was kicked or lost their connection: last seen is now.</summary>
        public static void Left(int slot)
        {
            ForgetOtherGame();
            if (!slots.TryGetValue(slot, out ulong key)) return;
            slots.Remove(slot);
            Mod.RecentPlayers.Left(new[] { key });
            PlayerList.Seen(key);
        }

        /// <summary>You left: everyone you were playing with was last seen now.</summary>
        public static void YouLeft()
        {
            var keys = new HashSet<ulong>(slots.Values);
            slots.Clear();
            Mod.RecentPlayers.Left(keys);
            foreach (ulong key in keys) PlayerList.Seen(key);
            PlayerList.EndSession();
        }
    }
}
