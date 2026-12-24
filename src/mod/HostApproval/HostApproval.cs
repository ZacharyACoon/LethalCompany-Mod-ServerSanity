using System;
using System.Collections.Generic;
using System.Linq;
using GameNetcodeStuff;
using TMPro;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.UI;
using Object = UnityEngine.Object;

namespace ServerSanity
{
    /// <summary>
    /// Host only: the "Require host approval to:" settings. An action by a player who isn't on the Trust List waits for
    /// the host, who gets the same dialog for each kind, in the middle of the screen, in the clock's color, font and size:
    ///
    ///   {user}
    ///   REQUESTS TO FLIP THE LEVER     (and TO LAND ON {MOON} or TO TAKE OFF; or BUY, with a table of what and the total; CHANGE MOONS; DETACH CRUISER; MOVE {furniture})
    ///
    ///   [Trust {user} this Session]
    ///   [Yes] [No]
    ///
    /// with the mouse free to click it. The option under the mouse has the Esc menu's highlight: an orange bar behind it,
    /// with its text black. Trust adds the player to the Trust List until the host leaves the game, and says yes to this
    /// and to their other waiting requests. No, Esc or a click anywhere else says no.
    ///
    /// Requests wait in turn, one dialog at a time. A request goes away once it can't be done any more, e.g. the ship
    /// has left. What waiting means is up to each kind: the lever, the store, moons and the magnet are refused at once and done by
    /// the host on Yes (see ApprovalPatches and MagnetApprovalPatches); furniture moves at once and is put back on No (see HostOnlyFurniture).
    ///
    /// The dialog uses the game's own "special menu" state (PlayerControllerB.inSpecialMenu, as the belt bag's), which
    /// stops looking around, using items and interacting, and which the game's Esc key ends without opening the Esc
    /// menu. The game's SetInSpecialMenu(true) can't be used, as it also opens one of the game's own menus. The dialog
    /// waits while the host is typing, at the terminal, in the Esc menu or in another such menu.
    /// </summary>
    internal static class HostApproval
    {
        private static readonly List<Request> waiting = new List<Request>();

        // What a trusted player just did (Zac): shown to the host like a request, for a few seconds, without asking anything
        // and without taking the mouse. A waiting request always goes first.
        private const float NoticeSeconds = 5;
        private static Request notice;
        private static float noticeUntil;
        private static bool noticeTrusted; // says "TRUSTED": approval was needed, but they're trusted

        /// <summary>A notice of this kind by the client that is still on screen, if any, to add to.</summary>
        public static T NoticeOf<T>(ulong client, bool trusted) where T : Request =>
            notice is T same && same.Client == client && noticeTrusted == trusted && Time.time < noticeUntil ? same : null;

        /// <summary>Shows the host what a trusted player did, for <see cref="NoticeSeconds"/>. Takes the place of the last one.</summary>
        public static void Notify(ulong client, Request request, bool trusted)
        {
            if (!LobbyListing.IsHost) return;
            request.Client = client;
            request.Name = NameOf(client);
            Display(request, trusted);
        }

        private static void Display(Request request, bool trusted)
        {
            // The lever sends a second request for the same pull: it stays the same notice, and isn't heard again.
            bool same = notice != null && Time.time < noticeUntil && request.Replaces(notice);
            notice = request;
            noticeTrusted = trusted;
            if (!same) noticeUntil = Time.time + NoticeSeconds;
            Mod.Log.LogInfo($"{(trusted ? "Trusted" : "Notice")}: {request}.");
            try { Dialog.Make(); }
            catch (Exception e) { Mod.Log.LogError($"Could not show the notice: {e}"); }
        }

        /// <summary>Keeps a notice on screen for its full time again, e.g. after more was added to it.</summary>
        public static void Renew() => noticeUntil = Time.time + NoticeSeconds;

        /// <summary>One action waiting for the host.</summary>
        internal abstract class Request
        {
            public ulong Client;
            public string Name;

            /// <summary>Such as "REQUESTS TO FLIP LEVER".</summary>
            public abstract string Heading { get; }
            /// <summary>The heading of a notice, for what goes ahead without asking (Zac): "IS ..." instead of "REQUESTS TO ...".</summary>
            public virtual string NoticeHeading => Heading;

