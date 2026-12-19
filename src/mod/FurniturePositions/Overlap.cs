using HarmonyLib;
using UnityEngine;

namespace ServerSanity
{
    /// <summary>
    /// "Temporarily allow overlapping furniture.": until the ship's lever is pulled again, you can place furniture in build
    /// mode, in your own or someone else's game, where the game shows it in red, inside walls or other furniture. Never saved.
    /// </summary>
    // Game code (ShipBuildModeManager of the installed game, checked):
    // - Update decides every frame, only in the game of who is building: the preview is red if it touches something, and
    //   it can be placed (CanConfirmPosition) if it isn't red and is inside the ship's room.
    // - Neither the host's side of the placing message, nor the other players' games, nor loading a save check it again.
    internal static class FurnitureOverlap
    {
        private static bool on;

        public static bool InGame => StartOfRound.Instance != null;

        public static bool On => on && InGame;

        public static void Toggle() => on = !On;

        public static void Clear()
        {
            if (!on) return;
            on = false;
            MenuFramework.Menus.Refresh(); // someone else can pull the lever while the menu is open
        }
    }

    [HarmonyPatch(typeof(ShipBuildModeManager), "Update")]
    internal static class FurnitureOverlapPatch
    {
        private static void Postfix(ShipBuildModeManager __instance, ref bool ___CanConfirmPosition)
        {
            if (!FurnitureOverlap.On || !__instance.InBuildMode || ___CanConfirmPosition) return;
            // Still only inside the ship: furniture outside it would be hard to get back.
            ___CanConfirmPosition = StartOfRound.Instance.shipInnerRoomBounds.bounds.Contains(__instance.ghostObject.position);
            __instance.ghostObjectRenderer.sharedMaterial = ___CanConfirmPosition ? __instance.ghostObjectGreen : __instance.ghostObjectRed;
        }
    }

    /// <summary>The lever is pulled to land, by anyone. The game's StartGame sends this to every player, only when the ship does land.</summary>
    [HarmonyPatch(typeof(StartOfRound), nameof(StartOfRound.ResetPlayersLoadedValueClientRpc))]
    internal static class FurnitureOverlapLandPatch
    {
        private static void Prefix() => FurnitureOverlap.Clear();
    }

    /// <summary>The lever is pulled to leave, by anyone. The host sends this to every player, only when the ship does leave.</summary>
    [HarmonyPatch(typeof(StartOfRound), nameof(StartOfRound.EndGameClientRpc))]
    internal static class FurnitureOverlapLeavePatch
    {
        private static void Prefix() => FurnitureOverlap.Clear();
    }

    /// <summary>A new game is hosted or joined.</summary>
    [HarmonyPatch(typeof(StartOfRound), "Start")]
    internal static class FurnitureOverlapNewGamePatch
    {
        private static void Prefix() => FurnitureOverlap.Clear();
    }
}
