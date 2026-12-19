using System.Data;
using Dapper;

namespace BlueTrack.Api.Data;

/// <summary>D-409: what a tag can be put on. Each has its own link table (script 90).</summary>
public enum TagOwner
{
    Target,
    AccessGroup
}

/// <summary>
/// D-409 (script 90): tags on Targets and Access Groups. Free text, one shared list of names (web.tag), case ignored
/// (the first spelling saved is kept). A tag nothing uses any more is removed whenever tags are saved.
/// </summary>
public sealed class TagRepository(IDbConnectionFactory connectionFactory)
{
    public const int MaxLength = 50;
    public const int MaxPerItem = 20;

    private static (string Table, string KeyColumn) LinkTable(TagOwner owner) => owner switch
    {
        TagOwner.Target => ("web.target_tag", "TargetKey"),
        TagOwner.AccessGroup => ("web.access_group_tag", "AccessGroupKey"),
        _ => throw new ArgumentOutOfRangeException(nameof(owner))
    };

    /// <summary>
    /// The tags as typed: each trimmed, inner spaces collapsed, duplicates (case ignored) dropped, in the order given.
    /// An error when one is too long, has a comma, or there are too many.
    /// </summary>
    public static (string? Error, IReadOnlyList<string> Tags) Normalize(IEnumerable<string?>? tags)
    {
        var result = new List<string>();
        foreach (var raw in tags ?? [])
        {
            if (string.IsNullOrWhiteSpace(raw)) continue;
            var tag = string.Join(' ', raw.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
            if (tag.Length > MaxLength) return ($"A tag can't be longer than {MaxLength} characters: '{tag}'.", []);
            if (tag.Contains(',')) return ($"A tag can't contain a comma: '{tag}'.", []);
            if (!result.Contains(tag, StringComparer.OrdinalIgnoreCase)) result.Add(tag);
        }
        return result.Count > MaxPerItem ? ($"At most {MaxPerItem} tags can be given.", []) : (null, result);
    }

    /// <summary>Every tag name in use (one left only by a deleted item is not), alphabetically, with how many Targets and Access Groups have it.</summary>
    public async Task<IReadOnlyList<TagUse>> GetAllAsync()
    {
        using var connection = connectionFactory.Create();
        return (await connection.QueryAsync<TagUse>("""
            SELECT tg.TagName,
                   (SELECT COUNT(*) FROM web.target_tag tt WHERE tt.TagKey = tg.TagKey) AS TargetCount,
                   (SELECT COUNT(*) FROM web.access_group_tag gt WHERE gt.TagKey = tg.TagKey) AS AccessGroupCount
            FROM web.tag tg
            WHERE EXISTS (SELECT 1 FROM web.target_tag tt WHERE tt.TagKey = tg.TagKey)
               OR EXISTS (SELECT 1 FROM web.access_group_tag gt WHERE gt.TagKey = tg.TagKey)
            ORDER BY tg.TagName
            """)).AsList();
    }

    /// <summary>The tags of each of <paramref name="keys"/>, alphabetically; a key with none is left out.</summary>
    public async Task<IReadOnlyDictionary<int, IReadOnlyList<string>>> GetForAsync(TagOwner owner, IReadOnlyCollection<int> keys)
    {
        if (keys.Count == 0) return new Dictionary<int, IReadOnlyList<string>>();
        var (table, keyColumn) = LinkTable(owner);
        using var connection = connectionFactory.Create();
        // D-420: in batches, so an export's thousands of keys stay under SQL Server's 2,100-parameter limit.
        var rows = new List<(int Key, string TagName)>();
        foreach (var batch in keys.Distinct().Chunk(2000))
        {
            rows.AddRange(await connection.QueryAsync<(int Key, string TagName)>($"""
                SELECT l.{keyColumn}, tg.TagName
                FROM {table} l JOIN web.tag tg ON tg.TagKey = l.TagKey
                WHERE l.{keyColumn} IN @Keys
                ORDER BY tg.TagName
                """, new { Keys = batch }));
        }
        return rows.GroupBy(r => r.Key).ToDictionary(g => g.Key, g => (IReadOnlyList<string>)g.Select(r => r.TagName).ToList());
    }

    /// <summary>Gives <paramref name="key"/> exactly <paramref name="tags"/> (already normalised). Returns its tags before.</summary>
    public async Task<IReadOnlyList<string>> ReplaceAsync(TagOwner owner, int key, IReadOnlyList<string> tags)
    {
        using var connection = connectionFactory.Create();
        connection.Open();
        using var transaction = connection.BeginTransaction();
        var before = await CurrentAsync(connection, transaction, owner, key);
        var (table, keyColumn) = LinkTable(owner);
        await connection.ExecuteAsync($"DELETE FROM {table} WHERE {keyColumn} = @key", new { key }, transaction);
        await AddAsync(connection, transaction, owner, key, tags);
        await RemoveUnusedAsync(connection, transaction);
        transaction.Commit();
        return before;
    }

    /// <summary>Adds <paramref name="add"/> to and removes <paramref name="remove"/> from <paramref name="key"/>'s tags (both normalised). Returns its tags before and after.</summary>
    public async Task<(IReadOnlyList<string> Before, IReadOnlyList<string> After)> ChangeAsync(TagOwner owner, int key, IReadOnlyList<string> add, IReadOnlyList<string> remove)
    {
        using var connection = connectionFactory.Create();
        connection.Open();
        using var transaction = connection.BeginTransaction();
        var before = await CurrentAsync(connection, transaction, owner, key);
        var (table, keyColumn) = LinkTable(owner);
        if (remove.Count > 0)
        {
            await connection.ExecuteAsync($"""
                DELETE l FROM {table} l JOIN web.tag tg ON tg.TagKey = l.TagKey
                WHERE l.{keyColumn} = @key AND tg.TagName IN @remove
                """, new { key, remove }, transaction);
        }
        var kept = before.Where(t => !remove.Contains(t, StringComparer.OrdinalIgnoreCase)).ToList();
        var toAdd = add.Where(t => !kept.Contains(t, StringComparer.OrdinalIgnoreCase)).ToList();
        if (kept.Count + toAdd.Count > MaxPerItem)
        {
            throw new InvalidOperationException($"It would have more than {MaxPerItem} tags.");
        }
        await AddAsync(connection, transaction, owner, key, toAdd);
        await RemoveUnusedAsync(connection, transaction);
        var after = await CurrentAsync(connection, transaction, owner, key);
        transaction.Commit();
        return (before, after);
    }

    private static async Task<IReadOnlyList<string>> CurrentAsync(IDbConnection connection, IDbTransaction transaction, TagOwner owner, int key)
    {
        var (table, keyColumn) = LinkTable(owner);
        return (await connection.QueryAsync<string>($"""
            SELECT tg.TagName FROM {table} l JOIN web.tag tg ON tg.TagKey = l.TagKey
            WHERE l.{keyColumn} = @key ORDER BY tg.TagName
            """, new { key }, transaction)).AsList();
    }

    private static async Task AddAsync(IDbConnection connection, IDbTransaction transaction, TagOwner owner, int key, IReadOnlyList<string> tags)
    {
        var (table, keyColumn) = LinkTable(owner);
        foreach (var tag in tags)
        {
            // The tag's row, made the first time a name is used (UPDLOCK/HOLDLOCK: two saves of a new name make one row).
            var tagKey = await connection.QuerySingleOrDefaultAsync<int?>(
                "SELECT TagKey FROM web.tag WITH (UPDLOCK, HOLDLOCK) WHERE TagName = @tag", new { tag }, transaction)
                ?? await connection.QuerySingleAsync<int>("INSERT INTO web.tag (TagName) OUTPUT inserted.TagKey VALUES (@tag)", new { tag }, transaction);
            await connection.ExecuteAsync($"""
                IF NOT EXISTS (SELECT 1 FROM {table} WHERE {keyColumn} = @key AND TagKey = @tagKey)
                    INSERT INTO {table} ({keyColumn}, TagKey) VALUES (@key, @tagKey)
                """, new { key, tagKey }, transaction);
        }
    }

    private static Task RemoveUnusedAsync(IDbConnection connection, IDbTransaction transaction) =>
        connection.ExecuteAsync("""
            DELETE tg FROM web.tag tg
            WHERE NOT EXISTS (SELECT 1 FROM web.target_tag tt WHERE tt.TagKey = tg.TagKey)
              AND NOT EXISTS (SELECT 1 FROM web.access_group_tag gt WHERE gt.TagKey = tg.TagKey)
            """, transaction: transaction);
}

/// <summary>D-409: a tag name in use, and how many of each have it.</summary>
public sealed class TagUse
{
    public required string TagName { get; init; }
    public int TargetCount { get; init; }
    public int AccessGroupCount { get; init; }
}
