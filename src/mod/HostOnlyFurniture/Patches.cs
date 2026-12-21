using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using Unity.Netcode;
using UnityEngine;
using Object = UnityEngine.Object;

namespace ServerSanity
{
    // Host only: with the require_approval_furniture setting on, moves and stores of ship furniture (every
    // PlaceableShipObject) by anyone but the host and the players on the Trust List wait for the host (see HostApproval).
    // A move happens at once, and is put back if the host says no; a store happens only if the host says yes. With
    // cheat_detection on, those by players who aren't in the ship are refused outright (see RemoteInteraction).
    //
    // Game code (ShipBuildModeManager of the installed game, checked):
    // - Moving: the player's own game moves the object at once, then sends PlaceShipObjectServerRpc, which relays it
    //   to everyone else with PlaceShipObjectClientRpc (ignored by the player named as the one who moved it).
    //   PlaceShipObject puts the collider at the given position and the mesh at the given rotation.
    // - Storing: the player's own game only sends StoreObjectServerRpc; everything else happens on the host.
    // So a refused store needs nothing more, and after a refused move only the mover's game is wrong: the host sends
    // the object's real spot back, as if the host had just placed it there.
    //
    // The clipboard and the sticky note are items, with a lock of their own (see ShipPapers).

    /// <summary>Records who sent the build mode RPC the host is running right now.</summary>
    [HarmonyPatch]
    internal static class FurnitureRpcSender
    {
        private static ulong? current;

        private static IEnumerable<MethodBase> TargetMethods() =>
            AccessTools.GetDeclaredMethods(typeof(ShipBuildModeManager))
                .Where(m => m.IsStatic && m.Name.StartsWith("__rpc_handler_"));

        private static void Prefix(__RpcParams rpcParams) => current = rpcParams.Server.Receive.SenderClientId;

        private static void Finalizer() => current = null;

        /// <summary>Who sent it, if it's someone else than the host.</summary>
        internal static bool FromPlayer(out ulong client)
        {
            client = current ?? NetworkManager.ServerClientId;
            return LobbyListing.IsHost && current.HasValue && client != NetworkManager.ServerClientId;
        }

        internal static PlaceableShipObject FurnitureOf(NetworkObjectReference objectRef) =>
            objectRef.TryGet(out NetworkObject obj) && obj != null ? obj.GetComponentInChildren<PlaceableShipObject>() : null;

        /// <summary>Whether the client's moves and stores wait for the host.</summary>
        internal static bool NeedsApproval(ulong client) => Mod.Settings.RequireApprovalFurniture && !PlayerList.Trusted.ContainsClient(client);

        /// <summary>
        /// Refuses the running RPC: it's given an empty object reference, so the game's method finds no object and does
        /// nothing, but still does its own network bookkeeping, which skipping it would not.
        /// </summary>
        internal static void Refuse(ref NetworkObjectReference objectRef, string action, ulong client, PlaceableShipObject furniture)
        {
            objectRef = default;
            Mod.Log.LogInfo($"Refused a furniture {action} by client {client}: {(furniture != null ? furniture.parentObject?.name : "unknown object")}.");
        }

        /// <summary>Where the furniture is, as PlaceShipObject takes it.</summary>
        internal static (Vector3 position, Vector3 rotation) PoseOf(PlaceableShipObject furniture) =>
            (furniture.placeObjectCollider.transform.position, furniture.mainMesh.transform.eulerAngles);

        /// <summary>Sends the furniture to this spot in everybody's game, as if the host had placed it there.</summary>
        internal static void PlaceForEveryone(ShipBuildModeManager build, PlaceableShipObject furniture, NetworkObjectReference objectRef,
            (Vector3 position, Vector3 rotation) pose, bool alsoHere)
        {
            if (alsoHere) build.PlaceShipObject(pose.position, pose.rotation, furniture, false);
            int host = (int)GameNetworkManager.Instance.localPlayerController.playerClientId;
            build.PlaceShipObjectClientRpc(pose.position, pose.rotation, objectRef, host); // the host's game ignores its own
        }
    }

    [HarmonyPatch(typeof(ShipBuildModeManager), nameof(ShipBuildModeManager.PlaceShipObjectServerRpc))]
    internal static class FurnitureMovePatch
    {
        private struct State
        {
            public NetworkObjectReference ObjectRef;
            public PlaceableShipObject Furniture;
            public bool Refused;
            public ulong Client;
            public (Vector3 position, Vector3 rotation) Before;
        }

        private static void Prefix(ref NetworkObjectReference objectRef, out State __state)
        {
            __state = new State { ObjectRef = objectRef };
            if (!FurnitureRpcSender.FromPlayer(out ulong client)) return;
            PlaceableShipObject furniture = FurnitureRpcSender.FurnitureOf(objectRef);
            if (RemoteInteraction.RefuseFurniture(client, "move"))
            {
                FurnitureRpcSender.Refuse(ref objectRef, "move", client, furniture);
                __state.Furniture = furniture;
                __state.Refused = true;
            }
            else if (furniture != null && FurnitureRpcSender.NeedsApproval(client))
            {
                __state.Furniture = furniture;
                __state.Client = client;
                __state.Before = FurnitureRpcSender.PoseOf(furniture); // the host's game hasn't moved it yet
            }
        }

        private static void Postfix(ShipBuildModeManager __instance, State __state)
        {
            PlaceableShipObject furniture = __state.Furniture;
            if (furniture == null) return;
            try
            {
                if (__state.Refused) // put back in the mover's game: it's still where it was in the host's
                    FurnitureRpcSender.PlaceForEveryone(__instance, furniture, __state.ObjectRef, FurnitureRpcSender.PoseOf(furniture), false);
                else FurnitureRequest.Moved(__state.Client, furniture, __state.ObjectRef, __state.Before);
            }
            catch (Exception e) { Mod.Log.LogError($"Could not finish a furniture move: {e}"); }
        }
    }

