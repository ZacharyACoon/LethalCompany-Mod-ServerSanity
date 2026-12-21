using System;
using System.Linq;
using System.Reflection;
using GameNetcodeStuff;
using HarmonyLib;
using Unity.Netcode;
using UnityEngine;
using Random = UnityEngine.Random;

namespace ServerSanity
{
    // Host only: with the void_death_items_to_ship setting on, whatever a player holds when they die by falling off the
    // Company building's map is dropped in the ship instead of being destroyed.
    //
    // Game code (PlayerControllerB of the installed game, checked):
    // - The sea under the Company building is a trigger that kills with CauseOfDeath.Drowning and without a body. Nothing
    //   else there kills that way.
    // - The dying player's own game sends KillPlayerServerRpc, then empties its own item slots without moving the items.
    //   On the host, a death without a body despawns every item in the player's slots. A belt bag that is despawned takes
    //   everything in it along.
    // - So the items are taken out of the slots right before that, with what the game sends when a player drops something:
    //   DiscardItemRpc (switches the item off) and ThrowObjectClientRpc (where it lands). It's still the same item, so its
    //   value, its charge and what's in a belt bag stay as they are.
    // - The dying player's game ignores both for its own items, so it needs the host to own the item, and a
    //   ThrowObjectClientRpc of some other player.
    [HarmonyPatch(typeof(PlayerControllerB), "KillPlayerServerRpc")]
    internal static class VoidDeathItems
    {
        internal const string CompanyScene = "CompanyBuilding";
        private const float Inch = 0.0254f;

        private static readonly FieldInfo RpcStage = AccessTools.Field(typeof(NetworkBehaviour), "__rpc_exec_stage");
        private static readonly object Sending = Enum.ToObject(RpcStage.FieldType, 0);
        private static readonly object Executing = Enum.ToObject(RpcStage.FieldType, 1);
        private static readonly MethodInfo DiscardItemRpc = AccessTools.Method(typeof(GrabbableObject), "DiscardItemRpc");
        private static readonly MethodInfo ThrowObjectClientRpc = AccessTools.Method(typeof(PlayerControllerB), "ThrowObjectClientRpc");

        private static void Prefix(PlayerControllerB __instance, bool spawnBody, int causeOfDeath)
        {
            // Also with keep_scrap_in_ship on (Zac): at the Company, falling in the void is the way to take scrap off the ship.
            if (!(Mod.Settings.VoidDeathItemsToShip || Mod.Settings.KeepScrapInShip) || !LobbyListing.IsHost) return;
            if (spawnBody || causeOfDeath != (int)CauseOfDeath.Drowning) return;
            if (StartOfRound.Instance.currentLevel.sceneName != CompanyScene) return;
            // The host's own death runs this method twice: to send it, and to handle it.
            if (!Executing.Equals(RpcStage.GetValue(__instance))) return;

            // While this says "executing", calling another RPC of this player would run it here instead of sending it.
            RpcStage.SetValue(__instance, Sending);
            try { MoveItems(__instance); }
            finally { RpcStage.SetValue(__instance, Executing); }
        }

        private static void MoveItems(PlayerControllerB player)
        {
            // The host's own game still cleans up after itself once this is done, which needs these two.
            bool holding = player.isHoldingObject;
            GrabbableObject held = player.currentlyHeldObjectServer;
            if (player.IsOwner) player.DisableJetpackControlsLocally(); // else a jetpack in use would explode when dropped

            int moved = 0;
            for (int i = 0; i < player.ItemSlots.Length; i++)
                if (MoveToShip(player, player.ItemSlots[i])) { player.ItemSlots[i] = null; moved++; }
            if (MoveToShip(player, player.ItemOnlySlot)) { player.ItemOnlySlot = null; moved++; }

            if (player.IsOwner)
            {
                player.isHoldingObject = holding;
                player.currentlyHeldObjectServer = held;
            }
            if (moved > 0) Mod.Log.LogInfo($"{player.playerUsername} died in the void: moved {moved} item(s) to the ship.");
        }

        /// <summary>False if there is nothing to move, or it failed: the game then despawns the item as usual.</summary>
        private static bool MoveToShip(PlayerControllerB player, GrabbableObject item)
        {
            if (item == null || item is RagdollGrabbableObject) return false;
            try
            {
                Vector3 floor = ShipFloor(item);
                int rotation = Random.Range(0, 360);

                // For the host, while it doesn't own the item yet: for its owner, this also clears the control tips.
                // An item that fails to switch off is still moved.
                try { item.DiscardItem(); }
                catch (Exception e) { Mod.Log.LogWarning($"Could not switch off {item.itemProperties?.itemName}: {e.Message}"); }
                if (!item.IsOwner) item.NetworkObject.RemoveOwnership();
                // For everyone but the host.
                DiscardItemRpc.Invoke(item, null);

                Land(player, item, true, true, floor, rotation);
                return true;
            }
            catch (Exception e)
            {
                Mod.Log.LogError($"Could not move {item.itemProperties?.itemName} to the ship: {e}");
                return false;
            }
        }

        /// <summary>
        /// Makes something the player holds, or just threw, land somewhere for everyone. The spot is relative to the ship if
        /// it's in there, else to propsContainer.
        /// </summary>
        internal static void Land(PlayerControllerB player, GrabbableObject item, bool inShip, bool inShipRoom, Vector3 spot, int rotation)
        {
            // For everyone but that player.
            Throw(player, item, inShip, inShipRoom, spot, rotation);
            if (player.IsOwner) player.SetObjectAsNoLongerHeld(inShip, inShipRoom, spot, item, rotation);
            else
            {
                // For that player. An empty player slot if there is one, as this also marks that player as holding nothing.
                PlayerControllerB other = StartOfRound.Instance.allPlayerScripts.FirstOrDefault(p => p != player && !p.isPlayerControlled)
                    ?? GameNetworkManager.Instance.localPlayerController;
                OnlyTo.Client = player.OwnerClientId;
                try { Throw(other, item, inShip, inShipRoom, spot, rotation); }
                finally { OnlyTo.Client = null; }
            }
        }

        internal static void Throw(PlayerControllerB player, GrabbableObject item, bool inShip, bool inShipRoom, Vector3 spot, int rotation) =>
            ThrowObjectClientRpc.Invoke(player, new object[] { inShip, inShipRoom, spot, (NetworkObjectReference)item.NetworkObject, rotation });

        /// <summary>
        /// The middle of the ship, relative to the ship, an inch above where the item would normally lie so it doesn't end up
        /// in the floor.
        /// </summary>
        internal static Vector3 ShipFloor(GrabbableObject item)
        {
            StartOfRound round = StartOfRound.Instance;
            Vector3 floor = item.GetItemFloorPosition(round.middleOfShipNode.position); // straight down from there
            return round.elevatorTransform.InverseTransformPoint(floor + Vector3.up * Inch);
        }
    }

    /// <summary>The game's ClientRpcs go to everyone. While Client is set, they only go to that player.</summary>
    [HarmonyPatch(typeof(NetworkBehaviour), "__endSendClientRpc")]
    internal static class OnlyTo
    {
        internal static ulong? Client;

        private static void Prefix(ref ClientRpcParams clientRpcParams)
        {
            if (Client.HasValue) clientRpcParams.Send.TargetClientIds = new[] { Client.Value };
        }
    }
}
