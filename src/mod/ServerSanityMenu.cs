using System;
using System.Linq;
using Unity.Netcode;

namespace ServerSanity
{
    /// <summary>The mod's entries in the framework's menu (the Esc menu, and Mods in the start menu): the recent players and the submenus. The framework starts each clickable line with "> ". All of it is for the host, except the recent players, Auto-Suit, choosing a spray paint color, overlapping furniture and most of Anti-Cheat; in someone else's game the submenus still open, with the host's options dimmed.</summary>
    internal static class ServerSanityMenu
    {
        // What a click on each line is called.
        private const string AllowJoinsId = "allow_joins_in_orbit";
        private const string FriendsOnlyLobbyId = "friends_only_lobby";
        private const string PublicLobbyId = "public_lobby";
        private const string FilterPlayersId = "filter_players";
        private const string BanListId = "ban_list";
        private const string FurnitureId = "host_only_furniture";
        private const string AllowListId = "furniture_allow_list";
        private const string ClipboardAndStickyNoteId = "furniture_include_clipboard_and_sticky_note";
        private const string LobbyId = "lobby";
        private const string FurniturePositionsId = "furniture_positions";
        private const string EverybodyDiesId = "everybody_dies";
        private const string LoseAllScrapId = "lose_all_scrap";
        private const string LoseNewScrapId = "lose_new_scrap";
        private const string KeepNewScrapId = "keep_new_scrap";
        private const string ResetDayId = "reset_day";
        private const string SprayPaintMenuId = "spray_paint_menu";
        private const string SprayPaintId = "spray_paint_color";
        private const string PurplePaintId = "spray_paint_purple";
        private const string GreenPaintId = "spray_paint_green";
        private const string RedPaintId = "spray_paint_red";
        private const string YellowPaintId = "spray_paint_yellow";
        private const string AutoSuitMenuId = "auto_suit_menu";
        private const string AutoSuitId = "auto_suit";
        internal const string SuitRowPrefix = "auto_suit_row:"; // and the suit's name
        private const string ResetDayNowId = "reset_day_now";
        private const string CancelVoteId = "cancel_vote_to_leave";
        private const string VoidDeathItemsId = "void_death_items_to_ship";
        private const string SaveBackupsId = "save_backups";
        private const string CheatDetectionId = "cheat_detection";
        private const string CheatLogToChatId = "cheat_detection_log_to_chat";
        private const string CheatBlockId = "cheat_detection_block";
        private const string CheatAutoKickId = "cheat_detection_auto_kick";
        private const string CheatAutoBanId = "cheat_detection_auto_ban";
        private const string AllowItemTeleportingId = "allow_item_teleporting";
        private const string SaveFurnitureId = "save_furniture_positions";
        private const string LoadFurnitureId = "load_furniture_positions";
        private const string AutoLoadFurnitureId = "auto_load_furniture_positions";
        private const string OverlapFurnitureId = "overlap_furniture";

        // A clock showing 3, for what turns itself off again. The menu's font has it; it has no hourglass or clock emoji.
        private const string Clock = "\u25F7";

        /// <summary>
        /// Adds the entries. The numbers are where they go between the game's: Invite Friends is 20, Settings 60,
        /// the Mod List 70 and Quit 80.
        /// </summary>
        public static void Add()
        {
            MenuFramework.Menus.AddEntry(Mod.Guid + ".recent_players", 10, RecentPlayersMenu.Content, RecentPlayersMenu.Click);
            AddSubmenu("quality_of_life", 30, "Quality of Life", "Fixes to common issues.", QualityOfLifeContent);
            AddSubmenu("anti_grief", 40, "Anti-Grief", "Help manage grief that players cause.", AntiGriefContent);
            AddSubmenu("anti_cheat", 50, "Anti-Cheat", "Help detect and manage cheats.", AntiCheatContent);
        }

        private static void AddSubmenu(string id, int priority, string title, string subtitle, Func<string> content) =>
            MenuFramework.Menus.AddEntry($"{Mod.Guid}.{id}", priority, () => Link(id, title),
                _ => MenuFramework.Menus.Open(title, subtitle, content, Click));

