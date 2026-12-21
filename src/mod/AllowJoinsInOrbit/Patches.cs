using System;
using System.Collections;
using HarmonyLib;
using Unity.Netcode;
using UnityEngine;

namespace ServerSanity
{
    // Host only: other players don't need (or use) this mod.
    // Core rule: while the ship is in orbit and a slot is free, the lobby is listed and joinable. Otherwise it isn't.
    // A mission runs from the lever pull (StartOfRound.StartGame) until the ship is back in orbit
    // (StartOfRound.SetShipReadyToLand); the lobby is hidden and joins are rejected in that time. (The game's join
    // message resets every other player's ship monitor to "Orbiting", which a host-only mod can't undo.)
    //
    // Method names are checked against LethalCompany.GameLibs.Steam 81.0.5 (signatures only);
    // what the game's methods do inside is assumed from earlier game versions and LateCompany, so test in game.

    /// <summary>Single place that decides whether the lobby is listed/joinable.</summary>
    internal static class LobbyListing
    {
        internal static bool IsHost => NetworkManager.Singleton != null && NetworkManager.Singleton.IsHost;

        // Clicking the setting on and off shouldn't spam Steam: it takes effect once it has been left alone for a second,
        // and at most every 5 seconds. allowInOrbit and publicLobby are the values in effect; the menu shows what was clicked.
        private const float QuietSeconds = 1f;
        private const float SecondsBetweenChanges = 5f;
        private static bool allowInOrbit;
        private static bool publicLobby;
        internal static bool? LastOpen; // only to log changes
        private static float changedAt = -SecondsBetweenChanges;
        private static Coroutine waiting;

        /// <summary>True while hosting a Steam lobby (not LAN).</summary>
        internal static bool HasLobby => IsHost && GameNetworkManager.Instance != null && GameNetworkManager.Instance.currentLobby.HasValue;

        /// <summary>
        /// The "Friends Only / Public" choice in the Lobby menu. This is the game's own record of what was chosen when hosting this lobby: only in
        /// memory, and replaced the next time a game is hosted.
        /// </summary>
        internal static bool WantPublic
        {
            get => GameNetworkManager.Instance?.lobbyHostSettings?.isLobbyPublic ?? false;
            set { if (GameNetworkManager.Instance?.lobbyHostSettings != null) GameNetworkManager.Instance.lobbyHostSettings.isLobbyPublic = value; }
        }

        /// <summary>
        /// The only place that changes the lobby's type, and only after the other type was clicked. Whether the lobby can be
        /// joined is separate (CanJoinNow): the type must not change with it, or Steam may stop listing the lobby.
        /// </summary>
        private static void UsePublicSetting()
        {
            if (!HasLobby || publicLobby == WantPublic) return;
            Steamworks.Data.Lobby lobby = GameNetworkManager.Instance.currentLobby.Value;
            if (WantPublic ? lobby.SetPublic() : lobby.SetFriendsOnly()) publicLobby = WantPublic;
            else
            {
                Mod.Log.LogWarning("Steam refused to change the lobby's type.");
                WantPublic = publicLobby; // so the menu shows what the lobby is
            }
            Mod.Log.LogInfo($"Lobby type: {(publicLobby ? "public" : "friends only")}.");
        }

        /// <summary>A new ship: no click is waiting and no lobby depends on the old value.</summary>
        internal static void UseSettingNow()
        {
            waiting = null;
            allowInOrbit = Mod.Settings.AllowJoinsInOrbit;
            publicLobby = WantPublic; // the game has just created the lobby like this
            LastOpen = null;
        }

        internal static void SettingClicked()
        {
            StartOfRound round = StartOfRound.Instance;
            if (round == null) return; // start menu: the next ship reads it
            if (waiting != null) round.StopCoroutine(waiting); // every click starts the wait again
            waiting = round.StartCoroutine(UseSettingLater());
        }

        private static IEnumerator UseSettingLater()
        {
            yield return new WaitForSecondsRealtime(Mathf.Max(QuietSeconds, changedAt + SecondsBetweenChanges - Time.realtimeSinceStartup));
            waiting = null;
            bool joinsChanged = allowInOrbit != Mod.Settings.AllowJoinsInOrbit;
            if (!joinsChanged && publicLobby == WantPublic) yield break; // clicked back to what it was
            changedAt = Time.realtimeSinceStartup;
            UsePublicSetting();
            if (!joinsChanged) yield break;
            allowInOrbit = Mod.Settings.AllowJoinsInOrbit;
            Refresh();
        }

        /// <summary>
        /// True when joins are accepted now: the ship is in orbit and a slot is free. With the allow_joins_in_orbit
        /// setting off, only until the game has started (the first lever pull), like the unmodded game.
        /// </summary>
        internal static bool CanJoinNow() => !MissionState.InProgress && HasFreeSlot() && (allowInOrbit || !GameHasStarted);

        private static bool GameHasStarted => GameNetworkManager.Instance != null && GameNetworkManager.Instance.gameHasStarted;

