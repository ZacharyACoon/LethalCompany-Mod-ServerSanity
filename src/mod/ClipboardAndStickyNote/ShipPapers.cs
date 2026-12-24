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

namespace ServerSanity
{
    /// <summary>
    /// The clipboard and the sticky note in the ship: their saved positions (with the furniture's), and their lock.
    ///
    /// Game code (the installed game, its ship scene and its Netcode, checked):
    /// - They aren't furniture but items, which are picked up and dropped. They're part of the ship's scene and not in the
    ///   save file, so they're back in their first place each time a game is hosted.
    /// - A dropped item is sent as a spot and which way it's turned, and every game lays it flat there. Once it has landed,
    ///   the game leaves it alone.
    /// - The host can despawn an object of the scene without removing it, and spawn it again. That sends every game where
    ///   it is and its whole rotation. Players who join get the same. So that's how these two are moved, once they lie still.
    /// - But a game keeps an item that lies still at the spot it last landed on (targetFloorPosition), every frame, and
    ///   spawning it again doesn't change that. So with other players here, it's first dropped on the spot, which sets
    ///   that in every game, then spawned again for the rotation. A player who joins later sets it from where it is.
    /// </summary>
    internal static class ShipPapers
    {
        private const float Settle = 1; // seconds for an item to land in everyone's game too

        private static readonly HashSet<GrabbableObject> moving = new HashSet<GrabbableObject>();

        internal static bool IsOne(GrabbableObject item) => NameOf(item) != null;

        private static string NameOf(GrabbableObject item) =>
            item == null || item.itemProperties == null ? null :
            item is ClipboardItem ? "clipboard_item" :
            item.itemProperties.name == "StickyNote" ? "sticky_note_item" : null;

        private static StartOfRound Round => StartOfRound.Instance;

        /// <summary>Not held by anyone, not in a belt bag, and one of the scene's.</summary>
        private static bool IsFree(GrabbableObject item) => item != null && item.IsSpawned && item.NetworkObject.IsSceneObject == true &&
            !item.isHeld && !item.heldByPlayerOnServer && !item.isHeldByEnemy &&
            !Object.FindObjectsOfType<BeltBagItem>().Any(bag => bag.objectsInBag.Contains(item));

        private static IEnumerable<(string name, GrabbableObject item)> Free() =>
            Object.FindObjectsOfType<GrabbableObject>().Select(item => (name: NameOf(item), item)).Where(p => p.name != null && IsFree(p.item) && !moving.Contains(p.item));

        private static IEnumerable<(string name, GrabbableObject item)> InShip() =>
            Free().Where(p => p.item.reachedFloorTarget && (p.item.isInElevator || Round.shipBounds.bounds.Contains(p.item.transform.position)));

        // Both relative to the ship.
        private static Vector3 Spot(GrabbableObject item) => Round.elevatorTransform.InverseTransformPoint(item.transform.position);
        private static Quaternion Turn(GrabbableObject item) => Quaternion.Inverse(Round.elevatorTransform.rotation) * item.transform.rotation;

        private static bool HasPlace(FurniturePosition at) => at?.position?.Length == 3 && at.rotation?.Length == 3;
        private static Vector3 ToVector(float[] a) => new Vector3(a[0], a[1], a[2]);

        private static bool IsAt(GrabbableObject item, FurniturePosition at) => HasPlace(at) &&
            Vector3.Distance(Spot(item), ToVector(at.position)) < 0.01f && Quaternion.Angle(Turn(item), Quaternion.Euler(ToVector(at.rotation))) < 0.5f;

        internal static bool HasUnsaved(Dictionary<string, FurniturePosition> saved) =>
            InShip().Any(p => !saved.TryGetValue(p.name, out FurniturePosition at) || !IsAt(p.item, at));

        internal static bool HasUnloaded(Dictionary<string, FurniturePosition> saved) =>
            Free().Any(p => saved.TryGetValue(p.name, out FurniturePosition to) && HasPlace(to) && !IsAt(p.item, to));

