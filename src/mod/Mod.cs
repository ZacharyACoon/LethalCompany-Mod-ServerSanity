using System;
using BepInEx.Logging;
using HarmonyLib;

namespace ServerSanity
{
    /// <summary>Mod start-up.</summary>
    internal static class Mod
    {
        public const string Guid = "zacharyacoon.serversanity";
        public const string Name = "Server Sanity";
        public const string ModName = "zacharyacoon_server-sanity";
        public const string Version = ModVersion.Value; // from git tags, e.g. 1.2.3 or 1.2.4-dev (Directory.Build.targets)

        internal static ManualLogSource Log;
        internal static Settings Settings;
        internal static RecentPlayersStore RecentPlayers;

        public static void Init()
        {
            // Patch each class separately so one renamed game method doesn't disable everything.
            var harmony = new Harmony(Guid);
            foreach (Type type in typeof(Mod).Assembly.GetTypes())
            {
                if (type.GetCustomAttributes(typeof(HarmonyPatch), false).Length == 0) continue;
                try { harmony.CreateClassProcessor(type).Patch(); }
                catch (Exception e) { Log.LogError($"Failed to apply {type.Name}: {e.Message}"); }
            }

            Log.LogInfo($"Loaded {ModName} v{Version}.");
        }
    }
}
