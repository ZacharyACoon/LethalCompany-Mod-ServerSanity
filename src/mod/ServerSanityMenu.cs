using System;
using System.Linq;
using Unity.Netcode;

namespace ServerSanity
{
    /// <summary>The mod's entries in the framework's menu (the Esc menu, and Mods in the start menu): the recent players and the submenus. The framework starts each clickable line with "> ". All of it is for the host, except the recent players, Auto-Suit, overlapping furniture, stopping sounds and most of Anti-Cheat; in someone else's game the submenus still open, with the host's options dimmed.</summary>
    internal static class ServerSanityMenu
    {
        // What a click on each line is called.
        private const string AllowJoinsId = "allow_joins_in_orbit";
        private const string FriendsOnlyLobbyId = "friends_only_lobby";
        private const string PublicLobbyId = "public_lobby";
        private const string FilterPlayersId = "filter_players";
        private const string BanListId = "ban_list";
        private const string ApproveStoreId = "require_approval_store";
        private const string ApproveMoonId = "require_approval_moon";
        private const string ApproveLeverId = "require_approval_lever";
        private const string ApproveMagnetId = "require_approval_magnet";
        private const string NotifyHostId = "notify_host";
        private const string ApproveFurnitureId = "require_approval_furniture";
        private const string TrustListId = "trust_list";
        private const string ApproveLandId = "require_approval_land";
        private const string ApproveTakeOffId = "require_approval_take_off";
        private const string AllowTakeOffAfter9Id = "allow_take_off_after_9am";
        private const string AllowCompanyOnDeadlineId = "allow_company_on_deadline";
        private const string AllowLandAtCompanyId = "allow_land_at_company";
        private const string AllowLandAfterMoonApprovalId = "allow_land_after_moon_approval";
        private const string HostApprovalMenuId = "host_approval_menu";
        private const string LobbyId = "lobby";
        private const string EverybodyDiesId = "everybody_dies";
        private const string LoseAllScrapId = "lose_all_scrap";
        private const string KeepScrapId = "keep_scrap";
        private const string LoseNewScrapId = "lose_new_scrap";
        private const string KeepNewScrapId = "keep_new_scrap";
        private const string ResetDayId = "reset_day";
        private const string AutoSuitMenuId = "auto_suit_menu";
        private const string AutoSuitId = "auto_suit";
        internal const string SuitRowPrefix = "auto_suit_row:"; // and the suit's name
        private const string ResetDayNowId = "reset_day_now";
        private const string CancelVoteId = "cancel_vote_to_leave";
        private const string VoidDeathItemsId = "void_death_items_to_ship";
        private const string KeepScrapInShipId = "keep_scrap_in_ship";
        private const string ClearSprayPaintId = "clear_spray_paint";
        private const string StopSoundsId = "stop_sounds";
        private const string SaveBackupsId = "save_backups";
        private const string CheatOffId = "cheat_detection_off_this_lobby";
        private const string CheatLogToChatId = "cheat_detection_log_to_chat";
        private const string CheatBlockId = "cheat_detection_block";
        private const string CheatAutoKickId = "cheat_detection_auto_kick";
        private const string CheatAutoBanId = "cheat_detection_auto_ban";
        private const string AllowItemTeleportingId = "allow_item_teleporting";
        private const string SaveFurnitureId = "save_furniture_positions";
        private const string LoadFurnitureId = "load_furniture_positions";
        private const string AutoLoadFurnitureId = "auto_load_furniture_positions";
        private const string SaveScrapId = "save_scrap_pile";
        private const string AutoPileScrapId = "auto_pile_scrap";
        private const string SaveToolsId = "save_tool_pile";
        private const string LoadToolsId = "load_tool_piles";
        private const string AutoPileToolsId = "auto_pile_tools";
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
            Link(AutoSuitMenuId, "Auto-Suit"),
            Link(EverybodyDiesId, "If Everybody Dies"),
            "",
            FurnitureActions(),
            "",
            ToolPiles(),
            "",
            ScrapPile());

