using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using GameNetcodeStuff;
using HarmonyLib;
using Unity.Netcode;
using UnityEngine;
using Object = UnityEngine.Object;

namespace ServerSanity
{
    /// <summary>
    /// With the cheat_detection setting on, what a player does to something out of their reach counts as a detection (see
    /// Detections). The host also refuses it.
    ///
    /// Game code (the installed game, checked): the reach is only checked in the player's own game. The host carries out
    /// every request, and for most things anyone can send it, about anything. The requests listed here are the ones that
    /// come from a player using, taking, throwing or hitting something by hand, setting off a trap, and at the terminal.
    ///
    /// In someone else's game, only what the host passes on can be seen: after the fact, and without who really sent it.
    /// Some of it says which player it was (a cheater can put someone else there), the rest only that it happened. For the
    /// latter, it's a detection when no player at all could have done it. When a monster catches a player, only who was
    /// caught is told: it's a detection when the monster is nowhere near them, and it's not known who made it.
    /// The newer kind of request ("Rpc") arrives as it was sent, with who it says sent it, so it's checked as the host does.
    /// </summary>
    internal static partial class RemoteInteraction
    {
        private const float Shot = 23; // meters a shotgun hits enemies at: 15, with a 5 m wide aim, and 3 of tolerance
        private const float Haunted = 21; // meters a haunted door is moved from by a player's game: 18, and 3 of tolerance
        private const float Catch = 20; // meters between a monster and who it catches: it isn't in the same spot in every game
        private const float CruiserLag = 25; // meters, in someone else's game: a Cruiser that drives isn't where it is for its driver
        private const string FromAway = " from {0:0} m away";

        /// <summary>Whether the player may do this. The last one is what was sent along.</summary>
        private delegate bool Rule(PlayerControllerB player, NetworkBehaviour target, object[] args);

        private class Request
        {
            public Type Type;
            public string Method;
            public string Code; // for the note about a banned player
            public string What; // for the host to read; {0} is the thing's name
            public string Away; // how far that was
            public Rule Allowed;
            public Action<PlayerControllerB, NetworkBehaviour, object[]> Refused; // tells the player's game, where it waits for an answer
            public Func<NetworkBehaviour, object[], PlayerControllerB> Target; // who it's done to or for; null: see TargetOf
            public bool OnlyLogged; // never a kick or ban, and not blocked when it's about the player themself
            public string Why; // for the detection log, when it's not about distance or who: "not at terminal"
            public bool Passed; // the newer kind ("Rpc"), which the host passes on to everyone else
            public string Rpc => $"{Type.Name}.{Method}";
        }

        /// <summary>What the host sends everyone when it carries out a request.</summary>
        private class Echo
        {
            public Type Type;
            public string Method;
            public Request Of;
            public Func<NetworkBehaviour, object[], int> Who; // the player's slot; null: it doesn't say
            public Func<object[], object[]> Sent; // what was sent along, in the order of the request; null: the same
            public Func<NetworkBehaviour, object[], bool> Ignore; // the game or the host's mods send it too
            public float Caught; // more than 0: it's about a player this is done to (Of.Target), who must be this close
        }

        internal static bool IsExecuting(NetworkBehaviour target) => Executing.Equals(RpcStage.GetValue(target));

        /// <summary>As the game's method does first. Needed before sending anything from the middle of a request.</summary>
        internal static void StopExecuting(NetworkBehaviour target) => RpcStage.SetValue(target, Sending);

        /// <summary>The client whose request the host is handling right now. Null: none.</summary>
        internal static ulong? SenderId => Sender.Current;

        /// <summary>
        /// In someone else's game: the client who sent the newer kind of request ("Rpc") that is being handled right now, as
        /// it says itself. 0, the host, for anything else.
        /// </summary>
        internal static ulong Claimed => Sender.Claimed;

        private static readonly FieldInfo RpcStage = AccessTools.Field(typeof(NetworkBehaviour), "__rpc_exec_stage");
        private static readonly object Sending = Enum.ToObject(RpcStage.FieldType, 0);
        private static readonly object Executing = Enum.ToObject(RpcStage.FieldType, 1);
        private static readonly FieldInfo BigDoorOpen = AccessTools.Field(typeof(TerminalAccessibleObject), "isDoorOpen");

        private static readonly FieldInfo SlamOnIntervals = AccessTools.Field(typeof(SpikeRoofTrap), "slamOnIntervals");

        private static readonly Dictionary<string, Request> requests = new Dictionary<string, Request>(); // by type and method
        private static readonly Dictionary<string, Echo> echoes = new Dictionary<string, Echo>(); // the same

        // What mods that sort or teleport items send. With allow_item_teleporting on, the distance doesn't matter for these
        // where nothing is at stake.
        private static readonly HashSet<string> movesItems = new HashSet<string>
        {
            "GrabObjectServerRpc", "ThrowObjectServerRpc", "PlaceObjectServerRpc",
            "TryAddObjectToBagServerRpc", "RemoveFromBagServerRpc", "RemoveFromBagNonElevatorParentServerRpc",
            "AddObjectToDeskServerRpc", "CheckIfFurnitureIsAvailableForPlacingServerRpc",
        };

