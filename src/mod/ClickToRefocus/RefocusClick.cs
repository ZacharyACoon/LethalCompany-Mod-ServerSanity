using System;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.InputSystem.Controls;
using UnityEngine.InputSystem.LowLevel;

namespace ServerSanity
{
    /// <summary>
    /// The click that goes back into the game's window from another one does nothing in the game: no item used, no button
    /// or dialog clicked. Only in this player's own game, hosting or not.
    ///
    /// The press is taken out of the mouse's input before anything reads it, so it covers the game, its menus, this mod's
    /// dialogs and other mods alike. That click comes right after the window gets the focus. A press later than that is a
    /// click of its own, such as after going back with only Alt+Tab, and is left alone.
    /// </summary>
    internal static class RefocusClick
    {
        // Both have to pass: going back can hold up the game for longer than the time, with the click still to be read.
        private const float Seconds = 0.1f;
        private const int Frames = 3;

        private static float focusedAt = float.NegativeInfinity;
        private static int focusedFrame = int.MinValue / 2;
        private static int ignored; // a bit for each button whose press is ignored until it's let go

        public static void Init()
        {
            Application.focusChanged += FocusChanged;
            InputSystem.onEvent += new Action<InputEventPtr, InputDevice>(OnEvent);
        }

        private static void FocusChanged(bool focused)
        {
            ignored = 0;
            if (!focused) return;
            focusedAt = Time.realtimeSinceStartup;
            focusedFrame = Time.frameCount;
        }

        private static void OnEvent(InputEventPtr input, InputDevice device)
        {
            bool justFocused = Time.realtimeSinceStartup - focusedAt < Seconds || Time.frameCount - focusedFrame < Frames;
            if (!justFocused && ignored == 0) return;
            if (!(device is Mouse mouse) || !(input.IsA<StateEvent>() || input.IsA<DeltaStateEvent>())) return;
            Filter(mouse.leftButton, 1, input, justFocused);
            Filter(mouse.rightButton, 2, input, justFocused);
            Filter(mouse.middleButton, 4, input, justFocused);
            Filter(mouse.backButton, 8, input, justFocused);
            Filter(mouse.forwardButton, 16, input, justFocused);
        }

        private static void Filter(ButtonControl button, int bit, InputEventPtr input, bool justFocused)
        {
            if (!button.ReadValueFromEvent(input, out float value)) return; // not in this event
            if (value < 0.5f) ignored &= ~bit; // let go: the next press counts
            else if (justFocused || (ignored & bit) != 0)
            {
                ignored |= bit;
                button.WriteValueIntoEvent(0f, input);
            }
        }
    }
}
