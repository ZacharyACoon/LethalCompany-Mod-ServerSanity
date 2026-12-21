using System.Linq;

namespace ServerSanity
{
    /// <summary>
    /// How loud you hear a player. This is the game's own volume slider for that player, in its list of players in the Esc
    /// menu, which the framework's menu covers. The game sets the voice by that slider every frame.
    /// </summary>
    internal static class PlayerVolume
    {
        /// <summary>The game's slider for this player. Null if they aren't in your game.</summary>
        private static UnityEngine.UI.Slider GameSlider(string steamId)
        {
            if (StartOfRound.Instance == null || StartOfRound.Instance.localPlayerController == null) return null;
            QuickMenuManager menu = StartOfRound.Instance.localPlayerController.quickMenuManager;
            if (menu == null || menu.playerListSlots == null || !ulong.TryParse(steamId, out ulong id)) return null;
            // A player without a Steam ID (PlayerKey) has the slot of their place in the game.
            int place = PlayerKey.PlaceOf(id);
            PlayerListSlot slot = place < 0
                ? menu.playerListSlots.FirstOrDefault(s => s != null && s.isConnected && s.playerSteamId == id)
                : PlayerKey.Lan && place < menu.playerListSlots.Length && menu.playerListSlots[place] != null && menu.playerListSlots[place].isConnected
                    ? menu.playerListSlots[place] : null;
            return slot?.volumeSlider;
        }

        /// <summary>Whether this player's volume can be changed now.</summary>
        public static bool CanChange(string steamId) => GameSlider(steamId) != null;

        // The game's sliders, as set in its scene: a player starts at 5, a little louder than 0, which is the voice as it is.
        private const float GameMin = -20f, GameMax = 20f, GameStart = 5f;

        /// <summary>
        /// A slider for a menu's content. For a player who isn't in your game it's greyed out, where the game's slider starts,
        /// so it doesn't look moved next to the sliders of the players who are.
        /// </summary>
        public static string Slider(string steamId)
        {
            UnityEngine.UI.Slider now = GameSlider(steamId);
            if (now == null) return MenuFramework.Menus.Disabled(MenuFramework.Menus.Slider(GameStart, _ => { }, GameMin, GameMax));
            return MenuFramework.Menus.Slider(now.value, volume =>
            {
                // Looked up again: they may have left while it was dragged.
                UnityEngine.UI.Slider slider = GameSlider(steamId);
                if (slider != null) slider.value = volume;
            }, now.minValue, now.maxValue);
        }
    }
}
