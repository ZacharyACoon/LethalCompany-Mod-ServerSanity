using System;
using HarmonyLib;

namespace ServerSanity
{
    /// <summary>
    /// QuickMenuManager.AddUserToPlayerList(steamId, playerName, playerObjectId) runs on the host
    /// and every client whenever player Steam IDs/names are synced on join, so it covers both roles.
    /// </summary>
    [HarmonyPatch(typeof(QuickMenuManager), "AddUserToPlayerList")]
    internal static class RecordPlayerPatch
    {
        private static void Postfix(object[] __args)
        {
            try
            {
                if (__args.Length < 3 || !(__args[0] is ulong steamId) || !(__args[2] is int place)) return;
                string name = __args[1] as string;

                // In a LAN game everyone has Steam ID 0 (checked in the game: StartOfRound.OnPlayerConnectedClientRpc), so
                // they are known by their place instead.
                ulong key = PlayerKey.Of(steamId, place);
                if (key == 0 || PlayerKey.IsYou(steamId, place)) return; // skip yourself

                GameNetworkManager gnm = GameNetworkManager.Instance;
                ulong session = gnm != null && gnm.currentLobby.HasValue ? gnm.currentLobby.Value.Id.Value : 0;

                Presence.Joined(key);
                if (Mod.RecentPlayers.Encounter(key, name, session)) PlayerList.Seen(key, name);
            }
            catch (Exception e)
            {
                Mod.Log.LogError($"RecordPlayerPatch: {e}");
            }
        }
    }
}
