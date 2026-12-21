using System.Collections.Generic;

namespace ServerSanity
{
    /// <summary>
    /// Your own note about a player, one per player: the recent players and the ban list show the same one. It's kept by
    /// Steam ID, so it's still there after an unban, or when a player you haven't seen in a long time comes back. A player
    /// without a Steam ID (LAN, see PlayerKey) has a note only until the game closes: it is never saved.
    /// </summary>
    internal static class PlayerNotes
    {
        private static readonly Dictionary<string, string> unsaved = new Dictionary<string, string>();

        private static Dictionary<string, string> NotesOf(string steamId) =>
            PlayerKey.IsSteam(steamId) ? Mod.Settings.PlayerNotes : unsaved;

        public static string Get(string steamId) => NotesOf(steamId).TryGetValue(steamId, out string note) ? note : null;

        /// <summary>Saves a player's note. An empty or blank one is removed.</summary>
        public static void Set(string steamId, string note)
        {
            if (string.IsNullOrWhiteSpace(note)) NotesOf(steamId).Remove(steamId);
            else NotesOf(steamId)[steamId] = note.Trim();
            if (PlayerKey.IsSteam(steamId)) Mod.Settings.Save();
        }

        /// <summary>A text box with a player's note, for a menu's content. An edit is saved right away.</summary>
        public static string Box(string steamId) => MenuFramework.Menus.TextBox(Get(steamId), note => Set(steamId, note));
    }
}
