using System;
using System.Collections.Generic;
using GameNetcodeStuff;
using HarmonyLib;
using Unity.Netcode;
using UnityEngine;

namespace ServerSanity
{
    // Host only: with the keep_scrap_in_ship setting on ("Prevent removing scrap from ship. (except at company)"), scrap
    // that a player who isn't the host and isn't on the Trust List picked up in the ship room, and then drops outside its
    // door, goes back to where they picked it up, for everyone. Not at the Company building, where scrap is carried off
    // the ship to be sold (falling into its void is handled by VoidDeathItems).
    //
    // Game code (PlayerControllerB of the installed game, checked):
    // - Picking up sends GrabObjectServerRpc; dropping sends ThrowObjectServerRpc with where it lands (relative to the
    //   ship if droppedInElevator, else to propsContainer), and the host tells everyone. Then it's moved again, as for a
    //   death in the Company's void (see VoidDeathItems).
    // - The host can't make an unmodded player drop what they hold: DespawnHeldObjectClientRpc, the only call that takes
    //   it out of a player's hands, is ignored by that player's own game. So walking out holding it isn't stopped.
    // - Scrap dropped when its carrier dies, and scrap put on a surface outside, aren't covered.
    [HarmonyPatch]
    internal static class KeepScrapInShip
    {
        /// <summary>A drop this close outside the door still counts as inside (Zac: about a foot), so it doesn't glitch there.</summary>
        private const float DoorMargin = 0.3048f;

        // Where each was picked up: relative to the ship, and its turn as the game keeps it.
        private static readonly Dictionary<GrabbableObject, (Vector3 spot, int turn)> fromShip = new Dictionary<GrabbableObject, (Vector3, int)>();

        private static GrabbableObject ItemOf(NetworkObjectReference reference) =>
            reference.TryGet(out NetworkObject obj) && obj != null ? obj.GetComponentInChildren<GrabbableObject>() : null;

        private static bool IsScrap(GrabbableObject item) => item != null && item.itemProperties != null && item.itemProperties.isScrap;

        [HarmonyPatch(typeof(PlayerControllerB), "GrabObjectServerRpc")]
        [HarmonyPrefix]
        private static void Grabbed(NetworkObjectReference grabbedObject)
        {
            if (!LobbyListing.IsHost) return;
            GrabbableObject item = ItemOf(grabbedObject);
            // Not if it was picked up again before it landed: the first spot counts.
            if (IsScrap(item) && item.isInShipRoom && item.isInElevator && !fromShip.ContainsKey(item))
                fromShip[item] = (item.reachedFloorTarget ? item.targetFloorPosition : StartOfRound.Instance.elevatorTransform.InverseTransformPoint(item.transform.position), item.floorYRot);
        }

        [HarmonyPatch(typeof(PlayerControllerB), "ThrowObjectServerRpc")]
        [HarmonyPostfix]
        private static void Dropped(PlayerControllerB __instance, NetworkObjectReference grabbedObject, bool droppedInElevator, Vector3 targetFloorPosition)
        {
            if (!LobbyListing.IsHost) return;
            foreach (GrabbableObject gone in new List<GrabbableObject>(fromShip.Keys)) if (gone == null) fromShip.Remove(gone); // of an earlier game
            GrabbableObject item = ItemOf(grabbedObject);
            if (item == null || !fromShip.TryGetValue(item, out var from)) return;
            StartOfRound round = StartOfRound.Instance;
            Vector3 lands = droppedInElevator ? round.elevatorTransform.TransformPoint(targetFloorPosition) : targetFloorPosition;
            Bounds room = round.shipInnerRoomBounds.bounds;
            room.Expand(DoorMargin * 2);
            if (room.Contains(lands))
            {
                fromShip.Remove(item); // back in the ship anyway
                return;
            }
            if (!Mod.Settings.KeepScrapInShip || round.currentLevel == null || round.currentLevel.sceneName == VoidDeathItems.CompanyScene) return;
            ulong client = __instance.OwnerClientId;
            if (client == NetworkManager.ServerClientId || PlayerList.Trusted.ContainsClient(client)) return;
            try
            {
                VoidDeathItems.Land(__instance, item, true, true, from.spot, from.turn);
                fromShip.Remove(item);
                Mod.Log.LogInfo($"{__instance.playerUsername} dropped {item.itemProperties.itemName} outside the ship: put it back where it was picked up.");
            }
            catch (Exception e) { Mod.Log.LogError($"Could not put {item.itemProperties?.itemName} back in the ship: {e}"); }
        }
    }
}
