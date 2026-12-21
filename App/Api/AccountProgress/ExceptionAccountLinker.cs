using BlueTrack.Api.Data;
using BlueTrack.Api.Models;

namespace BlueTrack.Api.AccountProgress;

/// <summary>
/// Sets an account's status to Risk Accepted / Excluded with a given exception, as the edit page would: through
/// AccountProgressSaveService's rules (an Active exception scoped to the account; segregation of duties when on) and
/// under the account's edit lock, taken as <c>userKey</c> and refused when someone else holds it. Shared by the
/// Risk Exceptions import (D-183) and an exception's final approval (D-426).
/// </summary>
public sealed class ExceptionAccountLinker(
    AccountProgressRepository progressRepository,
    AccountProgressLockRepository lockRepository,
    AccountProgressSaveService saveService)
{
    public const string RiskAcceptedStatus = "Risk Accepted / Excluded";

    /// <summary>Null on success, else why it wasn't linked (for a person to read).</summary>
    public async Task<string?> LinkAsync(long accountKey, int exceptionKey, int userKey, string auditDetail)
    {
        var riskAcceptedKey = await progressRepository.GetStatusKeyAsync(RiskAcceptedStatus);
        if (riskAcceptedKey is null) return $"the '{RiskAcceptedStatus}' status doesn't exist.";
        var before = await progressRepository.GetDetailAsync(accountKey);
        if (before is null) return "the account has no progress record.";

        var alreadyHeld = await lockRepository.IsHeldByAsync(accountKey, userKey);
        var lockStatus = alreadyHeld ? null : await lockRepository.TryAcquireAsync(accountKey, userKey);
        if (!alreadyHeld && (lockStatus is null || lockStatus.LockedByUserKey != userKey))
            return $"the account is being edited by {lockStatus?.LockedByName ?? "another user"}.";
        try
        {
            var result = await saveService.SaveAsync(accountKey, before, new SaveAccountProgressRequest
            {
                CurrentStageKey = before.CurrentStageKey, CurrentStatusKey = riskAcceptedKey.Value, RiskLevelKey = before.RiskLevelKey,
                AccountTypeKey = before.AccountTypeKey, SORKey = before.SORKey, ApplicationKey = before.ApplicationKey, OwnerName = before.OwnerName, BusinessUnit = before.BusinessUnit,
                TargetRemediationDate = before.TargetRemediationDate, ActualCompletionDate = before.ActualCompletionDate, Notes = before.Notes,
                ExceptionKey = exceptionKey
            }, userKey, auditDetail: auditDetail);
            return result.Saved ? null : result.Error;
        }
        finally
        {
            if (!alreadyHeld) await lockRepository.ReleaseAsync(accountKey, userKey);
        }
    }

    /// <summary>D-426: whether the account is already Risk Accepted / Excluded with this exception.</summary>
    public async Task<bool> IsLinkedAsync(long accountKey, int exceptionKey) =>
        (await progressRepository.GetDetailAsync(accountKey))?.ExceptionKey == exceptionKey;
}
