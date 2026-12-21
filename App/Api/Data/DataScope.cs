namespace BlueTrack.Api.Data;

/// <summary>
/// D-429: the user whose Safes this request (or code it calls) may see, or null for all data. Set by
/// <see cref="Auth.SafeScopeMiddleware"/> for a scoped user's request only; <see cref="SqlConnectionFactory"/> then
/// puts it in each connection's SESSION_CONTEXT, where web.SafeScopePolicy's row-level security reads it.
/// An AsyncLocal flows into work started with Task.Run, so a background job started from a request calls
/// <see cref="Clear"/> first: ETL work must never be scoped.
/// </summary>
public static class DataScope
{
    /// <summary>The session key the row-level security predicates read (96_BlueTrack_SafeScoping.sql).</summary>
    public const string SessionKey = "BlueTrack.ScopeUserKey";

    private static readonly AsyncLocal<int?> Current = new();

    /// <summary>The scoped user's UserKey; 0 sees no Safes. Null: all data.</summary>
    public static int? ScopeUserKey => Current.Value;

    public static void Set(int userKey) => Current.Value = userKey;

    public static void Clear() => Current.Value = null;
}