        static RemoteInteraction()
        {
            // Items.
            Add<PlayerControllerB>("GrabObjectServerRpc", "item.grab", "took {0}", (player, _, args) => CanTake(player, args),
                (player, _, args) => Answer(player, "GrabObjectClientRpc", false, args[0]));
            Add<BeltBagItem>("TryAddObjectToBagServerRpc", "beltbag.add", "put {0} in a belt bag", (player, _, args) => CanTake(player, args),
                (player, bag, _) => Answer(bag, "CancelAddObjectToBagClientRpc", (int)player.playerClientId));
            Add<BeltBagItem>("TryCheckingBagServerRpc", "beltbag.open", "looked in {0}", NearIt,
                (player, bag, _) => Answer(bag, "DenyCheckingBagClientRpc", (int)player.playerClientId));
            // When refused, it stays in the bag for everyone else.
            Add<BeltBagItem>("RemoveFromBagServerRpc", "beltbag.remove", "took {0} out of a belt bag", (player, bag, args) =>
                Reach.Near(player, bag) && Reach.CanThrowTo(player, Dropped((bool)args[1], (Vector3)args[3])));
            Add<BeltBagItem>("RemoveFromBagNonElevatorParentServerRpc", "beltbag.remove", "took {0} out of a belt bag", (player, bag, args) =>
                Reach.Near(player, bag) && CanPlace(player, args[1], (Vector3)args[2]));
            Add<PlayerControllerB>("ThrowObjectServerRpc", "item.throw", "threw {0}",
                (player, _, args) => Has(player, args) && Reach.CanThrowTo(player, Dropped((bool)args[1], (Vector3)args[3])), DropHere, " {0:0} m away");
            Add<PlayerControllerB>("PlaceObjectServerRpc", "item.place", "put down {0}",
                (player, _, args) => Has(player, args) && CanPlace(player, args[1], (Vector3)args[2]), DropHere, " {0:0} m away");
            Add<GiftBoxItem>("OpenGiftBoxServerRpc", "gift.open", "opened {0}", NearIt);
            // Someone's own gun or jetpack can go off without them: a dropped gun misfires, and so does one held by an enemy.
            Add<ShotgunItem>("ShootGunServerRpc", "shotgun.shoot", "fired {0}", (player, gun, args) =>
                (Owns(player, gun) || Reach.Near(player, gun)) && (Reach.Near(player, (Vector3)args[0]) || Distance(gun, (Vector3)args[0]) <= Reach.Arm));
            Add<JetpackItem>("ExplodeJetpackServerRpc", "jetpack.explode", "blew up {0}", (player, jetpack, _) => Owns(player, jetpack) || Reach.Near(player, jetpack));

            // Hitting.
            Add<EnemyAI>("HitEnemyServerRpc", "enemy.hit", "hit {0}", CanHit);
            Add<PlayerControllerB>("DamagePlayerFromOtherClientServerRpc", "player.hit", "hit {0}", NearIt); // not with a shotgun: that's up to the game of who is hit
            Add<Turret>("EnterBerserkModeServerRpc", "turret.berserk", "hit {0}", NearIt);

            // Traps. A landmine is also set off by what a player threw on it, and by their dead body.
            Add<Landmine>("PressMineServerRpc", "landmine.press", "set off a landmine", CanSetOff);
            Add<Landmine>("ExplodeMineServerRpc", "landmine.explode", "set off a landmine", CanSetOff);
            Add<SpikeRoofTrap>("SpikeTrapSlamServerRpc", "spiketrap.slam", "set off a spike trap", NearIt);

            // Doors, buttons, levers and the like.
            Add<AnimatedObjectTrigger>("UpdateAnimServerRpc", "object.use", "used {0}", CanAnimate);
            Add<AnimatedObjectTrigger>("UpdateAnimTriggerServerRpc", "object.use", "used {0}", NearItsTrigger);
            Add<InteractTrigger>("UpdateUsedByPlayerServerRpc", "object.use", "used {0}", NearItsTrigger);
            Add<DoorLock>("UnlockDoorServerRpc", "door.unlock", "unlocked a door", NearItsTrigger);
            Add<DoorLock>("PlayerPickLockServerRpc", "door.picklock", "picked the lock of a door", NearItsTrigger);
            Add<LockPicker>("PlaceLockPickerServerRpc", "door.picklock", "put a lockpicker on a door", (player, _, args) => Reach.Near(player, Sent<DoorLock>(args)));
            Add<EntranceTeleport>("TeleportPlayerServerRpc", "entrance.use", "used an entrance", NearItsTrigger);
            Add<SteamValveFixInteraction>("FixValveServerRpc", "valve.fix", "fixed a steam valve", NearItsTrigger);
            Add<MineshaftElevatorController>("CallElevatorServerRpc", "elevator.call", "called the elevator", NearItsTrigger);
            Add<MineshaftElevatorController>("PressElevatorButtonServerRpc", "elevator.use", "used the elevator", NearItsTrigger);
            Add<ItemDropship>("OpenShipServerRpc", "dropship.open", "opened the dropship", NearItsTrigger);
            Add<DepositItemsDesk>("AddObjectToDeskServerRpc", "company.sell", "put something on the Company's counter", NearItsTrigger);
            // The Company monster. The game never asks the host to make it attack. Everyone's game tells the host about noise
            // near the counter, also of other players, so someone must be there.
            Add<DepositItemsDesk>("AttackPlayersServerRpc", "company.attack", "made the Company monster attack", (player, desk, _) =>
            {
                Reach.Near(player, desk, 0); // for the distance
                return false;
            });
            Add<DepositItemsDesk>("SetPatienceServerRpc", "company.anger", "made the Company monster angry", (player, desk, args) =>
                CompanyNoise(desk, -(float)args[0], mood => mood.irritability));
            Add<DepositItemsDesk>("SetTimesHeardNoiseServerRpc", "company.anger", "made the Company monster angry", (player, desk, args) =>
                CompanyNoise(desk, (float)args[0], mood => mood.sensitivity * 2));
            // Each player's game tells the host when the monster grabs them.
            Add<DepositItemsDesk>("CheckAnimationGrabPlayerServerRpc", "company.grab", "made the Company monster grab someone", (player, desk, args) =>
                (int)args[1] == (int)player.playerClientId && Reach.Near(player, desk, CompanyArm));
            Add<PlaceableObjectsSurface>("CheckIfFurnitureIsAvailableForPlacingServerRpc", "item.place", "put something on furniture", NearItsTrigger);

            // The ship. Its remote control doesn't send this: every game switches the lights by itself when the remote is used.
            Add<ShipLights>("SetShipLightsServerRpc", "ship.lights", "switched the ship's lights",
                (player, lights, args) => ((ShipLights)lights).areLightsOn == (bool)args[0] || Reach.NearShip(player));
            Add<StartOfRound>("SetDoorsClosedServerRpc", "ship.doors", "used the ship's doors",
                (player, _, args) => StartOfRound.Instance.hangarDoorsClosed == (bool)args[0] || Reach.NearShip(player));
            Add<StartOfRound>("SetMagnetOnServerRpc", "ship.magnet", "switched the ship's magnet",
                (player, _, args) => StartOfRound.Instance.magnetOn == (bool)args[0] || Reach.NearShip(player));
            Add<StartOfRound>("StopShipSpeakerServerRpc", "ship.speaker", "stopped the ship's speaker", (player, _, __) => Reach.NearShip(player));
            Add<ManualCameraRenderer>("SwitchScreenOnServerRpc", "ship.monitor", "switched the ship's monitor", (player, _, __) => Reach.NearShip(player));
            Add<StartMatchLever>("PlayLeverPullEffectsServerRpc", "ship.lever", "pulled the ship's lever", NearItsTrigger);
            Add<StartOfRound>("StartGameServerRpc", "ship.start", "pulled the ship's lever", NearThe<StartMatchLever>);
            Add<StartOfRound>("EndGameServerRpc", "ship.leave", "pulled the ship's lever", NearThe<StartMatchLever>);
            Add<ShipTeleporter>("PressTeleportButtonServerRpc", "teleporter.use", "used the teleporter", NearItsTrigger);
            Add<ShipAlarmCord>("PullCordServerRpc", "horn.use", "pulled the loud horn", NearItsTrigger);
            Add<ItemCharger>("PlayChargeItemEffectServerRpc", "charger.use", "used the item charger", NearItsTrigger);
            Add<UnlockableSuit>("SwitchSuitServerRpc", "suit.change", "changed suits", NearItsTrigger);
            Add<TVScript>("TurnOnTVServerRpc", "tv.enable", "switched the television", NearItsTrigger);
            Add<TVScript>("TurnOffTVServerRpc", "tv.disable", "switched the television", NearItsTrigger);

            // The terminal. What it only switches off for a moment comes back on wherever the player is by then.
            Add<Terminal>("SetTerminalInUseServerRpc", "terminal.use", "used the terminal", (player, terminal, args) => !(bool)args[0] || Reach.Near(player, terminal));
            Add<Terminal>("BuyItemsServerRpc", "terminal.buy", "bought items", NearIt);
            Add<Terminal>("BuyVehicleServerRpc", "terminal.buy", "bought a vehicle", NearIt);
            Add<StartOfRound>("BuyShipUnlockableServerRpc", "terminal.buy", "bought something for the ship", NearThe<Terminal>);
            Add<StartOfRound>("ReturnUnlockableFromStorageServerRpc", "terminal.storage", "took furniture out of storage", NearThe<Terminal>);
            Add<StartOfRound>("ChangeLevelServerRpc", "terminal.route", "routed the ship", NearThe<Terminal>);
            Add<HUDManager>("UseSignalTranslatorServerRpc", "terminal.signal", "used the signal translator", NearThe<Terminal>);
            Add<TerminalAccessibleObject>("SetDoorOpenServerRpc", "terminal.door", "used a door of the terminal",
                (player, door, args) => Equals(BigDoorOpen?.GetValue(door), args[0]) ||
                    ((TerminalAccessibleObject)door).terminalCodeCooldownEvent?.GetPersistentEventCount() > 0 || Reach.NearTrigger(player, door));
            Add<Landmine>("ToggleMineServerRpc", "landmine.disable", "switched off a landmine while not on the terminal", (player, _, args) => (bool)args[0] || Reach.OnTerminal(player));
            Add<Turret>("ToggleTurretServerRpc", "turret.disable", "switched off a turret while not on the terminal", (player, _, args) => (bool)args[0] || Reach.OnTerminal(player));
            Add<SpikeRoofTrap>("ToggleSpikesServerRpc", "spiketrap.disable", "switched off a spike trap while not on the terminal", (player, _, args) => (bool)args[0] || Reach.OnTerminal(player));

            // The Cruiser.
            // Some also say who the driver is: that's the player themselves.
            foreach ((string method, string code, int driver) in new[]
            {
                ("SetPlayerInControlOfVehicleServerRpc", "cruiser.drive", 0), ("TryIgnitionServerRpc", "cruiser.ignition", 0),
                ("StartIgnitionServerRpc", "cruiser.ignition", 0), ("RemoveKeyFromIgnitionServerRpc", "cruiser.ignition", 0),
                ("ShiftToGearServerRpc", "cruiser.gear", 1), ("SetHonkServerRpc", "cruiser.honk", 1),
                ("UseTurboBoostServerRpc", "cruiser.boost", -1), ("AddTurboBoostServerRpc", "cruiser.boost", 0),
                ("AddEngineOilServerRpc", "cruiser.oil", 0), ("SetRadioOnServerRpc", "cruiser.radio", -1),
                ("SetRadioStationServerRpc", "cruiser.radio", -1), ("ToggleHeadlightsServerRpc", "cruiser.headlights", -1),
                ("SpringDriverSeatServerRpc", "cruiser.seat", -1), ("PushTruckServerRpc", "cruiser.push", -1),
                ("PushTruckFromOwnerServerRpc", "cruiser.push", -1),
            })
            {
                Rule near = (player, cruiser, _) => Rides(player, cruiser) || Reach.Near(player, cruiser) || NearLateCruiser(player, cruiser);
                Add<VehicleController>(method, code, driver < 0 ? "used the Cruiser" : "used the Cruiser as {1}", driver < 0 ? near : Both(Self(driver), near));
                if (driver >= 0) requests[Key(typeof(VehicleController), method)].Target = Them(driver);
            }
            // Its hood also opens by itself when it's damaged, in the game of whoever drove it last.
            Add<VehicleController>("SetHoodOpenServerRpc", "cruiser.hood", "used the Cruiser's hood", (player, cruiser, _) => Owns(player, cruiser) || Reach.Near(player, cruiser));

            AddAllowList();
            AddReasons();
            requests[Key(typeof(DepositItemsDesk), "CheckAnimationGrabPlayerServerRpc")].Target = Them(1);
            // Auto-Suit and other mods change a player's own suit from anywhere.
            Request suit = requests[Key(typeof(UnlockableSuit), "SwitchSuitServerRpc")];
            suit.Target = Them(0);
            suit.OnlyLogged = true;
            AddEchoes();
        }

