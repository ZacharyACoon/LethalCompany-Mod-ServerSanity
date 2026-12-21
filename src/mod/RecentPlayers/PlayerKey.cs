using GameNetcodeStuff;
using Unity.Netcode;

namespace ServerSanity
{
    /// <summary>
    /// What the player lists know a player by: their Steam ID, or for a player without one (a LAN game, where the game
    /// gives everyone Steam ID 0 and calls them "Player #1" and so on) the number of their place in the game plus one.
    /// Real Steam IDs are far bigger than that, so the two never meet. A player without a Steam ID is only known by that
    /// place: whoever has it in a later LAN game is taken to be the same player, so they can't be banned.
    /// </summary>
    internal static class PlayerKey
    {
        private const ulong MostPlaces = 1000; // no game has more players than this

        /// <summary>Whether this is a real Steam ID.</summary>
        public static bool IsSteam(ulong key) => key > MostPlaces;

        public static bool IsSteam(string key) => ulong.TryParse(key, out ulong id) && IsSteam(id);

        /// <summary>Whether this is a LAN game, where nobody has a Steam ID.</summary>
        public static bool Lan => GameNetworkManager.Instance != null && GameNetworkManager.Instance.disableSteam;

        /// <summary>
        /// The key of the player in this place, with this Steam ID (0 for none). 0 for a player without a Steam ID in a Steam
        /// game: someone who just joined, whose Steam ID hasn't arrived yet.
        /// </summary>
        public static ulong Of(ulong steamId, int place) => steamId != 0 ? steamId : Lan && place >= 0 ? (ulong)place + 1 : 0;

        public static ulong Of(PlayerControllerB player, int place) => Of(player.playerSteamId, place);

        /// <summary>The place of a player without a Steam ID; -1 for a Steam ID.</summary>
        public static int PlaceOf(ulong key) => IsSteam(key) || key == 0 ? -1 : (int)key - 1;

        /// <summary>Whether the player in this place is you. In a LAN game there is no Steam ID to tell by.</summary>
        public static bool IsYou(ulong steamId, int place)
        {
            if (steamId != 0) return Steamworks.SteamClient.IsValid && steamId == Steamworks.SteamClient.SteamId.Value;
            StartOfRound round = StartOfRound.Instance;
            NetworkManager network = NetworkManager.Singleton;
            if (round != null && network != null && round.ClientPlayerList != null &&
                round.ClientPlayerList.TryGetValue(network.LocalClientId, out int yours)) return yours == place;
            PlayerControllerB you = GameNetworkManager.Instance?.localPlayerController;
            if (you != null) return (int)you.playerClientId == place;
            return place == 0 && network != null && network.IsServer; // the host is always in the first place
        }
    }
}