        /// <summary>The type of the lobby being hosted. Dimmed with neither chosen when there is none.</summary>
        private static string LobbyType()
        {
            bool has = LobbyListing.HasLobby;
            string friendsOnly = Radio(FriendsOnlyLobbyId, has && !LobbyListing.WantPublic, "Friends Only");
            string isPublic = Radio(PublicLobbyId, has && LobbyListing.WantPublic, "Public");
            return Dim($"{friendsOnly} / {isPublic}", !has);
        }

        private static string QualityOfLifeContent() => string.Join("\n",
            Link(LobbyId, "Lobby"),
            Link(FurniturePositionsId, "Furniture Positions"),
            Link(AutoSuitMenuId, "Auto-Suit"),
            Link(SprayPaintMenuId, "Spray Paint Color"),
            Link(EverybodyDiesId, "If Everybody Dies"));

        private static string EverybodyDiesContent() => ForHost(string.Join("\n",
            Choice(LoseAllScrapId, EverybodyDies.LoseAllScrap, "Lose all scrap on the ship. (Vanilla Default)"),
            Choice(LoseNewScrapId, EverybodyDies.LoseNewScrap, "Keep scrap from previous days."),
            Choice(KeepNewScrapId, EverybodyDies.KeepNewScrap, "Keep all scrap that made it to the ship."),
            Choice(ResetDayId, EverybodyDies.ResetDay, "Reset the day entirely.")));

        private static string LobbyContent() => string.Join("\n",
            ForHost(Checkbox(AllowJoinsId, Mod.Settings.AllowJoinsInOrbit, "Allow players to join in orbit.")),
            ForHost(LobbyType()),
            $"{ForHost(Checkbox(FilterPlayersId, Mod.Settings.FilterPlayers, "Filter Players."))} {Link(BanListId, "[Ban List]")}");

        private static string FurniturePositionsContent() => string.Join("\n",
            ForHost(FurnitureActions()),
            ForHost(Checkbox(ClipboardAndStickyNoteId, Mod.Settings.IncludeClipboardAndStickyNote, "Include the clipboard and sticky note.")),
            $"{ForHost(Checkbox(FurnitureId, Mod.Settings.HostOnlyFurniture, "Filter players."))} {Link(AllowListId, "[Allow List]")}",
            OverlapFurniture());

        // Opened from Quality of Life, like the Ban List from its line.
        private static void OpenLobby() =>
            MenuFramework.Menus.Open("Lobby", "Who can join.", LobbyContent, Click);

        private static void OpenFurniturePositions() =>
            MenuFramework.Menus.Open("Furniture Positions", "Where furniture goes, and who can move it.", FurniturePositionsContent, Click);

        private static void OpenAutoSuit()
        {
            AutoSuitDrag.Ensure();
            MenuFramework.Menus.Open("Auto-Suit", "What you wear when you join or respawn.", AutoSuitContent, Click);
        }

        private static void OpenEverybodyDies() =>
            MenuFramework.Menus.Open("If Everybody Dies", "What happens at the end of the day.", EverybodyDiesContent, Click);

        private static void OpenSprayPaint() =>
            MenuFramework.Menus.Open("Spray Paint Color", "Choose the spray paint color to be delivered at the next moon.", SprayPaintContent, Click);

        /// <summary>The checkbox is only for while hosting; the color can be chosen anywhere, also while it's unchecked. All of it is dimmed while hosting the weekly challenge moon.</summary>
        private static string SprayPaintContent()
        {
            bool challenge = LobbyListing.IsHost && SprayPaint.ChallengeMoon;
            string why = challenge ? " (challenge moon)" : "";
            string colors = string.Join("\n",
                Color(PurplePaintId, SprayPaintColor.Purple, "Purple"),
                Color(GreenPaintId, SprayPaintColor.Green, "Green"),
                Color(RedPaintId, SprayPaintColor.Red, "Red"),
                Color(YellowPaintId, SprayPaintColor.Yellow, "Yellow"));
            return MenuFramework.Menus.Disabled(Checkbox(SprayPaintId, Mod.Settings.SprayPaintColorEnabled, $"Next moon spray paint color:{why}"), !LobbyListing.IsHost || challenge) +
                "\n" + MenuFramework.Menus.Disabled(MenuFramework.Menus.Indent(colors), challenge);
        }

