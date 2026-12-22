namespace BlueTrack.Api.Models;

/// <summary>D-427: the reminder and expiry settings (web.app_config).</summary>
public sealed class ExceptionExpirySettings
{
    public string ReminderDays { get; init; } = "";
    public string Action { get; init; } = "NotifyOnly";
    public int GraceDays { get; init; }
    public int? AccountStatusKey { get; init; }
    public string? AccountStatusName { get; init; }
}

/// <summary>D-427: an Active exception past its review date and the grace period.</summary>
public sealed class ExpiringException
{
    public int ExceptionKey { get; init; }
    public required string ExceptionID { get; init; }
    public DateTime ReviewDate { get; init; }
}

/// <summary>D-427: an account moved off an exception rejected at expiry, with the status it had.</summary>
public sealed class MovedAccount
{
    public long AccountKey { get; init; }
    public int OldStatusKey { get; init; }
}

/// <summary>D-427: one person (requester or approver) to email about one exception.</summary>
public sealed class ExceptionRecipientRow
{
    public required string Email { get; init; }
    public string? DisplayName { get; init; }
    public int ExceptionKey { get; init; }
    public required string ExceptionID { get; init; }
    public required string ScopeType { get; init; }
    public string? ScopeName { get; init; }
    public DateTime ReviewDate { get; init; }
    public string? RejectedComment { get; init; }

    /// <summary>D-437: the person is the owner of the account the exception is scoped to, not its requester or approver.</summary>
    public bool AsAccountOwner { get; init; }
}