            /// <summary>Lines under the heading, shown as a table: each a list of cells, in plain text; no cells: a blank line.</summary>
            public virtual IEnumerable<string[]> Rows => Enumerable.Empty<string[]>();

            public virtual bool IsPossible => true;

            public abstract void Yes();

            public virtual void No() { }

            /// <summary>Whether this takes the place of the other, which is then dropped.</summary>
            public virtual bool Replaces(Request other) => false;

            /// <summary>Goes up when the request changes, e.g. more is added to it, so a dialog showing it shows it again.</summary>
            public int Version { get; private set; }

            public void Changed() => Version++;

            /// <summary>For the log.</summary>
            public override string ToString() => $"{Name} {Heading.ToLowerInvariant()}";
        }

        /// <summary>A waiting request of this kind by the client, if any.</summary>
        public static T Find<T>(ulong client) where T : Request =>
            waiting.OfType<T>().FirstOrDefault(r => r.Client == client && r.IsPossible);

        /// <summary>Adds a request by the client, to be answered after those already waiting.</summary>
        public static void Ask(ulong client, Request request)
        {
            request.Client = client;
            request.Name = NameOf(client);
            if (!request.IsPossible) return;
            int replaced = waiting.FindIndex(request.Replaces);
            if (replaced >= 0) waiting[replaced] = request;
            else waiting.Add(request);
            Mod.Log.LogInfo($"Waiting for the host: {request}.");
            try { Dialog.Make(); }
            catch (Exception e) { Mod.Log.LogError($"Could not show the request: {e}"); }
        }

        /// <summary>Waiting requests of this kind that can still be done.</summary>
        public static IEnumerable<T> Waiting<T>() where T : Request => waiting.OfType<T>().Where(r => r.IsPossible).ToList();

        /// <summary>Says yes for the host, as if it had clicked it, such as when the host can't any more.</summary>
        public static void YesForHost(Request request) => Give(request, Answer.Yes);

        /// <summary>Whether the player with this connection is the only one left alive. The host counts.</summary>
        public static bool IsOnlyOneAlive(ulong client)
        {
            PlayerControllerB[] alive = StartOfRound.Instance?.allPlayerScripts.Where(p => p.isPlayerControlled && !p.isPlayerDead).ToArray();
            return alive != null && alive.Length == 1 && alive[0].OwnerClientId == client;
        }

        /// <summary>The first request that can still be done. Drops the rest before it, and everything when not hosting.</summary>
        private static Request Current
        {
            get
            {
                if (!LobbyListing.IsHost) waiting.Clear();
                while (waiting.Count > 0 && !waiting[0].IsPossible) waiting.RemoveAt(0);
                return waiting.Count > 0 ? waiting[0] : null;
            }
        }

        private enum Answer { Yes, No, Trust }

        private static void Give(Request request, Answer answer)
        {
            waiting.Remove(request);
            if (!LobbyListing.IsHost) return;
            Mod.Log.LogInfo($"{answer} to {request}.");
            try
            {
                if (answer == Answer.No)
                {
                    if (request.IsPossible) request.No();
                    return;
                }
                if (request.IsPossible) request.Yes();
                if (answer != Answer.Trust) return;
                TrustForSession(request.Client);
                foreach (Request other in waiting.Where(r => r.Client == request.Client).ToList())
                {
                    waiting.Remove(other);
                    if (other.IsPossible) other.Yes();
                }
            }
            catch (Exception e) { Mod.Log.LogError($"Could not finish the answer to {request}: {e}"); }
        }

        private static void TrustForSession(ulong client)
        {
            StartOfRound round = StartOfRound.Instance;
            if (round == null || !round.ClientPlayerList.TryGetValue(client, out int index)) return;
            PlayerControllerB player = round.allPlayerScripts[index];
            ulong key = PlayerKey.Of(player, index);
            if (key == 0) return;
            string steamId = key.ToString();
            RecentPlayer known = Mod.RecentPlayers.Players.FirstOrDefault(p => p.steamId == steamId);
            PlayerList.Trusted.AddForSession(known ?? new RecentPlayer
            {
                steamId = steamId,
                username = player.playerUsername,
                lastSeenUtc = DateTime.UtcNow.ToString("o"),
            });
        }

