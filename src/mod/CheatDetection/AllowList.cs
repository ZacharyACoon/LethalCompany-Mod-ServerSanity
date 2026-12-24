using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using System.Text.RegularExpressions;
using GameNetcodeStuff;
using HarmonyLib;
using Unity.Netcode;
using UnityEngine;

namespace ServerSanity
{
    /// <summary>
    /// The allow list: every request a player's game can send the host about something it doesn't own is checked. One
    /// that isn't on the list must be about something within the player's reach. The list says which can come from
    /// further away, and when. Requests that need ownership are left out: the host already refuses those from anyone
    /// but the owner.
    ///
    /// Game code (the installed game, checked): who sends each of these, and what it says.
    /// - A monster catching, hitting or grabbing a player is sent by that player's own game, with their own number.
    /// - What a monster decides, and how it moves, is sent by the game of whoever the monster belongs to. But every game
    ///   decides some of it for itself, from any distance: when an eyeless dog hears a noise, each one takes it over.
    /// - After a round, every game makes all players stand up (StartOfRound.ReviveDeadPlayers), and sends that for each.
    /// - An item is used, dropped, charged, ... by whoever holds it.
    /// - The newer kind of request ("Rpc") says itself who sent it, so that can't be trusted: the host is told by its
    ///   connection instead. The host also passes those on to everyone else, which a refused one isn't.
    /// </summary>
    internal static partial class RemoteInteraction
    {
        private const float OnPad = 10; // meters from the inverse teleporter
        private const string Unlisted = "remote";

        private static readonly Rule Any = (_, __, ___) => true;
        private static readonly Rule Never = (_, __, ___) => false;
        private static readonly Rule OwnsIt = (player, target, _) => Owns(player, target);

        /// <summary>The sender is that player.</summary>
        private static readonly Rule IsThem = (player, target, _) => target == player;

        /// <summary>
        /// An item: they hold it, or it's nobody's and near them. In someone else's game, who holds it isn't always known
        /// after joining, but whose it is, is.
        /// </summary>
        private static readonly Rule Holds = (player, target, _) =>
        {
            var item = (GrabbableObject)target;
            if (!LobbyListing.IsHost && Owns(player, item)) return true;
            PlayerControllerB holder = item.isHeld ? item.playerHeldBy : null;
            return holder != null ? holder == player : Owns(player, item) || Reach.Near(player, item);
        };

        /// <summary>The player sent along is the sender.</summary>
        private static Rule Self(int arg) => (player, _, args) => Convert.ToInt64(args[arg]) == (long)player.playerClientId;

        private static Rule Both(Rule a, Rule b) => (player, target, args) => a(player, target, args) && b(player, target, args);

        private static Rule Either(Rule a, Rule b) => (player, target, args) => a(player, target, args) || b(player, target, args);

        private static Rule Within(float distance) => (player, target, _) => Reach.Near(player, target, distance);

        /// <summary>The player sent along, or null.</summary>
        private static Func<NetworkBehaviour, object[], PlayerControllerB> Them(int arg) => (_, args) => PlayerAt(args[arg]);

        private static PlayerControllerB PlayerAt(object arg)
        {
            long slot = Convert.ToInt64(arg);
            PlayerControllerB[] players = StartOfRound.Instance.allPlayerScripts;
            return slot >= 0 && slot < players.Length ? players[slot] : null;
        }

        private static void Allow(string rpc, string code, string what, Rule allowed, Func<NetworkBehaviour, object[], PlayerControllerB> target = null)
        {
            int dot = rpc.IndexOf('.');
            Type type = rpc.StartsWith("PlayerControllerB.") ? typeof(PlayerControllerB) : AccessTools.TypeByName(rpc.Substring(0, dot));
            if (type == null)
            {
                Mod.Log.LogError($"Cheat Detection: the game has no {rpc}.");
                return;
            }
            requests[Key(type, rpc.Substring(dot + 1))] = new Request
            {
                Type = type, Method = rpc.Substring(dot + 1), Code = code, What = what, Away = FromAway, Allowed = allowed, Target = target,
            };
        }

        private static void Allow(IEnumerable<string> rpcs, string code, string what, Rule allowed)
        {
            foreach (string rpc in rpcs) Allow(rpc, code, what, allowed);
        }

