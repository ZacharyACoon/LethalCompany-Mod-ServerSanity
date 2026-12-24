using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using GameNetcodeStuff;
using HarmonyLib;
using Unity.Netcode;
using UnityEngine;
using Object = UnityEngine.Object;
using Random = UnityEngine.Random;

namespace ServerSanity
{
    /// <summary>Where a pile is.</summary>
    public class PilePosition
    {
        public string furniture; // what it lies on, if the game attached it to that (a cupboard's shelf); null: the ship itself
        public float[] position; // relative to that furniture, or to the ship
        public float[] facing;   // the direction it's turned to, also relative
    }

    /// <summary>
    /// "Tool Piles", one for each type of tool, and "Scrap Pile", one for all scrap. Used for every save file and saved with
    /// the settings. Tools are what the store sells, keys, shotguns, shells and knives (Zac); those are never scrap here.
    /// Save takes only the very last tool, or scrap, that the host put down (Zac). Auto-Pile moves whatever any player puts
    /// down in the ship to its pile, for everyone, turned and scattered a little; scrap only from inside the room (Zac). Load does that with all tools lying
    /// in the ship.
    ///
    /// Game code (the installed game, checked):
    /// - Dropping gives a spot relative to the ship and floorYRot, which way it's turned. Every game keeps it exactly there,
    ///   so also at that height. How high above the surface differs between items (Item.verticalOffset).
    /// - Putting something on furniture attaches it to that furniture, so it moves along. That message has no turn in it:
    ///   each game uses the last floorYRot it has for the item. So a drop is sent first, which sets that, then the placing.
    /// - The drop says whether the item is in the ship's room, and each game adds or takes off the scrap's value when that
    ///   changes. The placing uses whether the player it's sent as is in there, so for scrap that must be someone who is.
    /// - An item's hasHitGround stays on when it's moved without being picked up, so moving them makes no noise.
    /// - A player who joins gets each item where the host has it and lets it fall from there in their own game, which can
    ///   miss the shelf it's on. So the tool piles are sent to them once more. Not the scrap: that could count it twice.
    /// </summary>
    [HarmonyPatch]
    internal static class Piles
    {
        private const int MostTurn = 15;              // degrees from the pile's, either way (Zac)
        private const int AnyTurn = 180;              // for keys: any direction (Zac)
        private const float Scatter = 0.12f;          // meters from the pile's spot, at most
        private const float UncheckedScatter = 0.03f; // where the surface it lies on can't be found
        // What the game drops and places items on: the layers of GetItemFloorPosition and of PlaceableObjectsSurface.
        private const int Surfaces = 268437761 | 1073744640;

        private static readonly MethodInfo PlaceObjectClientRpc = AccessTools.Method(typeof(PlayerControllerB), "PlaceObjectClientRpc");
        private static readonly FieldInfo ladderActivated = AccessTools.Field(typeof(ExtensionLadderItem), "ladderActivated");

        // The very last tool, by the item's name, and scrap that the host put down. Null: none since the last Save.
        private static (string name, PilePosition at)? lastTool;
        private static PilePosition lastScrap;

        private static Dictionary<string, PilePosition> tools => Mod.Settings.ToolPiles;
        private static StartOfRound Round => StartOfRound.Instance;

        public static bool HasUnsavedTool => FurniturePositions.CanSave && lastTool.HasValue;
        public static bool HasUnsavedScrap => FurniturePositions.CanSave && lastScrap != null;

        /// <summary>Whether Load has something to move.</summary>
        public static bool HasUnloaded => FurniturePositions.CanSave && tools.Count > 0 && Lying().Any(item => IsTool(item) && TryGetPile(item, out Pile pile) && !IsIn(item, pile));

        /// <summary>Only the type of the last tool put down. The other types keep their piles.</summary>
        public static void SaveTool()
        {
            if (!HasUnsavedTool) return;
            tools[lastTool.Value.name] = lastTool.Value.at;
            lastTool = null;
            Mod.Settings.Save();
        }

        public static void SaveScrap()
        {
            if (!HasUnsavedScrap) return;
            Mod.Settings.ScrapPile = lastScrap;
            lastScrap = null;
            Mod.Settings.Save();
        }