        private static string NameOf(ulong client) =>
            StartOfRound.Instance?.allPlayerScripts.FirstOrDefault(p => p.isPlayerControlled && p.OwnerClientId == client)?.playerUsername
            ?? $"player {client}";

        /// <summary>The dialog. Made on the HUD's canvas the first time it's needed, and kept until the HUD goes (leaving the game).</summary>
        private class Dialog : MonoBehaviour
        {
            private const string TrustId = "trust";
            private const string YesId = "yes";
            private const string NoId = "no";
            private const int LongestName = 26; // characters
            private const float TextAlpha = 0.65f; // of the clock's
            private const float Width = 1600f, Height = 1200f; // the clock's units: room for a long order
            private static readonly Color HighlightColor = new Color32(0xFF, 0x70, 0x00, 0xFF); // the Esc menu's

            private static Dialog current;

            private TextMeshProUGUI text;
            private RectTransform bar; // behind the option under the mouse
            private GameObject dim; // the dialog's background, behind its text
            private Canvas canvas;
            private CanvasGroup group;
            private Request shown; // null: hidden
            private int shownVersion;
            private string hovered;

            public static void Make()
            {
                if (current != null) return;
                TextMeshProUGUI clock = HUDManager.Instance != null ? HUDManager.Instance.clockNumber : null;
                Canvas canvas = clock != null && clock.canvas != null ? clock.canvas.rootCanvas : null;
                if (canvas == null)
                {
                    Mod.Log.LogWarning("Host approval: the game's clock wasn't found, so requests can't be shown.");
                    return;
                }
                // Its own canvas, drawn on the screen over everything. The HUD's own canvas is drawn into a picture that is added
                // onto the screen, where black adds nothing, so the dimming (Zac) didn't show there. Its units are the HUD's,
                // so the dialog keeps the same size.
                Canvas hud = canvas;
                var overlayGo = new GameObject("ServerSanity_HostApprovalCanvas", typeof(RectTransform));
                UnityEngine.SceneManagement.SceneManager.MoveGameObjectToScene(overlayGo, hud.gameObject.scene); // gone with the HUD
                canvas = overlayGo.AddComponent<Canvas>();
                canvas.renderMode = RenderMode.ScreenSpaceOverlay;
                canvas.sortingOrder = 32000;
                CanvasGroup group = overlayGo.AddComponent<CanvasGroup>(); // to fade a notice out
                group.blocksRaycasts = false;
                group.interactable = false;
                CanvasScaler scaler = overlayGo.AddComponent<CanvasScaler>();
                scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
                scaler.referenceResolution = ((RectTransform)hud.transform).rect.size;
                scaler.screenMatchMode = CanvasScaler.ScreenMatchMode.MatchWidthOrHeight;
                scaler.matchWidthOrHeight = 1f;

                var go = new GameObject("ServerSanity_HostApproval", typeof(RectTransform));
                var rect = (RectTransform)go.transform;
                rect.SetParent(canvas.transform, false);
                rect.SetAsLastSibling(); // above the rest of the HUD
                rect.anchorMin = rect.anchorMax = rect.pivot = new Vector2(0.5f, 0.5f);
                rect.anchoredPosition = Vector2.zero;
                // The clock's size on screen, whatever the scale of the objects it's in.
                float scale = hud.transform.lossyScale.y > 0 ? clock.transform.lossyScale.y / hud.transform.lossyScale.y : 1f;
                rect.localScale = Vector3.one * scale;
                rect.sizeDelta = new Vector2(Width, Height);
                TextMeshProUGUI text = go.AddComponent<TextMeshProUGUI>();
                text.font = clock.font;
                text.fontSharedMaterial = clock.fontSharedMaterial; // the clock's see-through red is partly its material's
                text.fontSize = clock.fontSize;
                text.fontStyle = clock.fontStyle;
                Color color = clock.color;
                color.a *= TextAlpha; // see-through, so its edges look less jagged
                text.color = color;
                text.alignment = TextAlignmentOptions.Center;
                text.enableWordWrapping = false;
                text.raycastTarget = false;
                text.enabled = false;
                current = go.AddComponent<Dialog>();
                current.text = text;
                current.canvas = canvas;
                current.group = group;
                current.dim = AddDim(rect);
                current.bar = AddBar(rect);
            }