        private static void AddAllowList()
        {
            // Monsters catching players: only the player themselves says so.
            foreach ((string rpc, int arg) in new[]
            {
                ("BaboonBirdAI.StabPlayerDeathAnimServerRpc", 0), ("BushWolfEnemy.DoKillPlayerAnimationServerRpc", 0),
                ("ButlerEnemyAI.StabPlayerServerRpc", 0), ("CaveDwellerAI.KillPlayerAnimationServerRpc", 0),
                ("MaskedPlayerEnemy.KillPlayerAnimationServerRpc", 0), ("FlowermanAI.KillPlayerAnimationServerRpc", 0),
                ("FlowerSnakeEnemy.FSHitPlayerServerRpc", 0), ("JesterAI.KillPlayerServerRpc", 0), ("MouthDogAI.KillPlayerServerRpc", 0),
                ("NutcrackerEnemyAI.LegKickPlayerServerRpc", 0), ("PufferAI.BitePlayerServerRpc", 0), ("PumaAI.PumaDamagePlayerRpc", 0),
                ("RadMechAI.GrabPlayerServerRpc", 0), ("ForestGiantAI.GrabPlayerServerRpc", 0), ("SandSpiderAI.HitPlayerServerRpc", 0),
                ("CrawlerAI.HitPlayerServerRpc", 0), ("StingrayAI.ShowSpitOnPlayerServerRpc", 0), ("BlobAI.SlimeKillPlayerEffectServerRpc", 0),
                ("CentipedeAI.ClingToPlayerServerRpc", 0), ("RedLocustBees.BeeKillPlayerServerRpc", 0),
                ("SandSpiderAI.PlayerTripWebServerRpc", 1), ("SandSpiderAI.PlayerLeaveWebServerRpc", 1),
            })
                Allow(rpc, "player.kill", "made {0} attack {1}", Self(arg), Them(arg));
            Allow("ClaySurgeonAI.KillPlayerServerRpc", "player.kill", "made {0} attack", Within(20));
            Allow("HoarderBugAI.HitPlayerServerRpc", "player.kill", "made {0} attack", Within(20));
            Allow("GiantKiwiAI.SpawnExplosionAtPlayerBodyServerRpc", "enemy.explosion", "made {0} blow up a body",
                Both(Self(2), (_, kiwi, args) => Distance(kiwi, (Vector3)args[0]) <= 15), Them(2));
            Allow("SandSpiderAI.BreakWebServerRpc", "web.break", "broke a web", Self(1), Them(1));
            Allow("CaveDwellerPhysicsProp.DropBabyServerRpc", "item.drop", "dropped {0}", Self(0), Them(0));

            // The Cadaver growths, which belong to nobody in particular: a player's own infection, or someone they spray.
            Rule infection(int arg) => Either(Either(Self(arg), OwnsIt), (player, _, args) => PlayerAt(args[arg]) is PlayerControllerB them && Reach.Near(player, them));
            foreach ((string rpc, int arg) in new[]
            {
                ("CadaverGrowthAI.CoughSporesRpc", 1), ("CadaverGrowthAI.IncreaseBackFlowersRpc", 0), ("CadaverGrowthAI.InfectPlayerRpc", 0),
                ("CadaverGrowthAI.SyncBurstFromPlayerRpc", 0), ("CadaverGrowthAI.SyncInfectionMeterRpc", 0), ("CadaverGrowthAI.CurePlayerRpc", 0),
            })
                Allow(rpc, "player.infect", "changed the infection of {1}", infection(arg), Them(arg));
            Allow(new[]
            {
                "CadaverGrowthAI.SyncSpawnPlantRpc", "CadaverGrowthAI.SyncRemoveEradicationFromTileRpc", "CadaverGrowthAI.SyncAddGrowthTileRpc",
                "CadaverGrowthAI.SyncAddInitialGrowthTileRpc",
            }, "enemy.control", "grew Cadaver plants", OwnsIt);
            Allow(new[] { "CadaverGrowthAI.HealInfectionSyncRpc", "CadaverGrowthAI.AddToTimeSpentInPlantsRpc" }, "enemy.control", "changed {0}", Any);

            // What monsters do, from any distance. What they do to players is checked above.
            Allow(new[]
            {
                "EnemyAI.SwitchToBehaviourServerRpc", "EnemyAI.SyncAgentMaskSwimmingRpc", "EnemyAI.UpdateEnemyRotationServerRpc",
                "EnemyAI.UpdateEnemyPositionRpc", "EnemyAI.ChangeEnemyOwnerServerRpc", "Anomaly.DespawnAnomalyServerRpc",
                "BaboonBirdAI.DropScrapRpc",
                "BushWolfEnemy.SetAnimationSpeedServerRpc", "BushWolfEnemy.HitTongueServerRpc", "BushWolfEnemy.MatingCallServerRpc",
                "BushWolfEnemy.HitByEnemyServerRpc", "BushWolfEnemy.DodgedEnemyHitServerRpc",
                "ButlerEnemyAI.SyncSearchingMadlyServerRpc", "ButlerEnemyAI.SyncKilledLastTargetServerRpc", "ButlerEnemyAI.SyncKilledLastTargetFalseServerRpc",
                "ButlerEnemyAI.PingButlerAttentionRpc",
                "CadaverBloomAI.PingAttentionRpc", "CadaverBloomAI.SetNewTargetPlayerRpc", "CadaverBloomAI.SyncBitePlayerRpc",
                "CadaverBloomAI.SyncChompingAnimRpc", "CadaverBloomAI.ChestBurstRpc",
                "CaveDwellerAI.SetBabyNearTransformingServerRpc", "CaveDwellerAI.PingAttentionServerRpc", "CaveDwellerAI.ScareBabyServerRpc",
                "CaveDwellerAI.SetBabySittingServerRpc", "CaveDwellerAI.SetBabyRolledOverServerRpc", "CaveDwellerAI.SetBabyCryingServerRpc",
                "CaveDwellerAI.SetBabyBServerRpc", "CaveDwellerAI.SetBabyRunningServerRpc", "CaveDwellerAI.SetBabySquirmingServerRpc",
                "CaveDwellerAI.ClearBabyObservingServerRpc", "CaveDwellerAI.SetBabyObservingPlayerServerRpc", "CaveDwellerAI.SetBabyObservingObjectServerRpc",
                "CaveDwellerAI.SyncCaveHidingSpotServerRpc", "CaveDwellerAI.TurnIntoAdultServerRpc", "CaveDwellerAI.SetFakingBabyVoiceServerRpc",
                "CaveDwellerAI.MakeFakeCryServerRpc", "CaveDwellerAI.SetClickingMandiblesServerRpc", "CaveDwellerAI.FinishLeapServerRpc",
                "CaveDwellerAI.DoLeapServerRpc", "CaveDwellerAI.DoScreamServerRpc",
                "CentipedeAI.TriggerCentipedeFallServerRpc", "CentipedeAI.GetHitAndRunAwayServerRpc", "CentipedeAI.StopClingingServerRpc",
                "CrawlerAI.CollideWithWallServerRpc", "CrawlerAI.BeginChasingPlayerServerRpc", "CrawlerAI.MakeScreechNoiseServerRpc",
                "CrawlerAI.EatPlayerBodyServerRpc",
                "DoublewingAI.AlertBirdServerRpc", "FlowermanAI.ResetFlowermanStealthTimerServerRpc", "FlowerSnakeEnemy.StopClingingServerRpc",
                "GiantKiwiAI.PeckTreeServerRpc", "GiantKiwiAI.SetSleepingServerRpc", "GiantKiwiAI.AddToThreatsHoldingEggListServerRpc",
                "GiantKiwiAI.SyncWatchingThreatServerRpc", "GiantKiwiAI.DropScrapRpc", "GiantKiwiAI.PryOpenDoorServerRpc",
                "GiantKiwiAI.SetDancingServerRpc", "GiantKiwiAI.SyncWalkAnimSpeedServerRpc", "GiantKiwiAI.StartAttackingThreatServerRpc",
                "GiantKiwiAI.ScreechServerRpc", "GiantKiwiAI.PingBirdAttentionServerRpc",
                "LassoManAI.BeginChasingPlayerServerRpc", "MouthDogAI.EndLungeServerRpc", "MouthDogAI.StopKillAnimationServerRpc",
                "NutcrackerEnemyAI.SetLostPlayerInChaseServerRpc", "NutcrackerEnemyAI.SeeMovingThreatServerRpc", "NutcrackerEnemyAI.AimGunServerRpc",
                "NutcrackerEnemyAI.SwitchTargetServerRpc",
                "PumaAI.StartLeapToTreeRpc", "PumaAI.StartTreeDropRpc", "PumaAI.StartTreeClimbRpc", "PumaAI.PingPumaAttentionRpc",
                "PumaAI.SyncMovementVelocityRpc", "PumaAI.SyncStalkingFrozenRpc", "PumaAI.SyncStalkingChargeRpc", "PumaAI.SyncHidingQuicklyRpc",
                "RadMechAI.SetExplosionServerRpc", "RedLocustBees.SyncLastKnownHivePositionServerRpc", "RedLocustBees.EnterAttackZapModeServerRpc",
                "SpringManAI.SetCoilheadOnCooldownServerRpc", "StingrayAI.CreateSlimeRpc",
            }, "enemy.control", "controlled {0}", Any);
            Allow("EnemyAI.KillEnemyServerRpc", "enemy.kill", "killed {0}", OwnsIt); // only sent by the game it belongs to
            Allow("RoundManager.DespawnEnemyServerRpc", "enemy.despawn", "despawned a monster", Never); // only the host's game does
            // A door opened by a monster near it, or by the haunting of a player near it.
            Allow(new[] { "DoorLock.OpenDoorAsEnemyServerRpc", "DoorLock.CloseDoorNonPlayerServerRpc" }, "door.enemy", "moved a door as a monster",
                (player, door, _) => Reach.Near(player, door, Haunted) ||
                    RoundManager.Instance != null && RoundManager.Instance.SpawnedEnemies.Any(e => e != null && Distance(door, e.transform.position) <= 8));

            // Items.
            Allow(new[]
            {
                "GrabbableObject.InteractLeftRightServerRpc", "GrabbableObject.GrabServerRpc", "GrabbableObject.ActivateItemRpc",
                "GrabbableObject.DiscardItemRpc", "GrabbableObject.UseUpItemBatteriesServerRpc", "GrabbableObject.EquipItemServerRpc",
                "GrabbableObject.PocketItemServerRpc", "BeltBagItem.GrabItemInBagServerRpc", "BeltBagItem.StopCheckingBagServerRpc",
                "HauntedMaskItem.CreateMimicServerRpc", "PatcherTool.ShockPatcherToolServerRpc", "PatcherTool.StopShockingServerRpc",
                "SprayPaintItem.SyncKillingWeedRpc", "SprayPaintItem.SyncKillingCadaverPlantRpc", "SprayPaintItem.StopKillingCadaverPlantServerRpc",
                "SprayPaintItem.StopKillingWeedServerRpc", "SprayPaintItem.KillWeedRpc", "SprayPaintItem.KillCadaverPlantRpc",
            }, "item.use", "used {0}", Holds);
            Allow("GrabbableObject.ChangeOwnershipOfPropServerRpc", "item.own", "took over {0}", Never); // the game never sends it
            Allow("RagdollGrabbableObject.GetBodyIdRpc", "item.use", "used {0}", Any);
            Allow(new[] { "RadarBoosterItem.RadarBoosterFlashServerRpc", "RadarBoosterItem.PingRadarBoosterServerRpc" }, "item.use", "used {0}",
                Either(Holds, (player, _, __) => Reach.OnTerminal(player)));
            // Every game sends these, for its own player: asking the host whether an egg will explode when someone holds
            // one, which the host decides. And kicking a ball that anyone ran into.
            Allow("StunGrenadeItem.SetExplodeOnThrowServerRpc", "item.use", "used {0}", Any);
            // At the Company, every game plays the wall sound for every walkie-talkie that is on, wherever it is.
            Allow("WalkieTalkie.PlayWallAudioRpc", "item.use", "used {0}", Any);
            Allow("SoccerBallProp.KickBallServerRpc", "item.kick", "kicked {0}", Both(Self(1), (_, ball, __) =>
                StartOfRound.Instance.allPlayerScripts.Any(p => p.isPlayerControlled && !p.isPlayerDead && Reach.Near(p, ball))), Them(1));

            // Players: each one's own game speaks for them.
            Allow(new[]
            {
                "PlayerControllerB.UpdatePlayerPositionRpc", "PlayerControllerB.LandFromJumpRpc",
                "PlayerControllerB.ShovePlayerRpc", "PlayerControllerB.DropAllHeldItemsRpc", "PlayerControllerB.DropAllHeldItemsNonexactRpc",
                "PlayerControllerB.DisableInVehicleAnimationServerRpc", "PlayerControllerB.SendNewPlayerValuesServerRpc",
            }, "player.control", "acted as {0}", IsThem);
            Allow("PlayerControllerB.SyncCrouchingClientRpc", "player.control", "acted as {0}", Either(IsThem, (_, __, args) => !(bool)args[0])); // standing up
            Allow("InteractTrigger.StopUsingServerRpc", "object.use", "stopped {1} using {0}", Self(0), Them(0));
            Allow("ShipAlarmCord.StopPullingCordServerRpc", "horn.use", "stopped {1} pulling the loud horn", Self(0), Them(0));

            // The ship and the terminal.
            Allow("ShipTeleporter.TeleportPlayerOutServerRpc", "teleporter.teleport", "teleported {1} with the inverse teleporter", OnTheTeleporter, Them(0));
            Allow("ShipTeleporter.TeleportPlayerBodyOutServerRpc", "teleporter.teleport", "teleported the body of {1} with the inverse teleporter", OnTheTeleporter, Them(0));
            // Every game moves the monitor on when its player is gone, at landing and at the end of a round.
            Allow("ManualCameraRenderer.SwitchRadarTargetServerRpc", "monitor.switch", "switched the ship's monitor", Any);
            Allow("MoveToExitSpecialAnimation.PowerSurgeChairServerRpc", "object.use", "shocked {0}", Within(30));
            Allow(new[] { "Terminal.PlayTerminalAudioServerRpc", "Terminal.SyncTerminalValuesServerRpc" }, "terminal.use", "used the terminal", NearIt);
            Allow(new[] { "EntranceTeleport.SyncStartOpeningDoorRpc", "EntranceTeleport.SyncFinishOpeningEntranceRpc" }, "entrance.use", "used an entrance", NearItsTrigger);
            Allow("TimeOfDay.SetShipLeaveEarlyServerRpc", "ship.vote", "voted for the ship to leave while alive, or again", CanVote);
            Allow("BridgeTriggerType2.AddToBridgeInstabilityServerRpc", "bridge.break", "shook a bridge", Within(30));
            Allow("DoorLock.PlayerStopPickingLockServerRpc", "door.picklock", "stopped picking a lock", Any);
            Allow("DepositItemsDesk.CheckAllPlayersSoldItemsServerRpc", "company.sell", "sold items", Any);
            // Moving and storing furniture is checked where it's refused (see HostOnlyFurniture).
            Allow(new[] { "ShipBuildModeManager.PlaceShipObjectServerRpc", "ShipBuildModeManager.StoreObjectServerRpc" }, "furniture.move", "moved furniture", Any);

            // Chat and levels.
            Allow("HUDManager.AddPlayerChatMessageServerRpc", "chat.impersonate", "wrote in chat as {1}", Self(1), Them(1));
            Allow("HUDManager.AddTextMessageServerRpc", "chat.system", "wrote in chat as the game", (_, __, args) => GameText.IsMatch(args[0] as string ?? ""));
            // Sent while joining too, maybe before the player's game knows its own number. Only the badge next to a name.
            Allow(new[] { "HUDManager.SyncPlayerLevelServerRpc", "HUDManager.SyncAllPlayerLevelsServerRpc", "HUDManager.SendErrorMessageServerRpc" },
                "player.level", "changed a level", Any);
            Allow(new[] { "HUDManager.ScanNewCreatureServerRpc", "HUDManager.GetNewStoryLogServerRpc" }, "terminal.log", "added to the terminal's logs", Any);

            // Joining, loading and keeping things in step: nothing to check.
            Allow(new[]
            {
                "StartOfRound.PlayerLoadedServerRpc", "StartOfRound.SyncAlreadyHeldObjectsServerRpc", "StartOfRound.SyncShipUnlockablesServerRpc",
                "StartOfRound.PlayerHasRevivedServerRpc", "StartOfRound.SyncCompanyBuyingRateServerRpc", "RoundManager.FinishedGeneratingLevelServerRpc",
                "TVScript.SyncTVServerRpc", "GlobalEffects.PlayAnimAndAudioServerRpc", "GlobalEffects.PlayAnimationServerRpc", "GlobalEffects.PlayAudioServerRpc",
                "SoundManager.PlayAmbienceClipServerRpc", "SoundManager.PlayAudio1AtPositionServerRpc", "TimeOfDay.SplashWaterRpc",
                "TimeOfDay.ReceiveInfoFromClientForShowingAdServerRpc",
                "CinespecManager.GetClientCalculatingCinespecRpc", "CinespecManager.ResetClientCalculatingCinespecRpc", "CinespecManager.SyncNewShotRpc",
            }, "sync", "synced {0}", Any);
            // Only in the game's debug menu.
            Allow(new[] { "StartOfRound.Debug_SyncSetTimeScaleRpc", "StartOfRound.SwitchIsInsideFactoryRpc" }, "debug", "used the debug menu", Never);
            Allow("RoundManager.BreakTreeServerRpc", "tree.break", "broke a tree",
                Both(Self(1), (player, _, args) => Reach.Near(player, (Vector3)args[0], 40)), Them(1));

            // The rest of the Cruiser: whoever drives it, or is near it.
            Rule atCruiser = (player, cruiser, _) => Owns(player, cruiser) || Rides(player, cruiser) || Reach.Near(player, cruiser, 30);
            Allow(new[] { "VehicleController.CarBumpServerRpc", "VehicleController.CarCollisionServerRpc" }, "cruiser.crash", "crashed the Cruiser", atCruiser);
            Allow("VehicleController.DestroyCarServerRpc", "cruiser.destroy", "destroyed the Cruiser", atCruiser);
            Allow(new[] { "VehicleController.RevCarServerRpc", "VehicleController.CancelTryIgnitionServerRpc" }, "cruiser.ignition", "used the Cruiser as {1}",
                Both(Self(0), atCruiser));
            Allow(new[] { "VehicleController.PassengerLeaveVehicleServerRpc", "VehicleController.RemovePlayerControlOfVehicleServerRpc" }, "cruiser.leave",
                "made {1} leave the Cruiser", Self(0));
            foreach (string rpc in new[] { "RevCarServerRpc", "CancelTryIgnitionServerRpc", "PassengerLeaveVehicleServerRpc", "RemovePlayerControlOfVehicleServerRpc" })
                requests[Key(typeof(VehicleController), rpc)].Target = Them(0);
        }

