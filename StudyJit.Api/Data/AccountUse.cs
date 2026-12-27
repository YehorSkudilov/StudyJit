namespace StudyJit.Api.Data;

/// <summary>
/// When an account was last used, and since when it's deactivated for not being used (Auth/AccountActivity.cs). A table
/// of its own, not columns on the user: Identity writes a user's whole row at once (a wrong password, a new code), which
/// would put back what another request just changed here. An account without a row hasn't been used since this exists.
/// Deleted with the account.
/// </summary>
public class AccountUse
{
    public string UserId { get; set; } = "";
    /// <summary>The latest sign-in, session refresh or signed-in request from any device, the website included.</summary>
    public DateTimeOffset LastUsedAt { get; set; }
    /// <summary>Deactivated since then: no sessions until its owner enters an emailed code (or an admin reactivates it). Null: active.</summary>
    public DateTimeOffset? DeactivatedAt { get; set; }
    /// <summary>The days without use it was deactivated after; null when an admin did it by hand.</summary>
    public int? DeactivatedDays { get; set; }
    /// <summary>An admin's exemption: never deactivated for not being used (e.g. the store reviewers' account).</summary>
    public bool KeepActive { get; set; }
}
