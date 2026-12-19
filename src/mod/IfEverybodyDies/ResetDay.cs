using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using Unity.Netcode;
using UnityEngine;
using Object = UnityEngine.Object;

namespace ServerSanity
{
    // Host only: if everybody died and "Reset the day entirely." is chosen, or the host clicked "Reset the day now.", a day
    // that ends on a moon doesn't count. The deadline, credits and ship
    // items go back to how they were at the lever pull, like restarting the game and loading the save again.
    //
    // Game code (StartOfRound.EndOfGame of the installed game, checked):
    // - Every player's game takes the rest of the day off the deadline by itself (PassTimeToNextDay), so it's given a
    //   time and deadline beforehand that make the result come out unchanged.
    // - Items are despawned, then the dead are revived and fined, then the host either fires everyone, starts a new
    //   quota, or goes on with AllPlayersHaveRevivedClientRpc, which ends in an autosave.
    // - The game doesn't save items or credits between the lever pull and that autosave, so the save made at the lever
    //   pull is still there to load the items from.
    // - Items that living players hold are dropped for every player before they're despawned (DespawnPropsAtEndOfRound).
    // - The ship leaves when someone pulls the lever: PlayLeverPullEffectsServerRpc(false) moves the lever for every
    //   player, EndGameServerRpc makes the ship leave. The host can call both, dead or alive.
    // - Furniture, upgrades and an attached cruiser bought that day are kept, so their price is taken off the credits.
    //   (Furniture could be removed, but nothing tells the other players' games that it can be bought again.) Prices
    //   are in the terminal's nodes. Only vehicles can be on sale, and the sales change before the credits are put back.
    internal static class ResetDay
    {
        /// <summary>True from the end of a reset day until everything has been put back.</summary>
        internal static bool Rewinding;

        private static bool requested; // "Reset the day now." was clicked this day

        // Keeps the deadline from being rounded down to a day less, or to "now" (fired), by small differences between
        // each player's clock. A day is 1080.
        private const float DeadlineMargin = 30f;

        private static float deadline;
        private static int credits, survivedInARow, daysSpent, deaths, scrapCollected, steps, orderedVehicle, attachedVehicle;
        private static List<int> orderedItems; // null: no start of a day to go back to
        private static HashSet<int> unlocked;
        private static int[] sales;
        private static bool freeVehicle; // the warranty: the next vehicle costs nothing

        internal static bool Landed => StartOfRound.Instance != null && StartOfRound.Instance.shipHasLanded;

        /// <summary>True while landed on a moon with a day that can be reset, until the ship starts leaving.</summary>
        internal static bool CanResetNow =>
            LobbyListing.IsHost && Landed && !StartOfRound.Instance.shipIsLeaving && !StartOfRound.Instance.shipLeftAutomatically &&
            CanRewind(StartOfRound.Instance);

        private static bool CanRewind(StartOfRound round) =>
            orderedItems != null && round.IsServer && !round.isChallengeFile && round.currentLevel.planetHasTime;

        /// <summary>Makes the ship leave, as if the host pulled the lever. The day is reset once it has ended.</summary>
        internal static void ResetNow()
        {
            if (!CanResetNow) return;
            StartOfRound round = StartOfRound.Instance;
            requested = true;
            Mod.Log.LogInfo("Resetting the day: the ship is leaving.");
            Object.FindObjectOfType<StartMatchLever>().PlayLeverPullEffectsServerRpc(false);
            round.EndGameServerRpc((int)round.localPlayerController.playerClientId);
        }

        /// <summary>Taken at every lever pull, so that the option can still be chosen during the day.</summary>
        internal static void Remember(StartOfRound round)
        {
            Rewinding = false;
            requested = false;
            orderedItems = null; // set again below; stays null if this fails
            GameNetworkManager.Instance.SaveGame();

            Terminal terminal = Object.FindObjectOfType<Terminal>();
            deadline = TimeOfDay.Instance.timeUntilDeadline;
            credits = terminal.groupCredits;
            unlocked = new HashSet<int>(Unlocked(round));
            sales = (int[])terminal.itemSalesPercentages.Clone();
            freeVehicle = terminal.hasWarrantyTicket;
            orderedItems = new List<int>(terminal.orderedItemsFromTerminal);
            orderedVehicle = terminal.orderedVehicleFromTerminal;
            attachedVehicle = round.attachedVehicle != null ? round.attachedVehicle.vehicleID : -1;
            survivedInARow = round.daysPlayersSurvivedInARow;
            daysSpent = round.gameStats.daysSpent;
            deaths = round.gameStats.deaths;
            scrapCollected = round.gameStats.scrapValueCollected;
            steps = round.gameStats.allStepsTaken;
        }