        /// <summary>True when the host has a free slot (connected players &lt; player slots).</summary>
        internal static bool HasFreeSlot()
        {
            StartOfRound round = StartOfRound.Instance;
            if (round == null || round.allPlayerScripts == null) return true; // not in a game yet: let the game decide
            int players = round.connectedPlayersAmount + 1; // connectedPlayersAmount doesn't count the host
            int slots = round.allPlayerScripts.Length;     // 4 in vanilla; more with player-count mods

            GameNetworkManager gnm = GameNetworkManager.Instance;
            if (gnm != null && gnm.currentLobby.HasValue && gnm.currentLobby.Value.MaxMembers > 0)
                slots = Math.Min(slots, gnm.currentLobby.Value.MaxMembers);

            return players < slots;
        }

        /// <summary>Host only: list and open the lobby if a slot is free, otherwise close it.</summary>
        internal static void Refresh()
        {
            if (!IsHost) return;
            GameNetworkManager gnm = GameNetworkManager.Instance;
            if (gnm == null || !gnm.currentLobby.HasValue) return;
            gnm.SetLobbyJoinable(true); // LobbyJoinablePatch replaces the value with CanJoinNow()
        }
    }

    /// <summary>
    /// Host only: whether a mission is in progress, from the lever pull until the ship is back in orbit.
    /// Checked in the game code:
    /// - Start: StartOfRound.StartGame (server only) does nothing unless inShipPhase; otherwise it loads the moon.
    ///   The lever (StartMatchLever.StartGame) calls it on the host directly or through StartGameServerRpc.
    ///   The time between the lever pull and landing counts as the mission.
    /// - End: StartOfRound.SetShipReadyToLand sets inShipPhase = true and makes the lever usable again. It runs from
    ///   AllPlayersHaveRevivedClientRpc (end of every round, company moon included) and
    ///   EndPlayersFiredSequenceClientRpc (fired / game over); the host runs both itself.
    /// - Fired: FirePlayersAfterDeadlineClientRpc, from the end of a day or from "eject" in orbit, until the end above.
    /// - StartOfRound.Start (a new ship scene, e.g. a new lobby): not in a mission.
    /// </summary>
    internal static class MissionState
    {
        internal static bool InProgress { get; private set; }

        private static void Set(bool inProgress, string why)
        {
            if (InProgress == inProgress) return;
            InProgress = inProgress;
            Mod.Log.LogInfo(inProgress
                ? $"Mission started ({why}): the lobby is hidden and joins are refused until the ship is back in orbit."
                : $"Back in orbit ({why}).");
            LobbyListing.Refresh();
        }

        [HarmonyPatch(typeof(StartOfRound), nameof(StartOfRound.StartGame))]
        private static class Begin
        {
            private static void Prefix(StartOfRound __instance, out bool __state) =>
                __state = LobbyListing.IsHost && __instance.inShipPhase; // StartGame returns at once unless in orbit

            private static void Postfix(bool __state) { if (__state) Set(true, "lever pulled"); }
        }

        /// <summary>
        /// Being fired counts as a mission too, also when the terminal's "eject" does it in orbit. The game ends it only once
        /// every connected player has said they've been through it (PlayerHasRevivedServerRpc), so someone who joined
        /// partway through would keep everyone on the fired screen. The unmodded game refuses joins then (gameHasStarted).
        /// The host runs this for everyone, and EndPlayersFiredSequenceClientRpc ends with SetShipReadyToLand (End below).
        /// </summary>
        [HarmonyPatch(typeof(StartOfRound), nameof(StartOfRound.FirePlayersAfterDeadlineClientRpc))]
        private static class Fired
        {
            private static void Prefix() { if (LobbyListing.IsHost) Set(true, "players fired"); }
        }

        [HarmonyPatch(typeof(StartOfRound), "SetShipReadyToLand")]
        private static class End
        {
            private static void Postfix() { if (LobbyListing.IsHost) Set(false, "ship ready to land"); }
        }

        [HarmonyPatch(typeof(StartOfRound), "Start")]
        private static class NewShip
        {
            private static void Postfix()
            {
                InProgress = false;
                LobbyListing.UseSettingNow();
            }
        }
    }

    /// <summary>
    /// SetLobbyJoinable sets the Steam lobby's joinable flag, which also hides it from the lobby list when false.
    /// On the host, CanJoinNow decides instead: in orbit and a free slot.
    /// </summary>
    [HarmonyPatch(typeof(GameNetworkManager), nameof(GameNetworkManager.SetLobbyJoinable))]
    internal static class LobbyJoinablePatch
    {
        private static void Prefix(ref bool joinable)
        {
            if (!LobbyListing.IsHost) return;
            bool open = LobbyListing.CanJoinNow();
            if (LobbyListing.LastOpen != open) Mod.Log.LogInfo($"Lobby open for joining: {open}.");
            LobbyListing.LastOpen = open;
            joinable = open;
        }
    }

