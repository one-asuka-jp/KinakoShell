namespace KinakoShell;

internal enum AccessMode { Off, Starting, Switching, Stopping, Blocked, Protected, Live, Reviewed, StopUnknown }

// Presentation only. The receiver remains the authority for access control.
internal sealed record AccessDisplay(string Label, string Tone, string Hint)
{
    public static AccessDisplay For(AccessMode mode, int approved) => mode switch
    {
        AccessMode.Off => new(Ui.Get("AIOff"), "Idle", Ui.Get("LiveSharingIsOff")),
        AccessMode.Blocked => new(Ui.Get("AIBlockedApproved", approved), "Held",
            Ui.Get("TheScreenIsPrivateApprovedViewers")),
        AccessMode.Protected => new(Ui.Get("AIInputProtectedApproved", approved), "Pending",
            Ui.Get("TheLastSharedScreenRemainsVisible")),
        AccessMode.Live => new(Ui.Get("AILiveApproved", approved), "Live",
            Ui.Get("ApprovedViewersCanReceiveScreenUpdates")),
        AccessMode.Reviewed => new(Ui.Get("AIReviewedOnlyApproved", approved), "Fixed",
            Ui.Get("ApprovedViewersSeeOnlyTheSnapshot")),
        AccessMode.StopUnknown => new(Ui.Get("AIStopUnconfirmed"), "Live", Ui.Get("NoStopAcknowledgmentCheckTheReceiver")),
        _ => new(mode switch { AccessMode.Starting => Ui.Get("AIStarting"), AccessMode.Stopping => Ui.Get("AIStopping"), _ => Ui.Get("AISwitching") }, "Pending", Ui.Get("WaitUntilTheStatusIsConfirmed"))
    };
}
