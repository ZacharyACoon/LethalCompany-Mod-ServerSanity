namespace ServerSanity
{
    /// <summary>
    /// Host only: cancels dead players' vote for the ship to leave early.
    ///
    /// Game code (TimeOfDay of the installed game, checked):
    /// - Each vote runs SetShipLeaveEarlyServerRpc on the host, which counts it. Once there are as many votes as dead
    ///   players (one is enough if only one is dead), SetShipLeaveEarlyClientRpc tells everyone the ship leaves a tenth
    ///   of a day later (shipLeaveAutomaticallyTime).
    /// - Only the host acts on that time: TimeOfDayEvents makes the ship leave once the day gets there. So putting the
    ///   host's values back, as TimeOfDay.Update does at the start of a day, really cancels it for everyone.
    /// - Nothing the host can send clears the other players' own "ship leaving early" state: they keep the HUD icon,
    ///   and can't vote again that day. A chat message tells them instead.
    /// </summary>
    internal static class VoteToLeave
    {
        private const float NormalLeaveTime = 0.998f; // the game's own value: just before midnight

        /// <summary>True when there are votes to cancel, passed or not, and the ship isn't leaving yet.</summary>
        internal static bool CanCancel =>
            LobbyListing.IsHost && TimeOfDay.Instance != null && TimeOfDay.Instance.votesForShipToLeaveEarly > 0 &&
            TimeOfDay.Instance.currentDayTimeStarted && StartOfRound.Instance != null && !StartOfRound.Instance.shipIsLeaving;

        internal static void Cancel()
        {
            if (!CanCancel) return;
            TimeOfDay time = TimeOfDay.Instance;
            Mod.Log.LogInfo($"Cancelled the vote to leave ({time.votesForShipToLeaveEarly} votes, passed: {time.shipLeaveAutomaticallyTime < NormalLeaveTime}).");

            time.votesForShipToLeaveEarly = 0;
            time.votedShipToLeaveEarlyThisRound = false;
            time.shipLeaveAutomaticallyTime = NormalLeaveTime;
            time.shipLeavingAlertCalled = false; // late in the day, the game's normal "leaving soon" alert still comes
            HUDManager.Instance.shipLeavingEarlyIcon.enabled = false;
            HUDManager.Instance.AddTextToChatOnServer("The host cancelled the vote to leave.");
        }
    }
}
