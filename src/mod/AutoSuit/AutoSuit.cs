using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using GameNetcodeStuff;
using HarmonyLib;
using Object = UnityEngine.Object;

namespace ServerSanity
{
    /// <summary>
    /// Puts the first suit on the priority list that the ship has on you, hosting or not: when you join, when a better one
    /// becomes available and when you come back after dying. In between, you can change suits as usual.
    ///
    /// Game code (of the installed game, checked):
    /// - UnlockableSuit.SwitchSuitToThis is what using a suit on the rack does: it changes your suit in your own game and
    ///   tells the others through the host. It does nothing when you already wear that one.
    /// - After you join, the host sends what everyone wears (SyncShipUnlockablesClientRpc), with you in the orange suit. A
    ///   suit put on before that arrives would be undone, but only in your own game.
    /// - A suit only knows which one it is from its first Update on (suitID, from syncedSuitID).
    /// </summary>
    internal static class AutoSuit
    {
        // These are about one game: the ship is new in each.
        private static StartOfRound synced; // the host has sent what everyone wears
        private static StartOfRound joined; // had its turn at joining
        private static StartOfRound waiting; // a better suit is about to be put on

        // All of the unmodded game's, for in the start menu: the game only has its list in a ship.
        private static readonly string[] vanilla = { "Bee", "Bunny", "Green", "Hazmat", "Orange", "Pajama", "Purple" };

        private static PlayerControllerB You => GameNetworkManager.Instance != null ? GameNetworkManager.Instance.localPlayerController : null;

        private static List<string> InGame()
        {
            StartOfRound round = StartOfRound.Instance;
            return (round != null ? round.unlockablesList.unlockables.Where(IsSuit).Select(Name) : vanilla).ToList();
        }