            /// <param name="notice">Only telling the host: no answers, and "TRUSTED" if <paramref name="trusted"/>.</param>
            private string Text(Request request, string hovered, bool notice = false, bool trusted = false)
            {
                string name = RecentPlayersMenu.Literal(RecentPlayersMenu.Cut(request.Name, LongestName));
                var lines = new List<string> { name, notice ? request.NoticeHeading : request.Heading };
                lines.AddRange(Table(request.Rows.ToList()));
                lines.Add("");
                if (notice)
                {
                    if (trusted) lines.Add("TRUSTED"); // instead of the answers (Zac)
                    else lines.RemoveAt(lines.Count - 1); // no blank line at the end
                    return string.Join("\n", lines);
                }
                lines.Add(Option(TrustId, $"[Trust {name} this Session]", hovered));
                lines.Add($"{Option(YesId, "[Yes]", hovered)} {Option(NoId, "[No]", hovered)}");
                return string.Join("\n", lines);
            }

            /// <summary>
            /// The rows as a table in the middle, as compact as it can be: each column as wide as its widest cell, the first
            /// to the left and the rest to the right, as prices and counts are. Every row is as wide as the table, so centering
            /// each line keeps the columns lined up. The cells are plain text.
            /// </summary>
            private IEnumerable<string> Table(List<string[]> rows)
            {
                if (rows.Count == 0) yield break;
                string sign = CreditSign();
                string Cell(string cell) => RecentPlayersMenu.Literal(cell).Replace("$", "</noparse>" + sign + "<noparse>");
                float Width(string cell) => text.GetPreferredValues(Cell(cell)).x;
                int columns = rows.Max(r => r.Length);
                float[] widths = new float[columns];
                foreach (string[] row in rows)
                    for (int i = 0; i < row.Length; i++) widths[i] = Math.Max(widths[i], Width(row[i]));
                float gap = text.fontSize * 1.5f;
                foreach (string[] row in rows)
                {
                    if (row.Length == 0) { yield return ""; continue; } // a blank line
                    var line = new System.Text.StringBuilder();
                    for (int i = 0; i < columns; i++)
                    {
                        string cell = i < row.Length ? row[i] : "";
                        float room = widths[i] - (cell.Length > 0 ? Width(cell) : 0f);
                        if (i > 0) line.Append(Space(gap));
                        if (i > 0) line.Append(Space(room)); // to the right
                        line.Append(Cell(cell));
                        if (i == 0) line.Append(Space(room)); // to the left
                    }
                    yield return line.ToString();
                }
            }

            /// <summary>
            /// The terminal's sign for credits (Zac): its font draws "$" as that, the dialog's doesn't. That font is named, so the
            /// text can use it for just that letter.
            /// </summary>
            private static string CreditSign()
            {
                TMP_FontAsset font = Object.FindObjectOfType<Terminal>()?.topRightText?.font;
                if (font == null) return "$";
                MaterialReferenceManager.AddFontAsset(font);
                return $"<font=\"{font.name}\">$</font>";
            }

            private static string Space(float width) => width > 0f ? $"<space={width.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture)}>" : "";

            private static string Option(string id, string label, string hovered) =>
                id == hovered ? $"<link=\"{id}\"><color=#000000>{label}</color></link>" : $"<link=\"{id}\">{label}</link>";

