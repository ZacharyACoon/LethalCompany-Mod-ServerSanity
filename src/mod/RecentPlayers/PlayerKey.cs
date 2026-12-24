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

        public static bool IsYourSteamId(ulong key) => Steamworks.SteamClient.IsValid && key == Steamworks.SteamClient.SteamId.Value;

        /// <summary>Whether the player in this place is you. Not told by Steam ID: a LAN game has none, and a second copy of the game on your
        /// account has yours.</summary>
        public static bool IsYou(int place)
        {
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
