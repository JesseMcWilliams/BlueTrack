using BlueTrack.Api.Data;

namespace BlueTrack.Api.Controllers;

/// <summary>D-409: tags as the bulk edits and the audit log give them: one comma-separated text.</summary>
internal static class TagEdits
{
    /// <summary>The bulk-edit fields that change tags, not the item itself.</summary>
    public static readonly HashSet<string> BulkFields = new(StringComparer.OrdinalIgnoreCase) { "AddTags", "RemoveTags" };

    public static (string? Error, IReadOnlyList<string> Tags) Parse(string? commaSeparated) =>
        TagRepository.Normalize(commaSeparated?.Split(',') ?? []);

    public static string? Join(IEnumerable<string> tags)
    {
        var joined = string.Join(", ", tags);
        return joined.Length == 0 ? null : joined;
    }
}