        /// <summary>One that is held or outside keeps what it was last saved with.</summary>
        internal static void Save(Dictionary<string, FurniturePosition> saved)
        {
            // Says which were left out and why, as Load can only move what was saved.
            foreach (GrabbableObject item in Object.FindObjectsOfType<GrabbableObject>().Where(IsOne))
                Mod.Log.LogInfo($"Furniture Positions: {NameOf(item)} scene object {item.NetworkObject.IsSceneObject}, free {IsFree(item)}, landed {item.reachedFloorTarget}, in ship {item.isInElevator || Round.shipBounds.bounds.Contains(item.transform.position)}.");
            foreach ((string name, GrabbableObject item) in InShip())
            {
                Vector3 spot = Spot(item), turn = Turn(item).eulerAngles;
                saved[name] = new FurniturePosition { position = new[] { spot.x, spot.y, spot.z }, rotation = new[] { turn.x, turn.y, turn.z } };
            }
        }

        internal static void Load(Dictionary<string, FurniturePosition> saved)
        {
            moving.RemoveWhere(item => item == null); // of an earlier game
            foreach ((string name, GrabbableObject item) in Free().ToList())
                if (saved.TryGetValue(name, out FurniturePosition to) && HasPlace(to) && !IsAt(item, to))
                    Round.StartCoroutine(Move(name, item, ToVector(to.position), Quaternion.Euler(ToVector(to.rotation))));
        }

        private static IEnumerator Move(string name, GrabbableObject item, Vector3 spot, Quaternion turn)
        {
            moving.Add(item);
            try
            {
                // It first has to land on the spot in everyone's game. Each game keeps an item that isn't held or falling
                // at the spot it last landed on, every frame, and spawning it again doesn't change that spot. So without
                // this, the other players would see it back where it was, turned the new way. Not needed when nobody else
                // is here and it already lies in the ship, as the host's own spot is set below.
                bool others = Round.connectedPlayersAmount > 0;
                if (others || !item.reachedFloorTarget || item.transform.parent == null || item.transform.parent == Round.propsContainer)
                {
                    if (!Try(name, () => Drop(item, spot))) yield break;
                    yield return new WaitUntil(() => !IsFree(item) || item.reachedFloorTarget);
                    yield return new WaitForSeconds(Settle);
                }
                // Someone may have picked it up, or the ship may be on its way by now.
                if (IsFree(item) && item.reachedFloorTarget && FurniturePositions.CanSave) Try(name, () => Put(item, spot, turn));
            }
            finally { moving.Remove(item); }
            MenuFramework.Menus.Refresh();
        }

        private static bool Try(string name, Action action)
        {
            try { action(); return true; }
            catch (Exception e) { Mod.Log.LogError($"Could not move the {name}: {e}"); return false; }
        }

        private static void Put(GrabbableObject item, Vector3 spot, Quaternion turn)
        {
            item.transform.SetPositionAndRotation(Round.elevatorTransform.TransformPoint(spot), Round.elevatorTransform.rotation * turn);
            item.targetFloorPosition = item.transform.localPosition;
            item.NetworkObject.Despawn(false);
            item.NetworkObject.Spawn(true);
        }

        /// <summary>Who to move an item as: an empty player slot if there is one, as this also marks that player as holding nothing.</summary>
        internal static PlayerControllerB SlotToDropAs() =>
            Enumerable.Range(0, Round.allPlayerScripts.Length)
                .Where(slot => !Round.allPlayerScripts[slot].isPlayerControlled && !Round.allPlayerScripts[slot].isPlayerDead && !Round.ClientPlayerList.ContainsValue(slot))
                .Select(slot => Round.allPlayerScripts[slot]).FirstOrDefault() ?? GameNetworkManager.Instance.localPlayerController;

        /// <summary>As if a player dropped it there.</summary>
        private static void Drop(GrabbableObject item, Vector3 spot)
        {
            VoidDeathItems.Throw(SlotToDropAs(), item, true, item.isInShipRoom, spot, 0);

            // The host's own game, which may have skipped that: it does so for a player that is its own.
            item.transform.SetParent(Round.elevatorTransform, true);
            item.isInElevator = true;
            item.startFallingPosition = item.transform.localPosition;
            item.targetFloorPosition = spot;
            item.floorYRot = 0;
            item.hasHitGround = false;
            item.reachedFloorTarget = false;
            item.fallTime = 0;
        }

        internal static (Vector3 spot, Quaternion turn) PlaceOf(GrabbableObject item) => (Spot(item), Turn(item));

        internal static bool IsInShip(GrabbableObject item) => item.isInElevator || Round.shipBounds.bounds.Contains(item.transform.position);

        /// <summary>Puts it back there once the drop is done, as Load does. Not if someone picks it up again first.</summary>
        internal static void Return(GrabbableObject item, Vector3 spot, Quaternion turn) => Round.StartCoroutine(ReturnWhenFree(item, spot, turn));

