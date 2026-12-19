using System;
using System.Collections.Generic;
using Unity.Netcode;
using UnityEngine;

namespace ServerSanity
{
    /// <summary>Where one piece of furniture stands, as the game's own placing code takes it.</summary>
    public class FurniturePosition
    {
        public float[] position;
        public float[] rotation;
        public bool stored; // in storage; the position is then where it last stood, if known
    }

    /// <summary>One saved furniture layout, used for every save file and saved with the settings.</summary>
    internal static class FurniturePositions
    {
        private static Dictionary<string, FurniturePosition> saved
        {
            get => Mod.Settings.SavedFurniture;
            set => Mod.Settings.SavedFurniture = value;
        }

        // The game places furniture at world positions, so only while the ship is in orbit or landed, as in build mode.
        public static bool CanSave
        {
            get
            {
                StartOfRound round = StartOfRound.Instance;
                return round != null && round.IsServer && !round.firingPlayersCutsceneRunning && (round.inShipPhase || round.shipHasLanded);
            }
        }

        public static bool CanLoad => CanSave && saved != null;

        /// <summary>Whether Save would change the saved layout. Not right after Save or Load, until something is moved.</summary>
        public static bool HasUnsaved
        {
            get
            {
                if (!CanSave) return false;
                if (saved == null) return true;
                foreach ((string name, PlaceableShipObject furniture) in InShip())
                    if (!saved.TryGetValue(name, out FurniturePosition at) || at == null || at.stored || !IsAt(furniture, at)) return true;
                foreach (UnlockableItem item in StartOfRound.Instance.unlockablesList.unlockables)
                    if (item.inStorage && !(saved.TryGetValue(item.unlockableName, out FurniturePosition at) && at != null && at.stored)) return true;
                return false;
            }
        }

        /// <summary>Whether Load has something to move or store. Not while the furniture is as it was saved.</summary>
        public static bool HasUnloaded
        {
            get
            {
                if (!CanLoad) return false;
                foreach ((string name, PlaceableShipObject furniture) in InShip())
                {
                    if (furniture.inUse || !saved.TryGetValue(name, out FurniturePosition to) || to == null) continue;
                    if (to.stored || (HasPlace(to) && !IsAt(furniture, to))) return true;
                }
                return false;
            }
        }

        public static void Save()
        {
            if (!CanSave) return;
            // Furniture that isn't owned right now keeps what it was last saved with.
            if (saved == null) saved = new Dictionary<string, FurniturePosition>();
            foreach ((string name, PlaceableShipObject furniture) in InShip())
                saved[name] = new FurniturePosition { position = ToArray(Position(furniture)), rotation = ToArray(Rotation(furniture)) };
            // Stored furniture may not exist in the ship at all, so this goes by the game's list.
            foreach (UnlockableItem item in StartOfRound.Instance.unlockablesList.unlockables)
            {
                if (!item.inStorage) continue;
                if (!saved.TryGetValue(item.unlockableName, out FurniturePosition at) || at == null) saved[item.unlockableName] = at = new FurniturePosition();
                at.stored = true;
            }
            Mod.Settings.Save();
        }

        /// <summary>Moves the furniture in the ship to its saved positions, or into storage, for everyone.</summary>
        /// <param name="only">The unlockable ID of a piece just bought, which is never stored; null for all furniture.</param>
        public static void Load(int? only = null)
        {
            if (!CanLoad) return;
            foreach ((string name, PlaceableShipObject furniture) in InShip())
            {
                if (only != null && furniture.unlockableID != only) continue;
                if (furniture.inUse) continue; // someone is at the terminal; the game doesn't let it be moved either
                if (!saved.TryGetValue(name, out FurniturePosition to) || to == null) continue;
                try
                {
                    if (to.stored && only == null) Store(furniture);
                    else if (HasPlace(to) && !IsAt(furniture, to)) Place(furniture, ToVector(to.position), ToVector(to.rotation));
                }
                catch (Exception e) { Mod.Log.LogError($"Could not move {name}: {e}"); }
            }
        }

