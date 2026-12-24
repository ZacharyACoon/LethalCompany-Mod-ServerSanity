using BepInEx;

namespace ServerSanity
{
    /// <summary>BepInEx entry point.</summary>
    [BepInPlugin(Mod.Guid, Mod.Name, ModVersion.Numeric)] // BepInEx needs plain X.Y.Z
    [BepInDependency("zacharyacoon.vanillacompatible", BepInDependency.DependencyFlags.SoftDependency)] // optional: load after it if present
    [BepInDependency(MenuFramework.Mod.Guid)]
    public class Plugin : BaseUnityPlugin
    {
        private void Awake()
        {
            Mod.Log = Logger;
            Mod.Settings = Settings.Load(Paths.ConfigPath);
            Mod.RecentPlayers = new RecentPlayersStore(Paths.ConfigPath);
            DetectionLog.Load(Paths.ConfigPath);
            PlayerList.Init();
            Mod.Init();
            ServerSanityMenu.Add();
            RefocusClick.Init();
        }
    }
}
