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
    /// Detects players who move too fast or fly, from the positions they send. It can't be blocked: the game lets everyone
    /// decide where they are.
    ///
    /// Game code (PlayerControllerB.Update and LateUpdate of the installed game, checked): a player sends their position
    /// each time they moved half a meter (UpdatePlayerPositionRpc), relative to what they stand on, such as the ship. So
    /// someone who hovers in place sends none, and is noticed by everything else they send meanwhile. They
    /// move at movementSpeed, a bit more downhill and after TZP, times 2.25 while sprinting, or slide at maxSlipSpeed.
    /// Falling isn't limited, so only the horizontal speed counts. Explosions, some enemies and the Cruiser push them too.
    ///
    /// Teleports: positions are sent reliably, in order, so a step longer than MovementTrack.LongestStep is a jump. The game's
    /// own (entrances, the ship's teleporters, reviving, getting out of the Cruiser) run PlayerControllerB.TeleportPlayer in
    /// every game, so also here. A few only in their own: falling out of the map (OutOfBoundsTrigger, back to the main
    /// entrance, the ship or outside it), the end of a ladder, and back into the ship in orbit or while it lands
    /// (StartOfRound.TeleportPlayerInShipIfOutOfRoomBounds). Any other jump is a cheat, such as "/home" to the ship.
    /// </summary>
    internal static class Movement
    {
        private const float Sprint = 2.25f;
        private const float Steepest = 0.75f; // how much of slopeIntensity is added at most: the slope's sine, for about 48°
        private const float Tolerance = 1.1f;

        // In the air is when there is nothing this far under their feet, in meters. Those can be half a meter lower than the
        // last position they sent. A jump ends before it counts as flying.
        private const float Below = 0.75f;
        private const float Around = 0.5f; // and to the sides; players are 0.4 wide to each side

        // When nothing is heard of a player for longer than this, their connection may have hung, so it doesn't count as
        // time in the air. Except after a really long time: then they hover without doing anything else.
        private const float LongestGap = 0.2f;
        private const float SilentFor = 5;

        private const float ElevatorRadius = 4, ElevatorHeight = 6; // it isn't at the same height in every game while it moves
        private const float CarriedFor = 5; // seconds after a jetpack and the like
        // A jetpack's speed lasts until they land, however long they fall, but not for longer than this.
        private const float LongestJetpackFall = 30; // seconds
        private const float AfterLanding = 1; // seconds, as they may slide on a bit
        private const float TzpFor = 60; // seconds after holding it
        private const float CheckEvery = 0.2f;

        // A jump is the game's own when it moved them this long before, or does so this long after (its message can come later).
        private const float TeleportBefore = 3, TeleportAfter = 2; // seconds
        private const float OutOfBoundsReach = 10; // meters from where the game notices that they fell out of the map

        private const float DownhillFor = 2; // seconds that it makes players faster, also after it
        private const float Downhill = 0.05f; // how far down for each meter
        private const float PushedFor = 3; // seconds
        private const float ExplosionReach = 35; // meters, as in the game
        private const float PushReach = 12; // meters from an enemy or Cruiser that pushes players
        private const float FindVehiclesEvery = 5;

        // More than 0 while a player slides on slime, as their game told everyone.
        private static readonly FieldInfo Sliding = AccessTools.Field(typeof(PlayerControllerB), "slimeSlipAudioVolumeSync");

        private class Mover
        {
            public readonly MovementTrack Track = new MovementTrack();
            public Transform Frame; // what the last position is relative to
            public Vector3 Position;
            public float Time;
            public float Height; // all the ups and downs so far, relative to what they were on, as the ship moves too
            public float Heard, Alive; // when something last came from them, and for how long since the last check, without gaps
            public float Silence, SilenceEnded; // the last time nothing at all came from them for a while: how long, and when it ended
            public float CarriedUntil, TzpUntil, PushedUntil, FasterUntil;
            public float JetpackUntil; // while they fly with a jetpack, or fall after it until they land
            public float ByGame = float.MinValue; // when the game last moved them, such as through an entrance
            public float JumpAt, Jump; // a jump that the game hasn't moved them for (yet): when, and how far
        }

        private static readonly Dictionary<PlayerControllerB, Mover> movers = new Dictionary<PlayerControllerB, Mover>();
        private static readonly Collider[] found = new Collider[32];
        private static VehicleController[] vehicles = new VehicleController[0];
        private static float nextCheck, nextVehicles, loggedTop;

        // Who really sent what the host is handling: for this kind of message, the sender the game is told can be made up.
        private static ulong? sender;

        /// <summary>Also in orbit, and while the ship lands or takes off. Not while players are fired: they fly out of the ship.</summary>
        private static bool IsPlaying(StartOfRound round) => round != null && !round.newGameIsLoading && !round.firingPlayersCutsceneRunning && !round.suckingPlayersOutOfShip;

        private static void Moved(PlayerControllerB player, Vector3 position, bool grounded)
        {
            if (Detections.Off || !IsPlaying(StartOfRound.Instance) || !player.isPlayerControlled || player.isPlayerDead) return;
            if (LobbyListing.IsHost && sender != null && sender != player.OwnerClientId) return; // someone else moves them
            if (!LobbyListing.IsHost && RemoteInteraction.Claimed != player.OwnerClientId) return; // the same, as far as can be known
            Mover mover = Get(player);
            if (grounded && !player.jetpackControls && mover.JetpackUntil > Time.realtimeSinceStartup)
                mover.JetpackUntil = Time.realtimeSinceStartup + AfterLanding;

            // Not Time.time: that doesn't go on as long as your game hangs.
            float now = Time.realtimeSinceStartup;
            Transform frame = player.transform.parent;
            Vector3 from = mover.Frame != null ? mover.Frame.TransformPoint(mover.Position) : Vector3.zero;
            Vector3 to = frame != null ? frame.TransformPoint(position) : position;
            bool first = mover.Frame == null;
            mover.Frame = frame;
            mover.Position = position;
            // Only a silence of everything they send can be a hang. Someone who stands still sends no positions, but may
            // talk, and their game sends other things.
            float quiet = mover.SilenceEnded >= mover.Time ? mover.Silence : 0;
            mover.Time = now;

            if (!LobbyListing.IsHost) Hear(mover, now); // the host's game passes on what others send, so it's not known when they did
            if (!OnTheirFeet(player, mover, now) || first) return;

            Vector3 step = to - from;
            mover.Height += step.y;
            float down = -step.y;
            step.y = 0;
            if (step.magnitude > MovementTrack.LongestStep && now - mover.ByGame > TeleportBefore && now >= mover.PushedUntil && !OwnGameMoves(from, to))
            {
                mover.JumpAt = now;
                mover.Jump = step.magnitude;
            }
            if (down > step.magnitude * Downhill || Sliding?.GetValue(player) is float sliding && sliding > 0) mover.FasterUntil = now + DownhillFor;
            float top = Top(player, now < mover.TzpUntil, now < mover.FasterUntil);
            if (mover.Track.TooFast(now, step.magnitude, top, now < mover.PushedUntil, quiet))
                Detections.Add(player, "cheat speed", "moved too fast", $" ({mover.Track.Speed:0} m/s, possible is {top:0} m/s)", blocked: false, detail: $"{mover.Track.Speed:0} m/s");
            if (step.magnitude > MovementTrack.LongestStep) mover.Track.Landed(); // a teleport
            else CheckFlight(player, mover, to, now);
        }

        private static void CheckFlight(PlayerControllerB player, Mover mover, Vector3 feet, float now)
        {
            float passed = mover.Alive;
            mover.Alive = 0;
            if (mover.Track.Flying(passed, mover.Height, NothingBelow(player, feet), now < mover.PushedUntil))
                Detections.Add(player, "cheat flight", "flew", $" (in the air for {mover.Track.Air:0.0} seconds)", blocked: false);
        }

        private static void Hear(Mover mover, float now)
        {
            mover.Alive += Mathf.Clamp(now - mover.Heard, 0, LongestGap);
            if (now - mover.Heard >= MovementTrack.ShortestHang)
            {
                mover.Silence = now - mover.Heard;
                mover.SilenceEnded = now;
            }
            mover.Heard = now;
        }

        private static bool OnTheirFeet(PlayerControllerB player, Mover mover, float now)
        {
            if (!player.inVehicleAnimation && !player.inSpecialInteractAnimation && !player.isClimbingLadder && now >= mover.CarriedUntil &&
                now >= mover.JetpackUntil) return true;
            mover.ByGame = now; // such as at the end of a ladder
            mover.Track.Landed();
            mover.Alive = 0;
            return false;
        }

        /// <summary>The fastest a player can go, in m/s. Your own values count too, for mods that make everyone faster.</summary>
        /// <param name="faster">Downhill, or sliding on slime.</param>
        private static float Top(PlayerControllerB player, bool tzp, bool faster)
        {
            PlayerControllerB you = GameNetworkManager.Instance != null ? GameNetworkManager.Instance.localPlayerController : null;
            if (you == null) you = player;
            float speed = Mathf.Max(you.movementSpeed, player.movementSpeed) + (faster ? Mathf.Max(0, you.slopeIntensity) * Steepest : 0);
            AnimationCurve effect = StartOfRound.Instance.drunknessSpeedEffect;
            if (tzp && effect != null && effect.length > 0) speed *= 1 + Mathf.Max(0, effect.keys.Max(k => k.value)) / 5;
            float top = Mathf.Max(speed * Sprint, faster ? you.maxSlipSpeed : 0) * Tolerance;
            if (!tzp && !faster && !Mathf.Approximately(top, loggedTop))
            {
                loggedTop = top;
                Mod.Log.LogInfo($"Cheat Detection: the fastest possible speed on flat ground is {top:0.0} m/s.");
            }
            return top;
        }

        /// <summary>Whether this jump is one that only their own game makes, from what the game does then.</summary>
        private static bool OwnGameMoves(Vector3 from, Vector3 to)
        {
            StartOfRound round = StartOfRound.Instance;
            if ((round.inShipPhase || !round.shipHasLanded) && round.shipInnerRoomBounds != null)
            {
                Bounds room = round.shipInnerRoomBounds.bounds;
                room.Expand(2);
                if (room.Contains(to)) return true;
            }
            foreach (OutOfBoundsTrigger trigger in Object.FindObjectsByType<OutOfBoundsTrigger>(FindObjectsSortMode.None))
            {
                Collider area = trigger != null ? trigger.GetComponent<Collider>() : null;
                if (area != null && area.bounds.SqrDistance(from) < OutOfBoundsReach * OutOfBoundsReach) return true;
            }
            return false;
        }

        [HarmonyPatch(typeof(PlayerControllerB), "TeleportPlayer")]
        private static class Teleported
        {
            private static void Postfix(PlayerControllerB __instance)
            {
                if (__instance == null || !movers.TryGetValue(__instance, out Mover mover)) return;
                mover.ByGame = Time.realtimeSinceStartup;
                if (Time.realtimeSinceStartup - mover.JumpAt <= TeleportAfter) mover.Jump = 0;
            }
        }

        private static void CheckJumps(float now)
        {
            foreach (KeyValuePair<PlayerControllerB, Mover> each in movers)
            {
                Mover mover = each.Value;
                if (mover.Jump <= 0 || now - mover.JumpAt <= TeleportAfter) continue;
                float jump = mover.Jump;
                mover.Jump = 0;
                if (!Detections.Off && each.Key != null && each.Key.isPlayerControlled)
                    Detections.Add(each.Key, "cheat teleport", "teleported", $" ({jump:0} m)", blocked: false, detail: $"{jump:0}m");
            }
        }

        private static bool NothingBelow(PlayerControllerB player, Vector3 feet)
        {
            StartOfRound round = StartOfRound.Instance;
            MineshaftElevatorController elevator = RoundManager.Instance != null ? RoundManager.Instance.currentMineshaftElevator : null;
            if (elevator != null && elevator.elevatorInsidePoint != null)
            {
                Vector3 away = feet - elevator.elevatorInsidePoint.position;
                if (Mathf.Abs(away.y) < ElevatorHeight && new Vector2(away.x, away.z).magnitude < ElevatorRadius) return false;
            }
            if (!round.inShipPhase && (!round.shipHasLanded || round.shipIsLeaving)) Physics.SyncTransforms(); // the ship moves
            int count = Physics.OverlapCapsuleNonAlloc(feet + Vector3.up * (1 - Around), feet + Vector3.down * (Below - Around), Around, found,
                round.allPlayersCollideWithMask | round.playersMask, QueryTriggerInteraction.Ignore);
            for (int i = 0; i < count; i++)
                if (!found[i].transform.IsChildOf(player.transform)) return false;
            return true;
        }

        [HarmonyPatch(typeof(PlayerControllerB), "UpdatePlayerPositionRpc")]
        private static class Position
        {
            private static void Prefix(PlayerControllerB __instance, out bool __state) =>
                __state = !__instance.IsOwner && RemoteInteraction.IsExecuting(__instance);

            // After the game's own code, which changes what the position is relative to.
            private static void Postfix(PlayerControllerB __instance, Vector3 __0, bool __4, bool __state)
            {
                if (__state) Moved(__instance, __0, __4);
            }
        }

        [HarmonyPatch]
        private static class Receive
        {
            private static MethodBase TargetMethod() => AccessTools.Method(AccessTools.TypeByName("Unity.Netcode.NetworkMessageManager"), "HandleMessage");

            private static void Prefix(ulong __2)
            {
                sender = __2;
                if (!LobbyListing.IsHost) return;
                foreach (KeyValuePair<PlayerControllerB, Mover> mover in movers)
                    if (mover.Key != null && mover.Key.OwnerClientId == __2) Hear(mover.Value, Time.realtimeSinceStartup);
            }
        }

        /// <summary>Keeps track of who is moved by something else than their own feet.</summary>
        [HarmonyPatch(typeof(StartOfRound), "Update")]
        private static class Tick
        {
            private static void Postfix(StartOfRound __instance)
            {
                if (!IsPlaying(__instance))
                {
                    movers.Clear();
                    return;
                }
                float now = Time.realtimeSinceStartup;
                if (now < nextCheck && now > nextCheck - CheckEvery) return;
                nextCheck = now + CheckEvery;

                foreach (PlayerControllerB player in __instance.allPlayerScripts)
                {
                    if (!player.isPlayerControlled)
                    {
                        movers.Remove(player); // the next player in this slot is someone else
                        continue;
                    }
                    if (player.jetpackControls) Get(player).JetpackUntil = now + LongestJetpackFall;
                    if (player.jetpackControls || player.inAnimationWithEnemy != null) Carried(player, now);
                    if (player.currentlyHeldObjectServer is TetraChemicalItem) Get(player).TzpUntil = now + TzpFor;
                }
                CheckHovering(__instance, now);
                CheckJumps(now);
                if (RoundManager.Instance == null) return;
                foreach (EnemyAI enemy in RoundManager.Instance.SpawnedEnemies)
                {
                    if (enemy is FlowerSnakeEnemy snake) Carried(snake.clingingToPlayer, now);
                    else if (enemy is BushWolfEnemy fox) Carried(fox.draggingPlayer, now);
                    else if (enemy is RadMechAI || enemy is GiantKiwiAI || enemy is PumaAI) Pushed(enemy.transform.position, PushReach, now);
                }
                if (now >= nextVehicles || now < nextVehicles - FindVehiclesEvery)
                {
                    nextVehicles = now + FindVehiclesEvery;
                    vehicles = Object.FindObjectsByType<VehicleController>(FindObjectsSortMode.None);
                }
                foreach (VehicleController vehicle in vehicles)
                    if (vehicle != null) Pushed(vehicle.transform.position, PushReach, now);
            }

            private static void CheckHovering(StartOfRound round, float now)
            {
                if (Detections.Off) return;
                foreach (PlayerControllerB player in round.allPlayerScripts)
                {
                    if (!player.isPlayerControlled || player.isPlayerDead || player.IsOwner) continue;
                    if (!movers.TryGetValue(player, out Mover mover) || mover.Frame == null || !OnTheirFeet(player, mover, now)) continue;
                    if (now - mover.Time > SilentFor) mover.Alive = Mathf.Max(mover.Alive, CheckEvery);
                    if (mover.Alive > 0) CheckFlight(player, mover, mover.Frame.TransformPoint(mover.Position), now);
                }
            }

            private static void Carried(PlayerControllerB player, float now)
            {
                if (player != null) Get(player).CarriedUntil = now + CarriedFor;
            }

        }

        /// <summary>Players around here may have been pushed away.</summary>
        private static void Pushed(Vector3 from, float reach, float now)
        {
            foreach (PlayerControllerB player in StartOfRound.Instance.allPlayerScripts)
                if (player.isPlayerControlled && (player.transform.position - from).sqrMagnitude < reach * reach) Get(player).PushedUntil = now + PushedFor;
        }

        private static Mover Get(PlayerControllerB player)
        {
            if (!movers.TryGetValue(player, out Mover mover)) movers[player] = mover = new Mover();
            return mover;
        }

        [HarmonyPatch(typeof(Landmine), "SpawnExplosion")]
        private static class Explosion
        {
            private static void Prefix(Vector3 __0)
            {
                if (IsPlaying(StartOfRound.Instance)) Pushed(__0, ExplosionReach, Time.realtimeSinceStartup);
            }
        }
    }
}
