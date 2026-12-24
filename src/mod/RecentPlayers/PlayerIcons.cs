using System;
using System.Collections.Generic;
using System.Text.RegularExpressions;
using GameNetcodeStuff;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace ServerSanity
{
    /// <summary>
    /// The pictures in the recent players: a speaker behind each player's volume slider, which lights up while you can hear
    /// that player talking, and the Steam logo on the profile buttons.
    ///
    /// The framework's menus are text, which is only read again after a click or an edit. So the text has a link where each
    /// icon goes, and this, on the framework's text object, puts an image there every frame. It also has the text read again
    /// when someone joins or leaves.
    /// </summary>
    internal class PlayerIcons : MonoBehaviour
    {
        /// <summary>What a click on a profile button is called: this and the player's Steam ID.</summary>
        public const string ProfileId = "profile:";
        private const string VoiceId = "voice:";

        private const float SecondsBetweenChecks = 0.5f;
        private const float QuietestHeard = 0.01f; // a voice fainter than this, of its full volume, is silence
        private const float HoldSeconds = 0.3f; // so the light doesn't flicker between words
        private const float SpeakerStrength = 0.6f; // fainter than the slider's handle, which can be right on it
        private const float GoneStrength = 0.25f;   // for a slider or Steam logo that can't be used, like the framework's dimmed text
        private const float GlowStrength = 0.3f;    // the light on the part of the slider past its handle
        private static readonly Color Orange = new Color32(0xFF, 0x70, 0x00, 0xFF); // the text's

        private static readonly Regex HasIcons = new Regex($"<link=\"[^\">]*{VoiceId}");

        private static bool looking; // for the text that was just read

        private readonly Dictionary<string, Image> icons = new Dictionary<string, Image>(); // by link
        private readonly Dictionary<ulong, float> lastHeard = new Dictionary<ulong, float>();
        private readonly List<Slider> sliders = new List<Slider>(); // the framework's, on the text now
        private TMP_Text body;
        private float checkAt; // when to look for players who joined or left

        // ---------- for a menu's content ----------

        /// <summary>
        /// Marks the line of this player's volume slider, for the speaker and the light behind it. The link is empty, so the mouse
        /// doesn't find it.
        /// </summary>
        public static string Voice(string steamId) => Link(VoiceId + steamId, "") + " ";

        /// <summary>
        /// A button with the Steam logo, over two characters that can't be seen (Zac: no brackets on buttons in a column, a
        /// single space around it). They keep the room for the logo, and the highlight, which only covers characters that are
        /// drawn. TextMeshPro has no </alpha>, so it's a see-through colour.
        /// A player without a Steam ID (PlayerKey) has the logo dimmed, and nothing to click.
        /// </summary>
        public static string ProfileButton(string steamId) => PlayerKey.IsSteam(steamId)
            ? Link(ProfileId + steamId, LogoRoom)
            : MenuFramework.Menus.Disabled(Link(ProfileId + steamId, LogoRoom)); // the framework takes away the link's name

        private const string LogoRoom = "<color=#00000000>##</color>";
        private const string LogoRoomText = "##"; // the characters of LogoRoom

        private static string Link(string id, string text)
        {
            if (!looking)
            {
                // The text isn't on screen yet: find it when the next frame is drawn.
                looking = true;
                Canvas.willRenderCanvases += FindText;
            }
            return $"<link=\"{id}\">{text}</link>";
        }

        private static void FindText()
        {
            Canvas.willRenderCanvases -= FindText;
            looking = false;
            try
            {
                foreach (TextMeshProUGUI text in FindObjectsOfType<TextMeshProUGUI>())
                    if (text.text != null && HasIcons.IsMatch(text.text) && text.GetComponent<PlayerIcons>() == null)
                        text.gameObject.AddComponent<PlayerIcons>();
            }
            catch (Exception e) { Mod.Log.LogError($"Could not show the icons of the recent players: {e}"); }
        }

        // ---------- on the text ----------

        private void Awake() => body = GetComponent<TMP_Text>();

        private void LateUpdate()
        {
            if (Time.unscaledTime >= checkAt)
            {
                checkAt = Time.unscaledTime + SecondsBetweenChecks;
                RecentPlayersMenu.RefreshIfChanged();
            }

            Listen();
            foreach (Image icon in icons.Values) icon.enabled = false;

            TMP_TextInfo info = body.textInfo;
            if (info == null) return;
            body.GetComponentsInChildren(false, sliders);
            string highlighted = MenuFramework.Menus.HighlightedId;
            string player = null; // of the last voice, which comes before the profile button on its line
            for (int i = 0; i < info.linkCount && i < info.linkInfo.Length; i++)
            {
                TMP_LinkInfo link = info.linkInfo[i];
                int first = link.linkTextfirstCharacterIndex, last = first + link.linkTextLength - 1;
                if (first >= info.characterCount || last >= info.characterCount) continue;

                string id = OwnId(link.GetLinkID());
                if (!id.StartsWith(VoiceId, StringComparison.Ordinal) && !id.StartsWith(ProfileId, StringComparison.Ordinal))
                {
                    // A dimmed profile button: the framework took its name away, but its characters are still the logo's room.
                    if (player != null && last > first && link.GetLinkText() == LogoRoomText)
                    {
                        Color dim = Orange;
                        dim.a = GoneStrength;
                        ShowOver("nosteam:" + player, SteamLogo, dim, info.characterInfo[first], info.characterInfo[last]);
                    }
                    continue;
                }
                string steamId = id.Substring(id.IndexOf(':') + 1);
                if (id.StartsWith(VoiceId, StringComparison.Ordinal)) player = steamId;
                // Black on the button's highlight, like the text.
                bool black = highlighted != null && highlighted == id;
                Color color = black ? Color.black : Orange;
                if (id.StartsWith(VoiceId, StringComparison.Ordinal))
                {
                    ShowVoice(steamId, SliderAt(info.characterInfo[first]), black, info.characterInfo[first]);
                }
                else if (id.StartsWith(ProfileId, StringComparison.Ordinal) && last > first)
                    ShowOver(id, SteamLogo, color, info.characterInfo[first], info.characterInfo[last]);
            }
        }

        /// <summary>
        /// A link as this mod named it, such as voice:(Steam ID). The framework puts something before the links of mods that
        /// are straight in the framework's menu.
        /// </summary>
        private static string OwnId(string id)
        {
            int player = id.LastIndexOf(':');
            return player < 1 ? id : id.Substring(id.LastIndexOf(':', player - 1) + 1);
        }

        /// <summary>Who is talking now, by the same test as the game's own icons for spectators, and can be heard.</summary>
        private void Listen()
        {
            StartOfRound round = StartOfRound.Instance;
            if (round == null || round.allPlayerScripts == null) return;
            for (int i = 0; i < round.allPlayerScripts.Length; i++)
            {
                PlayerControllerB p = round.allPlayerScripts[i];
                ulong key = p != null ? PlayerKey.Of(p, i) : 0; // a Steam ID, or in a LAN game the place
                if (key == 0 || !(p.isPlayerControlled || p.isPlayerDead) || p.voicePlayerState == null) continue;
                if (p.voicePlayerState.IsSpeaking && p.voicePlayerState.Amplitude > 0.005f && CanHear(p, round.audioListener)) lastHeard[key] = Time.unscaledTime;
            }
        }

        /// <summary>
        /// Whether this player's voice reaches you. The game (StartOfRound.UpdatePlayerVoiceEffects) has already set up the
        /// sound of each voice: without a place while you hear them over a walkie-talkie or are both dead, at no volume while
        /// they're dead and you aren't, and otherwise where they are, fading with the distance to what you listen from.
        /// </summary>
        private static bool CanHear(PlayerControllerB player, AudioListener listener)
        {
            AudioSource voice = player.currentVoiceChatAudioSource;
            if (voice == null || player.voicePlayerState.Volume <= 0f) return false;
            if (voice.spatialBlend <= 0f) return true;
            return listener != null && Loudness(voice, Vector3.Distance(voice.transform.position, listener.transform.position)) > QuietestHeard;
        }

        /// <summary>How much of a sound is left at a distance, from 0 to 1, the way Unity fades it.</summary>
        private static float Loudness(AudioSource sound, float distance)
        {
            float near = sound.minDistance, far = sound.maxDistance;
            switch (sound.rolloffMode)
            {
                case AudioRolloffMode.Custom:
                    return sound.GetCustomCurve(AudioSourceCurveType.CustomRolloff).Evaluate(Mathf.Clamp01(distance / far));
                case AudioRolloffMode.Linear:
                    return 1f - Mathf.InverseLerp(near, far, distance);
                default: // logarithmic; it stops fading at the far distance
                    return distance <= near ? 1f : near / Mathf.Min(distance, far);
            }
        }

        private bool IsTalking(string steamId) =>
            ulong.TryParse(steamId, out ulong id) && lastHeard.TryGetValue(id, out float at) && Time.unscaledTime - at <= HoldSeconds;

        /// <summary>The framework's slider on the same line as this character. Null if there is none.</summary>
        private Slider SliderAt(TMP_CharacterInfo c)
        {
            foreach (Slider slider in sliders)
            {
                Rect area = AreaOf(slider);
                if (area.yMin < Middle(c) && Middle(c) < area.yMax) return slider;
            }
            return null;
        }

        /// <summary>Where a slider is, in the text's own units.</summary>
        private Rect AreaOf(Slider slider)
        {
            Rect own = ((RectTransform)slider.transform).rect;
            return new Rect((Vector2)slider.transform.localPosition + own.position, own.size);
        }

        /// <summary>
        /// The speaker in the middle behind a player's slider, and the light between them while the player talks: full up to the
        /// slider's handle, so its volume can still be seen. The speaker turns the other colour then, or it would be lost in the light.
        /// </summary>
        private void ShowVoice(string steamId, Slider slider, bool black, TMP_CharacterInfo line)
        {
            if (slider == null) return; // the player isn't in your game, or the list is empty
            Rect area = AreaOf(slider);
            bool talking = slider.interactable && IsTalking(steamId);
            Color light = black ? Color.black : Orange, speaker = talking ? black ? Orange : Color.black : light;
            speaker.a = !slider.interactable ? GoneStrength : talking ? 1f : SpeakerStrength;

            // Each new one goes behind what is there, so the last one here is the furthest back.
            float size = Mathf.Min(LineHeight(line) * 0.9f, area.width);
            Show(VoiceId + steamId, Speaker, speaker, area.center, new Vector2(size, size), behind: true);
            if (!talking) return;
            float filled = area.width * slider.normalizedValue;
            Show("light:" + steamId, null, light, new Vector2(area.xMin + filled / 2f, area.center.y), new Vector2(filled, area.height), behind: true);
            light.a = GlowStrength;
            Show("glow:" + steamId, null, light, area.center, area.size, behind: true);
        }

        /// <summary>An icon in the space between two characters.</summary>
        private void ShowOver(string id, Func<Sprite> sprite, Color color, TMP_CharacterInfo left, TMP_CharacterInfo right) =>
            Show(id, sprite, color, new Vector2((left.origin + right.xAdvance) / 2f, Middle(left)),
                Vector2.one * Mathf.Min(LineHeight(left) * 0.85f, right.xAdvance - left.origin));

        private void ShowBetween(string id, Func<Sprite> sprite, Color color, TMP_CharacterInfo left, TMP_CharacterInfo right) =>
            Show(id, sprite, color, new Vector2((left.xAdvance + right.origin) / 2f, Middle(left)),
                Vector2.one * Mathf.Min(LineHeight(left) * 0.85f, right.origin - left.xAdvance));

        /// <param name="sprite">Null for a plain rectangle.</param>
        /// <param name="behind">Whether it goes behind the sliders, and everything else on the text.</param>
        private void Show(string id, Func<Sprite> sprite, Color color, Vector2 middle, Vector2 size, bool behind = false)
        {
            if (!icons.TryGetValue(id, out Image icon))
            {
                icons[id] = icon = Create(sprite?.Invoke());
                if (behind) icon.transform.SetAsFirstSibling();
            }
            icon.rectTransform.sizeDelta = size;
            icon.rectTransform.localPosition = middle;
            icon.color = color;
            icon.enabled = true;
        }

        /// <summary>The height halfway up a character's line.</summary>
        private float Middle(TMP_CharacterInfo c) => c.baseLine + (body.font.faceInfo.ascentLine + body.font.faceInfo.descentLine) / 2f * Scale(c);

        private float LineHeight(TMP_CharacterInfo c) => (body.font.faceInfo.ascentLine - body.font.faceInfo.descentLine) * Scale(c);

        private float Scale(TMP_CharacterInfo c) => c.pointSize / body.font.faceInfo.pointSize * body.font.faceInfo.scale;

        private Image Create(Sprite sprite)
        {
            var go = new GameObject("ServerSanity_Icon", typeof(RectTransform));
            var rt = (RectTransform)go.transform;
            rt.SetParent(body.transform, false); // scrolls with the text, and goes away with it
            rt.anchorMin = rt.anchorMax = rt.pivot = new Vector2(0.5f, 0.5f);
            Image icon = go.AddComponent<Image>();
            icon.sprite = sprite;
            icon.raycastTarget = false; // clicks go to the text
            return icon;
        }

        // ---------- the pictures ----------

        private static readonly string[] SpeakerPixels =
        {
            "................",
            ".......#.....#..",
            "......##......#.",
            ".....###...#..#.",
            "....####....#..#",
            ".#######.#..#..#",
            ".#######..#..#.#",
            ".#######..#..#.#",
            ".#######..#..#.#",
            ".#######..#..#.#",
            ".#######.#..#..#",
            "....####....#..#",
            ".....###...#..#.",
            "......##......#.",
            ".......#.....#..",
            "................",
        };

        private static Sprite speaker, steamLogo;

        private static Sprite Speaker() => speaker != null ? speaker :
            speaker = Draw(SpeakerPixels.Length, false, (x, y) => SpeakerPixels[SpeakerPixels.Length - 1 - y][x] == '#' ? 1f : 0f);

        private static Sprite SteamLogo() => steamLogo != null ? steamLogo : steamLogo = Draw(64, true, (x, y) =>
        {
            // Smooth edges: how many of 4 x 4 points in the pixel are in the logo.
            int inside = 0;
            for (int i = 0; i < 16; i++)
                if (InSteamLogo(new Vector2(x + (i % 4 + 0.5f) / 4f, y + (i / 4 + 0.5f) / 4f) / 64f)) inside++;
            return inside / 16f;
        });

        /// <summary>The Steam logo, in a square from 0 to 1: a disc with a crank cut out of it.</summary>
        private static bool InSteamLogo(Vector2 p)
        {
            Vector2 edge = new Vector2(0f, 0.43f), small = new Vector2(0.35f, 0.29f), big = new Vector2(0.65f, 0.62f);
            if (Vector2.Distance(p, new Vector2(0.5f, 0.5f)) > 0.49f) return false;
            float fromBig = Vector2.Distance(p, big), fromSmall = Vector2.Distance(p, small);
            if (fromBig < 0.20f) return fromBig > 0.10f && fromBig < 0.145f;
            if (fromSmall < 0.135f) return fromSmall < 0.075f;
            return !InBar(p, edge, 0.10f, small, 0.10f) && !InBar(p, small, 0.11f, new Vector2(0.62f, 0.55f), 0.13f);
        }

        /// <summary>Whether it's in a bar between two points, with that half width at each end.</summary>
        private static bool InBar(Vector2 p, Vector2 a, float aWidth, Vector2 b, float bWidth)
        {
            float t = Mathf.Clamp01(Vector2.Dot(p - a, b - a) / (b - a).sqrMagnitude);
            return Vector2.Distance(p, Vector2.Lerp(a, b, t)) < Mathf.Lerp(aWidth, bWidth, t);
        }

        /// <summary>A white picture, from how solid each pixel is; y counts from the bottom.</summary>
        private static Sprite Draw(int size, bool smooth, Func<int, int, float> alpha)
        {
            var texture = new Texture2D(size, size, TextureFormat.RGBA32, smooth)
            {
                filterMode = smooth ? FilterMode.Trilinear : FilterMode.Point,
                wrapMode = TextureWrapMode.Clamp,
                hideFlags = HideFlags.HideAndDontSave,
            };
            for (int y = 0; y < size; y++)
                for (int x = 0; x < size; x++)
                    texture.SetPixel(x, y, new Color(1f, 1f, 1f, alpha(x, y)));
            texture.Apply(smooth);
            Sprite sprite = Sprite.Create(texture, new Rect(0f, 0f, size, size), new Vector2(0.5f, 0.5f));
            sprite.hideFlags = HideFlags.HideAndDontSave;
            return sprite;
        }
    }
}
