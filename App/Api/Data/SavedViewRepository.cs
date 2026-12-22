using Dapper;

namespace BlueTrack.Api.Data;

/// <summary>D-440: web.saved_view and web.saved_view_default (script 104).</summary>
public sealed class SavedViewRepository(IDbConnectionFactory connectionFactory)
{
    public sealed class Row
    {
        public int SavedViewKey { get; init; }
        public string ListKey { get; init; } = "";
        public int OwnerUserKey { get; init; }
        public string? OwnerName { get; init; }
        public string ViewName { get; init; } = "";
        public string QueryJson { get; init; } = "{}";
        public string? ColumnsJson { get; init; }
        public bool IsShared { get; init; }
    }

    private const string Select = """
        SELECT v.SavedViewKey, v.ListKey, v.OwnerUserKey, u.DisplayName AS OwnerName, v.ViewName, v.QueryJson, v.ColumnsJson, v.IsShared
        FROM web.saved_view v
        JOIN web.app_user u ON u.UserKey = v.OwnerUserKey
        """;

    /// <summary>The user's own views on the list and everyone's shared ones (own first, then by name), and their default.</summary>
    public async Task<(IReadOnlyList<Row> Views, int? DefaultViewKey)> ListAsync(string listKey, int userKey)
    {
        using var connection = connectionFactory.Create();
        var views = (await connection.QueryAsync<Row>($"""
            {Select}
            WHERE v.ListKey = @listKey AND (v.OwnerUserKey = @userKey OR v.IsShared = 1)
            ORDER BY CASE WHEN v.OwnerUserKey = @userKey THEN 0 ELSE 1 END, v.ViewName
            """, new { listKey, userKey })).AsList();
        var defaultKey = await connection.QuerySingleOrDefaultAsync<int?>(
            "SELECT SavedViewKey FROM web.saved_view_default WHERE UserKey = @userKey AND ListKey = @listKey", new { userKey, listKey });
        return (views, defaultKey);
    }

    public async Task<Row?> GetAsync(int savedViewKey)
    {
        using var connection = connectionFactory.Create();
        return await connection.QuerySingleOrDefaultAsync<Row>($"{Select} WHERE v.SavedViewKey = @savedViewKey", new { savedViewKey });
    }

    public async Task<int> CountOwnAsync(string listKey, int userKey)
    {
        using var connection = connectionFactory.Create();
        return await connection.ExecuteScalarAsync<int>(
            "SELECT COUNT(*) FROM web.saved_view WHERE ListKey = @listKey AND OwnerUserKey = @userKey", new { listKey, userKey });
    }

    /// <summary>The new view's key, or null when the user already has a view of that name on the list.</summary>
    public async Task<int?> InsertAsync(string listKey, int userKey, string name, string queryJson, string? columnsJson, bool isShared)
    {
        using var connection = connectionFactory.Create();
        try
        {
            return await connection.QuerySingleAsync<int>("""
                INSERT INTO web.saved_view (ListKey, OwnerUserKey, ViewName, QueryJson, ColumnsJson, IsShared)
                OUTPUT inserted.SavedViewKey
                VALUES (@listKey, @userKey, @name, @queryJson, @columnsJson, @isShared)
                """, new { listKey, userKey, name, queryJson, columnsJson, isShared });
        }
        catch (Microsoft.Data.SqlClient.SqlException ex) when (ex.Number is 2601 or 2627)
        {
            return null;
        }
    }

    /// <summary>
    /// False when the owner already has another view of that name. A view no longer shared stops being anyone
    /// else's default.
    /// </summary>
    public async Task<bool> UpdateAsync(int savedViewKey, string name, string queryJson, string? columnsJson, bool isShared)
    {
        using var connection = connectionFactory.Create();
        try
        {
            await connection.ExecuteAsync("""
                UPDATE web.saved_view
                SET ViewName = @name, QueryJson = @queryJson, ColumnsJson = @columnsJson, IsShared = @isShared, ModifiedDate = SYSUTCDATETIME()
                WHERE SavedViewKey = @savedViewKey;
                IF @isShared = 0
                    DELETE d FROM web.saved_view_default d
                    JOIN web.saved_view v ON v.SavedViewKey = d.SavedViewKey
                    WHERE d.SavedViewKey = @savedViewKey AND d.UserKey <> v.OwnerUserKey;
                """, new { savedViewKey, name, queryJson, columnsJson, isShared });
            return true;
        }
        catch (Microsoft.Data.SqlClient.SqlException ex) when (ex.Number is 2601 or 2627)
        {
            return false;
        }
    }

    /// <summary>Deletes the view; anyone's default on it goes with it (ON DELETE CASCADE).</summary>
    public async Task DeleteAsync(int savedViewKey)
    {
        using var connection = connectionFactory.Create();
        await connection.ExecuteAsync("DELETE FROM web.saved_view WHERE SavedViewKey = @savedViewKey", new { savedViewKey });
    }

    /// <summary>Sets (or, with null, clears) the view the user's list opens with.</summary>
    public async Task SetDefaultAsync(int userKey, string listKey, int? savedViewKey)
    {
        using var connection = connectionFactory.Create();
        await connection.ExecuteAsync("""
            DELETE FROM web.saved_view_default WHERE UserKey = @userKey AND ListKey = @listKey;
            IF @savedViewKey IS NOT NULL
                INSERT INTO web.saved_view_default (UserKey, ListKey, SavedViewKey) VALUES (@userKey, @listKey, @savedViewKey);
            """, new { userKey, listKey, savedViewKey });
    }
}