        /// <summary>
        /// For in someone else's game. Left out is what the game also does by itself, such as closing the ship's doors.
        /// </summary>
        private static void AddEchoes()
        {
            // Items.
            See<PlayerControllerB>("GrabObjectClientRpc", "GrabObjectServerRpc", Itself, args => new[] { args[1] }, (_, args) => !(bool)args[0]);
            See<PlayerControllerB>("ThrowObjectClientRpc", "ThrowObjectServerRpc", Itself, args => new[] { args[3], args[0], args[1], args[2], args[4] },
                // The host may have void_death_items_to_ship on.
                (_, args) => (bool)args[1] && Reach.AtCompany);
            See<PlayerControllerB>("PlaceObjectClientRpc", "PlaceObjectServerRpc", Itself, args => new[] { args[3], args[0], args[1], args[2] });
            See<BeltBagItem>("TryAddObjectToBagClientRpc", "TryAddObjectToBagServerRpc", Slot(1));
            See<BeltBagItem>("ConfirmCheckingBagClientRpc", "TryCheckingBagServerRpc", Slot(0));
            See<BeltBagItem>("RemoveFromBagClientRpc", "RemoveFromBagServerRpc", Slot(4));
            See<BeltBagItem>("RemoveFromBagNonElevatorParentClientRpc", "RemoveFromBagNonElevatorParentServerRpc", Slot(3));
            See<GiftBoxItem>("OpenGiftBoxClientRpc", "OpenGiftBoxServerRpc", null, args => new object[0]); // else it would be named after the gift
            See<GiftBoxItem>("OpenGiftBoxNoPresentClientRpc", "OpenGiftBoxServerRpc", null);
            See<ShotgunItem>("ShootGunClientRpc", "ShootGunServerRpc", null);
            See<PlaceableObjectsSurface>("ConfirmPlaceOnFurnitureClientRpc", "CheckIfFurnitureIsAvailableForPlacingServerRpc", Slot(0));

            // Hitting, and traps. A spike trap that slams on a timer is sent by the host's game.
            See<EnemyAI>("HitEnemyClientRpc", "HitEnemyServerRpc", Slot(1));
            See<PlayerControllerB>("DamagePlayerFromOtherClientClientRpc", "DamagePlayerFromOtherClientServerRpc", Slot(2));
            See<Turret>("EnterBerserkModeClientRpc", "EnterBerserkModeServerRpc", Slot(0));
            See<Landmine>("PressMineClientRpc", "PressMineServerRpc", null);
            See<Landmine>("ExplodeMineClientRpc", "ExplodeMineServerRpc", null);
            See<SpikeRoofTrap>("SpikeTrapSlamClientRpc", "SpikeTrapSlamServerRpc", Slot(0), null, (trap, _) => !Equals(SlamOnIntervals?.GetValue(trap), false));

            // Doors, buttons, levers and the like. The host's game and mods also move some by themselves.
            See<AnimatedObjectTrigger>("UpdateAnimClientRpc", "UpdateAnimServerRpc", Slot(2), null, (_, args) => (int)args[2] == 0);
            See<AnimatedObjectTrigger>("UpdateAnimTriggerClientRpc", "UpdateAnimTriggerServerRpc", null, null, (_, __) => true); // only for Reach.Used
            See<InteractTrigger>("UpdateUsedByPlayerClientRpc", "UpdateUsedByPlayerServerRpc", Slot(0));
            See<LockPicker>("PlaceLockPickerClientRpc", "PlaceLockPickerServerRpc", null);
            See<EntranceTeleport>("TeleportPlayerClientRpc", "TeleportPlayerServerRpc", Slot(0));
            See<SteamValveFixInteraction>("FixValveClientRpc", "FixValveServerRpc", null);
            See<ItemDropship>("OpenShipClientRpc", "OpenShipServerRpc", null);

            // Monsters catching players.
            foreach ((string type, string method, string request) in new[]
            {
                ("BaboonBirdAI", "StabPlayerDeathAnimClientRpc", "StabPlayerDeathAnimServerRpc"),
                ("BushWolfEnemy", "DoKillPlayerAnimationClientRpc", "DoKillPlayerAnimationServerRpc"),
                ("ButlerEnemyAI", "StabPlayerClientRpc", "StabPlayerServerRpc"),
                ("CaveDwellerAI", "KillPlayerAnimationClientRpc", "KillPlayerAnimationServerRpc"),
                ("MaskedPlayerEnemy", "KillPlayerAnimationClientRpc", "KillPlayerAnimationServerRpc"),
                ("FlowermanAI", "KillPlayerAnimationClientRpc", "KillPlayerAnimationServerRpc"),
                ("FlowerSnakeEnemy", "ClingToPlayerClientRpc", "FSHitPlayerServerRpc"),
                ("JesterAI", "KillPlayerClientRpc", "KillPlayerServerRpc"),
                ("MouthDogAI", "KillPlayerClientRpc", "KillPlayerServerRpc"),
                ("NutcrackerEnemyAI", "LegKickPlayerClientRpc", "LegKickPlayerServerRpc"),
                ("PufferAI", "BitePlayerClientRpc", "BitePlayerServerRpc"),
                ("RadMechAI", "GrabPlayerClientRpc", "GrabPlayerServerRpc"),
                ("ForestGiantAI", "GrabPlayerClientRpc", "GrabPlayerServerRpc"),
                ("SandSpiderAI", "HitPlayerClientRpc", "HitPlayerServerRpc"),
                ("CrawlerAI", "HitPlayerClientRpc", "HitPlayerServerRpc"),
                ("BlobAI", "SlimeKillPlayerEffectClientRpc", "SlimeKillPlayerEffectServerRpc"),
                ("CentipedeAI", "ClingToPlayerClientRpc", "ClingToPlayerServerRpc"),
                ("RedLocustBees", "BeeKillPlayerClientRpc", "BeeKillPlayerServerRpc"),
            })
                if (requests.TryGetValue($"{type}.{request}", out Request caught)) // else it's in the log already
                    echoes.Add($"{type}.{method}", new Echo { Type = caught.Type, Method = method, Of = caught, Caught = Catch });
            Request grab = requests[Key(typeof(DepositItemsDesk), "CheckAnimationGrabPlayerServerRpc")];
            echoes.Add(Key(grab.Type, "ConfirmAnimationGrabPlayerClientRpc"),
                new Echo { Type = grab.Type, Method = "ConfirmAnimationGrabPlayerClientRpc", Of = grab, Caught = CompanyArm });

            // The ship.
            See<StartOfRound>("EndGameClientRpc", "EndGameServerRpc", Slot(0));
            See<ShipTeleporter>("TeleportPlayerOutClientRpc", "TeleportPlayerOutServerRpc", null);
            See<StartOfRound>("StopShipSpeakerClientRpc", "StopShipSpeakerServerRpc", Slot(0));
            See<ShipTeleporter>("PressTeleportButtonClientRpc", "PressTeleportButtonServerRpc", null);
            See<ShipAlarmCord>("PullCordClientRpc", "PullCordServerRpc", Slot(0));
            See<ItemCharger>("PlayChargeItemEffectClientRpc", "PlayChargeItemEffectServerRpc", Slot(0));
            See<UnlockableSuit>("SwitchSuitClientRpc", "SwitchSuitServerRpc", Slot(0));
            // The host's mods can move and store furniture from anywhere.
            See<ShipBuildModeManager>("PlaceShipObjectClientRpc", Furniture("move"), Slot(3), null, (_, args) => (int)args[3] == 0);
            See<ShipBuildModeManager>("StoreShipObjectClientRpc", Furniture("store"), Slot(1), null, (_, args) => (int)args[1] == 0);

            // The terminal.
            See<Terminal>("BuyVehicleClientRpc", "BuyVehicleServerRpc", null);
            See<StartOfRound>("BuyShipUnlockableClientRpc", "BuyShipUnlockableServerRpc", null);
            See<StartOfRound>("ReturnUnlockableFromStorageClientRpc", "ReturnUnlockableFromStorageServerRpc", null);
            See<HUDManager>("UseSignalTranslatorClientRpc", "UseSignalTranslatorServerRpc", null);
            See<TerminalAccessibleObject>("SetDoorOpenClientRpc", "SetDoorOpenServerRpc", null);
            See<Landmine>("ToggleMineClientRpc", "ToggleMineServerRpc", null);
            See<Turret>("ToggleTurretClientRpc", "ToggleTurretServerRpc", null);
            See<SpikeRoofTrap>("ToggleSpikesClientRpc", "ToggleSpikesServerRpc", null);

            // The Cruiser.
            See<VehicleController>("SetPlayerInControlOfVehicleClientRpc", "SetPlayerInControlOfVehicleServerRpc", Slot(0));
            See<VehicleController>("TryIgnitionClientRpc", "TryIgnitionServerRpc", Slot(0));
            See<VehicleController>("StartIgnitionClientRpc", "StartIgnitionServerRpc", Slot(0));
            See<VehicleController>("RemoveKeyFromIgnitionClientRpc", "RemoveKeyFromIgnitionServerRpc", Slot(0));
            See<VehicleController>("ShiftToGearClientRpc", "ShiftToGearServerRpc", Slot(1));
            See<VehicleController>("SetHonkClientRpc", "SetHonkServerRpc", Slot(1));
            See<VehicleController>("AddTurboBoostClientRpc", "AddTurboBoostServerRpc", Slot(0));
            See<VehicleController>("AddEngineOilClientRpc", "AddEngineOilServerRpc", Slot(0));
            See<VehicleController>("PushTruckClientRpc", "PushTruckServerRpc", null);
            See<VehicleController>("ToggleHeadlightsClientRpc", "ToggleHeadlightsServerRpc", null);
        }

