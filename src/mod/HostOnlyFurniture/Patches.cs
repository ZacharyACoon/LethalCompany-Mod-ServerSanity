using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using Unity.Netcode;
using UnityEngine;

namespace ServerSanity
{
    // Host only: with the host_only_furniture setting on, moves and stores of ship furniture (every
    // PlaceableShipObject) sent by anyone but the host and the players on the allow list are refused. With
    // cheat_detection on, so are those by players who aren't in the ship (see RemoteInteraction).
    //
    // Game code (ShipBuildModeManager of the installed game, checked):
    // - Moving: the player's own game moves the object at once, then sends PlaceShipObjectServerRpc, which relays it
    //   to everyone else with PlaceShipObjectClientRpc (ignored by the player named as the one who moved it).
    // - Storing: the player's own game only sends StoreObjectServerRpc; everything else happens on the host.
    // So a refused store needs nothing more, and after a refused move only the mover's game is wrong: the host sends
    // the object's real spot back, as if the host had just placed it there.
    //
    // The clipboard and the sticky note are only refused with furniture_include_clipboard_and_sticky_note on too.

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

        private static bool IsAllowed(ulong clientId)
        {
            StartOfRound round = StartOfRound.Instance;
            if (round == null || !round.ClientPlayerList.TryGetValue(clientId, out int player)) return false;
            // Someone who just joined has the Steam ID of the slot's last player until their own arrives, so that
            // player must still be in the game.
            ulong steamId = round.allPlayerScripts[player].playerSteamId;
            return PlayerList.FurnitureAllowed.Contains(steamId) && Presence.Current().Contains(steamId);
        }

        /// <summary>
        /// True if the running RPC must be refused. It's then given an empty object reference: the game's method finds
        /// no object and does nothing, but still does its own network bookkeeping, which skipping it would not.
        /// </summary>
        internal static bool Refuse(ref NetworkObjectReference objectRef, string action, out PlaceableShipObject furniture)
        {
            furniture = null;
            if (!LobbyListing.IsHost) return false;
            if (!current.HasValue || current.Value == NetworkManager.ServerClientId) return false;
            if (objectRef.TryGet(out NetworkObject obj) && obj != null) furniture = obj.GetComponentInChildren<PlaceableShipObject>();
            bool locked = Mod.Settings.HostOnlyFurniture && !IsAllowed(current.Value) &&
                (Mod.Settings.IncludeClipboardAndStickyNote || !FurniturePositions.IsClipboardOrStickyNote(furniture));
            if (!locked && !RemoteInteraction.RefuseFurniture(current.Value, action)) { furniture = null; return false; }

            objectRef = default;
            Mod.Log.LogInfo($"Refused a furniture {action} by client {current.Value}: {(furniture != null ? furniture.parentObject?.name : "unknown object")}.");
            return true;
        }
    }

    [HarmonyPatch(typeof(ShipBuildModeManager), nameof(ShipBuildModeManager.PlaceShipObjectServerRpc))]
    internal static class FurnitureMovePatch
    {
        private static void Prefix(ref NetworkObjectReference objectRef, out (NetworkObjectReference objectRef, PlaceableShipObject furniture) __state)
        {
            __state = (objectRef, null);
            if (FurnitureRpcSender.Refuse(ref objectRef, "move", out PlaceableShipObject furniture)) __state.furniture = furniture;
        }

        /// <summary>Puts it back in the mover's game.</summary>
        private static void Postfix(ShipBuildModeManager __instance, (NetworkObjectReference objectRef, PlaceableShipObject furniture) __state)
        {
            PlaceableShipObject furniture = __state.furniture;
            if (furniture == null) return;
            try
            {
                // ShipBuildModeManager.PlaceShipObject puts the collider at the given position and the mesh at the given
                // rotation, so these two describe where it is on the host, which never moved it.
                Vector3 position = furniture.placeObjectCollider.transform.position;
                Vector3 rotation = furniture.mainMesh.transform.eulerAngles;
                int host = (int)GameNetworkManager.Instance.localPlayerController.playerClientId;
                __instance.PlaceShipObjectClientRpc(position, rotation, __state.objectRef, host);
            }
            catch (Exception e) { Mod.Log.LogError($"Could not put furniture back for the player who moved it: {e}"); }
        }
    }

    [HarmonyPatch(typeof(ShipBuildModeManager), nameof(ShipBuildModeManager.StoreObjectServerRpc))]
    internal static class FurnitureStorePatch
    {
        private static void Prefix(ref NetworkObjectReference objectRef) => FurnitureRpcSender.Refuse(ref objectRef, "store", out _);
    }
}