    /// <summary>
    /// The game can leave the Steam lobby at game start; keep it so players can still find it. Also with the setting
    /// off (the lobby is hidden then), so turning it on mid-game can open the lobby again.
    /// </summary>
    [HarmonyPatch(typeof(GameNetworkManager), nameof(GameNetworkManager.LeaveLobbyAtGameStart))]
    internal static class KeepLobbyAtGameStartPatch
    {
        private static bool Prefix()
        {
            if (!LobbyListing.IsHost) return true;
            Mod.Log.LogInfo("Keeping the Steam lobby open at game start.");
            return false; // skip the original
        }
    }

    /// <summary>
    /// ConnectionApproval rejects joins once gameHasStarted is set ("Game has already started!"); the game sets it at
    /// the first lever pull and never clears it. In orbit with a free slot, hide that flag from the check so the join
    /// goes through. During a mission the game's own check applies unchanged (the lobby is hidden then anyway).
    /// Every other rejection (full, version, kicked) still applies.
    /// </summary>
    [HarmonyPatch(typeof(GameNetworkManager), nameof(GameNetworkManager.ConnectionApproval))]
    internal static class ConnectionApprovalPatch
    {
        private static void Prefix(GameNetworkManager __instance, out bool __state)
        {
            __state = __instance.gameHasStarted;
            if (__state && LobbyListing.CanJoinNow()) __instance.gameHasStarted = false;
        }

        private static void Postfix(GameNetworkManager __instance, NetworkManager.ConnectionApprovalRequest request,
                                    NetworkManager.ConnectionApprovalResponse response, bool __state)
        {
            __instance.gameHasStarted = __state;
            if (response == null) return;
            if (NetworkManager.Singleton != null && request.ClientNetworkId == NetworkManager.Singleton.LocalClientId) return; // the host itself
            if (PlayerFilter.Refuse(request, response)) return;

            // The game's "Lobby is full!" check counts only players who finished loading. Netcode adds every approved
            // client to ConnectedClientsIds right away (NetworkConnectionManager.AddClient), so count those instead:
            // players still loading then take their slot, and a join with no slot left is refused.
            if (response.Approved && NetworkManager.Singleton != null && StartOfRound.Instance != null &&
                StartOfRound.Instance.allPlayerScripts != null &&
                NetworkManager.Singleton.ConnectedClientsIds.Count >= StartOfRound.Instance.allPlayerScripts.Length)
            {
                response.Approved = false;
                response.Reason = "Lobby is full!";
                Mod.Log.LogInfo($"Refused a join: every slot is taken or being joined ({NetworkManager.Singleton.ConnectedClientsIds.Count} connected or loading).");
                return;
            }
            if (!__state) return;

            bool startedReason = response.Reason != null && response.Reason.IndexOf("started", StringComparison.OrdinalIgnoreCase) >= 0;

            // Fallback in case the game checks another flag for "already started".
            if (!response.Approved && startedReason && LobbyListing.CanJoinNow())
            {
                response.Approved = true;
                response.Reason = "";
            }
            if (response.Approved) Mod.Log.LogInfo("Approved a join after the game started (ship in orbit).");
        }
    }

    /// <summary>A player left: a slot opened, so relist the lobby.</summary>
    [HarmonyPatch(typeof(StartOfRound), nameof(StartOfRound.OnClientDisconnect))]
    internal static class PlayerLeftPatch
    {
        private static void Postfix() => LobbyListing.Refresh();
    }

    /// <summary>
    /// Anyone joined (new player or reconnect). Re-apply the listing rule (closes it if this filled the last slot).
    /// </summary>
    [HarmonyPatch(typeof(StartOfRound), nameof(StartOfRound.OnPlayerConnectedClientRpc))]
    internal static class PlayerJoinedPatch
    {
        private static void Postfix(StartOfRound __instance, ulong clientId)
        {
            if (!LobbyListing.IsHost) return;
            LobbyListing.Refresh();
            if (clientId == NetworkManager.Singleton.LocalClientId || __instance.inShipPhase) return;
            // Joins are refused during missions, and the game's StartGameServerRpc only starts once every counted
            // player has loaded (fullyLoadedPlayers.Count >= connectedPlayersAmount + 1). This is only reachable if
            // a join approved in orbit finishes after the ship has landed.
            Mod.Log.LogWarning($"Player {clientId} finished joining after the ship landed; they stay in the ship until the next round.");
        }
    }

    /// <summary>Round state changed: re-apply the listing rule in case the game changed the lobby (MissionState also refreshes).</summary>
    [HarmonyPatch(typeof(StartOfRound), nameof(StartOfRound.StartGame))]
    internal static class RoundStartPatch
    {
        private static void Postfix() => LobbyListing.Refresh();
    }

    [HarmonyPatch(typeof(StartOfRound), nameof(StartOfRound.ShipHasLeft))]
    internal static class ShipLeftPatch
    {
        private static void Postfix() => LobbyListing.Refresh();
    }
}