        // What the game runs when someone stores furniture: it tells every player, and refuses if there is scrap on it.
        private static void Store(PlaceableShipObject furniture) =>
            ShipBuildModeManager.Instance.StoreObjectServerRpc(furniture.parentObject.GetComponent<NetworkObject>(), 0); // 0: the host

        private static bool HasPlace(FurniturePosition at) => at.position?.Length == 3 && at.rotation?.Length == 3;

        /// <summary>Already there, for everyone: the game sends every move to all players. So nothing is sent twice.</summary>
        private static bool IsAt(PlaceableShipObject furniture, FurniturePosition at) =>
            HasPlace(at) && Vector3.Distance(Position(furniture), ToVector(at.position)) < 0.01f
            && Quaternion.Angle(Quaternion.Euler(Rotation(furniture)), Quaternion.Euler(ToVector(at.rotation))) < 0.5f;

        private static void Place(PlaceableShipObject furniture, Vector3 position, Vector3 rotation)
        {
            ShipBuildModeManager builder = ShipBuildModeManager.Instance;
            builder.PlaceShipObject(position, rotation, furniture, false);
            furniture.parentObject.MoveToOffset(); // now, not at the end of the frame, so loading again right away sees it in place
            if (StartOfRound.Instance.connectedPlayersAmount == 0) return; // players who join later get the positions then
            // The message the game sends every player when someone moves furniture. Like then, the one who moved it
            // (the host) skips it.
            int host = (int)GameNetworkManager.Instance.localPlayerController.playerClientId;
            builder.PlaceShipObjectClientRpc(position, rotation, furniture.parentObject.GetComponent<NetworkObject>(), host);
        }

        /// <summary>The clipboard and the sticky note, which only count with the Include option on.</summary>
        internal static bool IsClipboardOrStickyNote(PlaceableShipObject furniture)
        {
            if (furniture == null) return false;
            string name = (furniture.parentObject != null ? furniture.parentObject.name : furniture.name).Replace(" ", "").ToLowerInvariant();
            return name.Contains("clipboard") || name.Contains("stickynote");
        }

        private static IEnumerable<(string, PlaceableShipObject)> InShip()
        {
            List<UnlockableItem> items = StartOfRound.Instance.unlockablesList.unlockables;
            foreach (PlaceableShipObject furniture in UnityEngine.Object.FindObjectsOfType<PlaceableShipObject>())
            {
                if (IsClipboardOrStickyNote(furniture))
                {
                    // Not bought, so maybe not in the game's list: saved by their own name.
                    if (!Mod.Settings.IncludeClipboardAndStickyNote || furniture.parentObject == null || furniture.parentObject.disableObject) continue;
                    bool listed = furniture.unlockableID >= 0 && furniture.unlockableID < items.Count;
                    yield return (listed ? items[furniture.unlockableID].unlockableName : furniture.parentObject.name, furniture);
                    continue;
                }
                if (furniture.unlockableID < 0 || furniture.unlockableID >= items.Count) continue;
                UnlockableItem item = items[furniture.unlockableID];
                if (item.inStorage || furniture.parentObject == null || furniture.parentObject.disableObject) continue;
                yield return (item.unlockableName, furniture);
            }
        }

        // PlaceShipObject puts the collider at the given position and the mesh at the given rotation.
        private static Vector3 Position(PlaceableShipObject furniture) => furniture.placeObjectCollider.transform.position;
        private static Vector3 Rotation(PlaceableShipObject furniture) => furniture.mainMesh.transform.eulerAngles;

        private static float[] ToArray(Vector3 v) => new[] { v.x, v.y, v.z };
        private static Vector3 ToVector(float[] a) => new Vector3(a[0], a[1], a[2]);
    }
}
