namespace ServerSanity
{
    /// <summary>
    /// Your own note about a player, one per player: the recent players and the ban list show the same one. It's kept by
    /// Steam ID, so it's still there after an unban, or when a player you haven't seen in a long time comes back.
    /// </summary>
    internal static class PlayerNotes
    {
        public static string Get(string steamId) => Mod.Settings.PlayerNotes.TryGetValue(steamId, out string note) ? note : null;

        /// <summary>Saves a player's note. An empty or blank one is removed.</summary>
        public static void Set(string steamId, string note)
        {
            if (string.IsNullOrWhiteSpace(note)) Mod.Settings.PlayerNotes.Remove(steamId);
            else Mod.Settings.PlayerNotes[steamId] = note.Trim();
            Mod.Settings.Save();
        }

        /// <summary>A text box with a player's note, for a menu's content. An edit is saved right away.</summary>
        public static string Box(string steamId) => MenuFramework.Menus.TextBox(Get(steamId), note => Set(steamId, note));
    }
}