        public static void Load()
        {
            if (!FurniturePositions.CanSave) return;
            foreach (GrabbableObject item in Lying().Where(IsTool)) MoveToPile(item, null);
        }

        // ---- Which items

        private static Terminal terminal;

        private static bool IsTool(GrabbableObject item)
        {
            if (item == null || item.itemProperties == null) return false;
            if (item is KeyItem || item is ShotgunItem || item is GunAmmo || item is KnifeItem) return true; // not sold, but Zac wants them too
            if (terminal == null) terminal = Object.FindObjectOfType<Terminal>();
            return terminal != null && terminal.buyableItemsList.Contains(item.itemProperties);
        }

        /// <summary>Not bodies, and not the Maneater while it's small.</summary>
        private static bool IsScrap(GrabbableObject item) => item != null && item.itemProperties != null && item.itemProperties.isScrap &&
            !IsTool(item) && !(item is RagdollGrabbableObject) && !(item is CaveDwellerPhysicsProp) && !ShipPapers.IsOne(item);

        /// <summary>The items in the ship that nobody holds, that aren't in a belt bag or on the Cruiser, and aren't an extended ladder or a live grenade.</summary>
        private static List<GrabbableObject> Lying()
        {
            GrabbableObject[] items = Object.FindObjectsOfType<GrabbableObject>();
            var bagged = new HashSet<GrabbableObject>(items.OfType<BeltBagItem>().SelectMany(bag => bag.objectsInBag));
            return items.Where(item => item.itemProperties != null && item.IsSpawned && item.isInElevator &&
                !item.isHeld && !item.heldByPlayerOnServer && !item.isHeldByEnemy && item.parentObject == null &&
                !item.deactivated && !item.itemUsedUp && !bagged.Contains(item) &&
                item.GetComponentInParent<VehicleController>() == null &&
                !(item is ExtensionLadderItem && (bool)ladderActivated.GetValue(item)) &&
                !(item is StunGrenadeItem grenade && (grenade.hasExploded || (grenade.pinPulled && !grenade.explodeOnCollision)))).ToList();
        }

        // ---- Where the piles are

        private struct Pile
        {
            public Transform parent; // the ship or the furniture
            public Vector3 spot;     // in the world, for this item
            public int turn;         // for this item, as the game keeps it: floorYRot
        }

        /// <summary>False if none is saved for it, or the furniture it's on isn't in the ship now.</summary>
        private static bool TryGetPile(GrabbableObject item, out Pile pile)
        {
            pile = default;
            bool tool = IsTool(item);
            PilePosition at = null;
            if (tool) tools.TryGetValue(item.itemProperties.itemName, out at);
            else if (IsScrap(item)) at = Mod.Settings.ScrapPile;
            if (at?.position?.Length != 3 || at.facing?.Length != 3) return false;
            Transform parent = at.furniture == null ? Round.elevatorTransform : FurnitureNamed(at.furniture);
            if (parent == null) return false;
            Vector3 facing = parent.TransformDirection(ToVector(at.facing));
            float yaw = Mathf.Atan2(facing.x, facing.z) * Mathf.Rad2Deg;
            pile.parent = parent;
            pile.spot = parent.TransformPoint(ToVector(at.position)) + Vector3.up * Above(item, tool);
            pile.turn = Mathf.RoundToInt(yaw) - 90 - Offset(item, tool);
            return true;
        }

        // A tool's pile is saved as that type lies there. The scrap pile is for items of all kinds, so it's saved without
        // what the game adds for the one that was put down: how high it lies above the surface, and how its model is turned.
        private static float Above(GrabbableObject item, bool tool) => tool ? 0 : item.itemProperties.verticalOffset;
        private static int Offset(GrabbableObject item, bool tool) => tool ? item.itemProperties.floorYOffset : 0;

        private static Transform FurnitureNamed(string name)
        {
            foreach ((string other, PlaceableShipObject furniture) in FurniturePositions.InShip())
                if (other == name) return furniture.parentObject.transform;
            return null;
        }

        private static int MostTurnOf(GrabbableObject item) => item is KeyItem ? AnyTurn : MostTurn;

