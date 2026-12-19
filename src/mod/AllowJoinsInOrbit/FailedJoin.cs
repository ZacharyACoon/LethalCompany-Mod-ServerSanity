using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using Unity.Netcode;

namespace ServerSanity
{
    /// <summary>
    /// Host only: one failed join must never block every later join.
    ///
    /// Netcode (Unity.Netcode.Runtime of the installed game, checked):
    /// - NetworkConnectionManager.ProcessPendingApprovals walks ClientsToApprove (Dictionary&lt;ulong, ConnectionApprovalResponse&gt;)
    ///   and calls HandleConnectionApproval(ownerClientId, response) for each approved client. It catches an exception
    ///   per client (Debug.LogException), but adds the client to its "remove from ClientsToApprove" list only when
    ///   HandleConnectionApproval returns normally.
    /// - So a client whose approval throws stays in ClientsToApprove. HandleConnectionApproval has already added it with
    ///   AddClient, so every frame after that AddClient throws "An item with the same key has already been added", and
    ///   no later join is processed. Seen in a host log: a throw in the scene sync to the joiner
    ///   (SceneEventData.SortChildrenNetworkObjects), then the joiner and everyone after them stuck.
    /// Fix: swallow the failure, so Netcode removes the client from ClientsToApprove itself (checked again below), and
    /// disconnect that client a frame later so they can retry.
    /// </summary>
    internal static class FailedJoin
    {
        private static readonly List<ulong> failedJoins = new List<ulong>();

        [HarmonyPatch]
        private static class ApprovalFailed
        {
            private static MethodBase TargetMethod() =>
                AccessTools.Method(AccessTools.TypeByName("Unity.Netcode.NetworkConnectionManager"), "HandleConnectionApproval");

            private static Exception Finalizer(Exception __exception, ulong ownerClientId)
            {
                if (__exception == null) return null;
                if (!LobbyListing.IsHost) return __exception;
                Mod.Log.LogError($"Join of client {ownerClientId} failed on the host ({__exception.GetType().Name}: {__exception.Message}); disconnecting them so later joins still work.");
                if (!failedJoins.Contains(ownerClientId)) failedJoins.Add(ownerClientId);
                return null; // ProcessPendingApprovals then removes them from ClientsToApprove
            }
        }

        [HarmonyPatch]
        private static class AfterApprovals
        {
            private static FieldInfo clientsToApprove;

            private static MethodBase TargetMethod()
            {
                Type t = AccessTools.TypeByName("Unity.Netcode.NetworkConnectionManager");
                clientsToApprove = AccessTools.Field(t, "ClientsToApprove");
                return AccessTools.Method(t, "ProcessPendingApprovals");
            }

            private static void Postfix(object __instance)
            {
                if (failedJoins.Count == 0) return;
                ulong[] ids = failedJoins.ToArray();
                failedJoins.Clear();
                foreach (ulong id in ids)
                {
                    try
                    {
                        if (clientsToApprove?.GetValue(__instance) is IDictionary pending && pending.Contains(id))
                        {
                            pending.Remove(id);
                            Mod.Log.LogWarning($"Client {id} was still waiting for approval: removed.");
                        }
                    }
                    catch (Exception e) { Mod.Log.LogError($"Could not clear client {id}'s pending approval: {e.Message}"); }
                    Disconnect(id);
                }
            }
        }

        /// <summary>Next frame: not from inside Netcode's own update.</summary>
        private static void Disconnect(ulong clientId)
        {
            if (StartOfRound.Instance != null) StartOfRound.Instance.StartCoroutine(DisconnectNextFrame(clientId));
            else DisconnectNow(clientId);
        }

        private static IEnumerator DisconnectNextFrame(ulong clientId)
        {
            yield return null;
            DisconnectNow(clientId);
        }

        private static void DisconnectNow(ulong clientId)
        {
            NetworkManager nm = NetworkManager.Singleton;
            if (nm == null || !nm.IsServer || nm.ShutdownInProgress || clientId == nm.LocalClientId) return;
            try
            {
                nm.DisconnectClient(clientId, "Joining failed on the host. Please try again.");
                Mod.Log.LogInfo($"Disconnected client {clientId} after their failed join.");
            }
            catch (Exception e) { Mod.Log.LogError($"Could not disconnect client {clientId}: {e.Message}"); }
        }
    }
}
