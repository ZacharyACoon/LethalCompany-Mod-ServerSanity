using System;
using System.Text;
using GameNetcodeStuff;
using HarmonyLib;
using Unity.Netcode;

namespace ServerSanity
{
    /// <summary>
    /// Host only: with the filter_players setting on, players on the ban list can't join. A player who is in the
    /// game when they're banned is kicked, whatever the setting is.
    ///
    /// Game code (GameNetworkManager of the installed game, checked): a joining player first enters the Steam lobby, then
    /// connects to the host and sends "game version,Steam ID". ConnectionApproval reads the same text to refuse players
    /// who were kicked.
    /// </summary>
    internal static class PlayerFilter
    {
        private const string Message = "Banned."; // to a banned player who tries to join; the unmodded game shows it
        private const string BannedMessage = "Kicked."; // to a player who is banned while in the game
        private const string KickedMessage = "You were kicked."; // they can join again

        private static bool IsBanned(ulong steamId) => Mod.Settings.FilterPlayers && PlayerList.Banned.Contains(steamId);

        /// <summary>Refuses the join if the player is banned. Called from ConnectionApprovalPatch.</summary>
        internal static bool Refuse(NetworkManager.ConnectionApprovalRequest request, NetworkManager.ConnectionApprovalResponse response)
        {
            string[] sent = Encoding.ASCII.GetString(request.Payload ?? new byte[0]).Split(',');
            if (sent.Length < 2 || !ulong.TryParse(sent[1], out ulong steamId) || !IsBanned(steamId)) return false;
            response.Approved = false;
            response.Reason = Message;
            Mod.Log.LogInfo($"Refused a join: {steamId} is on the ban list.");
            return true;
        }

        /// <summary>
        /// Disconnects a player who is in the game you host. Like the game's own StartOfRound.KickPlayer, but that one also
        /// refuses the player until you host again, so unbanning them wouldn't let them back in.
        /// </summary>
        internal static void Kick(ulong steamId, bool banned)
        {
            StartOfRound round = StartOfRound.Instance;
            if (!LobbyListing.IsHost || round == null || round.allPlayerScripts == null) return;
            // Someone who just joined has the Steam ID of the slot's last player until their own arrives, so the kicked
            // player must still be in the game.
            if (!Presence.Current().Contains(steamId)) return;

            // In a LAN game the player is known by their place (PlayerKey).
            int slot = Array.FindIndex(round.allPlayerScripts, p => p != null && (p.isPlayerControlled || p.isPlayerDead) &&
                PlayerKey.Of(p, Array.IndexOf(round.allPlayerScripts, p)) == steamId);
            if (slot <= 0) return; // 0: the host
            Kick(round.allPlayerScripts[slot], banned);
        }

        /// <summary>Disconnects this player, also one without a Steam ID (Zac: auto-kick and auto-ban skip nobody).</summary>
        internal static void Kick(PlayerControllerB player, bool banned)
        {
            StartOfRound round = StartOfRound.Instance;
            if (!LobbyListing.IsHost || round == null || player == null || !(player.isPlayerControlled || player.isPlayerDead)) return;
            int slot = Array.IndexOf(round.allPlayerScripts, player);
            if (slot <= 0 || player.actualClientId == NetworkManager.ServerClientId) return; // the host
            ulong steamId = PlayerKey.Of(player, slot);
            try
            {
                NetworkManager.Singleton.DisconnectClient(player.actualClientId, banned ? BannedMessage : KickedMessage);
                HUDManager.Instance.AddTextToChatOnServer($"[playerNum{slot}] was kicked."); // what the game says
                Mod.Log.LogInfo($"Kicked {steamId}{(banned ? ": they were banned" : "")}.");
            }
            catch (Exception e) { Mod.Log.LogError($"Could not kick {steamId}: {e}"); }
        }

        /// <summary>
        /// The game puts whoever enters the Steam lobby in the host's player list before they connect. Not a banned
        /// player, who won't get any further; this also keeps them out of the recent players.
        /// </summary>
        [HarmonyPatch(typeof(GameNetworkManager), "SteamMatchmaking_OnLobbyMemberJoined")]
        private static class EnteredLobby
        {
            private static bool Prefix(Steamworks.Friend __1) => !LobbyListing.IsHost || !IsBanned(__1.Id.Value);
        }
    }
}