        private static bool IsIn(GrabbableObject item, Pile pile)
        {
            if (item.transform.parent != pile.parent || item.floorYRot == -1) return false;
            Vector3 off = pile.parent.TransformPoint(item.targetFloorPosition) - pile.spot;
            return Mathf.Abs(off.y) < 0.01f && new Vector2(off.x, off.z).magnitude < Scatter + 0.01f &&
                Mathf.Abs(Mathf.DeltaAngle(item.floorYRot, pile.turn)) < MostTurnOf(item) + 1;
        }

        /// <summary>A random spot close by at the same height, on the same surface and not behind a wall. Else the spot itself.</summary>
        private static Vector3 Scattered(Vector3 spot)
        {
            bool found = SurfaceBelow(spot, out float height);
            for (int tries = 0; tries < 10; tries++)
            {
                Vector2 offset = Random.insideUnitCircle * (found ? Scatter : UncheckedScatter);
                Vector3 to = spot + new Vector3(offset.x, 0, offset.y);
                if (!found) return to;
                Vector3 up = Vector3.up * 0.1f;
                if (SurfaceBelow(to, out float other) && Mathf.Abs(other - height) < 0.02f &&
                    !Physics.Linecast(spot + up, to + up, Surfaces, QueryTriggerInteraction.Ignore)) return to;
            }
            return spot;
        }

        // From a bit above, as some items lie right on it or a little in it.
        private static bool SurfaceBelow(Vector3 spot, out float height)
        {
            bool hit = Physics.Raycast(spot + Vector3.up * 0.1f, Vector3.down, out RaycastHit surface, 1, Surfaces, QueryTriggerInteraction.Ignore);
            height = surface.point.y;
            return hit;
        }

        /// <summary>In the ship's room, so not on the platform, the railing, the roof or the ladder. A bit above the floor, as the game checks it for players.</summary>
        private static bool IsInRoom(Vector3 spot) => Round.shipInnerRoomBounds.bounds.Contains(spot + Vector3.up * 0.25f);

        private static Vector3 LandsAt(GrabbableObject item) =>
            item.transform.parent != null ? item.transform.parent.TransformPoint(item.targetFloorPosition) : item.targetFloorPosition;

        // ---- Moving

        /// <param name="dropper">Who just put it down, for Auto-Pile.</param>
        private static void MoveToPile(GrabbableObject item, PlayerControllerB dropper)
        {
            try
            {
                if (!TryGetPile(item, out Pile pile) || IsIn(item, pile)) return;
                Vector3 to = Scattered(pile.spot);
                Vector3 spot = pile.parent.InverseTransformPoint(to);
                int most = MostTurnOf(item);
                int turn = (int)Mathf.Repeat(pile.turn + Random.Range(-most, most + 1), 360);
                bool inRoom = IsInRoom(to), wasInRoom = item.isInShipRoom;

                foreach (ulong client in NetworkManager.Singleton.ConnectedClientsIds.ToList())
                    if (client != NetworkManager.ServerClientId) Send(client, item, pile.parent, spot, turn, inRoom);

                // The host's own game.
                PlayerControllerB by = dropper != null ? dropper : GameNetworkManager.Instance.localPlayerController;
                by.SetItemInElevator(inRoom, true, item);
                // As when it's dropped in there: for the list at the end of the day.
                if (inRoom && !wasInRoom && !Round.inShipPhase) RoundManager.Instance.CollectNewScrapForThisRound(item);
                item.transform.SetParent(pile.parent, true);
                item.startFallingPosition = item.transform.localPosition;
                item.targetFloorPosition = spot;
                item.floorYRot = turn;
                item.reachedFloorTarget = false;
                item.fallTime = 0;
            }
            catch (Exception e) { Mod.Log.LogError($"Could not move {item.itemProperties?.itemName} to its pile: {e}"); }
        }

