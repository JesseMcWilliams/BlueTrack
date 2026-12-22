using System.Net.Mail;
using System.Text.RegularExpressions;

namespace BlueTrack.Api.ScheduledReports;

/// <summary>
/// D-444: who a scheduled report may be sent to. An address is allowed when its
/// domain is exactly one of ScheduledReportRecipientDomains (Global Application
/// Configuration), or when it is the subscriber's own email address. With no
/// domains set, a subscriber can send only to themselves.
/// </summary>
public static partial class RecipientRules
{
    public const int MaxRecipients = 20;
    public const int MaxDomainsLength = 1000;

    [GeneratedRegex(@"^[a-z0-9]([a-z0-9-]{0,61}[a-z0-9])?(\.[a-z0-9]([a-z0-9-]{0,61}[a-z0-9])?)+$")]
    private static partial Regex DomainPattern();

    private static readonly char[] Separators = [',', ';', ' ', '\t', '\r', '\n'];

    /// <summary>The domains as stored ("a.com, b.org"), parsed; empty when none are set.</summary>
    public static IReadOnlyList<string> ParseDomains(string? stored) =>
        (stored ?? "").Split(Separators, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(d => d.TrimStart('@').ToLowerInvariant())
            .Where(d => d.Length > 0)
            .Distinct(StringComparer.Ordinal)
            .ToList();

    /// <summary>A setting value cleaned for saving: "" when empty, else "a.com, b.org".</summary>
    public static bool TryNormalizeDomains(string value, out string normalized, out string? error)
    {
        var domains = ParseDomains(value);
        var bad = domains.FirstOrDefault(d => !DomainPattern().IsMatch(d));
        normalized = string.Join(", ", domains);
        error = bad is not null
            ? $"'{bad}' isn't an email domain: list domains such as example.com, separated by commas."
            : normalized.Length > MaxDomainsLength ? $"The domain list can be up to {MaxDomainsLength} characters." : null;
        return error is null;
    }

    /// <summary>The recipients as typed, split; each a bare address (no display name).</summary>
    public static IReadOnlyList<string> ParseRecipients(string? value) =>
        (value ?? "").Split(Separators, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

    public static bool IsAddress(string value) =>
        MailAddress.TryCreate(value, out var address) && string.Equals(address.Address, value, StringComparison.OrdinalIgnoreCase)
        && address.DisplayName.Length == 0;

    public static bool IsAllowed(string address, IReadOnlyList<string> domains, string? ownEmail)
    {
        if (!string.IsNullOrWhiteSpace(ownEmail) && string.Equals(address, ownEmail.Trim(), StringComparison.OrdinalIgnoreCase)) return true;
        var at = address.LastIndexOf('@');
        return at > 0 && domains.Contains(address[(at + 1)..].ToLowerInvariant(), StringComparer.Ordinal);
    }

    /// <summary>Null when every recipient may be sent to, else what's wrong, for the subscriber.</summary>
    public static string? Check(IReadOnlyList<string> recipients, IReadOnlyList<string> domains, string? ownEmail)
    {
        if (recipients.Count == 0) return "Add at least one recipient.";
        if (recipients.Count > MaxRecipients) return $"A scheduled report can go to up to {MaxRecipients} recipients.";
        var notAddress = recipients.FirstOrDefault(r => !IsAddress(r));
        if (notAddress is not null) return $"'{notAddress}' isn't an email address.";
        var notAllowed = recipients.FirstOrDefault(r => !IsAllowed(r, domains, ownEmail));
        if (notAllowed is null) return null;
        if (domains.Count > 0)
            return $"'{notAllowed}' isn't allowed: scheduled reports go only to {string.Join(", ", domains.Select(d => "@" + d))} addresses"
                + (string.IsNullOrWhiteSpace(ownEmail) ? "." : " or your own.");
        return string.IsNullOrWhiteSpace(ownEmail)
            ? "Scheduled reports can go only to your own email address, and BlueTrack doesn't know it: ask an administrator to list the allowed email domains on Global Application Configuration."
            : $"'{notAllowed}' isn't allowed: scheduled reports can go only to your own address ({ownEmail}) until an administrator lists the allowed email domains.";
    }
}
