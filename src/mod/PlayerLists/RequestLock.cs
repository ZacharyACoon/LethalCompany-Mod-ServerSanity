using System;
using System.Reflection;
using Unity.Netcode;

namespace ServerSanity
{
    /// <summary>Host only: refuses a request of a player who isn't on a list, for Anti-Grief.</summary>
    internal static class RequestLock
    {
        /// <summary>Whether the request the host is handling right now is from a player who isn't the host and isn't on the list.</summary>
        internal static bool IsLockedOut(NetworkBehaviour target, PlayerList allowed, out ulong client)
        {
            client = RemoteInteraction.SenderId ?? NetworkManager.ServerClientId;
            // The same method sends a request and handles it.
            return LobbyListing.IsHost && RemoteInteraction.IsExecuting(target) && client != NetworkManager.ServerClientId && !allowed.ContainsClient(client);
        }

        /// <param name="putRight">Sends what the player's game needs to undo what it already did. Only that player gets it.</param>
        internal static void Refuse(NetworkBehaviour target, MethodBase request, ulong client, Action putRight)
        {
            RemoteInteraction.StopExecuting(target); // else an answer would run here instead of being sent
            Mod.Log.LogInfo($"Refused {request.Name} by client {client}: it's locked.");
            OnlyTo.Client = client;
            try { putRight(); }
            catch (Exception e) { Mod.Log.LogError($"Could not finish refusing {request.Name}: {e}"); }
            finally { OnlyTo.Client = null; }
        }
    }
}
