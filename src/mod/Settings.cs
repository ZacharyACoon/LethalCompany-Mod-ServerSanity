using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.Serialization;
using Newtonsoft.Json;
using Newtonsoft.Json.Converters;

namespace ServerSanity
{
    /// <summary>What is chosen in "If Everybody Dies".</summary>
    [JsonConverter(typeof(StringEnumConverter))]
    internal enum EverybodyDies
    {
        [EnumMember(Value = "lose_all_scrap")] LoseAllScrap, // like the unmodded game
        [EnumMember(Value = "lose_new_scrap")] LoseNewScrap,
        [EnumMember(Value = "keep_new_scrap")] KeepNewScrap,
        [EnumMember(Value = "reset_day")] ResetDay,
    }

    /// <summary>The spray paint colors, in the order of the game's own list of them (SprayPaintItem.sprayCanMats).</summary>
    [JsonConverter(typeof(StringEnumConverter))]
    internal enum SprayPaintColor
    {
        [EnumMember(Value = "green")] Green,
        [EnumMember(Value = "purple")] Purple,
        [EnumMember(Value = "red")] Red,
        [EnumMember(Value = "yellow")] Yellow,
    }

    /// <summary>
    /// The settings and lists, in BepInEx\config\mod_zacharyacoon_server-sanity.json. The values here are the defaults.
    /// What changes all the time while playing has its own file: the recent players (RecentPlayersStore) and the
    /// detection log (DetectionLog).
    /// </summary>
    internal class Settings
    {
        public const string FileName = "mod_" + Mod.ModName + ".json";

        [JsonProperty("allow_joins_in_orbit")] public bool AllowJoinsInOrbit = true;
        [JsonProperty("filter_players")] public bool FilterPlayers = true; // refuse the players on the ban list
        // Actions of players who aren't on trusted_players that wait for the host's Yes (see HostApproval).
        [JsonProperty("require_approval_store")] public bool RequireApprovalStore = false;
        [JsonProperty("require_approval_moon")] public bool RequireApprovalMoon = false;
        [JsonProperty("require_approval_lever")] public bool RequireApprovalLever = false;
        [JsonProperty("require_approval_magnet")] public bool RequireApprovalMagnet = false;
        [JsonProperty("require_approval_eject")] public bool RequireApprovalEject = true; // the terminal's "eject" (Zac)
        [JsonProperty("require_approval_furniture")] public bool RequireApprovalFurniture = false;
        [JsonProperty("void_death_items_to_ship")] public bool VoidDeathItemsToShip = true; // at the Company building
        [JsonProperty("keep_scrap_in_ship")] public bool KeepScrapInShip = false; // not at the Company building
        [JsonProperty("cheat_detection_disabled")] public bool CheatDetectionDisabled = false; // also "for this lobby", not saved: Detections
        [JsonProperty("cheat_detection_log_to_chat")] public bool CheatDetectionLogToChat = true; // the host's own chat
        [JsonProperty("cheat_detection_block")] public bool CheatDetectionBlock = false; // as a host
        [JsonProperty("cheat_detection_auto_kick")] public bool CheatDetectionAutoKick = false;
        [JsonProperty("cheat_detection_auto_ban")] public bool CheatDetectionAutoBan = false;
        // Kick and ban only after this many detections of one player within this many seconds (Zac). Every one is logged.
        [JsonProperty("cheat_detection_kick_ban_detections")] public int CheatDetectionKickBanDetections = 3;
        [JsonProperty("cheat_detection_kick_ban_seconds")] public float CheatDetectionKickBanSeconds = 60;
        [JsonProperty("allow_item_teleporting")] public bool AllowItemTeleporting = true; // in orbit and at the Company building
        [JsonProperty("auto_load_furniture_positions")] public bool AutoLoadFurniturePositions = false;
        [JsonProperty("everybody_dies_choice")] public EverybodyDies EverybodyDiesChoice = EverybodyDies.LoseAllScrap;
        // Only read: files from before LoseAllScrap have this checkbox instead, and the choice in them only counts when it's on.
        [JsonProperty("everybody_dies_enabled", NullValueHandling = NullValueHandling.Ignore)] public bool? OldEverybodyDiesEnabled;
        [JsonProperty("spray_paint_color_enabled")] public bool SprayPaintColorEnabled = false; // off: random, like the unmodded game
        [JsonProperty("spray_paint_color")] public SprayPaintColor SprayPaintColor = SprayPaintColor.Purple;
        [JsonProperty("auto_suit_enabled")] public bool AutoSuitEnabled = false;
        // The first one that the ship has is put on. Names as in the menu. Replace: else what is in the file is added to the default.
        [JsonProperty("auto_suit_priority", ObjectCreationHandling = ObjectCreationHandling.Replace)]
        public List<string> AutoSuitPriority = new List<string> { "Green", "Bee", "Bunny", "Hazmat", "Orange", "Pajama", "Purple" };

        [JsonProperty("banned_players")] public List<RecentPlayer> BannedPlayers = new List<RecentPlayer>();
        [JsonProperty("trusted_players")] public List<RecentPlayer> TrustedPlayers = new List<RecentPlayer>();
        [JsonProperty("player_notes")] public Dictionary<string, string> PlayerNotes = new Dictionary<string, string>(); // by Steam ID
        // By the furniture's name; null: nothing saved yet.
        [JsonProperty("furniture_positions", NullValueHandling = NullValueHandling.Ignore)] public Dictionary<string, FurniturePosition> SavedFurniture;

        private string path;
        private bool unreadable; // the file is there but couldn't be read

        /// <summary>Whether this is what should happen when everybody dies.</summary>
        public bool IfEverybodyDies(EverybodyDies choice) => EverybodyDiesChoice == choice;

        /// <summary>
        /// Reads the file, or creates it with the defaults. A file that can't be read (a typo, say) is never written over,
        /// so the lists in it aren't lost; changes are then not saved until it's fixed.
        /// </summary>
        public static Settings Load(string folder)
        {
            string path = Path.Combine(folder, FileName);
            Settings settings = null;
            bool exists = File.Exists(path);
            bool unreadable = false;
            if (exists)
            {
                try { settings = JsonConvert.DeserializeObject<Settings>(File.ReadAllText(path)); }
                catch (Exception e)
                {
                    unreadable = true;
                    Mod.Log.LogError($"Could not read {path}, using the default settings and saving nothing until it's fixed: {e.Message}");
                }
            }
            if (settings == null) settings = new Settings();
            settings.path = path;
            settings.unreadable = unreadable;
            if (settings.OldEverybodyDiesEnabled == false) settings.EverybodyDiesChoice = EverybodyDies.LoseAllScrap;
            settings.OldEverybodyDiesEnabled = null;
            settings.BannedPlayers = Valid(settings.BannedPlayers);
            settings.TrustedPlayers = Valid(settings.TrustedPlayers);
            if (settings.AutoSuitPriority == null) settings.AutoSuitPriority = new List<string>();
            if (settings.PlayerNotes == null) settings.PlayerNotes = new Dictionary<string, string>();
            if (!exists) settings.Save();
            return settings;
        }

        public void Save()
        {
            if (!unreadable) DataFile.Write(path, JsonConvert.SerializeObject(this, Formatting.Indented));
        }

        /// <summary>The players with a Steam ID that can be read, each once.</summary>
        internal static List<RecentPlayer> Valid(List<RecentPlayer> players) =>
            (players ?? new List<RecentPlayer>()).Where(p => p != null && ulong.TryParse(p.steamId, out _))
                .GroupBy(p => p.steamId).Select(same => same.First()).ToList();
    }
}