        private static Request Furniture(string action) => new Request
        {
            Type = typeof(ShipBuildModeManager), Code = $"furniture.{action}", What = $"did a furniture {action}", Away = FromAway,
            Allowed = (player, _, __) => Reach.NearShip(player),
        };

        private static void See<T>(string method, string request, Func<NetworkBehaviour, object[], int> who, Func<object[], object[]> sent = null,
            Func<NetworkBehaviour, object[], bool> ignore = null) => See<T>(method, requests[Key(typeof(T), request)], who, sent, ignore);

        private static void See<T>(string method, Request request, Func<NetworkBehaviour, object[], int> who, Func<object[], object[]> sent = null,
            Func<NetworkBehaviour, object[], bool> ignore = null) => echoes.Add(Key(typeof(T), method),
            new Echo { Type = typeof(T), Method = method, Of = request, Who = who, Sent = sent, Ignore = ignore });

        private static int Itself(NetworkBehaviour player, object[] args) => (int)((PlayerControllerB)player).playerClientId;

        private static Func<NetworkBehaviour, object[], int> Slot(int arg) => (_, args) => (int)args[arg];

        private static void Add<T>(string method, string code, string what, Rule allowed, Action<PlayerControllerB, NetworkBehaviour, object[]> refused = null,
            string away = FromAway) => requests.Add(Key(typeof(T), method),
            new Request { Type = typeof(T), Method = method, Code = code, What = what, Away = away, Allowed = allowed, Refused = refused });

