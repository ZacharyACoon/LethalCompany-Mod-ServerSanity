using System;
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
    /// Host only: with require_approval_lever, require_approval_store or require_approval_moon on, a lever pull, a
    /// purchase or a change of moons by a player who isn't the host and isn't on the Trust List is refused, and the host
    /// is asked (see HostApproval). Yes does it as the host would: everybody sees it, and the game makes its own checks,
    /// such as whether there are enough credits. The only player left alive can always pull the lever.
    ///
    /// Game code (StartMatchLever, StartOfRound and Terminal of the installed game, checked). The player's own game goes
    /// ahead before it asks the host, so a refused player's game has to be put right. Only theirs is told:
    /// - Lever: it moves in their game, which then ignores the next PlayLeverPullEffectsClientRpc, as that's normally its
    ///   own pull coming back. That must still come, or they would miss the next real pull. Then StartGameServerRpc or
    ///   EndGameServerRpc is sent. CancelStartGameClientRpc is the game's own way to refuse a start: it puts the lever back.
    ///   Nothing puts a refused takeoff back, so their game thinks the ship is leaving until it really does.
    /// - Store: the price is taken off in their game. It's taken off in everyone's at once too (Zac): the host keeps it
    ///   aside and sends everyone its credits and number of ordered items. More orders by the same player join the
    ///   waiting request, which the dialog shows as it grows. Yes orders it all without taking the price off again; No
    ///   gives it all back. Nothing takes back a refused Cruiser in the player's own game: their terminal thinks one is on
    ///   its way until one is delivered.
    /// - Moons: CancelChangeLevelClientRpc is the game's own way to refuse one, with the host's credits.
    /// </summary>
    [HarmonyPatch]
    internal static class ApprovalPatches
    {
        private static readonly (Type type, string method)[] patched =
        {
            (typeof(StartMatchLever), "PlayLeverPullEffectsServerRpc"),
            (typeof(StartOfRound), "StartGameServerRpc"),
            (typeof(StartOfRound), "EndGameServerRpc"),
            (typeof(Terminal), "BuyItemsServerRpc"),
            (typeof(Terminal), "BuyVehicleServerRpc"),
            (typeof(StartOfRound), "BuyShipUnlockableServerRpc"),
            (typeof(StartOfRound), "ChangeLevelServerRpc"),
        };

        // Not public in the game (the reference DLL has them public): by reflection, or the call fails at run time.
        private static readonly MethodInfo PlayLeverPullEffectsClientRpc = AccessTools.Method(typeof(StartMatchLever), "PlayLeverPullEffectsClientRpc");

        private static IEnumerable<MethodBase> TargetMethods() => patched.Select(l => (MethodBase)AccessTools.Method(l.type, l.method));

        /// <summary>After Cheat Detection's own check of the same requests, so that one still sees what untrusted players send.</summary>
        [HarmonyPriority(Priority.Low)]
        private static bool Prefix(NetworkBehaviour __instance, MethodBase __originalMethod, object[] __args)
        {
            string name = __originalMethod.Name;
            bool store = name.StartsWith("Buy", StringComparison.Ordinal), moon = name == "ChangeLevelServerRpc", lever = !store && !moon;
            bool land = name == "StartGameServerRpc" || name == "PlayLeverPullEffectsServerRpc" && (bool)__args[0];
            bool approval = store ? Mod.Settings.RequireApprovalStore : moon ? Mod.Settings.RequireApprovalMoon :
                Mod.Settings.RequireApprovalLever && (land ? Mod.Settings.RequireApprovalLand : Mod.Settings.RequireApprovalTakeOff);
            // Another player's, as the host gets it. The host's own needs neither approval nor a notice.
            ulong client = RemoteInteraction.SenderId ?? NetworkManager.ServerClientId;
            if (!LobbyListing.IsHost || client == NetworkManager.ServerClientId || !RemoteInteraction.IsExecuting(__instance)) return true;
            // What goes ahead without asking only notifies the host (Zac): "TRUSTED" when approval was needed but they
            // have it, plain when no approval is needed.
            bool trusted = PlayerList.Trusted.ContainsClient(client);
            bool free = !approval || trusted ||
                lever && HostApproval.IsOnlyOneAlive(client) || // nobody else to wait for
                Mod.Settings.AllowCompanyOnDeadline && moon && IsCompanyOnDeadline((int)__args[0]) || // to sell on the last day (Zac)
                Mod.Settings.AllowLandAtCompany && lever && land && IsCompany(StartOfRound.Instance?.currentLevelID ?? -1) || // landing there, any day (Zac)
                Mod.Settings.AllowLandAfterMoonApproval && lever && land && IsJustAllowed(client) || // the moon they were just allowed to route to (Zac)
                Mod.Settings.AllowTakeOffAfter9 && lever && IsLateAndAllAboard(); // taking off after 9 AM with everyone alive in the ship (Zac)
            if (free)
            {
                if (Mod.Settings.NotifyHost) Notify(client, name, __args, trusted: approval && trusted);
                return true;
            }
            if (store)
            {
                AskToBuy(__instance, __originalMethod, client, name, __args);
                return false;
            }
            HostApproval.Request request = RequestFor(name, __args); // before anything changes
            RequestLock.Refuse(__instance, __originalMethod, client, () => PutRight(name, __args));
            if (request != null) HostApproval.Ask(client, request);
            return false;
        }

        /// <summary>
        /// On a moon, after 9 AM by the HUD clock (6 AM + normalizedTimeOfDay * numberOfHours, as HUDManager.SetClock), with
        /// every living player on the ship: taking off then needs no approval (Zac).
        /// </summary>
        private static bool IsLateAndAllAboard()
        {
            StartOfRound round = StartOfRound.Instance;
            TimeOfDay time = TimeOfDay.Instance;
            if (round == null || time == null || !round.shipHasLanded || round.inShipPhase || round.shipIsLeaving) return false;
            int minutes = (int)(time.normalizedTimeOfDay * (60f * time.numberOfHours)) + 360;
            return minutes >= 9 * 60 && round.allPlayerScripts.Where(p => p.isPlayerControlled && !p.isPlayerDead).All(p => p.isInElevator || p.isInHangarShipRoom); // anywhere on the ship (Zac)
        }

        /// <summary>Whether it's the Company building, with 0 days left until the deadline.</summary>
        // The player whose moon change the host just said Yes to, that moon, and in which game. Gone once the ship lands.
        private static (ulong client, int level, StartOfRound round) justAllowed = (ulong.MaxValue, -1, null);

        private static bool IsJustAllowed(ulong client)
        {
            StartOfRound round = StartOfRound.Instance;
            return round != null && round == justAllowed.round && client == justAllowed.client && round.currentLevelID == justAllowed.level && round.inShipPhase;
        }

        /// <summary>Any landing ends it: it's for one landing.</summary>
        [HarmonyPatch(typeof(StartOfRound), nameof(StartOfRound.StartGame))]
        internal static class EndJustAllowed
        {
            private static void Postfix() => justAllowed = (ulong.MaxValue, -1, null);
        }

        /// <summary>Whether it's the Company building.</summary>
        private static bool IsCompany(int level)
        {
            SelectableLevel[] levels = StartOfRound.Instance?.levels;
            return levels != null && level >= 0 && level < levels.Length && levels[level].sceneName == VoidDeathItems.CompanyScene;
        }

        private static bool IsCompanyOnDeadline(int level)
        {
            SelectableLevel[] levels = StartOfRound.Instance?.levels;
            return levels != null && level >= 0 && level < levels.Length && levels[level].sceneName == VoidDeathItems.CompanyScene &&
                TimeOfDay.Instance != null && TimeOfDay.Instance.daysUntilDeadline <= 0;
        }

        /// <summary>Shows the host what a player is doing, which goes ahead without asking (Zac).</summary>
        private static void Notify(ulong client, string name, object[] args, bool trusted)
        {
            try
            {
                if (!name.StartsWith("Buy", StringComparison.Ordinal))
                {
                    HostApproval.Request request = RequestFor(name, args);
                    if (request != null) HostApproval.Notify(client, request, trusted);
                    return;
                }
                Order order = OrderFor(name, args);
                if (order == null) return;
                if (IsOwned(order.Unlockable)) return; // the game refuses it: nothing is bought
                BuyRequest shown = HostApproval.NoticeOf<BuyRequest>(client, trusted);
                if (shown != null)
                {
                    shown.Orders.Add(order);
                    shown.Changed();
                    HostApproval.Renew();
                    return;
                }
                var buy = new BuyRequest();
                buy.Orders.Add(order);
                HostApproval.Notify(client, buy, trusted);
            }
            catch (Exception e) { Mod.Log.LogError($"Could not show what {client} did: {e}"); }
        }

        private static HostApproval.Request RequestFor(string request, object[] args)
        {
            Terminal terminal = Object.FindObjectOfType<Terminal>();
            int credits = terminal != null ? terminal.groupCredits : 0;
            switch (request)
            {
                case "PlayLeverPullEffectsServerRpc": return new LeverRequest { Land = (bool)args[0] };
                case "StartGameServerRpc": return new LeverRequest { Land = true };
                case "EndGameServerRpc": return new LeverRequest { Land = false };
                case "ChangeLevelServerRpc": return new MoonRequest { Level = (int)args[0], Charge = credits - (int)args[1] };
                default: return null;
            }
        }

        /// <summary>
        /// Takes the price off for everyone and keeps it aside, then asks the host, adding to the player's waiting order if
        /// there is one. An order that costs more than there is gets refused, as the game would.
        /// </summary>
        /// <summary>A purchase as its request says, with what their terminal took off.</summary>
        private static Order OrderFor(string name, object[] args)
        {
            Terminal terminal = Object.FindObjectOfType<Terminal>();
            if (terminal == null) return null;
            var order = new Order { Charge = Math.Max(0, terminal.groupCredits - (int)args[1]) };
            switch (name)
            {
                case "BuyItemsServerRpc": order.Items = (int[])args[0]; break;
                case "BuyVehicleServerRpc": order.Vehicle = (int)args[0]; order.UseWarranty = (bool)args[2]; break;
                default: order.Unlockable = (int)args[0]; break;
            }
            return order;
        }

        private static void AskToBuy(NetworkBehaviour target, MethodBase request, ulong client, string name, object[] args)
        {
            Terminal terminal = Object.FindObjectOfType<Terminal>();
            if (terminal == null) return;
            Order order = OrderFor(name, args);
            // Furniture and upgrades are had once (Zac): one the ship has, or that is waiting already, isn't ordered again.
            if (order.Unlockable >= 0 && (IsOwned(order.Unlockable) || IsWaiting(order.Unlockable)))
            {
                Mod.Log.LogInfo($"Refused a second {UnlockableName(order.Unlockable)}: the ship has it or it's waiting already.");
                RequestLock.Refuse(target, request, client, () => PutRight(name, args));
                return;
            }
            if (order.Charge > terminal.groupCredits)
            {
                RequestLock.Refuse(target, request, client, () => PutRight(name, args));
                return;
            }
            RequestLock.Refuse(target, request, client, () => { });
            terminal.groupCredits -= order.Charge;
            terminal.SyncGroupCreditsClientRpc(terminal.groupCredits, terminal.numberOfItemsInDropship); // everyone, the player too
            BuyRequest waiting = HostApproval.Find<BuyRequest>(client);
            if (waiting != null)
            {
                waiting.Orders.Add(order);
                waiting.Changed();
                Mod.Log.LogInfo($"Added to the waiting order of {waiting.Name}.");
            }
            else
            {
                var buy = new BuyRequest();
                buy.Orders.Add(order);
                HostApproval.Ask(client, buy);
            }
        }

        /// <summary>Whether the ship has that upgrade or decoration (unlockable) already.</summary>
        private static bool IsOwned(int unlockable)
        {
            List<UnlockableItem> all = StartOfRound.Instance?.unlockablesList?.unlockables;
            return all != null && unlockable >= 0 && unlockable < all.Count && (all[unlockable].hasBeenUnlockedByPlayer || all[unlockable].alreadyUnlocked);
        }

        /// <summary>Whether that unlockable is in a purchase waiting for the host, anyone's.</summary>
        private static bool IsWaiting(int unlockable) =>
            HostApproval.Waiting<BuyRequest>().Any(r => r.Orders.Any(o => o.Unlockable == unlockable));

        private static string UnlockableName(int unlockable)
        {
            List<UnlockableItem> all = StartOfRound.Instance?.unlockablesList?.unlockables;
            return all != null && unlockable >= 0 && unlockable < all.Count ? all[unlockable].unlockableName : $"upgrade {unlockable}";
        }

        private static void PutRight(string request, object[] args)
        {
            Terminal terminal = Object.FindObjectOfType<Terminal>();
            switch (request)
            {
                case "PlayLeverPullEffectsServerRpc":
                    bool start = (bool)args[0];
                    StartMatchLever lever = Object.FindObjectOfType<StartMatchLever>();
                    PlayLeverPullEffectsClientRpc.Invoke(lever, new object[] { start });
                    if (start) lever.CancelStartGameClientRpc();
                    break;
                case "StartGameServerRpc": // sent anyway when the lever was let go before the answer above arrived
                    Object.FindObjectOfType<StartMatchLever>().CancelStartGameClientRpc();
                    break;
                case "BuyItemsServerRpc":
                case "BuyVehicleServerRpc":
                    terminal.SyncGroupCreditsClientRpc(terminal.groupCredits, terminal.numberOfItemsInDropship);
                    break;
                case "BuyShipUnlockableServerRpc": // -1: nothing was bought, as when the game itself refuses it
                    StartOfRound.Instance.BuyShipUnlockableClientRpc(terminal.groupCredits, -1);
                    break;
                case "ChangeLevelServerRpc":
                    StartOfRound.Instance.CancelChangeLevelClientRpc(terminal.groupCredits);
                    break;
            }
        }

        /// <summary>The whole name, with its catalog number, such as "220 Assurance" (Zac).</summary>
        /// The Company building gets " - COMPANY" after it, as in "71 Gordion - COMPANY" (Zac).
        private static string MoonName(SelectableLevel level) =>
            level == null ? "the moon" : (level.PlanetName ?? "") + (level.sceneName == VoidDeathItems.CompanyScene ? " - COMPANY" : "");

        /// <summary>The price as the terminal shows it.</summary>
        private static string Credits(int amount) => $"${amount}";

        internal sealed class LeverRequest : HostApproval.Request
        {
            public bool Land; // else take off

            /// <summary>Landing names the moon, which is where the ship goes down; taking off doesn't (Zac).</summary>
            public override string Heading => Land ? $"REQUESTS TO LAND ON\n{MoonName(StartOfRound.Instance?.currentLevel).ToUpperInvariant()}" : "REQUESTS TO TAKE OFF"; // Zac
            public override string NoticeHeading => Land ? $"IS LANDING ON\n{MoonName(StartOfRound.Instance?.currentLevel).ToUpperInvariant()}" : "IS TAKING OFF";

            public override bool IsPossible
            {
                get
                {
                    StartOfRound round = StartOfRound.Instance;
                    if (round == null) return false;
                    return Land
                        ? round.inShipPhase && !round.travellingToNewLevel && !round.beganLoadingNewLevel
                        : round.shipHasLanded && !round.shipIsLeaving && !round.inShipPhase;
                }
            }

            // A pull sends two requests: one for the lever, then one to land or take off.
            public override bool Replaces(HostApproval.Request other) => other is LeverRequest && other.Client == Client;

            public override void Yes()
            {
                StartMatchLever lever = Object.FindObjectOfType<StartMatchLever>();
                if (lever == null) return;
                // As when the host pulls it: everybody's lever moves (and in orbit the ship's start effects play), then the
                // game goes ahead, with its own checks, such as whether everybody has loaded.
                lever.PlayLeverPullEffectsServerRpc(Land);
                if (Land) lever.StartGame();
                else lever.EndGame();
            }
        }

        /// <summary>One purchase at the terminal: items, the Cruiser (a vehicle) or a ship upgrade or decoration (an unlockable).</summary>
        private sealed class Order
        {
            public int[] Items;
            public int Vehicle = -1;
            public bool UseWarranty;
            public int Unlockable = -1;
            public int Charge; // kept aside: already taken off the credits
        }

        /// <summary>A player's purchases waiting for the host, as one.</summary>
        private sealed class BuyRequest : HostApproval.Request
        {
            public readonly List<Order> Orders = new List<Order>();

            private int Total => Orders.Sum(o => o.Charge);

            public override string Heading => "REQUESTS TO BUY";
            public override string NoticeHeading => "IS BUYING";

            public override IEnumerable<string[]> Rows
            {
                get
                {
                    Terminal terminal = Object.FindObjectOfType<Terminal>();
                    var rows = new List<string[]>();
                    rows.Add(new string[0]); // blank lines around the items (Zac)
                    if (terminal != null)
                        foreach (IGrouping<int, int> same in Orders.Where(o => o.Items != null).SelectMany(o => o.Items).GroupBy(i => i))
                        {
                            int i = same.Key;
                            Item item = i >= 0 && i < terminal.buyableItemsList.Length ? terminal.buyableItemsList[i] : null;
                            int sale = i >= 0 && i < terminal.itemSalesPercentages.Length ? terminal.itemSalesPercentages[i] : 100;
                            int rate = item != null ? (int)(item.creditsWorth * (sale / 100f)) : 0;
                            rows.Add(new[] { item?.itemName ?? $"item {i}", Credits(rate), $"x{same.Count()}" });
                        }
                    foreach (Order order in Orders.Where(o => o.Vehicle >= 0))
                    {
                        string vehicle = terminal != null && order.Vehicle < terminal.buyableVehicles.Length ? terminal.buyableVehicles[order.Vehicle].vehicleDisplayName : $"vehicle {order.Vehicle}";
                        rows.Add(new[] { vehicle, Credits(order.Charge), "x1" });
                    }
                    foreach (Order order in Orders.Where(o => o.Unlockable >= 0))
                    {
                        List<UnlockableItem> unlockables = StartOfRound.Instance?.unlockablesList?.unlockables;
                        string unlockable = unlockables != null && order.Unlockable < unlockables.Count ? unlockables[order.Unlockable].unlockableName : $"upgrade {order.Unlockable}";
                        rows.Add(new[] { unlockable, Credits(order.Charge), "x1" });
                    }
                    rows.Add(new string[0]);
                    rows.Add(new[] { "Total", Credits(Total) });
                    return rows;
                }
            }

            public override void Yes()
            {
                Terminal terminal = Object.FindObjectOfType<Terminal>();
                if (terminal == null) return;
                // As if the host had ordered it at the terminal, with the price already taken off.
                int[] items = Orders.Where(o => o.Items != null).SelectMany(o => o.Items).ToArray();
                if (items.Length > 0) terminal.BuyItemsServerRpc(items, terminal.groupCredits, terminal.numberOfItemsInDropship + items.Length);
                foreach (Order order in Orders.Where(o => o.Vehicle >= 0)) terminal.BuyVehicleServerRpc(order.Vehicle, terminal.groupCredits, order.UseWarranty);
                foreach (Order order in Orders.Where(o => o.Unlockable >= 0))
                {
                    // Bought meanwhile (by the host, or a trusted player): the game would refuse it and keep the price.
                    if (IsOwned(order.Unlockable))
                    {
                        terminal.groupCredits += order.Charge;
                        terminal.SyncGroupCreditsClientRpc(terminal.groupCredits, terminal.numberOfItemsInDropship);
                        Mod.Log.LogInfo($"Gave back {order.Charge} credits: the ship already has {UnlockableName(order.Unlockable)}.");
                        continue;
                    }
                    StartOfRound.Instance.BuyShipUnlockableServerRpc(order.Unlockable, terminal.groupCredits);
                }
            }

            public override void No()
            {
                Terminal terminal = Object.FindObjectOfType<Terminal>();
                if (terminal == null) return;
                terminal.groupCredits += Total; // given back
                terminal.SyncGroupCreditsClientRpc(terminal.groupCredits, terminal.numberOfItemsInDropship);
            }
        }

        private sealed class MoonRequest : HostApproval.Request
        {
            public int Level;
            public int Charge; // what their terminal took off

            public override string Heading => "REQUESTS TO CHANGE MOON";
            public override string NoticeHeading => "IS CHANGING MOON";

            public override IEnumerable<string[]> Rows
            {
                get
                {
                    SelectableLevel[] levels = StartOfRound.Instance?.levels;
                    string moon = levels != null && Level >= 0 && Level < levels.Length ? MoonName(levels[Level]) : $"moon {Level}";
                    // A blank line, then the moon and its cost after one space (Zac).
                    yield return new string[0];
                    yield return new[] { $"{moon} {Credits(Math.Max(0, Charge))}" };
                }
            }

            public override bool IsPossible
            {
                get
                {
                    StartOfRound round = StartOfRound.Instance;
                    return round != null && round.inShipPhase && !round.travellingToNewLevel && !round.beganLoadingNewLevel && round.currentLevelID != Level;
                }
            }

            public override bool Replaces(HostApproval.Request other) => other is MoonRequest && other.Client == Client;

            public override void Yes()
            {
                Terminal terminal = Object.FindObjectOfType<Terminal>();
                if (terminal == null) return;
                int credits = terminal.groupCredits - Math.Max(0, Charge);
                if (credits < 0)
                {
                    Mod.Log.LogInfo($"Not enough credits for the route of {Name}.");
                    HUDManager.Instance?.DisplayTip("Moons", $"Not enough credits for the route of {Name}.");
                    return;
                }
                StartOfRound.Instance.ChangeLevelServerRpc(Level, credits); // as if the host had routed there
                justAllowed = (Client, Level, StartOfRound.Instance); // may land there next without asking again (Zac)
            }
        }
    }

    /// <summary>
    /// Host only: with require_approval_magnet on, turning off the ship's magnet while the Cruiser hangs on it, by a player
    /// who isn't the host and isn't on the Trust List, is refused, and the host is asked (see HostApproval). Yes pulls the
    /// magnet lever as the host would.
    ///
    /// Game code (AnimatedObjectTrigger, StartOfRound and VehicleController of the installed game, checked). The magnet
    /// lever is StartOfRound.magnetLever. A pull in the player's own game moves the lever and turns the magnet off there
    /// (SetMagnetOn), which sends SetMagnetOnServerRpc, then UpdateAnimServerRpc for the lever. Both are refused. Only the
    /// refused player is told: SetMagnetOnClientRpc and MagnetCarClientRpc put the magnet and the Cruiser on it back,
    /// and UpdateAnimClientRpc puts the lever back.
    /// </summary>
    [HarmonyPatch]
    internal static class MagnetApprovalPatches
    {
        // Not public in the game (the reference DLL has them public): by reflection, or the use fails at run time.
        private static readonly FieldInfo MagnetTargetPosition = AccessTools.Field(typeof(VehicleController), "magnetTargetPosition");
        private static readonly FieldInfo MagnetTargetRotation = AccessTools.Field(typeof(VehicleController), "magnetTargetRotation");
        private static readonly MethodInfo UpdateAnimClientRpc = AccessTools.Method(typeof(AnimatedObjectTrigger), "UpdateAnimClientRpc");

        [HarmonyPatch(typeof(StartOfRound), "SetMagnetOnServerRpc")]
        [HarmonyPriority(Priority.Low)]
        [HarmonyPrefix]
        private static bool SetMagnetOn(StartOfRound __instance, MethodBase __originalMethod, bool on)
        {
            if (on || !IsLockedOut(__instance, out ulong client)) return true;
            HostApproval.Request request = new MagnetRequest(); // before anything changes
            RequestLock.Refuse(__instance, __originalMethod, client, () =>
            {
                __instance.SetMagnetOnClientRpc(true);
                VehicleController vehicle = __instance.attachedVehicle;
                if (vehicle != null) vehicle.MagnetCarClientRpc((Vector3)MagnetTargetPosition.GetValue(vehicle), ((Quaternion)MagnetTargetRotation.GetValue(vehicle)).eulerAngles, -1);
            });
            HostApproval.Ask(client, request);
            return false;
        }

        [HarmonyPatch(typeof(AnimatedObjectTrigger), "UpdateAnimServerRpc")]
        [HarmonyPriority(Priority.Low)]
        [HarmonyPrefix]
        private static bool UpdateLever(AnimatedObjectTrigger __instance, MethodBase __originalMethod, bool setBool)
        {
            if (setBool || __instance != StartOfRound.Instance?.magnetLever || !IsLockedOut(__instance, out ulong client)) return true;
            // -1: from nobody, so their game doesn't take it for its own pull coming back. Turning the magnet on in their
            // game here does nothing more, as it's already back on there.
            RequestLock.Refuse(__instance, __originalMethod, client, () => UpdateAnimClientRpc.Invoke(__instance, new object[] { true, false, -1 }));
            return false;
        }

        private static bool IsLockedOut(NetworkBehaviour target, out ulong client)
        {
            client = 0;
            return Mod.Settings.RequireApprovalMagnet && IsCruiserOnMagnet && RequestLock.IsLockedOut(target, PlayerList.Trusted, out client);
        }

        /// <summary>In the host's game, which hasn't let go of it.</summary>
        private static bool IsCruiserOnMagnet
        {
            get
            {
                StartOfRound round = StartOfRound.Instance;
                return round != null && round.magnetOn && round.attachedVehicle != null && round.attachedVehicle.magnetedToShip;
            }
        }

        private sealed class MagnetRequest : HostApproval.Request
        {
            public override string Heading => "REQUESTS TO DETACH CRUISER";

            public override bool IsPossible => IsCruiserOnMagnet && StartOfRound.Instance.magnetLever != null;

            public override bool Replaces(HostApproval.Request other) => other is MagnetRequest && other.Client == Client;

            public override void Yes()
            {
                PlayerControllerB host = GameNetworkManager.Instance?.localPlayerController;
                AnimatedObjectTrigger lever = StartOfRound.Instance.magnetLever;
                if (host == null || !lever.boolValue) return;
                lever.TriggerAnimation(host); // as if the host had pulled it: everybody sees it, and the magnet goes off
            }
        }
    }
}