            private void Update()
            {
                PlayerControllerB you = GameNetworkManager.Instance != null ? GameNetworkManager.Instance.localPlayerController : null;
                Request request = Current;
                if (shown == null)
                {
                    if (request != null && you != null && !IsBusy(you))
                    {
                        noticeShown = null;
                        if (group != null) group.alpha = 1f;
                        Show(you, request);
                    }
                    else ShowNotice();
                    return;
                }
                if (you == null || request != shown) // gone, or can't be done any more
                {
                    Hide(you);
                    return;
                }
                if (!you.inSpecialMenu) // Esc: the game has ended the menu itself
                {
                    Hide(null);
                    Give(request, Answer.No);
                    return;
                }
                if (shown.Version != shownVersion) // more was added to it: show it again
                {
                    shownVersion = shown.Version;
                    hovered = null;
                    if (bar != null) bar.gameObject.SetActive(false);
                    text.text = Text(shown, null);
                    text.ForceMeshUpdate();
                    FitBackground();
                }
                Cursor.visible = true; // as long as it's open, whatever else sets it
                Mouse mouse = Mouse.current;
                if (mouse == null) return;
                Camera camera = canvas.renderMode == RenderMode.ScreenSpaceOverlay ? null : canvas.worldCamera;
                int link = TMP_TextUtilities.FindIntersectingLink(text, mouse.position.ReadValue(), camera);
                Highlight(link);
                if (!mouse.leftButton.wasPressedThisFrame) return;
                string id = link >= 0 ? text.textInfo.linkInfo[link].GetLinkID() : null;
                Hide(you);
                Give(request, id == YesId ? Answer.Yes : id == TrustId ? Answer.Trust : Answer.No); // No, or anywhere else
            }

            private Request noticeShown; // null: none on screen
            private int noticeVersion;

            /// <summary>The notice of a trusted player, while it lasts. Leaves the mouse and the player alone.</summary>
            private void ShowNotice()
            {
                Request now = notice != null && Time.time < noticeUntil ? notice : null;
                if (now == null)
                {
                    if (noticeShown == null) return;
                    noticeShown = null;
                    if (group != null) group.alpha = 1f;
                    text.enabled = false;
                    if (dim != null) dim.SetActive(false);
                    return;
                }
                // It fades out over its whole time (Zac).
                if (group != null) group.alpha = Mathf.Clamp01((noticeUntil - Time.time) / NoticeSeconds);
                if (now == noticeShown && now.Version == noticeVersion) return;
                bool isNew = noticeShown == null || !now.Replaces(noticeShown) && now != noticeShown;
                noticeShown = now;
                noticeVersion = now.Version;
                text.text = Text(now, null, notice: true, trusted: noticeTrusted);
                text.enabled = true;
                if (dim != null) dim.SetActive(true);
                FitBackground();
                if (isNew) PlayTipSound();
            }

            /// <summary>Typing, at the terminal, in the Esc menu or in another such menu.</summary>
            private static bool IsBusy(PlayerControllerB you) =>
                you.isTypingChat || you.inTerminalMenu || you.inSpecialMenu ||
                (you.quickMenuManager != null && you.quickMenuManager.isMenuOpen);

            private void Show(PlayerControllerB you, Request request)
            {
                // SetInSpecialMenu(true) without opening one of the game's menus.
                you.inSpecialMenu = true;
                Cursor.lockState = CursorLockMode.None;
                Cursor.visible = true;
                if (you.cursorIcon != null) you.cursorIcon.enabled = false;
                if (you.cursorTip != null) you.cursorTip.text = "";
                if (you.hoveringOverTrigger != null) you.previousHoveringOverTrigger = you.hoveringOverTrigger;
                you.hoveringOverTrigger = null;
                shown = request;
                shownVersion = request.Version;
                hovered = null;
                text.text = Text(request, null);
                text.enabled = true;
                if (dim != null) dim.SetActive(true);
                FitBackground();
                PlayTipSound();
            }

            /// <summary>The sound of the game's tips (Zac), for the host only.</summary>
            private static void PlayTipSound()
            {
                HUDManager hud = HUDManager.Instance;
                if (hud == null || hud.UIAudio == null || hud.tipsSFX == null || hud.tipsSFX.Length == 0) return;
                AudioClip clip = hud.tipsSFX[UnityEngine.Random.Range(0, hud.tipsSFX.Length)];
                if (clip != null) hud.UIAudio.PlayOneShot(clip);
            }

            private void Hide(PlayerControllerB you)
            {
                shown = null;
                if (dim != null) dim.SetActive(false);
                text.enabled = false;
                Highlight(-1);
                if (you != null && you.inSpecialMenu) you.SetInSpecialMenu(false); // locks the mouse again
            }