        private static string Key(Type type, string method) => $"{type.Name}.{method}";

        private const float CompanyHearing = 30; // meters from the counter: it hears 9 m around it, and items are thrown 15 m
        private const float CompanyArm = 20;

        /// <summary>Whether this much noise is possible, with someone at the counter to make it.</summary>
        private static bool CompanyNoise(NetworkBehaviour target, float amount, Func<CompanyMood, float> most)
        {
            var desk = (DepositItemsDesk)target;
            if (amount < 0 || desk.currentMood != null && amount > most(desk.currentMood)) return false;
            bool near = StartOfRound.Instance.allPlayerScripts.Any(p => p.isPlayerControlled && !p.isPlayerDead && Reach.Near(p, desk, CompanyHearing));
            Reach.Closest = float.MaxValue; // not about the player who sent it
            return near;
        }

        private static bool NearIt(PlayerControllerB player, NetworkBehaviour target, object[] args) => Reach.Near(player, target);

        private static bool NearItsTrigger(PlayerControllerB player, NetworkBehaviour target, object[] args) =>
            Rides(player, target) || Reach.NearTrigger(player, target) || NearLateCruiser(player, target);

        /// <summary>In someone else's game: whether it's a Cruiser or a part of one, and the player could be at it in their own game.</summary>
        private static bool NearLateCruiser(PlayerControllerB player, NetworkBehaviour thing) =>
            !LobbyListing.IsHost && thing.GetComponentInParent<VehicleController>() != null && Reach.Near(player, thing, CruiserLag);

        private static bool NearThe<T>(PlayerControllerB player, NetworkBehaviour target, object[] args) where T : Component
        {
            T thing = Object.FindObjectOfType<T>();
            return thing == null || Reach.Near(player, thing);
        }

