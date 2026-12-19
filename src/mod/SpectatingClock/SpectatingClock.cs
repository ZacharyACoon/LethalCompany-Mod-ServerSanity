using GameNetcodeStuff;
using HarmonyLib;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace ServerSanity
{
    /// <summary>
    /// While you are dead and spectating, the clock stays at the top of the screen, as when you are outside, with
    /// "(Spectating: name)" right below it. Only for your own game, hosting or not. Always on.
    ///
    /// Game code (the installed game, checked):
    /// - PlayerControllerB.KillPlayer calls HUDManager.HideHUD(true), which plays the HUD animator's "hideHud": the clock is
    ///   hidden with the rest of the HUD until the revive. "(Spectating: name)" (HUDManager.spectatingPlayerText) is not.
    /// - TimeOfDay keeps calling HUDManager.SetClock and SetClockIcon for a dead player, but also hides the clock
    ///   (SetClockVisible) while the inside lighting is on, which follows the spectated player.
    /// - TimeOfDay.currentDayTimeStarted turns false once the ship has left, before the end of day stats.
    /// So this shows a copy of the clock, next to the spectating text where the animator doesn't fade it, and keeps the
    /// copy's time and pictures the same as the game's clock. The copy is made when the HUD starts, before the animator
    /// has moved or faded anything, and only the time, the sprites and the ship leaving early icon are copied after that,
    /// since the animator may hide the clock's parts by their color, scale or active state.
    /// </summary>
    internal class SpectatingClock : MonoBehaviour
    {
        [HarmonyPatch(typeof(HUDManager), "Start")]
        private static class Attach
        {
            private static void Postfix(HUDManager __instance)
            {
                if (__instance.GetComponent<SpectatingClock>() == null) __instance.gameObject.AddComponent<SpectatingClock>();
            }
        }

        private HUDManager hud;
        private CanvasGroup copy;
        private Graphic[] originals; // the game clock's pictures and text
        private Graphic[] copies; // the same, in the copy, in the same order
        private TextMeshProUGUI spectating;
        private Vector3 spectatingPosition; // where the game has it
        private TextAlignmentOptions spectatingAlignment;
        private bool moved;
        private int shipLeavingIcon = -1; // its place among the graphics, if it's part of the clock
        private const float Opacity = 0.5f; // Zac's choice: half see-through on the death screen
        private float lookedAt; // when the game's clock was last looked at
        private readonly Vector3[] corners = new Vector3[4];

        private void Awake() => hud = GetComponent<HUDManager>();

        private void Start()
        {
            if (hud == null || hud.Clock == null || hud.Clock.canvasGroup == null || hud.spectatingPlayerText == null)
            {
                Mod.Log.LogWarning("Clock while spectating: the game's clock or spectating text wasn't found.");
                return;
            }
            Make();
        }

        // After the HUD's animators, so the spectating text stays where it's put.
        private void LateUpdate()
        {
            if (hud == null || hud.Clock == null || hud.Clock.canvasGroup == null || hud.spectatingPlayerText == null) return;
            if (copy == null) return;
            bool show = Spectating();
            if (!show && Time.time - lookedAt > 1f) LookAtClock();
            copy.alpha = Mathf.Lerp(copy.alpha, show ? Opacity : 0f, 10f * Time.deltaTime); // like the game's own HUD fade
            if (show)
            {
                Sync();
                MoveSpectatingText();
            }
            else Restore();
        }

        /// <summary>Dead, and the day is running on a moon that has time.</summary>
        private static bool Spectating()
        {
            PlayerControllerB you = GameNetworkManager.Instance != null ? GameNetworkManager.Instance.localPlayerController : null;
            StartOfRound round = StartOfRound.Instance;
            TimeOfDay time = TimeOfDay.Instance;
            return you != null && you.isPlayerDead && time != null && time.currentDayTimeStarted &&
                round != null && round.currentLevel != null && round.currentLevel.planetHasTime;
        }

        private void Make()
        {
            spectating = hud.spectatingPlayerText;
            GameObject original = hud.Clock.canvasGroup.gameObject;
            // The clock's object also holds the quota display, with its own animator (HUDManager.quotaAnimator). A copied
            // animator would play its first state on the copy, which can shrink or hide it. So the copy is made under an
            // inactive object, where nothing on it runs yet, and its animators are removed before it's moved.
            var holder = new GameObject("ServerSanity_SpectatingClockHolder");
            holder.SetActive(false);
            holder.transform.SetParent(original.transform.parent, false);
            GameObject made = Instantiate(original, holder.transform, false);
            made.transform.localPosition = original.transform.localPosition;
            made.transform.localRotation = original.transform.localRotation;
            made.transform.localScale = original.transform.localScale;
            made.name = "ServerSanity_SpectatingClock";
            Animator[] animators = made.GetComponentsInChildren<Animator>(true);
            foreach (Animator animator in animators) DestroyImmediate(animator);
            made.transform.SetParent(spectating.transform.parent, true); // stays where the clock is
            Destroy(holder);
            made.SetActive(true);
            copy = made.GetComponent<CanvasGroup>();
            copy.alpha = 0f;
            copy.interactable = false;
            copy.blocksRaycasts = false;
            originals = original.GetComponentsInChildren<Graphic>(true);
            copies = made.GetComponentsInChildren<Graphic>(true);
            shipLeavingIcon = System.Array.IndexOf(originals, hud.shipLeavingEarlyIcon);
            Mod.Log.LogInfo($"Clock while spectating: copied {Path(original.transform)} ({copies.Length} graphics, {animators.Length} animators removed) to {Path(made.transform.parent)}.");
        }

        private static string Path(Transform t) => t == null ? "" : t.parent == null ? t.name : Path(t.parent) + "/" + t.name;

        /// <summary>
        /// While alive with the clock showing, the colors of its parts, which the quota animator may set. Not while the
        /// HUD around it is hidden, as in the terminal.
        /// </summary>
        private void LookAtClock()
        {
            lookedAt = Time.time;
            PlayerControllerB you = GameNetworkManager.Instance != null ? GameNetworkManager.Instance.localPlayerController : null;
            CanvasGroup own = hud.Clock.canvasGroup;
            if (you == null || you.isPlayerDead || own.alpha < 0.9f) return;
            float around = 1f;
            foreach (CanvasGroup group in own.GetComponentsInParent<CanvasGroup>())
            {
                if (group == own) continue;
                around *= group.alpha;
                if (group.ignoreParentGroups) break;
            }
            if (around < 0.2f) return; // hidden
            for (int i = 0; i < originals.Length && i < copies.Length; i++)
                if (originals[i] != null && copies[i] != null) copies[i].color = originals[i].color;
        }

        /// <summary>The time, the sun or moon, and the ship leaving early icon.</summary>
        private void Sync()
        {
            for (int i = 0; i < originals.Length && i < copies.Length; i++)
            {
                Graphic from = originals[i], to = copies[i];
                if (from == null || to == null) continue;
                if (i == shipLeavingIcon) to.enabled = from.enabled;
                if (from is Image fromImage && to is Image toImage && toImage.sprite != fromImage.sprite) toImage.sprite = fromImage.sprite;
                if (from is TMP_Text fromText && to is TMP_Text toText && toText.text != fromText.text) toText.text = fromText.text;
            }
        }

        /// <summary>Centered right below the clock. Worked out in the parent's space, which the clock copy shares.</summary>
        private void MoveSpectatingText()
        {
            RectTransform rect = spectating.rectTransform;
            Transform parent = rect.parent;
            if (!moved)
            {
                spectatingPosition = rect.localPosition;
                spectatingAlignment = spectating.alignment;
                moved = true;
            }
            spectating.alignment = TextAlignmentOptions.Top;
            rect.localPosition = spectatingPosition;
            if (!ClockBounds(parent, out float left, out float right, out float bottom)) return;
            rect.GetWorldCorners(corners);
            Vector3 textBottomLeft = parent.InverseTransformPoint(corners[0]);
            Vector3 textTopRight = parent.InverseTransformPoint(corners[2]);
            float x = (left + right) / 2f - (textBottomLeft.x + textTopRight.x) / 2f;
            float y = bottom - textTopRight.y;
            rect.localPosition = spectatingPosition + new Vector3(x, y, 0f);
        }

        /// <summary>The left, right and bottom of what the clock copy shows, in the parent's space.</summary>
        private bool ClockBounds(Transform parent, out float left, out float right, out float bottom)
        {
            left = float.MaxValue;
            right = float.MinValue;
            bottom = float.MaxValue;
            foreach (Graphic graphic in copies)
            {
                if (graphic == null || !graphic.enabled || !graphic.gameObject.activeInHierarchy) continue;
                if (graphic is TMP_Text text)
                {
                    if (string.IsNullOrEmpty(text.text)) continue;
                    Bounds b = text.textBounds; // the letters, not the whole box
                    Add(parent, graphic.transform.TransformPoint(b.min), ref left, ref right, ref bottom);
                    Add(parent, graphic.transform.TransformPoint(b.max), ref left, ref right, ref bottom);
                }
                else
                {
                    graphic.rectTransform.GetWorldCorners(corners);
                    foreach (Vector3 corner in corners) Add(parent, corner, ref left, ref right, ref bottom);
                }
            }
            return bottom != float.MaxValue;
        }

        private static void Add(Transform parent, Vector3 world, ref float left, ref float right, ref float bottom)
        {
            Vector3 p = parent.InverseTransformPoint(world);
            left = Mathf.Min(left, p.x);
            right = Mathf.Max(right, p.x);
            bottom = Mathf.Min(bottom, p.y);
        }

        /// <summary>The spectating text back where the game had it.</summary>
        private void Restore()
        {
            if (!moved || spectating == null) return;
            spectating.rectTransform.localPosition = spectatingPosition;
            spectating.alignment = spectatingAlignment;
            moved = false;
        }
    }
}