        /// <summary>
        /// Why it's refused, for the detection log, where it's not just the distance or who it was done to: "not at terminal".
        /// </summary>
        private static void AddReasons()
        {
            foreach ((string rpc, string why) in new[]
            {
                ("Landmine.ToggleMineServerRpc", "not at terminal"), ("Turret.ToggleTurretServerRpc", "not at terminal"),
                ("SpikeRoofTrap.ToggleSpikesServerRpc", "not at terminal"),
                ("DepositItemsDesk.AttackPlayersServerRpc", "never sent by the game"),
                ("DepositItemsDesk.SetPatienceServerRpc", "nobody at counter or too much"),
                ("DepositItemsDesk.SetTimesHeardNoiseServerRpc", "nobody at counter or too much"),
                ("EnemyAI.KillEnemyServerRpc", "not owner"),
                ("RoundManager.DespawnEnemyServerRpc", "never sent by the game"),
                ("GrabbableObject.ChangeOwnershipOfPropServerRpc", "never sent by the game"),
                ("StartOfRound.Debug_SyncSetTimeScaleRpc", "debug menu only"), ("StartOfRound.SwitchIsInsideFactoryRpc", "debug menu only"),
                ("DoorLock.OpenDoorAsEnemyServerRpc", "no monster at door"), ("DoorLock.CloseDoorNonPlayerServerRpc", "no monster at door"),
                ("ShipTeleporter.TeleportPlayerOutServerRpc", "not on teleporter"), ("ShipTeleporter.TeleportPlayerBodyOutServerRpc", "not on teleporter"),
                ("TimeOfDay.SetShipLeaveEarlyServerRpc", "alive or voted twice"),
                ("HUDManager.AddTextMessageServerRpc", "not a game message"),
            })
                if (requests.TryGetValue(rpc, out Request request)) request.Why = why;
                else Mod.Log.LogError($"Cheat Detection: no {rpc} for a reason.");
            foreach (Request request in requests.Values)
                if (request.Why == null && (request.Code == "enemy.control" || request.Code == "cruiser.crash" || request.Code == "cruiser.destroy"))
                    request.Why = "not owner";
        }

