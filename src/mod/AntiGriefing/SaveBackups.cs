using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using HarmonyLib;
using Unity.Netcode;

namespace ServerSanity
{
    // Host only: each time the game saves one of the three save files, a copy of it is kept next to it, named
    // LCSaveFile1.20261217T141700.bak (the time is local). The last 10 of each file are kept.
    //
    // Game code (GameNetworkManager of the installed game, checked):
    // - The save files are LCSaveFile1, LCSaveFile2 and LCSaveFile3 (no extension) in the game's persistent data folder,
    //   and LCChallengeFile for the weekly challenge moon, which is left alone here.
    // - Every ES3.Save writes the file right away; nothing is cached. The host writes it in SaveGame (the autosave when
    //   the ship is back in orbit, and on leaving the game) and in ResetSavedGameValues (when fired). Both are done
    //   writing when they return.
    // - The start menu shows a file's credits and days from its GroupCredits and Stats_DaysSpent.
    [HarmonyPatch(typeof(GameNetworkManager))]
    internal static class SaveBackups
    {
        private const int Kept = 10; // per save file
        private const string TimeFormat = "yyyyMMdd'T'HHmmss";
        private const string Extension = ".bak";
        private static readonly string[] SaveFiles = { "LCSaveFile1", "LCSaveFile2", "LCSaveFile3" };

        /// <summary>One copy of a save file, with what the start menu would show for it.</summary>
        internal class Backup
        {
            public string Path;
            public DateTime Time;
            public int Days, Credits;
        }

        [HarmonyPostfix, HarmonyPatch(nameof(GameNetworkManager.SaveGame))]
        private static void AfterSave(GameNetworkManager __instance) => AfterWrite(__instance);

        [HarmonyPostfix, HarmonyPatch(nameof(GameNetworkManager.ResetSavedGameValues))]
        private static void AfterReset(GameNetworkManager __instance) => AfterWrite(__instance);

        private static void AfterWrite(GameNetworkManager game)
        {
            // Not hosting: the game wrote nothing to a save file.
            if (!game.isHostingGame || !SaveFiles.Contains(game.currentSaveFileName)) return;
            try { Make(game.currentSaveFileName); }
            catch (Exception e) { Mod.Log.LogError($"Could not back up {game.currentSaveFileName}: {e.Message}"); }
        }

        /// <summary>Restoring is only for the start menu: in a game, the game would write over it with what it has loaded.</summary>
        internal static bool CanRestore => StartOfRound.Instance == null &&
            (NetworkManager.Singleton == null || !NetworkManager.Singleton.IsListening);

        /// <summary>What "File 1" is: LCSaveFile1, and so on.</summary>
        internal static IEnumerable<(string name, string file)> Files() =>
            SaveFiles.Select((file, i) => ($"File {i + 1}", file));

        /// <summary>A save file's backups, newest first.</summary>
        internal static List<Backup> List(string file)
        {
            string folder = Path.GetDirectoryName(FullPath(file));
            if (!Directory.Exists(folder)) return new List<Backup>();
            var backups = new List<Backup>();
            foreach (string path in Directory.GetFiles(folder, $"{file}.*{Extension}"))
            {
                // LCSaveFile1.<time>[.ext].bak
                string time = Path.GetFileName(path).Substring(file.Length + 1).Split('.')[0];
                if (!DateTime.TryParseExact(time, TimeFormat, CultureInfo.InvariantCulture, DateTimeStyles.None, out DateTime at)) continue;
                backups.Add(new Backup { Path = path, Time = at });
            }
            return backups.OrderByDescending(b => b.Time).ToList();
        }

        /// <summary>Reads the credits and days of each backup: only for what is shown, as it reads each file.</summary>
        internal static Backup WithStats(Backup backup)
        {
            try
            {
                backup.Days = ES3.Load("Stats_DaysSpent", backup.Path, 0);
                backup.Credits = ES3.Load("GroupCredits", backup.Path, 0);
            }
            catch (Exception e) { Mod.Log.LogWarning($"Could not read {backup.Path}: {e.Message}"); }
            return backup;
        }

        /// <summary>
        /// Puts a backup back in its save file's slot. What is in the slot now is backed up first, so this can be undone the
        /// same way. False if it couldn't.
        /// </summary>
        internal static bool Restore(string file, string backupPath)
        {
            if (!CanRestore || !File.Exists(backupPath)) return false;
            try
            {
                string path = FullPath(file);
                string copy = path + ".tmp";
                File.Copy(backupPath, copy, true); // first, in case the backup is the one the next line removes
                Make(file);
                if (File.Exists(path)) File.Delete(path);
                File.Move(copy, path);
                Mod.Log.LogInfo($"Restored {Path.GetFileName(backupPath)} into {file}.");
                return true;
            }
            catch (Exception e)
            {
                Mod.Log.LogError($"Could not restore {backupPath} into {file}: {e.Message}");
                return false;
            }
        }

        /// <summary>
        /// Backs up the save file as it is now, unless it isn't there or is the same as its newest backup, and removes
        /// the backups past the last 10.
        /// </summary>
        private static void Make(string file)
        {
            string path = FullPath(file);
            if (!File.Exists(path)) return;
            List<Backup> backups = List(file);
            if (backups.Count == 0 || !Same(path, backups[0].Path))
            {
                string ext = Path.GetExtension(path); // none for the game's own files
                string name = $"{Path.GetFileNameWithoutExtension(path)}.{DateTime.Now.ToString(TimeFormat, CultureInfo.InvariantCulture)}{ext}{Extension}";
                File.Copy(path, Path.Combine(Path.GetDirectoryName(path), name), true);
                backups = List(file);
            }
            foreach (Backup old in backups.Skip(Kept)) File.Delete(old.Path);
        }

        private static bool Same(string a, string b) => File.ReadAllBytes(a).SequenceEqual(File.ReadAllBytes(b));

        /// <summary>Where Easy Save keeps a file: the game's persistent data folder.</summary>
        private static string FullPath(string file) => new ES3Settings(file).FullPath;
    }
}