        /// <summary>
        /// Tells one player. It's sent as another player who drops it, who then looks empty-handed to them: an empty slot, or
        /// else someone who holds nothing.
        /// </summary>
        private static void Send(ulong client, GrabbableObject item, Transform parent, Vector3 spot, int turn, bool inRoom)
        {
            PlayerControllerB host = GameNetworkManager.Instance.localPlayerController;
            PlayerControllerB by = ShipPapers.SlotToDropAs();
            if (by == host) by = Round.allPlayerScripts.FirstOrDefault(p => p.OwnerClientId != client && !p.isHoldingObject) ?? host;
            OnlyTo.Client = client;
            try
            {
                VoidDeathItems.Throw(by, item, true, inRoom, Round.elevatorTransform.InverseTransformPoint(parent.TransformPoint(spot)), turn);
                if (parent == Round.elevatorTransform) return;
                // Without anyone to send this as, it still lies on the furniture for them, but doesn't move along with it.
                if (item.itemProperties.isScrap)
                    by = Round.allPlayerScripts.FirstOrDefault(p => p.OwnerClientId != client && p.isPlayerControlled && !p.isHoldingObject &&
                        p.isInElevator && p.isInHangarShipRoom == inRoom);
                if (by != null)
                    PlaceObjectClientRpc.Invoke(by, new object[] { (NetworkObjectReference)parent.GetComponent<NetworkObject>(), spot, false, (NetworkObjectReference)item.NetworkObject });
            }
            finally { OnlyTo.Client = null; }
        }

        // ---- What the host puts down, for Save. These two run in the game of the player who does, for every way to do that.

        [HarmonyPatch(typeof(PlayerControllerB), nameof(PlayerControllerB.SetObjectAsNoLongerHeld))]
        [HarmonyPostfix]
        private static void Dropped(PlayerControllerB __instance, GrabbableObject dropObject) => PutDown(__instance, dropObject);

        [HarmonyPatch(typeof(PlayerControllerB), nameof(PlayerControllerB.PlaceGrabbableObject))]
        [HarmonyPostfix]
        private static void Placed(PlayerControllerB __instance, GrabbableObject placeObject) => PutDown(__instance, placeObject);

        private static void PutDown(PlayerControllerB player, GrabbableObject item)
        {
            try
            {
                // Not what a dying player loses.
                if (!LobbyListing.IsHost || GameNetworkManager.Instance == null || player != GameNetworkManager.Instance.localPlayerController || player.isPlayerDead) return;
                bool tool = IsTool(item);
                if (!tool && !IsScrap(item)) return;
                Transform parent = item.transform.parent;
                if (parent == null || item.GetComponentInParent<VehicleController>() != null) return;
                Transform on = Round.elevatorTransform;
                string furniture = null;
                foreach ((string name, PlaceableShipObject piece) in FurniturePositions.InShip())
                    if (parent.IsChildOf(piece.parentObject.transform)) (furniture, on) = (name, piece.parentObject.transform);
                if (furniture == null && !parent.IsChildOf(on)) return; // outside

                // As the game turns it once it lies there.
                float turn = item.floorYRot == -1 ? item.transform.eulerAngles.y - 90 - item.itemProperties.floorYOffset : item.floorYRot;
                float yaw = turn + 90 + Offset(item, tool);
                Vector3 spot = parent.TransformPoint(item.targetFloorPosition) - Vector3.up * Above(item, tool);
                var at = new PilePosition
                {
                    furniture = furniture,
                    position = ToArray(on.InverseTransformPoint(spot)),
                    facing = ToArray(on.InverseTransformDirection(Quaternion.Euler(0, yaw, 0) * Vector3.forward)),
                };
                if (tool) lastTool = (item.itemProperties.itemName, at);
                else lastScrap = at;
            }
            catch (Exception e) { Mod.Log.LogError($"Could not note where {item?.itemProperties?.itemName} was put down: {e}"); }
        }

        [HarmonyPatch(typeof(StartOfRound), "Start")]
        [HarmonyPostfix]
        private static void Started() => (lastTool, lastScrap) = (null, null); // of an earlier game

        // ---- Auto-Pile. The first two run on the host when any player, also the host, puts something down. Save still takes
        // the spot where the host put it down, as that is noted before it's moved.

        [HarmonyPatch(typeof(PlayerControllerB), "ThrowObjectServerRpc")]
        [HarmonyPostfix]
        private static void AnyoneDropped(PlayerControllerB __instance, NetworkObjectReference grabbedObject) => StartAutoPile(__instance, grabbedObject);

        [HarmonyPatch(typeof(PlayerControllerB), "PlaceObjectServerRpc")]
        [HarmonyPostfix]
        private static void AnyonePlaced(PlayerControllerB __instance, NetworkObjectReference grabbedObject) => StartAutoPile(__instance, grabbedObject);