        // What a player's own game puts in chat as the game.
        private static readonly Regex GameText = new Regex(@"^(.* joined the ship\.|.* was left behind\.|\[playerNum\d+\] started the ship\.)$", RegexOptions.Singleline);

        private static readonly HashSet<ulong> voted = new HashSet<ulong>();

        /// <summary>Only dead players vote, once a day.</summary>
        private static bool CanVote(PlayerControllerB player, NetworkBehaviour time, object[] _)
        {
            if (((TimeOfDay)time).votesForShipToLeaveEarly == 0) voted.Clear(); // a new day, or the host cancelled it
            return player.isPlayerDead && voted.Add(player.playerClientId);
        }

        /// <summary>The inverse teleporter beams out whoever stands on it.</summary>
        private static bool OnTheTeleporter(PlayerControllerB player, NetworkBehaviour target, object[] args)
        {
            var teleporter = (ShipTeleporter)target;
            PlayerControllerB them = PlayerAt(args[0]);
            if (them == null) return true; // nobody: nothing happens
            Vector3 at = them.isPlayerDead && them.deadBody != null ? them.deadBody.transform.position : them.transform.position;
            return teleporter.isInverseTeleporter && Vector3.Distance(at, teleporter.transform.position) <= OnPad;
        }

        /// <summary>Every request a player can send about what isn't theirs, in the game's own code.</summary>
        private static IEnumerable<MethodInfo> RequestsOfTheGame()
        {
            foreach (Type type in AccessTools.GetTypesFromAssembly(typeof(StartOfRound).Assembly))
                foreach (MethodInfo method in AccessTools.GetDeclaredMethods(type))
                {
                    // As written in the game's code: the attribute's own default isn't what Netcode goes by.
                    CustomAttributeData server = method.GetCustomAttributesData().FirstOrDefault(a => a.AttributeType == typeof(ServerRpcAttribute));
                    if (server != null ? server.NamedArguments.Any(a => a.MemberName == "RequireOwnership" && Equals(a.TypedValue.Value, false)) : ReachesHost(method))
                        yield return method;
                }
        }