namespace ServerSanity
{
    /// <summary>
    /// A waiting request to take off is done without the host once its player is the only one left alive, e.g. the host
    /// died, and stands in the ship in front of the lever (Zac). They could then pull it freely anyway.
    /// </summary>
    [HarmonyPatch(typeof(StartOfRound), "Update")]
    internal static class LastAliveLever
    {
        private const float Reach = 2.5f; // meters from the lever
        private static float nextCheck;

        private static void Postfix(StartOfRound __instance)
        {
            if (Time.time < nextCheck || !LobbyListing.IsHost) return;
            nextCheck = Time.time + 0.5f;
            if (!__instance.shipHasLanded || __instance.shipIsLeaving) return;
            foreach (ApprovalPatches.LeverRequest request in HostApproval.Waiting<ApprovalPatches.LeverRequest>())
            {
                if (request.Land || !HostApproval.IsOnlyOneAlive(request.Client)) continue;
                if (!__instance.ClientPlayerList.TryGetValue(request.Client, out int index)) continue;
                PlayerControllerB player = __instance.allPlayerScripts[index];
                StartMatchLever lever = Object.FindObjectOfType<StartMatchLever>();
                if (lever == null || !player.isInHangarShipRoom || Vector3.Distance(player.transform.position, lever.transform.position) > Reach) continue;
                Mod.Log.LogInfo($"{request.Name} is the last one alive, at the lever: taking off without the host.");
                HostApproval.YesForHost(request);
                return;
            }
        }
    }
}