        /// <summary>The day has ended: makes the rest of it take no time off the deadline.</summary>
        internal static void Begin(StartOfRound round)
        {
            bool wanted = requested || (round.allPlayersDead && Mod.Settings.IfEverybodyDies(EverybodyDies.ResetDay));
            requested = false;
            Rewinding = wanted && CanRewind(round);
            if (!Rewinding) return;

            TimeOfDay time = TimeOfDay.Instance;
            float wholeDays = Mathf.Max(0f, Mathf.Floor(deadline / time.totalTime)) * time.totalTime;
            time.SyncTimeClientRpc(time.globalTimeAtEndOfDay, Mathf.CeilToInt(Mathf.Max(deadline, wholeDays + DeadlineMargin)));
        }

        /// <summary>Everyone is revived and the autosave is next: puts the items, credits and orders back.</summary>
        internal static void Finish(StartOfRound round)
        {
            Rewinding = false;

            round.daysPlayersSurvivedInARow = survivedInARow; // sent to everyone at the end of the next day
            round.gameStats.daysSpent = daysSpent;
            round.gameStats.deaths = deaths;
            round.gameStats.scrapValueCollected = scrapCollected;
            round.gameStats.allStepsTaken = steps;

            Terminal terminal = Object.FindObjectOfType<Terminal>();
            terminal.orderedItemsFromTerminal.Clear();
            terminal.orderedItemsFromTerminal.AddRange(orderedItems);
            if (round.attachedVehicle == null && orderedVehicle != -1)
            {
                terminal.orderedVehicleFromTerminal = orderedVehicle;
                terminal.vehicleInDropship = true;
            }
            int cost = CostOfKept(round, terminal);
            int left = Mathf.Max(0, credits - cost);
            terminal.groupCredits = left;
            terminal.SyncGroupCreditsClientRpc(left, orderedItems.Count);

            AccessTools.Method(typeof(StartOfRound), "LoadShipGrabbableItems").Invoke(round, null);
            round.StartCoroutine(SyncShip(round));
            Mod.Log.LogInfo($"Restarted the day: deadline, credits and ship items are back to the start of it. Paid for what was bought for the ship: {cost}.");
        }

        /// <summary>What was paid that day for the furniture, upgrades and cruiser that stay.</summary>
        private static int CostOfKept(StartOfRound round, Terminal terminal)
        {
            int cost = 0;
            try
            {
                TerminalNode[] nodes = Resources.FindObjectsOfTypeAll<TerminalNode>();
                foreach (int id in Unlocked(round))
                    if (!unlocked.Contains(id)) cost += Price(nodes, node => node.shipUnlockableID == id);

                // A cruiser that was attached or already ordered at the start of the day isn't new.
                if (round.attachedVehicle != null && attachedVehicle == -1 && orderedVehicle == -1 && !freeVehicle)
                {
                    int vehicle = Array.FindIndex(terminal.buyableVehicles, v =>
                        v.vehiclePrefab.GetComponent<VehicleController>()?.vehicleID == round.attachedVehicle.vehicleID);
                    int sale = terminal.buyableItemsList.Length + vehicle; // the vehicles come after the items
                    if (vehicle != -1) cost += (int)(Price(nodes, node => node.buyVehicleIndex == vehicle) * (sales[sale] / 100f));
                }
            }
            catch (Exception e) { Mod.Log.LogError($"Could not work out the price of everything bought for the ship: {e}"); }
            return cost;
        }

        // Several nodes are about the same thing (buying, confirming, information); not all of them have the price.
        private static int Price(TerminalNode[] nodes, Func<TerminalNode, bool> about) =>
            nodes.Where(about).Select(node => node.itemCost).DefaultIfEmpty(0).Max();

        private static IEnumerable<int> Unlocked(StartOfRound round)
        {
            List<UnlockableItem> all = round.unlockablesList.unlockables;
            return Enumerable.Range(0, all.Count).Where(id => all[id].hasBeenUnlockedByPlayer);
        }

        private static IEnumerator SyncShip(StartOfRound round)
        {
            // A cruiser only attaches itself to the ship once the game is back in orbit, for every player.
            yield return new WaitForSeconds(1f);
            if (attachedVehicle != -1 && round.attachedVehicle == null && round.inShipPhase)
            {
                ES3.Save("AttachedVehicleID", attachedVehicle, GameNetworkManager.Instance.currentSaveFileName);
                AccessTools.Method(typeof(StartOfRound), "LoadAttachedVehicle").Invoke(round, null);
            }

            // Spawning doesn't tell the other players what the items are worth or what state they're in. This is what the
            // game sends whenever someone joins. It matches items by position, so they get a moment to settle first.
            yield return new WaitForSeconds(1f);
            round.SyncShipUnlockablesServerRpc();
        }
    }
}
