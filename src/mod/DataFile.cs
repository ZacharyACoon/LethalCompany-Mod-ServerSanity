using System;
using System.IO;

namespace ServerSanity
{
    /// <summary>
    /// The mod's files in BepInEx\config, next to the settings: mod_zacharyacoon_server-sanity_&lt;name&gt;.
    /// </summary>
    internal static class DataFile
    {
        public static string PathOf(string folder, string name) => Path.Combine(folder, "mod_" + Mod.ModName + "_" + name);

        /// <summary>The file's text; null if it isn't there yet.</summary>
        public static string Read(string path) => File.Exists(path) ? File.ReadAllText(path) : null;

        /// <summary>Adds to the end of the file, which is created if it isn't there.</summary>
        public static void Append(string path, string text)
        {
            try { File.AppendAllText(path, text); }
            catch (Exception e) { Mod.Log.LogError($"Could not write {path}: {e.Message}"); }
        }

        /// <summary>Through a second file, so a crash while writing doesn't leave half a file.</summary>
        public static void Write(string path, string text)
        {
            try
            {
                string tmp = path + ".tmp";
                File.WriteAllText(tmp, text);
                if (File.Exists(path)) File.Delete(path);
                File.Move(tmp, path);
            }
            catch (Exception e) { Mod.Log.LogError($"Could not write {path}: {e.Message}"); }
        }
    }
}