        /// <summary>Zac's layout. The two options under "Keep scrap:" are dimmed while it isn't chosen.</summary>
        private static string EverybodyDiesContent()
        {
            var s = Mod.Settings;
            string Keep(string id, EverybodyDies choice, string label) =>
                Dim(MenuFramework.Menus.Indent(Radio(id, s.KeepScrapChoice == choice, label)), !s.KeepsScrap);
            return ForHost(string.Join("\n",
                Radio(LoseAllScrapId, s.EverybodyDiesChoice == EverybodyDies.LoseAllScrap, "Lose all scrap. (Vanilla Default)"),
                Radio(KeepScrapId, s.KeepsScrap, "Keep scrap:"),
                Keep(LoseNewScrapId, EverybodyDies.LoseNewScrap, "from previous days."),
                Keep(KeepNewScrapId, EverybodyDies.KeepNewScrap, "on ship."),
                Radio(ResetDayId, s.EverybodyDiesChoice == EverybodyDies.ResetDay, "Reset the day entirely.")));
        }

        private static string LobbyContent() => string.Join("\n",
            ForHost(Checkbox(AllowJoinsId, Mod.Settings.AllowJoinsInOrbit, "Allow players to join in orbit.")),
            ForHost(LobbyType()),
            $"{ForHost(Checkbox(FilterPlayersId, Mod.Settings.FilterPlayers, "Filter Players."))} {MenuFramework.Menus.Submenu(BanListId, "Ban List")}");

        // Opened from Quality of Life, like the Ban List from its line.
        private static void OpenHostApproval() =>
            MenuFramework.Menus.Open("Require Host Approval", "What players need the host's approval or trust for.", HostApprovalContent, Click);

        /// <summary>Zac's layout. Under an unticked option, its own options are dimmed: they don't apply.</summary>
        private static string HostApprovalContent()
        {
            var s = Mod.Settings;
            string Indent(string text, int levels) => MenuFramework.Menus.Indent(text, levels);
            return string.Join("\n",
                ForHost(string.Join("\n",
                    "Require the host's approval or trust to:",
                    Indent(Checkbox(ApproveLeverId, s.RequireApprovalLever, "flip lever."), 1),
                    // Each line dimmed on its own: dimming inside a dimmed part would end it early. Under an unticked option, its own
                    // show unticked too (Zac); their settings are kept.
                    Dim(Indent(Checkbox(ApproveLandId, s.RequireApprovalLever && s.RequireApprovalLand, "to land."), 2), !s.RequireApprovalLever),
                    Dim(Indent(Checkbox(AllowLandAtCompanyId, s.RequireApprovalLever && s.RequireApprovalLand && s.AllowLandAtCompany, "but allow at company."), 3), !s.RequireApprovalLever || !s.RequireApprovalLand),
                    Dim(Indent(Checkbox(AllowLandAfterMoonApprovalId, s.RequireApprovalLever && s.RequireApprovalLand && s.AllowLandAfterMoonApproval, "but allow if just allowed to change moons."), 3), !s.RequireApprovalLever || !s.RequireApprovalLand),
                    Dim(Indent(Checkbox(ApproveTakeOffId, s.RequireApprovalLever && s.RequireApprovalTakeOff, "to take off."), 2), !s.RequireApprovalLever),
                    Dim(Indent(Checkbox(AllowTakeOffAfter9Id, s.RequireApprovalLever && s.RequireApprovalTakeOff && s.AllowTakeOffAfter9, "but allow after 9am, if everybody (alive) is back on ship."), 3),
                        !s.RequireApprovalLever || !s.RequireApprovalTakeOff),
                    Indent(Checkbox(ApproveMoonId, s.RequireApprovalMoon, "change moons."), 1),
                    Dim(Indent(Checkbox(AllowCompanyOnDeadlineId, s.RequireApprovalMoon && s.AllowCompanyOnDeadline, "but allow to company on deadline."), 2), !s.RequireApprovalMoon),
                    Indent(Checkbox(ApproveStoreId, s.RequireApprovalStore, "buy from the store."), 1),
                    Indent(Checkbox(ApproveFurnitureId, s.RequireApprovalFurniture, "move furniture."), 1),
                    Indent(Checkbox(ApproveMagnetId, s.RequireApprovalMagnet, "detach the cruiser."), 1))),
                "",
                Link(TrustListId, "Manage Trusts"));
        }

        private static void OpenLobby() =>
            MenuFramework.Menus.Open("Lobby", "Who can join.", LobbyContent, Click);