        /// <summary>
        /// The suits, the first choice first, each a line to drag up or down (<see cref="AutoSuitDrag"/>), with an arrow for
        /// where it can go. Never dimmed: the order can be changed in the start menu and in any game, also while the checkbox is off.
        /// </summary>
        private static string AutoSuitContent()
        {
            var names = AutoSuit.Names();
            string suits = string.Join("\n", names.Select((name, i) =>
                MenuFramework.Menus.Line(SuitRowPrefix + name, $"{SuitArrow(i, names.Count)} {name}")));
            return Checkbox(AutoSuitId, Mod.Settings.AutoSuitEnabled, "Automatically put the first available suit in order of preference.") +
                "\n" + MenuFramework.Menus.Indent(suits);
        }

        /// <summary>Down for the first, up for the last, both ways between. None when it's the only one.</summary>
        private static string SuitArrow(int i, int count) =>
            count < 2 ? " " : i == 0 ? "\u2193" : i == count - 1 ? "\u2191" : "\u2195";

        private static string AntiGriefContent() => string.Join("\n",
            ForHost(string.Join("\n",
                ResetDayNow(),
                CancelVote(),
                Checkbox(VoidDeathItemsId, Mod.Settings.VoidDeathItemsToShip, "Company void death items move back to ship."))),
            "",
            Link(SaveBackupsId, "Save Backups"));

        /// <summary>Also for in someone else's game, except the bans.</summary>
        private static string AntiCheatContent()
        {
            bool off = !Mod.Settings.CheatDetection;
            return string.Join("\n",
                Checkbox(CheatDetectionId, Mod.Settings.CheatDetection, "Enable cheat detection."),
                MenuFramework.Menus.Disabled(Checkbox(CheatLogToChatId, Mod.Settings.CheatDetectionLogToChat, "Log detections to my chat."), off),
                MenuFramework.Menus.Disabled(Checkbox(CheatBlockId, Mod.Settings.CheatDetectionBlock, "Block detected actions."), off || InSomeoneElsesGame),
                MenuFramework.Menus.Disabled(Checkbox(CheatAutoKickId, Mod.Settings.CheatDetectionAutoKick, "Automatically kick on detections."),
                    off || InSomeoneElsesGame),
                MenuFramework.Menus.Disabled(Checkbox(CheatAutoBanId, Mod.Settings.CheatDetectionAutoBan, "Automatically ban on detections."),
                    off || InSomeoneElsesGame),
                MenuFramework.Menus.Disabled(Checkbox(AllowItemTeleportingId, Mod.Settings.AllowItemTeleporting,
                    "Allow item teleporting/sorting in orbit and company."), off),
                "",
                DetectionLog.Content());
        }

        private static string Link(string id, string label) => $"<link=\"{id}\">{label}</link>";

        /// <summary>Dimmed while in someone else's game, where it would do nothing. Links to submenus stay outside it, so they can still be browsed.</summary>
        private static string ForHost(string text) => MenuFramework.Menus.Disabled(text, InSomeoneElsesGame);

        // Not just "not the host": in the start menu there is no game yet, and the settings can be changed there.
        private static bool InSomeoneElsesGame =>
            NetworkManager.Singleton != null && NetworkManager.Singleton.IsClient && !NetworkManager.Singleton.IsHost;

        /// <summary>Clickable while landed on a moon, dimmed otherwise. Doesn't depend on what is chosen in "If Everybody Dies".</summary>
        private static string ResetDayNow()
        {
            bool can = ResetDay.CanResetNow;
            string why = can || InSomeoneElsesGame ? "" : ResetDay.Landed ? " (not on this moon)" : " (not landed)";
            return Dim($"<link=\"{ResetDayNowId}\">Reset the day now.{why}</link>", !can);
        }