        private static IEnumerator ReturnWhenFree(GrabbableObject item, Vector3 spot, Quaternion turn)
        {
            float until = Time.time + 5;
            yield return new WaitUntil(() => item == null || IsFree(item) || Time.time > until);
            if (item == null || !IsFree(item) || moving.Contains(item)) yield break;
            Mod.Log.LogInfo($"Putting the {NameOf(item)} back.");
            yield return Move(NameOf(item), item, spot, turn);
        }

        /// <summary>For Auto-Load when a game is hosted. The items only take their first place in the first frame.</summary>
        internal static IEnumerator LoadWhenReady()
        {
            yield return null;
            yield return null;
            FurnitureAutoLoadPatch.Load();
        }
    }

    /// <summary>
    /// With "move furniture." approval on (require_approval_furniture): players who aren't on the Trust List can pick them
    /// up, but once they drop them anywhere, they go back where they were taken from, as Load moves them (Zac). They
    /// can't put them in a belt bag.
    /// </summary>
    [HarmonyPatch]
    internal static class ShipPapersLock
    {
        private static readonly MethodInfo CancelAddObjectToBagClientRpc = AccessTools.Method(typeof(BeltBagItem), "CancelAddObjectToBagClientRpc");

        // Where each was when a player who isn't trusted picked it up.
        private static readonly Dictionary<GrabbableObject, (Vector3 spot, Quaternion turn)> taken = new Dictionary<GrabbableObject, (Vector3, Quaternion)>();

        private static GrabbableObject PaperOf(object reference) =>
            ((NetworkObjectReference)reference).TryGet(out NetworkObject obj) && obj != null && ShipPapers.IsOne(obj.GetComponentInChildren<GrabbableObject>())
                ? obj.GetComponentInChildren<GrabbableObject>() : null;

        [HarmonyPatch(typeof(PlayerControllerB), "GrabObjectServerRpc")]
        [HarmonyPrefix]
        private static void Grabbed(PlayerControllerB __instance, NetworkObjectReference grabbedObject)
        {
            if (!Mod.Settings.RequireApprovalFurniture || !RequestLock.IsLockedOut(__instance, PlayerList.Trusted, out _)) return;
            taken.Keys.Where(i => i == null).ToList().ForEach(i => taken.Remove(i)); // of an earlier game
            GrabbableObject paper = PaperOf(grabbedObject);
            if (paper != null && !taken.ContainsKey(paper) && ShipPapers.IsInShip(paper)) taken[paper] = ShipPapers.PlaceOf(paper);
        }

        [HarmonyPatch(typeof(PlayerControllerB), "ThrowObjectServerRpc")]
        [HarmonyPostfix]
        private static void Thrown(NetworkObjectReference grabbedObject) => Dropped(grabbedObject);

        [HarmonyPatch(typeof(PlayerControllerB), "PlaceObjectServerRpc")]
        [HarmonyPostfix]
        private static void Placed(NetworkObjectReference grabbedObject) => Dropped(grabbedObject);

        private static void Dropped(NetworkObjectReference grabbedObject)
        {
            if (!LobbyListing.IsHost) return;
            GrabbableObject paper = PaperOf(grabbedObject);
            if (paper == null || !taken.TryGetValue(paper, out var from)) return;
            taken.Remove(paper);
            if (Mod.Settings.RequireApprovalFurniture) ShipPapers.Return(paper, from.spot, from.turn);
        }

        /// <summary>After Cheat Detection's own check of the same request.</summary>
        [HarmonyPatch(typeof(BeltBagItem), "TryAddObjectToBagServerRpc")]
        [HarmonyPriority(Priority.Low)]
        [HarmonyPrefix]
        private static bool Bagged(BeltBagItem __instance, MethodBase __originalMethod, object[] __args)
        {
            if (!Mod.Settings.RequireApprovalFurniture || !RequestLock.IsLockedOut(__instance, PlayerList.Trusted, out ulong client)) return true;
            if (PaperOf(__args[0]) == null) return true;
            // The game's own way to say no.
            RequestLock.Refuse(__instance, __originalMethod, client,
                () => CancelAddObjectToBagClientRpc.Invoke(__instance, new object[] { StartOfRound.Instance.ClientPlayerList[client] }));
            return false;
        }
    }
}