        private static bool Owns(PlayerControllerB player, NetworkBehaviour thing) =>
            thing.OwnerClientId == (LobbyListing.IsHost ? player.actualClientId : player.OwnerClientId); // only the host knows every actualClientId

        /// <summary>Whether the player sits in the Cruiser that this is, or is part of.</summary>
        private static bool Rides(PlayerControllerB player, NetworkBehaviour thing)
        {
            VehicleController cruiser = thing.GetComponentInParent<VehicleController>();
            return cruiser != null && (cruiser.currentDriver == player || cruiser.currentPassenger == player);
        }

        private static float Distance(Component thing, Vector3 spot) => Vector3.Distance(thing.transform.position, spot);

        private static T Sent<T>(object[] args) where T : Component =>
            ((NetworkObjectReference)args[0]).TryGet(out NetworkObject obj) ? obj.GetComponentInChildren<T>() : null;

        private static bool CanTake(PlayerControllerB player, object[] args)
        {
            GrabbableObject item = Sent<GrabbableObject>(args);
            // Not there anymore, or someone else was first: the game refuses it, and the item is already wherever they are.
            if (item == null || item.heldByPlayerOnServer) return true;
            // Every player's game moves these two by itself, so they can be anywhere for someone else.
            return item is RagdollGrabbableObject || item is CaveDwellerPhysicsProp || Reach.Near(player, item);
        }

        /// <summary>
        /// Whether the player carries the item, or it's close to them. The host moves whatever item a player says they threw.
        /// </summary>
        private static bool Has(PlayerControllerB player, object[] args)
        {
            GrabbableObject item = Sent<GrabbableObject>(args);
            if (item == null) return true; // not there anymore
            PlayerControllerB holder = Holder(item);
            if (holder != null) return holder == player;
            return item is RagdollGrabbableObject || item is CaveDwellerPhysicsProp || Reach.Near(player, item, Reach.LetGo);
        }

        private static PlayerControllerB Holder(GrabbableObject item) =>
            StartOfRound.Instance.allPlayerScripts.FirstOrDefault(p => p.ItemOnlySlot == item || p.ItemSlots.Contains(item));

        private static bool HeldByAnother(PlayerControllerB player, object[] args)
        {
            GrabbableObject item = args.Length > 0 && args[0] is NetworkObjectReference ? Sent<GrabbableObject>(args) : null;
            PlayerControllerB holder = item != null ? Holder(item) : null;
            return holder != null && holder != player;
        }

        /// <summary>Where something thrown lands. What is sent is relative to the ship, or to what holds everything outside of it.</summary>
        private static Vector3 Dropped(bool inShip, Vector3 spot) =>
            (inShip ? StartOfRound.Instance.elevatorTransform : StartOfRound.Instance.propsContainer).TransformPoint(spot);

        /// <summary>The same for something put on a thing: furniture, the Company's counter, the Cruiser, ...</summary>
        private static bool CanPlace(PlayerControllerB player, object on, Vector3 spot)
        {
            if (!((NetworkObjectReference)on).TryGet(out NetworkObject thing)) return true; // not there anymore
            PlayerPhysicsRegion region = thing.GetComponentInChildren<PlayerPhysicsRegion>();
            Transform parent = region != null && region.allowDroppingItems ? region.physicsTransform : thing.transform;
            return Reach.CanThrowTo(player, parent.TransformPoint(spot));
        }

        /// <summary>The player's own game already let go of the item, so instead of nothing happening, it lands at their feet.</summary>
        private static void DropHere(PlayerControllerB player, NetworkBehaviour _, object[] args)
        {
            GrabbableObject item = Sent<GrabbableObject>(args);
            if (item == null || !Has(player, args)) return;
            StartOfRound round = StartOfRound.Instance;
            Vector3 floor = item.GetItemFloorPosition(player.transform.position + Vector3.up * 0.5f);
            bool inShip = round.shipBounds.bounds.Contains(floor);
            Vector3 spot = (inShip ? round.elevatorTransform : round.propsContainer).InverseTransformPoint(floor);
            VoidDeathItems.Land(player, item, inShip, round.shipInnerRoomBounds.bounds.Contains(floor), spot, (int)player.transform.eulerAngles.y);
        }

        private static bool CanSetOff(PlayerControllerB player, NetworkBehaviour mine, object[] args)
        {
            if (((Landmine)mine).hasExploded || Reach.Near(player, mine)) return true;
            if (player.deadBody != null && Reach.Together(player.deadBody, mine)) return true;
            // What they threw is sent by their game, for as long as nobody else picks it up.
            return Object.FindObjectsByType<GrabbableObject>(FindObjectsSortMode.None).Any(item => Owns(player, item) && Reach.Together(item, mine));
        }

        private static bool CanHit(PlayerControllerB player, NetworkBehaviour enemy, object[] args)
        {
            // Nobody in particular hit it. For explosions (easter eggs, landmines, lightning, ...) that's sent by the game
            // of whoever the enemy belongs to at the moment, no matter who caused it and where they are.
            if ((int)args[1] < 0 && Owns(player, enemy)) return true;
            if (Reach.Near(player, enemy)) return true;
            // Shotguns: the one they hold, but also one they dropped that misfires, or that an enemy has. All are sent by the
            // game of whoever the gun belongs to.
            foreach (ShotgunItem gun in Object.FindObjectsByType<ShotgunItem>(FindObjectsSortMode.None))
                if (Owns(player, gun) && (Distance(enemy, gun.transform.position) <= Shot || gun.playerHeldBy == player && Reach.Near(player, enemy, Shot)))
                    return true;
            return false;
        }

        private static bool CanAnimate(PlayerControllerB player, NetworkBehaviour target, object[] args)
        {
            var trigger = (AnimatedObjectTrigger)target;
            if (trigger.isBool && trigger.boolValue == (bool)args[0]) return true; // changes nothing
            if (NearItsTrigger(player, target, args)) return true;
            return (int)args[2] < 0 && target.GetComponent<DoorLock>() != null && Reach.Near(player, target, Haunted);
        }

        /// <summary>Sends one of the game's own answers, which the game has no public method for.</summary>
        private static void Answer(NetworkBehaviour from, string method, params object[] args) =>
            AccessTools.Method(from.GetType(), method).Invoke(from, args);