        /// <summary>Clickable while there is a vote to cancel, dimmed otherwise.</summary>
        private static string CancelVote()
        {
            bool can = VoteToLeave.CanCancel;
            string why = can || InSomeoneElsesGame ? "" : " (not voted)";
            return Dim($"<link=\"{CancelVoteId}\">Cancel vote to leave.{why}</link>", !can);
        }

        private static string FurnitureActions()
        {
            string save = Dim($"<link=\"{SaveFurnitureId}\">Save</link>", !FurniturePositions.HasUnsaved);
            string load = Dim($"<link=\"{LoadFurnitureId}\">Load</link>", !FurniturePositions.HasUnloaded);
            return $"{save} / {load} / {Checkbox(AutoLoadFurnitureId, Mod.Settings.AutoLoadFurniturePositions, "Auto Load")}";
        }

        /// <summary>Until the next lever pull, also in someone else's game. Dimmed in the start menu, since it starts unchecked in every game.</summary>
        private static string OverlapFurniture() =>
            MenuFramework.Menus.Disabled(Checkbox(OverlapFurnitureId, FurnitureOverlap.On, "Temporarily allow overlapping furniture.", Clock), !FurnitureOverlap.InGame);

        // In someone else's game ForHost dims everything around it, and dimming a part again would end that early.
        private static string Dim(string text, bool dim) => MenuFramework.Menus.Disabled(text, dim && !InSomeoneElsesGame);

        private static string Checkbox(string id, bool on, string label, string mark = "x") =>
            $"<link=\"{id}\">[{(on ? mark : " ")}] {label}</link>";

        /// <summary>One of the "If Everybody Dies" options.</summary>
        private static string Choice(string id, EverybodyDies choice, string label) =>
            Radio(id, Mod.Settings.EverybodyDiesChoice == choice, label);

        private static string Color(string id, SprayPaintColor color, string label) =>
            Radio(id, Mod.Settings.SprayPaintColor == color, label);

        /// <summary>Like a checkbox with round marks, for options of which one is chosen.</summary>
        private static string Radio(string id, bool on, string label) =>
            $"<link=\"{id}\">({(on ? "*" : " ")}) {label}</link>";

        private static void Choose(EverybodyDies choice)
        {
            Mod.Settings.EverybodyDiesChoice = choice;
            Mod.Settings.Save();
        }

        private static void Choose(SprayPaintColor color)
        {
            Mod.Settings.SprayPaintColor = color;
            Mod.Settings.Save();
        }

        /// <summary>Only for this lobby, never saved.</summary>
        private static void ChooseLobbyType(bool isPublic)
        {
            if (LobbyListing.WantPublic == isPublic) return;
            LobbyListing.WantPublic = isPublic;
            LobbyListing.SettingClicked();
        }