        /// <summary>The saved order, also of suits the game doesn't have now, and then the other suits alphabetically.</summary>
        private static List<string> Order(IEnumerable<string> inGame) =>
            Mod.Settings.AutoSuitPriority.Concat(inGame.OrderBy(n => n, StringComparer.OrdinalIgnoreCase))
                .Where(n => !string.IsNullOrEmpty(n)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();

        /// <summary>The suits for the menu, the first choice first. In the start menu that's also what is saved from other mods.</summary>
        internal static List<string> Names()
        {
            List<string> inGame = InGame();
            List<string> order = Order(inGame);
            return StartOfRound.Instance == null ? order : order.Where(n => inGame.Contains(n, StringComparer.OrdinalIgnoreCase)).ToList();
        }

        /// <summary>Moves it to where the other one is in the menu, shifting the ones between: for dragging it there.</summary>
        internal static void MoveTo(string name, string to)
        {
            List<string> shown = Names();
            int from = shown.FindIndex(n => n.Equals(name, StringComparison.OrdinalIgnoreCase));
            int at = shown.FindIndex(n => n.Equals(to, StringComparison.OrdinalIgnoreCase));
            if (from < 0 || at < 0 || from == at) return;
            // The shown suits keep the places they have in the saved order, among those of suits not in this game.
            List<string> order = Order(InGame());
            List<int> places = shown.Select(n => order.IndexOf(n)).ToList();
            string moved = shown[from];
            shown.RemoveAt(from);
            shown.Insert(at, moved);
            for (int i = 0; i < shown.Count; i++) order[places[i]] = shown[i];
            Mod.Settings.AutoSuitPriority = order;
            Mod.Settings.Save();
            Wear();
        }

        private static bool IsSuit(UnlockableItem item) => item.unlockableType == 0 && item.suitMaterial != null;

        /// <summary>"Green suit" is Green and "Hazard suit" is Hazmat. Without what would break the menu's links.</summary>
        private static string Name(UnlockableItem suit)
        {
            string name = Regex.Replace(suit.unlockableName ?? "", "[<>\"]", "").Trim();
            name = Regex.Replace(name, " suit$", "", RegexOptions.IgnoreCase);
            return name.Equals("Hazard", StringComparison.OrdinalIgnoreCase) ? "Hazmat" : name;
        }

        /// <summary>The first suit on the list that is on the ship's rack, or null.</summary>
        private static UnlockableSuit Best(StartOfRound round)
        {
            List<UnlockableItem> all = round.unlockablesList.unlockables;
            List<string> order = Order(all.Where(IsSuit).Select(Name));
            return Object.FindObjectsByType<UnlockableSuit>(UnityEngine.FindObjectsSortMode.None)
                .Where(s => s.IsSpawned && s.suitID == s.syncedSuitID.Value && s.suitID >= 0 && s.suitID < all.Count && IsSuit(all[s.suitID]))
                .OrderBy(s => order.FindIndex(n => n.Equals(Name(all[s.suitID]), StringComparison.OrdinalIgnoreCase))).ThenBy(s => s.suitID)
                .FirstOrDefault();
        }

        /// <summary>Puts on the best suit. Nothing when off, not in a game yet, or dead: then it's done on coming back.</summary>
        internal static void Wear()
        {
            StartOfRound round = StartOfRound.Instance;
            PlayerControllerB you = You;
            if (!Mod.Settings.AutoSuitEnabled || round == null || joined != round || you == null || you.isPlayerDead) return;
            try
            {
                UnlockableSuit best = Best(round);
                if (best == null || best.suitID == you.currentSuitID) return;
                best.SwitchSuitToThis(you);
                Mod.Log.LogInfo($"Auto-Suit: put on {round.unlockablesList.unlockables[best.suitID].unlockableName}.");
            }
            catch (Exception e) { Mod.Log.LogError($"Auto-Suit failed: {e}"); }
        }

        /// <summary>Once in each game, when both your own player and what the host sends about the suits are there.</summary>
        private static void Join()
        {
            StartOfRound round = StartOfRound.Instance;
            if (round == null || joined == round || You == null || !round.IsServer && synced != round) return;
            joined = round;
            Wear();
        }

        /// <summary>A suit was added to the rack. Only matters when it's now the best one.</summary>
        private static void Added(UnlockableSuit suit)
        {
            StartOfRound round = StartOfRound.Instance;
            if (!Mod.Settings.AutoSuitEnabled || round == null || joined != round || waiting == round || Best(round) != suit) return;
            waiting = round;
            round.StartCoroutine(WearSoon());
        }

        // When a game is hosted, all suits are new at the same time.
        private static IEnumerator WearSoon()
        {
            yield return null;
            waiting = null;
            Wear();
        }

        [HarmonyPatch(typeof(PlayerControllerB), "ConnectClientToPlayerObject")]
        private static class PlayerReady
        {
            private static void Postfix() => Join();
        }

        [HarmonyPatch(typeof(StartOfRound), nameof(StartOfRound.SyncShipUnlockablesClientRpc))]
        private static class SuitsSynced
        {
            private static void Postfix(StartOfRound __instance)
            {
                synced = __instance;
                Join();
            }
        }

        /// <summary>In every player's game, a suit finds out here which one it is: bought, or there from the start.</summary>
        [HarmonyPatch(typeof(UnlockableSuit), "Update")]
        private static class SuitReady
        {
            private static void Prefix(UnlockableSuit __instance, out int __state) => __state = __instance.suitID;

            private static void Postfix(UnlockableSuit __instance, int __state)
            {
                if (__instance.suitID == __state) return;
                try { Added(__instance); }
                catch (Exception e) { Mod.Log.LogError($"Auto-Suit could not check a new suit: {e}"); }
            }
        }

        /// <summary>The dead come back at the end of the day. Every player's game does this by itself.</summary>
        [HarmonyPatch(typeof(StartOfRound), nameof(StartOfRound.ReviveDeadPlayers))]
        private static class Revived
        {
            private static void Prefix(out bool __state) => __state = You != null && You.isPlayerDead;

            private static void Postfix(bool __state)
            {
                if (__state) Wear();
            }
        }

        /// <summary>After being fired, the game has put everyone in the orange suit, and bought suits are gone.</summary>
        [HarmonyPatch(typeof(StartOfRound), nameof(StartOfRound.EndPlayersFiredSequenceClientRpc))]
        private static class Fired
        {
            private static void Postfix() => Wear();
        }
    }
}