        /// <summary>The player who sent the request that the host is handling right now. Null: the host, or nobody.</summary>
        private static PlayerControllerB Player(ulong? client) =>
            client.HasValue && client.Value != NetworkManager.ServerClientId && StartOfRound.Instance != null &&
            StartOfRound.Instance.ClientPlayerList.TryGetValue(client.Value, out int slot) ? StartOfRound.Instance.allPlayerScripts[slot] : null;

        /// <summary>For moving and storing furniture, which has its own way to refuse (see HostOnlyFurniture). Building is only possible in the ship.</summary>
        internal static bool RefuseFurniture(ulong client, string action)
        {
            PlayerControllerB player = Player(client);
            if (Detections.Off || player == null) return false;
            Reach.Closest = float.MaxValue;
            if (Reach.NearShip(player)) return false;
            Detected(player, $"furniture.{action}", $"did a furniture {action}", FromAway,
                action == "move" ? "ShipBuildModeManager.PlaceShipObjectServerRpc" : "ShipBuildModeManager.StoreObjectServerRpc", null, null, why: "not in ship");
            return true;
        }

        private static void Detected(PlayerControllerB player, Request request, NetworkBehaviour target, object[] args, bool blocked = true, bool acts = true)
        {
            PlayerControllerB them = TargetOf(request, target, args);
            if (them == player) them = null;
            string name = Name(target, args);
            string what = string.Format(request.What, name, them != null ? them.playerUsername : "someone");
            // The item it was about. A monster, turret, door, ... is already named by the request.
            GrabbableObject item = args.Length > 0 && args[0] is NetworkObjectReference ? Sent<GrabbableObject>(args) : target as GrabbableObject;
            Detected(player, request.Code, what, request.Away, request.Rpc, item != null ? name : null, them, blocked, request.Why, acts);
        }

        /// <summary>
        /// For the detection log: the request, then what it was about, who to, and how far, such as
        /// "PlayerControllerB.GrabObjectServerRpc Fancy lamp 40m" or "JesterAI.KillPlayerServerRpc iconic".
        /// </summary>
        private static void Detected(PlayerControllerB player, string code, string what, string away, string rpc, string subject, PlayerControllerB them,
            bool blocked = true, string why = null, bool acts = true)
        {
            bool measured = Reach.Closest < float.MaxValue;
            string distance = measured ? string.Format(away, Reach.Closest) : "";
            string detail = string.Join(" ", new[] { rpc, subject, them?.playerUsername, measured ? $"{Reach.Closest:0}m" : null, why }
                .Where(s => !string.IsNullOrEmpty(s)));
            Detections.Add(player, $"cheat remote rpc.{code}", what, distance + $" ({rpc})", blocked, detail, acts);
        }

        /// <summary>The player it was done to or for: who was sent along, the player it is, or who holds the item.</summary>
        private static PlayerControllerB TargetOf(Request request, NetworkBehaviour target, object[] args)
        {
            try
            {
                if (request.Target != null) return request.Target(target, args);
                if (target is PlayerControllerB player) return player;
                GrabbableObject item = args.Length > 0 && args[0] is NetworkObjectReference ? Sent<GrabbableObject>(args) : target as GrabbableObject;
                return item != null ? Holder(item) : null;
            }
            catch (Exception) { return null; }
        }

        private static string Name(NetworkBehaviour target, object[] args)
        {
            if (args.Length > 0 && args[0] is NetworkObjectReference) target = Sent<GrabbableObject>(args) ?? target;
            switch (target)
            {
                case GrabbableObject item when item.itemProperties != null: return item.itemProperties.itemName;
                case EnemyAI enemy when enemy.enemyType != null: return enemy.enemyType.enemyName;
                case PlayerControllerB player: return player.playerUsername;
                default: return target.name;
            }
        }

        /// <summary>
        /// Records who sent the request the host is handling right now. What a request says about who sent it can't be
        /// trusted.
        /// </summary>
        [HarmonyPatch]
        private static class Sender
        {
            internal static ulong? Current;
            internal static ulong Claimed;

            private static MethodBase TargetMethod() => AccessTools.Method(AccessTools.TypeByName("Unity.Netcode.RpcMessageHelpers"), "Handle");

            // The host's own are handled right when it sends them, so also in the middle of someone else's.
            private static void Prefix(out (ulong? current, ulong claimed) __state) => __state = (Current, Claimed);

            /// <summary>
            /// Starts with From(context.SenderId, rpcParams.Ext.Receive.SenderClientId): who the connection says sent it, and
            /// for the newer kind of request ("Rpc") who it says itself, which can be made up. Not with __args: Unity can't put a "ref struct" such as the context
            /// in an object[], and then the whole patch fails.
            /// </summary>
            private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
            {
                yield return new CodeInstruction(OpCodes.Ldarg_0);
                yield return new CodeInstruction(OpCodes.Ldfld, AccessTools.Field(AccessTools.TypeByName("Unity.Netcode.NetworkContext"), "SenderId"));
                yield return new CodeInstruction(OpCodes.Ldarg_3);
                yield return new CodeInstruction(OpCodes.Ldflda, AccessTools.Field(AccessTools.TypeByName("Unity.Netcode.__RpcParams"), "Ext"));
                yield return new CodeInstruction(OpCodes.Ldflda, AccessTools.Field(typeof(RpcParams), nameof(RpcParams.Receive)));
                yield return new CodeInstruction(OpCodes.Ldfld, AccessTools.Field(typeof(RpcReceiveParams), nameof(RpcReceiveParams.SenderClientId)));
                yield return new CodeInstruction(OpCodes.Call, AccessTools.Method(typeof(Sender), nameof(From)));
                foreach (CodeInstruction instruction in instructions) yield return instruction;
            }

            private static void From(ulong client, ulong claimed)
            {
                Current = client;
                Claimed = claimed;
            }

            private static void Finalizer((ulong? current, ulong claimed) __state) => (Current, Claimed) = __state;
        }

