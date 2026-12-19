using System;
using UnityEngine;
using UnityEngine.InputSystem;

namespace ServerSanity
{
    /// <summary>
    /// Dragging a suit up or down the Auto-Suit menu. The framework only reports clicks, so this watches the mouse button
    /// and the line under the mouse (Menus.HighlightedId): while the button is held on a suit, the suit moves to each
    /// other suit's line the mouse comes onto, and the menu is read again. A drag doesn't end in a click.
    /// </summary>
    internal class AutoSuitDrag : MonoBehaviour
    {
        private static AutoSuitDrag instance;
        private string held; // the suit being dragged

        /// <summary>Once, when the menu is first opened.</summary>
        public static void Ensure()
        {
            if (instance != null) return;
            var go = new GameObject("ServerSanity_AutoSuitDrag") { hideFlags = HideFlags.HideAndDontSave };
            DontDestroyOnLoad(go);
            instance = go.AddComponent<AutoSuitDrag>();
        }

        private static string SuitAt(string id) =>
            id != null && id.StartsWith(ServerSanityMenu.SuitRowPrefix, StringComparison.Ordinal) ? id.Substring(ServerSanityMenu.SuitRowPrefix.Length) : null;

        private void Update()
        {
            Mouse mouse = Mouse.current;
            if (mouse == null || !mouse.leftButton.isPressed)
            {
                held = null;
                return;
            }
            string under = SuitAt(MenuFramework.Menus.HighlightedId);
            if (mouse.leftButton.wasPressedThisFrame) held = under;
            if (held == null || under == null || under.Equals(held, StringComparison.OrdinalIgnoreCase)) return;
            try
            {
                AutoSuit.MoveTo(held, under);
                MenuFramework.Menus.Refresh();
            }
            catch (Exception e)
            {
                Mod.Log.LogError($"Auto-Suit could not move {held}: {e}");
                held = null;
            }
        }
    }
}