        private static void OpenAutoSuit()
        {
            AutoSuitDrag.Ensure();
            MenuFramework.Menus.Open("Auto-Suit", "What you wear when you join or respawn.", AutoSuitContent, Click);
        }

        private static void OpenEverybodyDies() =>
            MenuFramework.Menus.Open("If Everybody Dies", "What happens at the end of the day.", EverybodyDiesContent, Click);


        /// <summary>
        /// The suits, the first choice first, each a line to drag up or down (<see cref="AutoSuitDrag"/>), with an arrow for
        /// where it can go. Never dimmed: the order can be changed in the start menu and in any game, also while the checkbox is off.
        /// </summary>
        private static string AutoSuitContent()
        {
            var names = AutoSuit.Names();
            string suits = string.Join("\n", names.Select((name, i) =>
                MenuFramework.Menus.Line(SuitRowPrefix + name, $"{SuitArrow(i, names.Count)} {name}")));
            return Checkbox(AutoSuitId, Mod.Settings.AutoSuitEnabled, "Auto suit up in order of available preference.") +
                "\n" + MenuFramework.Menus.Indent(suits);
        }

        /// <summary>Down for the first, up for the last, both ways between. None when it's the only one.</summary>
        private static string SuitArrow(int i, int count) =>
            count < 2 ? " " : i == 0 ? "\u2193" : i == count - 1 ? "\u2191" : "\u2195";

        private static string AntiGriefContent() => string.Join("\n",
            ForHost(string.Join("\n",
                ResetDayNow(),
                CancelVote(),
                ClearPaint())),
            StopAllSounds(),
            "",
            Link(HostApprovalMenuId, "Require Host Approval"),
            ForHost(string.Join("\n",
                Checkbox(NotifyHostId, Mod.Settings.NotifyHost, "Notify when players perform major actions."),
                Checkbox(KeepScrapInShipId, Mod.Settings.KeepScrapInShip, "Prevent removing scrap from ship. (except at company)"),
                Checkbox(VoidDeathItemsId, Mod.Settings.VoidDeathItemsToShip, "Company void death items move back to ship."))),
            "",
            Link(SaveBackupsId, "Save Backups"));

        /// <summary>Also for in someone else's game, except the bans.</summary>
        private static string AntiCheatContent()
        {
            return string.Join("\n",
                // Zac: [ ], then the clock for this lobby only, then x for good.
                Checkbox(CheatOffId, Detections.Off, "Disable", Mod.Settings.CheatDetectionDisabled ? "x" : Clock),
                Checkbox(CheatLogToChatId, Mod.Settings.CheatDetectionLogToChat, "Log detections to my chat."),
                MenuFramework.Menus.Disabled(Checkbox(CheatBlockId, Mod.Settings.CheatDetectionBlock, "Attempt to block invalid actions."), InSomeoneElsesGame),
                MenuFramework.Menus.Disabled(Checkbox(CheatAutoKickId, Mod.Settings.CheatDetectionAutoKick, $"Kick after {Mod.Settings.CheatDetectionKickBanDetections} detections in {Mod.Settings.CheatDetectionKickBanSeconds:0.#} seconds."),
                    InSomeoneElsesGame),
                MenuFramework.Menus.Disabled(Checkbox(CheatAutoBanId, Mod.Settings.CheatDetectionAutoBan, $"Ban after {Mod.Settings.CheatDetectionKickBanDetections} detections in {Mod.Settings.CheatDetectionKickBanSeconds:0.#} seconds."),
                    InSomeoneElsesGame),
                Checkbox(AllowItemTeleportingId, Mod.Settings.AllowItemTeleporting,
                    "Allow item teleporting/sorting in orbit and company."),
                "",
                DetectionLog.Content());
        }

        private static string Link(string id, string label) => $"<link=\"{id}\">{label}</link>";