        private static void Click(string id)
        {
            switch (id)
            {
                case AllowJoinsId:
                    Mod.Settings.AllowJoinsInOrbit = !Mod.Settings.AllowJoinsInOrbit;
                    Mod.Settings.Save();
                    LobbyListing.SettingClicked();
                    break;
                case FriendsOnlyLobbyId:
                    ChooseLobbyType(false);
                    break;
                case PublicLobbyId:
                    ChooseLobbyType(true);
                    break;
                case FilterPlayersId:
                    Mod.Settings.FilterPlayers = !Mod.Settings.FilterPlayers;
                    Mod.Settings.Save();
                    break;
                case BanListId:
                    BanListMenu.Open();
                    break;
                case FurnitureId:
                    Mod.Settings.HostOnlyFurniture = !Mod.Settings.HostOnlyFurniture;
                    Mod.Settings.Save();
                    break;
                case AllowListId:
                    PlayerListMenu.OpenFurnitureAllowList();
                    break;
                case ClipboardAndStickyNoteId:
                    Mod.Settings.IncludeClipboardAndStickyNote = !Mod.Settings.IncludeClipboardAndStickyNote;
                    Mod.Settings.Save();
                    break;
                case LobbyId:
                    OpenLobby();
                    break;
                case FurniturePositionsId:
                    OpenFurniturePositions();
                    break;
                case EverybodyDiesId:
                    OpenEverybodyDies();
                    break;
                case LoseAllScrapId:
                    Choose(EverybodyDies.LoseAllScrap);
                    break;
                case LoseNewScrapId:
                    Choose(EverybodyDies.LoseNewScrap);
                    break;
                case KeepNewScrapId:
                    Choose(EverybodyDies.KeepNewScrap);
                    break;
                case ResetDayId:
                    Choose(EverybodyDies.ResetDay);
                    break;
                case SprayPaintMenuId:
                    OpenSprayPaint();
                    break;
                case SprayPaintId:
                    Mod.Settings.SprayPaintColorEnabled = !Mod.Settings.SprayPaintColorEnabled;
                    Mod.Settings.Save();
                    break;
                case PurplePaintId:
                    Choose(SprayPaintColor.Purple);
                    break;
                case GreenPaintId:
                    Choose(SprayPaintColor.Green);
                    break;
                case RedPaintId:
                    Choose(SprayPaintColor.Red);
                    break;
                case YellowPaintId:
                    Choose(SprayPaintColor.Yellow);
                    break;
                case AutoSuitMenuId:
                    OpenAutoSuit();
                    break;
                case AutoSuitId:
                    Mod.Settings.AutoSuitEnabled = !Mod.Settings.AutoSuitEnabled;
                    Mod.Settings.Save();
                    AutoSuit.Wear(); // nothing when just turned off
                    break;
                case string row when row.StartsWith(SuitRowPrefix, StringComparison.Ordinal):
                    break; // a suit is dragged, not clicked
                case ResetDayNowId:
                    ResetDay.ResetNow();
                    break;
                case CancelVoteId:
                    VoteToLeave.Cancel();
                    break;
                case VoidDeathItemsId:
                    Mod.Settings.VoidDeathItemsToShip = !Mod.Settings.VoidDeathItemsToShip;
                    Mod.Settings.Save();
                    break;
                case SaveBackupsId:
                    SaveBackupsMenu.Open();
                    break;
                case CheatDetectionId:
                    Mod.Settings.CheatDetection = !Mod.Settings.CheatDetection;
                    Mod.Settings.Save();
                    break;
                case CheatLogToChatId:
                    Mod.Settings.CheatDetectionLogToChat = !Mod.Settings.CheatDetectionLogToChat;
                    Mod.Settings.Save();
                    break;
                case CheatBlockId:
                    Mod.Settings.CheatDetectionBlock = !Mod.Settings.CheatDetectionBlock;
                    Mod.Settings.Save();
                    break;
                case CheatAutoKickId:
                    Mod.Settings.CheatDetectionAutoKick = !Mod.Settings.CheatDetectionAutoKick;
                    Mod.Settings.Save();
                    break;
                case CheatAutoBanId:
                    Mod.Settings.CheatDetectionAutoBan = !Mod.Settings.CheatDetectionAutoBan;
                    Mod.Settings.Save();
                    break;
                case AllowItemTeleportingId:
                    Mod.Settings.AllowItemTeleporting = !Mod.Settings.AllowItemTeleporting;
                    Mod.Settings.Save();
                    break;
                case SaveFurnitureId:
                    FurniturePositions.Save();
                    break;
                case LoadFurnitureId:
                    FurniturePositions.Load();
                    break;
                case AutoLoadFurnitureId:
                    Mod.Settings.AutoLoadFurniturePositions = !Mod.Settings.AutoLoadFurniturePositions;
                    Mod.Settings.Save();
                    break;
                case OverlapFurnitureId:
                    FurnitureOverlap.Toggle();
                    break;
            }
        }
    }
}
