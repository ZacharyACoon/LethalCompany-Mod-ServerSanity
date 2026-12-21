using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using GameNetcodeStuff;
using HarmonyLib;
using Unity.Netcode;
using UnityEngine;

namespace ServerSanity
{
    /// <summary>
    /// Host only: removes all spray paint, for everyone: from the ship, the players, and anything outside.
    ///
    /// Game code (SprayPaintItem of the installed game, checked):
    /// - Each player's game has its own paint, and nothing the host can send removes it. But it only keeps the last 600
    ///   spots (maxSprayPaintDecals): each new one after that is the oldest one, moved. So 600 new ones somewhere
    ///   nobody can see move all paint there.
    /// - That place is the platform that the players who aren't in the game stand on (notSpawnedPosition), a kilometer from
    ///   the ship. It's in the ship's scene, so it's there for everyone, in orbit and on every moon.
    /// - SprayPaintClientRpc adds a spot where the ray it's given hits something within 7 m. It's ignored by whoever owns
    ///   the can, when nobody holds the can, and within 0.175 m of that can's last spot.
    /// - So the host spawns a can of its own, and tells each player's game that some other player holds it: an unused or
    ///   dead one if there is one, as nobody sees those. That's put back, and the can removed, right after.
    /// </summary>
    internal static class ClearSprayPaint
    {
        private const float Settle = 1; // seconds for the new can to start in everyone's game
        private const int PerFrame = 10;
        private const int Spots = 20; // a row of them, a meter apart
        private const float Aside = 15; // meters from where the unused players stand; the platform goes on for 25

        private static readonly MethodInfo GrabObjectClientRpc = AccessTools.Method(typeof(PlayerControllerB), "GrabObjectClientRpc");
        private static readonly MethodInfo SwitchToSlotClientRpc = AccessTools.Method(typeof(PlayerControllerB), "SwitchToSlotClientRpc");

        private static StartOfRound clearing; // the game it's being done in, so that leaving halfway doesn't block the next one

        internal static bool InGame => LobbyListing.IsHost && StartOfRound.Instance != null;

        internal static bool Busy => clearing != null && clearing == StartOfRound.Instance;

        internal static void Clear()
        {
            if (!InGame || Busy) return;

            // The host's own game, like the game's shower does it.
            int cleared = 0;
            foreach (GameObject paint in SprayPaintItem.sprayPaintDecals)
            {
                if (paint == null || !paint.activeSelf) continue;
                paint.SetActive(false);
                cleared++;
            }
            Mod.Log.LogInfo($"Cleared the spray paint ({cleared} spots here).");

            if (Others().Any()) StartOfRound.Instance.StartCoroutine(ClearForOthers(StartOfRound.Instance));
        }

        private static IEnumerable<ulong> Others() =>
            NetworkManager.Singleton.ConnectedClientsIds.Where(id => id != NetworkManager.ServerClientId);

        private static IEnumerator ClearForOthers(StartOfRound round)
        {
            Item kind = round.allItemsList.itemsList.FirstOrDefault(IsSprayPaint);
            Vector3 above = round.notSpawnedPosition.position + Vector3.left * Aside;
            if (kind == null || !Physics.Raycast(above, Vector3.down, out RaycastHit platform, 50, 1 << 0, QueryTriggerInteraction.Ignore))
            {
                Failed(kind == null ? "no spray paint can in the game" : "nowhere to put it", "the other players");
                yield break;
            }

            clearing = round;
            SprayPaintItem can = null;
            var holders = new Dictionary<ulong, PlayerControllerB>(); // by whose game it's for
            try
            {
                // Where it's going to be held, as it's seen there for a moment.
                PlayerControllerB first = Others().Select(id => Holder(round, id)).FirstOrDefault(p => p != null);
                can = Object.Instantiate(kind.spawnPrefab, first != null ? first.transform.position : above, Quaternion.identity, round.propsContainer)
                    .GetComponent<SprayPaintItem>();
                can.itemUsedUp = true; // only here: keeps it out of the save file
                can.NetworkObject.Spawn();
                yield return new WaitForSeconds(Settle);

                var missed = new List<ulong>();
                if (can != null)
                    foreach (ulong id in Others().ToList())
                    {
                        PlayerControllerB holder = Holder(round, id);
                        if (holder == null) { missed.Add(id); continue; }
                        holders[id] = holder;
                        SendTo(id, GrabObjectClientRpc, holder, true, (NetworkObjectReference)can.NetworkObject);
                    }

                int sent = 0;
                int all = can != null ? can.maxSprayPaintDecals : 0;
                while (sent < all && can != null && can.IsSpawned) // gone when the ship left meanwhile
                {
                    for (int i = 0; i < PerFrame && sent < all; i++, sent++)
                        can.SprayPaintClientRpc(platform.point + Vector3.up + Vector3.forward * (sent % Spots), Vector3.down);
                    yield return null;
                }

                if (all == 0 || sent < all) Failed("interrupted", "the other players");
                else
                {
                    Mod.Log.LogInfo($"Cleared the spray paint for {holders.Count} other player(s).");
                    if (missed.Count > 0)
                        Failed("every other player's hands are full", string.Join(", ", missed.Select(id => Name(round, id))));
                }
            }
            finally
            {
                // Back to what that player really holds, then the can disappears.
                foreach (KeyValuePair<ulong, PlayerControllerB> held in holders)
                    if (held.Value != null && Others().Contains(held.Key)) SendTo(held.Key, SwitchToSlotClientRpc, held.Value, held.Value.currentItemSlot);
                if (can != null && can.IsSpawned) can.NetworkObject.Despawn();
                clearing = null;
            }
        }

        private static bool IsSprayPaint(Item item)
        {
            SprayPaintItem can = item != null && item.spawnPrefab != null ? item.spawnPrefab.GetComponent<SprayPaintItem>() : null;
            return can != null && !can.isWeedKillerSprayBottle;
        }

        /// <summary>
        /// Who holds the can in this player's game: never that player. Preferably one who isn't playing, then the host. Null
        /// if none has room for it.
        /// </summary>
        private static PlayerControllerB Holder(StartOfRound round, ulong id) =>
            round.allPlayerScripts.Where(p => p.OwnerClientId != id && (p.ItemOnlySlot == null || p.ItemSlots.Any(item => item == null)))
                .OrderBy(p => p.isPlayerControlled).ThenBy(p => p.OwnerClientId != NetworkManager.ServerClientId).FirstOrDefault();

        private static void SendTo(ulong id, MethodInfo rpc, PlayerControllerB player, params object[] args)
        {
            OnlyTo.Client = id;
            try { rpc.Invoke(player, args); }
            finally { OnlyTo.Client = null; }
        }

        private static string Name(StartOfRound round, ulong id) =>
            round.allPlayerScripts.FirstOrDefault(p => p.isPlayerControlled && p.OwnerClientId == id)?.playerUsername ?? $"player {id}";

        private static void Failed(string why, string who)
        {
            Mod.Log.LogWarning($"Could not clear the spray paint for {who}: {why}.");
            if (HUDManager.Instance != null) HUDManager.Instance.DisplayTip("Spray paint", $"Not cleared for {who}: {why}.");
        }
    }
}