        /// <summary>A button that does something, rather than opening a menu: the framework puts it in brackets (Zac).</summary>
        private static string Button(string id, string label) => MenuFramework.Menus.Button(id, label);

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
            return Dim(Button(ResetDayNowId, "Reset the day now.") + why, !can);
        }

        /// <summary>Clickable while there is a vote to cancel, dimmed otherwise.</summary>
        private static string CancelVote()
        {
            bool can = VoteToLeave.CanCancel;
            string why = can || InSomeoneElsesGame ? "" : " (not voted)";
            return Dim(Button(CancelVoteId, "Cancel vote to leave.") + why, !can);
        }

        /// <summary>Clickable while hosting a game, dimmed otherwise and while it's being done.</summary>
        private static string ClearPaint()
        {
            bool can = ClearSprayPaint.InGame && !ClearSprayPaint.Busy;
            string why = can || InSomeoneElsesGame ? "" : ClearSprayPaint.Busy ? " (clearing)" : ""; // not in a game: only dimmed (Zac)
            return Dim(Button(ClearSprayPaintId, "Clear all spray paint.") + why, !can);
        }

        /// <summary>Clickable in any game, also someone else's: it's only for this player.</summary>
        private static string StopAllSounds() =>
            MenuFramework.Menus.Disabled(Button(StopSoundsId, "Stop stuck sounds for me."), !StopSounds.InGame);

        private static string FurnitureActions()
        {
            string forHost = ForHost(string.Join("\n",
                Dim(Button(SaveFurnitureId, "Save"), !FurniturePositions.HasUnsaved),
                Dim(Button(LoadFurnitureId, "Load"), !FurniturePositions.HasUnloaded),
                Checkbox(AutoLoadFurnitureId, Mod.Settings.AutoLoadFurniturePositions, "Auto-Load")));
            // Never dimmed as a whole: overlapping is also for in someone else's game.
            return "Furniture Positions\n" + MenuFramework.Menus.Indent(forHost + "\n" + OverlapFurniture());
        }

        private static string ScrapPile() => ForHost("Scrap Pile\n" + MenuFramework.Menus.Indent(string.Join("\n",
            Dim(Button(SaveScrapId, "Save last placed scrap position."), !Piles.HasUnsavedScrap),
            Checkbox(AutoPileScrapId, Mod.Settings.AutoPileScrap, "Auto-Pile"))));

        private static string ToolPiles()
        {
            string lines = string.Join("\n",
                Dim(Button(SaveToolsId, "Save last placed tool type pile position."), !Piles.HasUnsavedTool),
                Dim(Button(LoadToolsId, "Load"), !Piles.HasUnloaded),
                Checkbox(AutoPileToolsId, Mod.Settings.AutoPileTools, "Auto-Pile"));
            return ForHost("Tool Piles\n" + MenuFramework.Menus.Indent(lines));
        }

        /// <summary>Until the next lever pull, also in someone else's game. Dimmed in the start menu, since it starts unchecked in every game.</summary>
        private static string OverlapFurniture() =>
            MenuFramework.Menus.Disabled(Checkbox(OverlapFurnitureId, FurnitureOverlap.On, "Temporarily allow overlap.", Clock), !FurnitureOverlap.InGame);

        // In someone else's game ForHost dims everything around it, and dimming a part again would end that early.
        private static string Dim(string text, bool dim) => MenuFramework.Menus.Disabled(text, dim && !InSomeoneElsesGame);

        private static string Checkbox(string id, bool on, string label, string mark = "x") =>
            $"<link=\"{id}\">[{(on ? mark : " ")}] {label}</link>";

        /// <summary>Like a checkbox with round marks, for options of which one is chosen.</summary>
        private static string Radio(string id, bool on, string label) =>
            $"<link=\"{id}\">({(on ? "*" : " ")}) {label}</link>";

        private static void Choose(EverybodyDies choice)
        {
            Mod.Settings.EverybodyDiesChoice = choice;
            if (Mod.Settings.KeepsScrap) Mod.Settings.LastKeepScrapChoice = choice;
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
                case ApproveStoreId:
                    Mod.Settings.RequireApprovalStore = !Mod.Settings.RequireApprovalStore;
                    Mod.Settings.Save();
                    break;
                case ApproveMoonId:
                    Mod.Settings.RequireApprovalMoon = !Mod.Settings.RequireApprovalMoon;
                    Mod.Settings.Save();
                    break;
                case ApproveLeverId:
                    Mod.Settings.RequireApprovalLever = !Mod.Settings.RequireApprovalLever;
                    Mod.Settings.Save();
                    break;
                case ApproveMagnetId:
                    Mod.Settings.RequireApprovalMagnet = !Mod.Settings.RequireApprovalMagnet;
                    Mod.Settings.Save();
                    break;
                case NotifyHostId:
                    Mod.Settings.NotifyHost = !Mod.Settings.NotifyHost;
                    Mod.Settings.Save();
                    break;
                case ApproveFurnitureId:
                    Mod.Settings.RequireApprovalFurniture = !Mod.Settings.RequireApprovalFurniture;
                    Mod.Settings.Save();
                    break;
                case HostApprovalMenuId:
                    OpenHostApproval();
                    break;
                case ApproveLandId:
                    Mod.Settings.RequireApprovalLand = !Mod.Settings.RequireApprovalLand;
                    Mod.Settings.Save();
                    break;
                case ApproveTakeOffId:
                    Mod.Settings.RequireApprovalTakeOff = !Mod.Settings.RequireApprovalTakeOff;
                    Mod.Settings.Save();
                    break;
                case AllowTakeOffAfter9Id:
                    Mod.Settings.AllowTakeOffAfter9 = !Mod.Settings.AllowTakeOffAfter9;
                    Mod.Settings.Save();
                    break;
                case AllowLandAfterMoonApprovalId:
                    Mod.Settings.AllowLandAfterMoonApproval = !Mod.Settings.AllowLandAfterMoonApproval;
                    Mod.Settings.Save();
                    break;
                case AllowLandAtCompanyId:
                    Mod.Settings.AllowLandAtCompany = !Mod.Settings.AllowLandAtCompany;
                    Mod.Settings.Save();
                    break;
                case AllowCompanyOnDeadlineId:
                    Mod.Settings.AllowCompanyOnDeadline = !Mod.Settings.AllowCompanyOnDeadline;
                    Mod.Settings.Save();
                    break;
                case TrustListId:
                    TrustListMenu.Open();
                    break;
                case LobbyId:
                    OpenLobby();
                    break;
                case EverybodyDiesId:
                    OpenEverybodyDies();
                    break;
                case LoseAllScrapId:
                    Choose(EverybodyDies.LoseAllScrap);
                    break;
                case KeepScrapId:
                    Choose(Mod.Settings.KeepScrapChoice);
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
                case ClearSprayPaintId:
                    ClearSprayPaint.Clear();
                    break;
                case StopSoundsId:
                    StopSounds.Stop();
                    break;
                case KeepScrapInShipId:
                    Mod.Settings.KeepScrapInShip = !Mod.Settings.KeepScrapInShip;
                    Mod.Settings.Save();
                    break;
                case VoidDeathItemsId:
                    Mod.Settings.VoidDeathItemsToShip = !Mod.Settings.VoidDeathItemsToShip;
                    Mod.Settings.Save();
                    break;
                case SaveBackupsId:
                    SaveBackupsMenu.Open();
                    break;
                case CheatOffId:
                    if (Mod.Settings.CheatDetectionDisabled)
                    {
                        Mod.Settings.CheatDetectionDisabled = false;
                        Detections.OffThisLobby = false;
                        Mod.Settings.Save();
                    }
                    else if (Detections.OffThisLobby)
                    {
                        Mod.Settings.CheatDetectionDisabled = true;
                        Mod.Settings.Save();
                    }
                    else Detections.OffThisLobby = true; // never saved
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
                case SaveToolsId:
                    Piles.SaveTool();
                    break;
                case LoadToolsId:
                    Piles.Load();
                    break;
                case SaveScrapId:
                    Piles.SaveScrap();
                    break;
                case AutoPileScrapId:
                    Mod.Settings.AutoPileScrap = !Mod.Settings.AutoPileScrap;
                    Mod.Settings.Save();
                    if (Mod.Settings.AutoPileScrap) Piles.AutoPileTurnedOn(true);
                    break;
                case AutoPileToolsId:
                    Mod.Settings.AutoPileTools = !Mod.Settings.AutoPileTools;
                    Mod.Settings.Save();
                    if (Mod.Settings.AutoPileTools) Piles.AutoPileTurnedOn(false);
                    break;
                case OverlapFurnitureId:
                    FurnitureOverlap.Toggle();
                    break;
            }
        }
    }
}
