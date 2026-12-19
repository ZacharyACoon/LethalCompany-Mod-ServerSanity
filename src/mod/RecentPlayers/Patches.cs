using System;
using HarmonyLib;
using Steamworks;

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
                if (__args.Length < 2 || !(__args[0] is ulong steamId)) return;
                string name = __args[1] as string;

                if (SteamClient.IsValid && steamId == SteamClient.SteamId.Value) return; // skip yourself

                GameNetworkManager gnm = GameNetworkManager.Instance;
                ulong session = gnm != null && gnm.currentLobby.HasValue ? gnm.currentLobby.Value.Id.Value : 0;

                Presence.Joined(steamId);
                if (Mod.RecentPlayers.Encounter(steamId, name, session)) PlayerList.Seen(steamId, name);
            }
            catch (Exception e)
            {
                Mod.Log.LogError($"RecordPlayerPatch: {e}");
            }
        }
    }
}
