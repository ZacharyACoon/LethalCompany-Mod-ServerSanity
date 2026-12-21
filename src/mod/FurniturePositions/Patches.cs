using System;
using System.Collections;
using HarmonyLib;
using UnityEngine;

namespace ServerSanity
{
    /// <summary>Auto Load when a game is hosted: the save file's own furniture has just been placed.</summary>
    [HarmonyPatch(typeof(StartOfRound), "Start")]
    internal static class FurnitureAutoLoadPatch
    {
        private static void Postfix(StartOfRound __instance)
        {
            Load();
            __instance.StartCoroutine(ShipPapers.LoadWhenReady());
        }

        internal static void Load(int? only = null)
        {
            if (!Mod.Settings.AutoLoadFurniturePositions) return;
            try { FurniturePositions.Load(only); }
            catch (Exception e) { Mod.Log.LogError($"Could not load the furniture positions: {e}"); }
        }
    }

    /// <summary>Auto Load after being fired, which resets the furniture. By now every player's game has done that.</summary>
    [HarmonyPatch(typeof(StartOfRound), nameof(StartOfRound.EndPlayersFiredSequenceClientRpc))]
    internal static class FurnitureAutoLoadAfterFiredPatch
    {
        private static void Postfix() => FurnitureAutoLoadPatch.Load();
    }

    /// <summary>Auto Load when furniture is bought, for that piece only. Runs on the host.</summary>
    [HarmonyPatch(typeof(StartOfRound), "UnlockShipObject")]
    internal static class FurnitureAutoLoadBoughtPatch
    {
        private static void Postfix(StartOfRound __instance, int unlockableID) => __instance.StartCoroutine(Load(unlockableID));

        // It can be bought while the ship is landing or leaving, when furniture can't be placed yet.
        private static IEnumerator Load(int unlockableID)
        {
            yield return new WaitUntil(() => FurniturePositions.CanSave);
            FurnitureAutoLoadPatch.Load(unlockableID);
        }
    }

    /// <summary>Save and Load in the menu are dimmed or not by where the furniture is, and others can move it while the menu is open.</summary>
    [HarmonyPatch(typeof(ShipBuildModeManager))]
    internal static class FurnitureMovedPatch
    {
        [HarmonyPatch(nameof(ShipBuildModeManager.PlaceShipObject)), HarmonyPostfix]
        private static void Placed(ShipBuildModeManager __instance) => __instance.StartCoroutine(RefreshMenu());

        [HarmonyPatch(nameof(ShipBuildModeManager.StoreObjectServerRpc)), HarmonyPostfix]
        private static void Stored(ShipBuildModeManager __instance) => __instance.StartCoroutine(RefreshMenu());

        // The game moves it at the end of the frame.
        private static IEnumerator RefreshMenu()
        {
            yield return null;
            MenuFramework.Menus.Refresh();
        }
    }
}
