using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEngine;

namespace ServerSanity
{
    public class Detection
    {
        public string steamId; // null: it isn't known who it was
        public string username;
        public string timeUtc;
        public string cheat; // as in a note about a player, such as "cheat remote rpc.turret.disable"
        public string detail; // of the last time, such as "27 m/s"; null: none
        public string action; // what was done the last time: "none", "blocked" or "banned"
    }

    /// <summary>
    /// The detection log. The last 50 since the game was started are at the bottom of the Anti-Cheat menu, last one first,
    /// as a table in small letters, the time local, 24-hour and HH:MM:SS:
    ///
    ///   Time       User         Detection
    ///   23:11:46   Name         PlayerControllerB.GrabObjectServerRpc Fancy lamp 40m
    ///   23:05:12   Other name   Speed 27 m/s
    ///
    /// Every detection is listed, also the same thing by the same player again.
    ///
    /// Every detection is added to the end of BepInEx\config\mod_zacharyacoon_server-sanity_ban-detections.txt, which
    /// keeps about the last 1000. A line of the file is "time, steam_id, username, detail, action", such as
    ///   2026-12-17T23:11:46.0000000Z, 76561198000000000, iconic, remote rpc.item.grab 12M PlayerControllerB.GrabObjectServerRpc, blocked
    /// The Steam ID is "unknown" when it isn't known; the action is none, blocked, kicked or banned.
    /// </summary>
    internal static class DetectionLog
    {
        private const int Shown = 50; // in the menu
        private const int Kept = 1000; // in the file
        private const int Extra = 100; // more than kept before the file is cut back, so it isn't rewritten every time
        private const int LongestName = 20; // characters
        private const int LongestDetection = 76; // characters: what fits from the Detection column to the menu's edge
        private const string Small = "70%"; // of the normal size, for every row: a letter is then about 0.9% of the menu's width

        private const string Header = "# time, steam_id, username, detail, action";
        private const string Comma = ", ";
        private const string Unknown = "unknown";

        private static List<Detection> log = new List<Detection>(); // oldest first
        private static List<Detection> Detections = new List<Detection>(); // the menu's, since the game was started, last one first
        private static string path;
        private static bool unreadable; // the file is there but couldn't be read: it isn't written over

        internal static void Load(string folder)
        {
            path = DataFile.PathOf(folder, "ban-detections.txt");
            try
            {
                string text = DataFile.Read(path);
                if (text == null) return;
                log = text.Split('\n').Select(Parse).Where(d => d != null).OrderBy(d => d.timeUtc, StringComparer.Ordinal).ToList();
                if (log.Count > Kept) log.RemoveRange(0, log.Count - Kept);
            }
            catch (Exception e)
            {
                unreadable = true;
                Mod.Log.LogError($"Could not read {path}, saving no detections until it's fixed: {e.Message}");
            }
        }

        /// <summary>Adds the newest detection to the file, or writes the file again when it has too many.</summary>
        private static void Save()
        {
            bool cut = log.Count > Kept + Extra;
            if (cut) log.RemoveRange(0, log.Count - Kept);
            if (unreadable) return;
            if (cut)
            {
                DataFile.Write(path, string.Join("\n", new[] { Header }.Concat(log.Select(Line))) + "\n");
            }
            else DataFile.Append(path, (File.Exists(path) ? "" : Header + "\n") + Line(log[log.Count - 1]) + "\n");
        }

        private static string Line(Detection d) => string.Join(Comma, d.timeUtc, d.steamId ?? Unknown, OneLine(d.username),
            NoCommas(d.cheat.Replace("cheat ", "") + (d.detail != null ? " " + d.detail : "")), d.action ?? "none");