    [HarmonyPatch(typeof(ShipBuildModeManager), nameof(ShipBuildModeManager.StoreObjectServerRpc))]
    internal static class FurnitureStorePatch
    {
        private static void Prefix(ref NetworkObjectReference objectRef)
        {
            if (!FurnitureRpcSender.FromPlayer(out ulong client)) return;
            NetworkObjectReference asked = objectRef;
            PlaceableShipObject furniture = FurnitureRpcSender.FurnitureOf(objectRef);
            bool cheat = RemoteInteraction.RefuseFurniture(client, "store");
            if (!cheat && !FurnitureRpcSender.NeedsApproval(client)) return;
            FurnitureRpcSender.Refuse(ref objectRef, "store", client, furniture);
            if (!cheat && furniture != null) HostApproval.Ask(client, new FurnitureRequest { StoreRef = asked, Stored = furniture });
        }
    }

    /// <summary>
    /// Taking furniture out of storage at the terminal. The player's own game only sends
    /// ReturnUnlockableFromStorageServerRpc (Terminal and StartOfRound of the installed game, checked), so a refused one
    /// needs nothing more: it waits for the host's Yes.
    /// </summary>
    [HarmonyPatch(typeof(StartOfRound), "ReturnUnlockableFromStorageServerRpc")]
    internal static class FurnitureRetrievePatch
    {
        [HarmonyPriority(Priority.Low)]
        private static bool Prefix(StartOfRound __instance, MethodBase __originalMethod, int unlockableID)
        {
            if (!Mod.Settings.RequireApprovalFurniture || !RequestLock.IsLockedOut(__instance, PlayerList.Trusted, out ulong client)) return true;
            RequestLock.Refuse(__instance, __originalMethod, client, () => { });
            HostApproval.Ask(client, new FurnitureRequest { Retrieved = unlockableID });
            return false;
        }
    }

    /// <summary>
    /// Moves and stores waiting for the host. A player's moves go in one request, until it's answered: No puts every
    /// piece they moved back where it was before their first move.
    /// </summary>
    internal sealed class FurnitureRequest : HostApproval.Request
    {
        private readonly Dictionary<PlaceableShipObject, (NetworkObjectReference objectRef, (Vector3, Vector3) before)> moved =
            new Dictionary<PlaceableShipObject, (NetworkObjectReference, (Vector3, Vector3))>();

        public NetworkObjectReference StoreRef; // for a store
        public PlaceableShipObject Stored;
        public int Retrieved = -1; // the unlockable, for taking it out of storage

        /// <summary>Such as "REQUESTS TO MOVE TELEVISION", with every piece moved, in the order they were moved.</summary>
        public override string Heading =>
            Stored != null ? $"REQUESTS TO MOVE {NameOf(Stored.unlockableID)} TO STORAGE" :
            Retrieved >= 0 ? $"REQUESTS TO MOVE {NameOf(Retrieved)} FROM STORAGE" :
            $"REQUESTS TO MOVE {string.Join(", ", moved.Keys.Where(f => f != null).Select(f => NameOf(f.unlockableID)))}";

        private static string NameOf(int unlockable)
        {
            List<UnlockableItem> unlockables = StartOfRound.Instance?.unlockablesList?.unlockables;
            string name = unlockables != null && unlockable >= 0 && unlockable < unlockables.Count ? unlockables[unlockable].unlockableName : "FURNITURE";
            return RecentPlayersMenu.Literal(name.ToUpperInvariant());
        }

        public override bool IsPossible =>
            Stored != null ? !InStorage(Stored.unlockableID) :
            Retrieved >= 0 ? InStorage(Retrieved) :
            moved.Keys.Any(f => f != null && !InStorage(f.unlockableID));

        public static void Moved(ulong client, PlaceableShipObject furniture, NetworkObjectReference objectRef, (Vector3, Vector3) before)
        {
            FurnitureRequest request = HostApproval.Find<FurnitureRequest>(client);
            if (request != null && request.Stored == null && request.Retrieved < 0)
            {
                if (!request.moved.ContainsKey(furniture))
                {
                    request.moved[furniture] = (objectRef, before);
                    request.Changed();
                }
                return;
            }
            request = new FurnitureRequest();
            request.moved[furniture] = (objectRef, before);
            HostApproval.Ask(client, request);
        }

        public override void Yes()
        {
            if (Retrieved >= 0)
            {
                StartOfRound.Instance.ReturnUnlockableFromStorageServerRpc(Retrieved); // as if the host had taken it out
                return;
            }
            if (Stored == null) return; // moves stay
            int host = (int)GameNetworkManager.Instance.localPlayerController.playerClientId;
            Object.FindObjectOfType<ShipBuildModeManager>()?.StoreObjectServerRpc(StoreRef, host); // as if the host had stored it
        }

        public override void No()
        {
            ShipBuildModeManager build = Object.FindObjectOfType<ShipBuildModeManager>();
            if (build == null) return;
            foreach (var piece in moved)
                if (piece.Key != null && !InStorage(piece.Key.unlockableID))
                    FurnitureRpcSender.PlaceForEveryone(build, piece.Key, piece.Value.objectRef, piece.Value.before, true);
        }

        private static bool InStorage(int unlockable)
        {
            List<UnlockableItem> unlockables = StartOfRound.Instance?.unlockablesList?.unlockables;
            return unlockables == null || unlockable < 0 || unlockable >= unlockables.Count || unlockables[unlockable].inStorage;
        }
    }
}