            /// <summary>
            /// The dialog's background (Zac): black at three quarters strength, just behind its text, sized to it by <see cref="FitBackground"/>.
            /// Just before the text in the same parent, so it's drawn behind it.
            /// </summary>
            private static GameObject AddDim(RectTransform text)
            {
                var go = new GameObject("ServerSanity_HostApprovalBackground", typeof(RectTransform));
                var rt = (RectTransform)go.transform;
                rt.SetParent(text.parent, false);
                rt.SetSiblingIndex(text.GetSiblingIndex());
                rt.anchorMin = rt.anchorMax = rt.pivot = new Vector2(0.5f, 0.5f);
                Image image = go.AddComponent<Image>();
                image.color = new Color(0f, 0f, 0f, 0.75f); // Zac
                image.raycastTarget = false;
                go.SetActive(false);
                return go;
            }

            /// <summary>Puts the background behind the text as it is now, with a margin of about a letter around it.</summary>
            private void FitBackground()
            {
                if (dim == null) return;
                text.ForceMeshUpdate();
                Bounds bounds = text.textBounds;
                float pad = text.fontSize;
                var rt = (RectTransform)dim.transform;
                rt.localScale = text.transform.localScale;
                rt.sizeDelta = new Vector2(bounds.size.x + 2 * pad, bounds.size.y + 2 * pad);
                rt.position = text.transform.TransformPoint(bounds.center);
                if (!logged)
                {
                    logged = true;
                    Mod.Log.LogInfo($"Host approval: dialog on {canvas.renderMode} canvas, order {canvas.sortingOrder}, screen {canvas.pixelRect}; background {rt.rect.size} at {rt.position}, shown {dim.activeInHierarchy}.");
                }
            }

            private static bool logged; // what the background looks like, once, in case it doesn't show

            /// <summary>The bar, just before the text in the same parent, so it's drawn behind it.</summary>
            private static RectTransform AddBar(RectTransform text)
            {
                var go = new GameObject("ServerSanity_HostApprovalHighlight", typeof(RectTransform));
                var rt = (RectTransform)go.transform;
                rt.SetParent(text.parent, false);
                rt.SetSiblingIndex(text.GetSiblingIndex());
                rt.anchorMin = rt.anchorMax = new Vector2(0.5f, 0.5f);
                rt.pivot = new Vector2(0f, 1f);
                Image image = go.AddComponent<Image>();
                image.color = HighlightColor;
                image.raycastTarget = false;
                go.SetActive(false);
                return rt;
            }

            private void Highlight(int link)
            {
                string id = link >= 0 ? text.textInfo.linkInfo[link].GetLinkID() : null;
                if (id == hovered) return;
                hovered = id;
                if (shown != null) text.text = Text(shown, id);
                if (bar == null) return;
                bar.gameObject.SetActive(id != null);
                if (id == null) return;
                // Around the option's characters, in the text's own space.
                TMP_LinkInfo info = text.textInfo.linkInfo[link];
                Vector3 min = new Vector3(float.MaxValue, float.MaxValue), max = new Vector3(float.MinValue, float.MinValue);
                for (int i = info.linkTextfirstCharacterIndex; i < info.linkTextfirstCharacterIndex + info.linkTextLength; i++)
                {
                    TMP_CharacterInfo c = text.textInfo.characterInfo[i];
                    min = Vector3.Min(min, new Vector3(c.bottomLeft.x, c.descender));
                    max = Vector3.Max(max, new Vector3(c.topRight.x, c.ascender));
                }
                float pad = text.fontSize * 0.1f;
                bar.position = text.transform.TransformPoint(new Vector3(min.x - pad, max.y, 0f));
                bar.localScale = text.transform.localScale;
                bar.sizeDelta = new Vector2(max.x - min.x + 2 * pad, max.y - min.y);
            }

            private void OnDestroy()
            {
                if (current == this) current = null;
                if (shown != null) Hide(GameNetworkManager.Instance != null ? GameNetworkManager.Instance.localPlayerController : null);
                if (bar != null) Destroy(bar.gameObject);
                if (dim != null) Destroy(dim);
                if (canvas != null) Destroy(canvas.gameObject); // its own
            }
        }
    }
}
