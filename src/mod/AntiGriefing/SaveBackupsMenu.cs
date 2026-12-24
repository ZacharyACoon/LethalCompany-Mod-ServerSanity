using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace ServerSanity
{
    /// <summary>
    /// The Save Backups submenu of Anti-Grief, with a submenu for each save file:
    ///
    ///   Save Backups        File 1
    ///   > File 1            > 20261217141700 - Days: 3, Credits: 120
    ///   > File 2
    ///   > File 3
    ///
    /// A file's backups are newest first. A click puts that backup back in its file's slot, after backing up what is there
    /// now. Only in the start menu; in a game the backups are listed but dimmed.
    /// </summary>
    internal static class SaveBackupsMenu
    {
        private const string FileId = "save_backups_file:"; // and the save file's name, like LCSaveFile1

        public static void Open() =>
            MenuFramework.Menus.Open("Save Backups", "Restore save files.", Content, Click);

        private static string Content() =>
            string.Join("\n", SaveBackups.Files().Select(f => $"<link=\"{FileId}{f.file}\">{f.name}</link>"));

        private static void Click(string id)
        {
            if (!id.StartsWith(FileId)) return;
            string file = id.Substring(FileId.Length);
            foreach (var f in SaveBackups.Files())
                if (f.file == file) FileMenu.Open(f.name, f.file);
        }

        /// <summary>One save file's backups.</summary>
        private class FileMenu
        {
            private const string RestoreId = "restore_save_backup:"; // and the backup's index in backups

            private readonly string file;
            // Read when the menu is opened, and again after a restore: reading them means opening each file.
            private List<SaveBackups.Backup> backups;

            private FileMenu(string file) => this.file = file;

            public static void Open(string name, string file)
            {
                var menu = new FileMenu(file);
                menu.Read();
                MenuFramework.Menus.Open(name, "Click a backup to restore it from main menu.", menu.Content, menu.Click);
            }

            private void Read() => backups = SaveBackups.List(file).Select(SaveBackups.WithStats).ToList();

            private string Content()
            {
                bool readOnly = !SaveBackups.CanRestore;
                return string.Join("\n", backups.Select((b, i) => MenuFramework.Menus.Disabled(Line(b, i), readOnly))
                    .DefaultIfEmpty(RecentPlayersMenu.None));
            }

            private static string Line(SaveBackups.Backup backup, int i)
            {
                string time = backup.Time.ToString("yyyyMMddHHmmss", CultureInfo.InvariantCulture);
                return MenuFramework.Menus.Button($"{RestoreId}{i}", $"{time} - Days: {backup.Days}, Credits: {backup.Credits}"); // restores: a button (Zac)
            }

            private void Click(string id)
            {
                if (!id.StartsWith(RestoreId) || !int.TryParse(id.Substring(RestoreId.Length), out int i) || i < 0 || i >= backups.Count) return;
                if (!SaveBackups.Restore(file, backups[i].Path)) return;
                Read();
                MenuFramework.Menus.Refresh();
            }
        }
    }
}