        private static bool IsOnFor(GrabbableObject item) => Mod.Settings.AutoPileTools && IsTool(item) || Mod.Settings.AutoPileScrap && IsScrap(item);

        private static void StartAutoPile(PlayerControllerB dropper, NetworkObjectReference reference)
        {
            if (!LobbyListing.IsHost || Round == null) return;
            if (!reference.TryGet(out NetworkObject obj) || obj == null) return;
            GrabbableObject item = obj.GetComponent<GrabbableObject>();
            if (IsOnFor(item)) Round.StartCoroutine(AutoPile(dropper, item));
        }

        private static IEnumerator AutoPile(PlayerControllerB dropper, GrabbableObject item)
        {
            // Using a ladder drops it, and the host may hear of the drop just before the use.
            yield return new WaitForSeconds(0.2f);
            // An Easter egg may explode where it lands. Only one that didn't goes to the pile.
            if (item is StunGrenadeItem { explodeOnCollision: true })
            {
                float until = Time.time + 5;
                yield return new WaitUntil(() => item == null || item.reachedFloorTarget || Time.time > until);
                yield return new WaitForSeconds(1);
            }
            if (item == null || Round == null || Round.firingPlayersCutsceneRunning) yield break;
            // Also while the ship lands or leaves: it's all relative to the ship. Not if someone took it again.
            if (Lying().Contains(item) && IsWhereItCounts(item)) MoveToPile(item, dropper);
        }

        /// <summary>Scrap only if it was put down inside (Zac).</summary>
        private static bool IsWhereItCounts(GrabbableObject item) => !IsScrap(item) || IsInRoom(LandsAt(item));

        /// <summary>When one of the checkboxes is turned on in a game: also what already lies there (Zac), by the same rules as a drop.</summary>
        public static void AutoPileTurnedOn(bool scrap)
        {
            if (LobbyListing.IsHost && Round != null) Round.StartCoroutine(AutoPileAll(scrap));
        }

        // A few at a time, as a ship can be full of scrap and each one is a message or two to every player.
        private static IEnumerator AutoPileAll(bool scrap)
        {
            const int atOnce = 5;
            var tried = new HashSet<GrabbableObject>();
            while (Round != null && !Round.firingPlayersCutsceneRunning)
            {
                // Looked up again each time: someone may have taken one, or turned the checkbox off.
                List<GrabbableObject> next = Lying().Where(item => !tried.Contains(item) && IsScrap(item) == scrap && IsOnFor(item) && item.reachedFloorTarget && IsWhereItCounts(item) &&
                    TryGetPile(item, out Pile pile) && !IsIn(item, pile)).Take(atOnce).ToList();
                if (next.Count == 0) break;
                foreach (GrabbableObject item in next)
                {
                    tried.Add(item);
                    MoveToPile(item, null);
                }
                yield return new WaitForSeconds(0.1f);
            }
            MenuFramework.Menus.Refresh(); // Load may have nothing left to do
        }

        // ---- Joining

        /// <summary>A player who joined has loaded the ship: this is where their game asks who holds what.</summary>
        [HarmonyPatch(typeof(StartOfRound), nameof(StartOfRound.SyncAlreadyHeldObjectsServerRpc))]
        [HarmonyPostfix]
        private static void Joined(StartOfRound __instance, int joiningClientId)
        {
            if (LobbyListing.IsHost && (ulong)joiningClientId != NetworkManager.ServerClientId) __instance.StartCoroutine(SendPiles((ulong)joiningClientId));
        }

        private static IEnumerator SendPiles(ulong client)
        {
            yield return new WaitForSeconds(2); // their game first lets everything fall
            if (Round == null || !NetworkManager.Singleton.ConnectedClientsIds.Contains(client)) yield break;
            try
            {
                foreach (GrabbableObject item in Lying())
                    if (!item.itemProperties.isScrap && TryGetPile(item, out Pile pile) && IsIn(item, pile))
                        Send(client, item, pile.parent, item.targetFloorPosition, item.floorYRot, item.isInShipRoom);
            }
            catch (Exception e) { Mod.Log.LogError($"Could not send the tool piles to client {client}: {e}"); }
        }

        private static float[] ToArray(Vector3 v) => new[] { v.x, v.y, v.z };
        private static Vector3 ToVector(float[] a) => new Vector3(a[0], a[1], a[2]);
    }
}