        [HarmonyPatch]
        private static class Check
        {
            private static IEnumerable<MethodBase> TargetMethods()
            {
                AddUnlisted();
                foreach ((Type type, string name) in requests.Values.Select(r => (r.Type, r.Method)).Concat(echoes.Values.Select(e => (e.Type, e.Method))).ToList())
                {
                    // The request itself, not another method of the same name.
                    MethodInfo method = AccessTools.GetDeclaredMethods(type).FirstOrDefault(m => m.Name == name &&
                        (m.GetCustomAttribute<ServerRpcAttribute>() != null || m.GetCustomAttribute<ClientRpcAttribute>() != null || m.GetCustomAttribute<RpcAttribute>() != null));
                    if (method == null)
                    {
                        Mod.Log.LogError($"Cheat Detection can't check {Key(type, name)}: the game doesn't have it.");
                        continue;
                    }
                    if (requests.TryGetValue(Key(type, name), out Request request)) request.Passed = method.GetCustomAttribute<ServerRpcAttribute>() == null; // which is an RpcAttribute too
                    yield return method;
                }
            }

            private static bool Prefix(NetworkBehaviour __instance, MethodBase __originalMethod, object[] __args)
            {
                try
                {
                    // The same method sends it and handles it.
                    if (!IsExecuting(__instance)) return true;
                    string key = Key(__originalMethod.DeclaringType, __originalMethod.Name);
                    if (echoes.TryGetValue(key, out Echo echo))
                    {
                        if (LobbyListing.IsHost) return true; // checked when it was requested
                        Watch(__instance, echo, __args);
                    }
                    else if (!LobbyListing.IsHost)
                    {
                        if (requests[key].Passed) WatchPassed(__instance, requests[key], __args);
                        return true;
                    }
                    else if (Refuse(__instance, requests[key], __args)) return false;
                    if (__instance is AnimatedObjectTrigger trigger) Reach.Used(trigger);
                }
                catch (Exception e) { Mod.Log.LogError($"Could not check {__originalMethod.Name}: {e}"); }
                return true;
            }

            /// <summary>In someone else's game: this is about to happen, and can't be stopped.</summary>
            private static void Watch(NetworkBehaviour target, Echo echo, object[] args)
            {
                StartOfRound round = StartOfRound.Instance;
                PlayerControllerB you = GameNetworkManager.Instance != null ? GameNetworkManager.Instance.localPlayerController : null;
                if (Detections.Off || round == null || you == null || echo.Ignore != null && echo.Ignore(target, args)) return;
                if (echo.Caught > 0)
                {
                    PlayerControllerB caught = TargetOf(echo.Of, target, args);
                    Reach.Closest = float.MaxValue;
                    if (caught != null && IsPlaying(caught) && !Reach.Near(caught, target, echo.Caught)) Detected(null, echo.Of, target, args);
                    return;
                }
                PlayerControllerB player = null;
                if (echo.Who != null)
                {
                    int slot = echo.Who(target, args);
                    if (slot < 0 || slot >= round.allPlayerScripts.Length) return; // nobody in particular
                    player = round.allPlayerScripts[slot];
                    if (player == you || !IsPlaying(player)) return;
                }
                if (echo.Sent != null) args = echo.Sent(args);
                if (target is BeltBagItem bag && echo.Of.Method == BeltBagRules.Request && BeltBagRules.Broken(bag, Sent<GrabbableObject>(args), out string cheat, out string what))
                {
                    Detections.Add(player, cheat, what);
                    return;
                }
                bool sorting = Mod.Settings.AllowItemTeleporting && Reach.InOrbitOrCompany && movesItems.Contains(echo.Of.Method);
                Reach.Closest = float.MaxValue;
                if (player != null ? echo.Of.Allowed(player, target, args) : round.allPlayerScripts.Any(p => IsPlaying(p) && echo.Of.Allowed(p, target, args))) return;
                Detected(player, echo.Of, target, args, blocked: !sorting, acts: !sorting);
            }

            /// <summary>
            /// In someone else's game: the newer kind of request, which the host passed on. Not the host's own: their game
            /// speaks for everyone, and so do their mods.
            /// </summary>
            private static void WatchPassed(NetworkBehaviour target, Request request, object[] args)
            {
                if (Detections.Off) return;
                PlayerControllerB player = Player(Sender.Claimed);
                if (player == null || !IsPlaying(player) || player == GameNetworkManager.Instance.localPlayerController) return;
                Reach.Closest = float.MaxValue;
                if (!request.Allowed(player, target, args)) Detected(player, request, target, args);
            }

            private static bool IsPlaying(PlayerControllerB player) => player.isPlayerControlled || player.isPlayerDead;

            private static bool Refuse(NetworkBehaviour target, Request request, object[] args)
            {
                PlayerControllerB player = Player(Sender.Current);
                if (Detections.Off || player == null) return false;
                Reach.Closest = float.MaxValue;
                // Not out of someone else's hands, though a sorting mod can be a moment too late for an item: that's no cheat.
                bool sorting = Mod.Settings.AllowItemTeleporting && Reach.InOrbitOrCompany && movesItems.Contains(request.Method);
                string cheat = null, what = null;
                bool stuffing = target is BeltBagItem bag && request.Method == BeltBagRules.Request &&
                    BeltBagRules.Broken(bag, Sent<GrabbableObject>(args), out cheat, out what);
                if (!stuffing && sorting && !HeldByAnother(player, args))
                {
                    // Allowed, but still listed, never blocked, kicked or banned.
                    if (!request.Allowed(player, target, args)) Detected(player, request, target, args, blocked: false, acts: false);
                    return false;
                }
                if (!stuffing && !sorting && request.Allowed(player, target, args)) return false;
                bool acts = !request.OnlyLogged;
                if (!Mod.Settings.CheatDetectionBlock || request.OnlyLogged && TargetOf(request, target, args) == player)
                {
                    if (stuffing) Detections.Add(player, cheat, what, blocked: false);
                    else Detected(player, request, target, args, blocked: false, acts: acts); // also out of someone's hands while sorting
                    return false;
                }

                RpcStage.SetValue(target, Sending); // as the game's method does first: else an answer would run here instead of being sent
                try
                {
                    if (stuffing) Detections.Add(player, cheat, what);
                    else Detected(player, request, target, args, acts: acts); // every block is logged (Zac)
                    request.Refused?.Invoke(player, target, args);
                    if (request.Passed) Forwarding.Refused = true;
                }
                catch (Exception e) { Mod.Log.LogError($"Could not finish refusing {request.Method}: {e}"); }
                return true;
            }
        }
    }
}