        private static readonly int[] ToHost = { 2, 5, 6, 7 }; // SendTo: Server, NotMe, Everyone, ClientsAndHost

        private static bool ReachesHost(MethodInfo method)
        {
            CustomAttributeData rpc = method.GetCustomAttributesData().FirstOrDefault(a => a.AttributeType == typeof(RpcAttribute));
            return rpc != null && rpc.ConstructorArguments.Count > 0 && ToHost.Contains(Convert.ToInt32(rpc.ConstructorArguments[0].Value));
        }

        /// <summary>
        /// Puts what isn't on the list on it as only allowed within reach, and says so in the log: after a game update,
        /// the new requests may need adding.
        /// </summary>
        private static void AddUnlisted()
        {
            var unlisted = new List<string>();
            foreach (MethodInfo method in RequestsOfTheGame())
            {
                string key = Key(method.DeclaringType, method.Name);
                if (requests.ContainsKey(key)) continue;
                unlisted.Add(key);
                requests[key] = new Request { Type = method.DeclaringType, Method = method.Name, Code = Unlisted, What = "used {0}", Away = FromAway, Allowed = NearIt };
            }
            if (unlisted.Count > 0) Mod.Log.LogWarning($"Cheat Detection: {unlisted.Count} requests aren't on the allow list, so they only work within reach: {string.Join(", ", unlisted)}.");
        }