        /// <summary>A detection from a line of the file; null for the header, a blank line or one that can't be read.</summary>
        private static Detection Parse(string line)
        {
            line = line.TrimEnd('\r');
            if (line.Length == 0 || line.StartsWith("#")) return null;
            // A name can have commas in it, the other columns can't: the name is what's left in the middle.
            string[] start = line.Split(new[] { Comma }, 3, StringSplitOptions.None);
            if (start.Length < 3) return null;
            int last = start[2].LastIndexOf(Comma), detailAt = start[2].LastIndexOf(Comma, Math.Max(last - 1, 0));
            if (last < 0 || detailAt < 0) return null;
            string steamId = start[1] == Unknown ? null : start[1];
            if (steamId != null && !ulong.TryParse(steamId, out _)) return null;

            // "remote rpc.item.grab 12M PlayerControllerB.GrabObjectServerRpc", "speed 27 m/s", "beltbag scrap": the cheat is
            // two words for remote and belt bag ones, else one.
            string[] words = start[2].Substring(detailAt + Comma.Length, last - detailAt - Comma.Length).Split(' ');
            int number = Math.Min(words[0] == "remote" || words[0] == "beltbag" ? 2 : 1, words.Length);
            return new Detection
            {
                timeUtc = start[0], steamId = steamId, username = start[2].Substring(0, detailAt),
                cheat = "cheat " + string.Join(" ", words.Take(number)),
                detail = number < words.Length ? string.Join(" ", words.Skip(number)) : null,
                action = start[2].Substring(last + Comma.Length),
            };
        }

        /// <summary>No line breaks, which would split a line.</summary>
        private static string OneLine(string text) => (text ?? "").Replace('\r', ' ').Replace('\n', ' ');

        /// <summary>No commas either, which would split a column.</summary>
        private static string NoCommas(string text) => OneLine(text).Replace(',', ' ');

        /// <param name="action">What was done: "none", "blocked", "kicked" or "banned".</param>
        internal static void Add(string steamId, string username, string cheat, string detail, string action)
        {
            log.Add(new Detection { steamId = steamId, username = username, timeUtc = DateTime.UtcNow.ToString("o"), cheat = cheat, detail = detail, action = action });
            Save();
            Detections.Insert(0, log[log.Count - 1]);
            if (Detections.Count > Shown) Detections.RemoveRange(Shown, Detections.Count - Shown);
            MenuFramework.Menus.Refresh(); // it may be open
        }

        internal static string Content()
        {
            var lines = Detections.Select(Row).DefaultIfEmpty(RecentPlayersMenu.None);
            return RecentPlayersMenu.NoMark + "Detections this game" + "\n" + // Zac: a header, not dimmed
                "<alpha=#40>(warning, some detections may be false positives)<alpha=#FF>\n" + // Zac: dimmed
                RecentPlayersMenu.NoMark + $"<size={Small}>{Columns("Time", "User", "Detection")}</size>\n" + string.Join("\n", lines);
        }

        /// <summary>One row of the table: the time (local, HH:MM:SS), the username and what was detected, all in small letters.</summary>
        private static string Row(Detection d) =>
            RecentPlayersMenu.NoMark + $"<nobr><size={Small}>" + Columns(
                LocalTime(d.timeUtc),
                RecentPlayersMenu.Literal(RecentPlayersMenu.Cut(OneLine(d.username), LongestName)),
                RecentPlayersMenu.Literal(RecentPlayersMenu.Cut(Says(d), LongestDetection))) + "</size></nobr>";

        /// <summary>The columns' places, as % of the menu's width.</summary>
        private static string Columns(string time, string user, string detection) =>
            $"{time}<pos=10%>{user}<pos=30%>{detection}";

        /// <summary>"2026-12-17T23:11:46.0000000Z" is "23:11:46" in UTC, in local time; empty if it can't be read.</summary>
        private static string LocalTime(string timeUtc) =>
            DateTime.TryParse(timeUtc, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.RoundtripKind, out DateTime time)
                ? time.ToLocalTime().ToString("HH:mm:ss", System.Globalization.CultureInfo.InvariantCulture) : "";

        /// <summary>
        /// A remote interaction is its request and its details ("PlayerControllerB.GrabObjectServerRpc Fancy lamp 40m"),
        /// anything else what it is and how much ("Speed 27 m/s").
        /// </summary>
        private static string Says(Detection d) =>
            NoCommas(d.detail != null && d.detail.Contains("Rpc") ? d.detail : $"{Readable(d.cheat)} {d.detail}");

        /// <summary>"cheat remote rpc.turret.disable" is "Remote turret.disable", "cheat speed" is "Speed".</summary>
        private static string Readable(string cheat)
        {
            string text = (cheat ?? "").Replace("cheat ", "").Replace("rpc.", "");
            return text.Length == 0 ? "" : char.ToUpperInvariant(text[0]) + text.Substring(1);
        }
    }
}
