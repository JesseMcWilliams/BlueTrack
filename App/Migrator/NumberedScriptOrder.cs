using System.Globalization;

namespace BlueTrack.Migrator;

/// <summary>
/// D-433: the order Database/*.sql runs in: by the number before the first underscore, then by name. DbUp's default
/// sorts names as ordinal text, so "100_..." would run before "11_..."; this sorts 99 before 100. A name without a
/// leading number sorts after every numbered one. Only the order changes: DbUp still matches names against
/// dbo.SchemaVersions with its own ordinal comparer, so the scripts already applied are recognised as before.
/// Kept free of DbUp types so App/Api.Tests can compile it in (the Migrator's own Program would clash with the API's).
/// </summary>
public sealed class NumberedScriptOrder : IComparer<string>
{
    public static readonly NumberedScriptOrder Instance = new();

    public int Compare(string? x, string? y)
    {
        if (ReferenceEquals(x, y)) return 0;
        if (x is null) return -1;
        if (y is null) return 1;
        var (xNumbered, xNumber) = LeadingNumber(x);
        var (yNumbered, yNumber) = LeadingNumber(y);
        if (xNumbered != yNumbered) return xNumbered ? -1 : 1;
        if (xNumbered && xNumber != yNumber) return xNumber.CompareTo(yNumber);
        return string.CompareOrdinal(x, y);
    }

    /// <summary>The digits a file name starts with, up to the first underscore (e.g. 98 from "98_BlueTrack_X.sql").</summary>
    public static (bool Numbered, long Number) LeadingNumber(string name)
    {
        var fileName = Path.GetFileName(name);
        var end = fileName.IndexOf('_');
        var prefix = end > 0 ? fileName[..end] : "";
        return prefix.Length > 0 && prefix.All(char.IsAsciiDigit) && long.TryParse(prefix, NumberStyles.None, CultureInfo.InvariantCulture, out var number)
            ? (true, number)
            : (false, 0);
    }
}