        /// <summary>
        /// The host passes on what a player sends everyone with the newer kind of request. A refused one isn't passed on.
        /// </summary>
        [HarmonyPatch]
        private static class Forwarding
        {
            internal static bool Refused;

            private static MethodBase TargetMethod() => AccessTools.Method(AccessTools.TypeByName("Unity.Netcode.ProxyMessage"), "Handle");

            private static void Prefix() => Refused = false;

            // Game code (Netcode's ProxyMessage.Handle, checked): a loop hands it to the host itself, then it's sent on.
            private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions, ILGenerator il)
            {
                List<CodeInstruction> code = instructions.ToList();
                int loop = code.FindLastIndex(i => i.opcode == OpCodes.Blt || i.opcode == OpCodes.Blt_S);
                if (loop < 0 || loop + 1 >= code.Count)
                {
                    Mod.Log.LogError("Cheat Detection can't stop refused requests from being passed on: Netcode isn't as expected.");
                    return code;
                }
                Label send = il.DefineLabel();
                code[loop + 1].labels.Add(send);
                code.InsertRange(loop + 1, new[]
                {
                    new CodeInstruction(OpCodes.Ldsfld, AccessTools.Field(typeof(Forwarding), nameof(Refused))),
                    new CodeInstruction(OpCodes.Brfalse, send),
                    new CodeInstruction(OpCodes.Ret),
                });
                return code;
            }
        }
    }
}
