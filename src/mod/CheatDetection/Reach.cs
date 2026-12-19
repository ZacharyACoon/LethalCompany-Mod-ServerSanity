using System;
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
    /// How far a player is from something, as your own game sees it.
    ///
    /// Game code (PlayerControllerB of the installed game, checked): players grab and use things up to 5 m from their
    /// camera. They send their position whenever they moved half a meter, before anything they do next, so the host knows
    /// quite well where they are, and so does everyone it passes that on to. What lags behind is a teleport the host does first, so where the player was in the last
    /// few seconds counts too. The rest of the tolerance is for things that aren't in quite the same spot in every game.
    /// </summary>
    internal static class Reach
    {
        internal const float Arm = 8; // meters: the game's 5, and 3 of tolerance
        internal const float LetGo = 10; // meters: from an item they let go of, as dying in a blast can throw them away from it
        private const float Throw = 15; // meters: easter eggs and stun grenades go furthest, 12, and 3 of tolerance
        private const float Fall = 80; // meters below the player that the game looks for a floor to drop something on
        private const float Height = 2.5f; // of a player, so it's measured from the nearest part of them
        private const float Remember = 3; // seconds
        private const float SampleEvery = 0.1f;

        private static StartOfRound round; // the game that all of this is about
        private static readonly Queue<(float time, Vector3[] players)> history = new Queue<(float, Vector3[])>(); // by player slot
        private static float nextSample;

        // Dropped by a death, a disconnect or a teleport: every game then lets the item fall by itself, so next to an edge
        // it can end up much lower for one player than for another. Until it's picked up again, its height doesn't count.
        private static readonly HashSet<GrabbableObject> dropped = new HashSet<GrabbableObject>();

        private static readonly Dictionary<AnimatedObjectTrigger, float> lastUsed = new Dictionary<AnimatedObjectTrigger, float>();

        private static readonly FieldInfo TerminalTrigger = AccessTools.Field(typeof(Terminal), "terminalTrigger");
        private static Terminal terminal;
        private static readonly Dictionary<PlayerControllerB, float> lastOnTerminal = new Dictionary<PlayerControllerB, float>();

        private static float lastSafe;

        /// <summary>Also for a moment after the lever is pulled: what was sent before that can still arrive.</summary>
        internal static bool InOrbitOrCompany => IsSafe(StartOfRound.Instance) || Time.time - lastSafe < Remember;

        private static bool IsSafe(StartOfRound round) => round != null && (round.inShipPhase || AtCompany);

        internal static bool AtCompany => StartOfRound.Instance != null && StartOfRound.Instance.currentLevel != null &&
            StartOfRound.Instance.currentLevel.sceneName == VoidDeathItems.CompanyScene;

        /// <summary>The shortest distance measured since this was last reset, to tell the host about.</summary>
        internal static float Closest;

        /// <summary>Whether the player is, or just was, within this distance of the thing.</summary>
        internal static bool Near(PlayerControllerB player, Component thing, float distance = Arm) =>
            thing != null && Near(player, Bounds(thing), distance, thing is GrabbableObject item && dropped.Contains(item));

        internal static bool Near(PlayerControllerB player, Vector3 spot, float distance = Arm) =>
            Near(player, new[] { new Bounds(spot, Vector3.zero) }, distance, false);

        private static bool Near(PlayerControllerB player, IEnumerable<Bounds> bounds, float distance, bool anyHeight)
        {
            List<Vector3> places = Places(player);
            float closest = float.MaxValue;
            foreach (Bounds box in bounds)
                foreach (Vector3 place in places)
                    closest = Mathf.Min(closest, Distance(place, box, anyHeight));
            Closest = Mathf.Min(Closest, closest);
            return closest <= distance;
        }

        /// <summary>Whether the player is in the ship or close to it.</summary>
        internal static bool NearShip(PlayerControllerB player)
        {
            Collider room = StartOfRound.Instance.shipInnerRoomBounds;
            return room == null || Near(player, new[] { room.bounds }, Arm, false);
        }

        /// <summary>Whether the player could have thrown something to this spot. It can land far below them.</summary>
        internal static bool CanThrowTo(PlayerControllerB player, Vector3 spot)
        {
            Closest = float.MaxValue; // the host is told how far it was thrown, not what was measured before
            return Near(player, new[] { new Bounds(spot + Vector3.up * Fall / 2, Vector3.up * Fall) }, Throw, false);
        }

        /// <summary>Whether two things are within this distance of each other.</summary>
        internal static bool Together(Component one, Component other, float distance = Arm)
        {
            List<Bounds> others = Bounds(other);
            return Bounds(one).Any(a => others.Any(b => Gap(a, b) <= distance));
        }

        private static float Gap(Bounds a, Bounds b) => new Vector3(
            Mathf.Max(a.min.x - b.max.x, 0, b.min.x - a.max.x),
            Mathf.Max(a.min.y - b.max.y, 0, b.min.y - a.max.y),
            Mathf.Max(a.min.z - b.max.z, 0, b.min.z - a.max.z)).magnitude;

        /// <summary>
        /// Whether the player is using the terminal, or just was. The game tells everyone who is on it, before anything that
        /// player does there.
        /// </summary>
        internal static bool OnTerminal(PlayerControllerB player)
        {
            InteractTrigger trigger = TerminalInUseBy();
            if (terminal == null) return true;
            bool near = Near(player, terminal);
            Closest = float.MaxValue; // it's not about the distance
            if (trigger == null) return near; // no telling who is on it
            if (player.currentTriggerInAnimationWith == trigger) return true;
            if (lastOnTerminal.TryGetValue(player, out float time) && Time.time - time < Remember) return true;
            // In use, but your game doesn't know by whom. If you joined after that, it doesn't know it's in use either.
            return near && terminal.placeableObject != null && (terminal.placeableObject.inUse || !LobbyListing.IsHost) &&
                StartOfRound.Instance.allPlayerScripts.All(p => p.currentTriggerInAnimationWith != trigger);
        }

        /// <summary>What players on the terminal are marked as using. Null if the game doesn't mark them.</summary>
        private static InteractTrigger TerminalInUseBy()
        {
            if (terminal == null) terminal = UnityEngine.Object.FindObjectOfType<Terminal>();
            var trigger = terminal != null ? TerminalTrigger?.GetValue(terminal) as InteractTrigger : null;
            return trigger != null && trigger.specialCharacterAnimation && trigger.stopAnimationManually ? trigger : null;
        }

        /// <summary>
        /// Whether the player is near something that is used through buttons or the like (InteractTrigger), which can be away
        /// from the thing itself. True if it has none, because then there is no telling where it's used from.
        /// </summary>
        internal static bool NearTrigger(PlayerControllerB player, Component thing)
        {
            if (Near(player, thing)) return true;
            bool any = false;
            foreach (Component trigger in Triggers(thing))
            {
                // Everyone's game runs what such a trigger sets off, and so sends the same thing as the player who used it.
                if (trigger is AnimatedObjectTrigger animated)
                {
                    if (lastUsed.TryGetValue(animated, out float time) && Time.time - time < Remember) return true;
                    continue;
                }
                any = true;
                if (Near(player, trigger)) return true;
            }
            return !any;
        }

        internal static void Used(AnimatedObjectTrigger trigger) => lastUsed[trigger] = Time.time;

        /// <summary>Everything that sets this off: on the thing itself, or set up in the level to call it, directly or through another one.</summary>
        private static IEnumerable<Component> Triggers(Component thing)
        {
            InteractTrigger[] interact = UnityEngine.Object.FindObjectsByType<InteractTrigger>(FindObjectsInactive.Include, FindObjectsSortMode.None);
            AnimatedObjectTrigger[] animated = UnityEngine.Object.FindObjectsByType<AnimatedObjectTrigger>(FindObjectsInactive.Include, FindObjectsSortMode.None);
            TerminalAccessibleObject[] coded = UnityEngine.Object.FindObjectsByType<TerminalAccessibleObject>(FindObjectsInactive.Include, FindObjectsSortMode.None);
            var found = new HashSet<Component>();
            var search = new Queue<Component>();
            search.Enqueue(thing);
            while (search.Count > 0)
            {
                Component target = search.Dequeue();
                found.UnionWith(target.GetComponentsInChildren<InteractTrigger>(true));
                found.UnionWith(interact.Where(t => Calls(target, t.onInteract, t.onInteractEarly, t.onInteractEarlyOtherClients,
                    t.onStopInteract, t.onCancelAnimation, t.holdingInteractEvent)));
                if (coded.Any(t => Calls(target, t.terminalCodeEvent, t.terminalCodeCooldownEvent)))
                    found.Add(UnityEngine.Object.FindObjectOfType<Terminal>());
                foreach (AnimatedObjectTrigger trigger in animated)
                    if (Calls(target, trigger.onTriggerBool) && found.Add(trigger)) search.Enqueue(trigger);
            }
            found.Remove(null);
            return found;
        }

        private static bool Calls(Component target, params UnityEngine.Events.UnityEventBase[] events)
        {
            foreach (UnityEngine.Events.UnityEventBase e in events)
                for (int i = 0; e != null && i < e.GetPersistentEventCount(); i++)
                {
                    UnityEngine.Object called = e.GetPersistentTarget(i);
                    if (called != null && (called == target || called == target.gameObject)) return true;
                }
            return false;
        }

        /// <summary>Where a player is and was: their body, the last position they sent, and the last few seconds.</summary>
        private static List<Vector3> Places(PlayerControllerB player)
        {
            Transform body = player.transform;
            var places = new List<Vector3>
            {
                body.position,
                body.parent != null ? body.parent.TransformPoint(player.serverPlayerPosition) : player.serverPlayerPosition,
            };
            int slot = (int)player.playerClientId;
            foreach ((_, Vector3[] players) in history)
                if (slot < players.Length) places.Add(players[slot]);
            return places;
        }

        /// <summary>The space something takes up.</summary>
        private static List<Bounds> Bounds(Component thing)
        {
            Vector3 position = thing.transform.position;
            if (thing is PlayerControllerB) return new List<Bounds> { new Bounds(position + Vector3.up * Height / 2, Vector3.up * Height) };

            var bounds = new List<Bounds> { new Bounds(position, Vector3.zero) };
            foreach (Collider collider in thing.GetComponentsInChildren<Collider>())
                if (collider.enabled) bounds.Add(collider.bounds); // a disabled one has none
            // Still flying, after being thrown: it may already have landed for the player.
            if (thing is GrabbableObject item && !item.isHeld && !item.heldByPlayerOnServer)
            {
                Transform parent = item.transform.parent;
                bounds.Add(new Bounds(parent != null ? parent.TransformPoint(item.targetFloorPosition) : item.targetFloorPosition, Vector3.zero));
            }
            return bounds;
        }

        private static float Distance(Vector3 player, Bounds box, bool anyHeight)
        {
            float x = Mathf.Max(box.min.x - player.x, 0, player.x - box.max.x);
            float y = anyHeight ? 0 : Mathf.Max(box.min.y - (player.y + Height), 0, player.y - box.max.y);
            float z = Mathf.Max(box.min.z - player.z, 0, player.z - box.max.z);
            return new Vector3(x, y, z).magnitude;
        }

        // Also while the setting is off, so it works right away when it's turned on.
        [HarmonyPatch(typeof(StartOfRound), "Update")]
        private static class Tick
        {
            private static void Postfix(StartOfRound __instance)
            {
                if (round != __instance)
                {
                    round = __instance;
                    history.Clear();
                    dropped.Clear();
                    lastUsed.Clear();
                    lastOnTerminal.Clear();
                    nextSample = 0;
                    lastSafe = float.MinValue;
                }
                if (Time.time < nextSample) return;
                nextSample = Time.time + SampleEvery;
                if (IsSafe(__instance)) lastSafe = Time.time;
                while (history.Count > 0 && history.Peek().time < Time.time - Remember) history.Dequeue();
                history.Enqueue((Time.time, __instance.allPlayerScripts.Select(p => p.transform.position).ToArray()));
                InteractTrigger trigger = TerminalInUseBy();
                foreach (PlayerControllerB player in __instance.allPlayerScripts)
                    if (trigger != null && player.currentTriggerInAnimationWith == trigger) lastOnTerminal[player] = Time.time;
                dropped.RemoveWhere(item => item == null || item.heldByPlayerOnServer || item.isHeld); // destroyed, or picked up again
            }
        }

        /// <summary>The game drops everything a player carries with this, not what they drop themselves.</summary>
        [HarmonyPatch(typeof(PlayerControllerB), "DropHeldItem")]
        private static class Dropped
        {
            private static void Postfix(GrabbableObject __0)
            {
                if (__0 != null) dropped.Add(__0);
            }
        }
    }
}
