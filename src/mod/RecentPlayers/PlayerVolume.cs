using UnityEngine;

namespace ServerSanity
{
    /// <summary>
    /// How loud you hear a player. The game keeps the volume of each slot's voice in SoundManager.playerVoiceVolumes, but sets it
    /// every frame from the slot's slider in the Esc menu, which the framework's menu covers. So both are set here, by slot.
    /// The name and Steam ID next to the game's slider aren't used: they can be someone else's (see Presence).
    /// </summary>
    internal static class PlayerVolume
    {
        // The game's sliders, as set in its scene: a player starts at 5, a little louder than 0, which is the voice as it is.
        private const float GameMin = -20f, GameMax = 20f, GameStart = 5f;
        private const float Silent = -70f; // what the game uses for a slider that's all the way down

        /// <summary>The game's slider for this slot.</summary>
        private static UnityEngine.UI.Slider GameSlider(int slot)
        {
            PlayerListSlot[] sliders = StartOfRound.Instance?.localPlayerController?.quickMenuManager?.playerListSlots;
            return sliders != null && slot >= 0 && slot < sliders.Length ? sliders[slot]?.volumeSlider : null;
        }

        /// <summary>A slider for a menu's content, for the player with this key who is in this slot.</summary>
        public static string Slider(int slot, ulong key)
        {
            UnityEngine.UI.Slider now = GameSlider(slot);
            if (now == null) return MenuFramework.Menus.Disabled(MenuFramework.Menus.Slider(GameStart, _ => { }, GameMin, GameMax));
            return MenuFramework.Menus.Slider(now.value, volume =>
            {
                // They may have left while it was dragged, and someone else may have their slot.
                if (Presence.KeyIn(slot) == key) Set(slot, volume);
            }, now.minValue, now.maxValue);
        }

        /// <summary>
        /// For a player who isn't in your game: no slider, but the space that marks a slider's place in the framework's text, so
        /// the rest of the line stays where it is (Zac). Without a slider there is no speaker either (PlayerIcons).
        /// </summary>
        public static string None() => " ";

        private static void Set(int slot, float volume)
        {
            UnityEngine.UI.Slider slider = GameSlider(slot);
            if (slider == null) return;
            slider.value = volume;
            float[] volumes = SoundManager.Instance != null ? SoundManager.Instance.playerVoiceVolumes : null;
            if (volumes == null || slot >= volumes.Length) return;
            float part = slider.value / slider.maxValue;
            volumes[slot] = Mathf.Approximately(part, -1f) ? Silent : part; // as QuickMenuManager.Update does
        }
    }
}
