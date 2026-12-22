using Dapper;
using BlueTrack.Api.Data;

namespace BlueTrack.Api.Owners;

/// <summary>D-436: one web.directory_person row (script 102).</summary>
public sealed class DirectoryPerson
{
    public const string Active = "Active";
    public const string Disabled = "Disabled";
    public const string NotFound = "NotFound";

    public int DirectoryPersonKey { get; init; }
    public string DirectoryType { get; init; } = "AD";
    public required string ExternalId { get; init; }
    public required string DomainName { get; init; }
    public required string SamAccountName { get; init; }
    public string? UserPrincipalName { get; init; }
    public string? Email { get; init; }
    public string? DisplayName { get; init; }
    public string DirectoryState { get; init; } = Active;
    public DateTime LastReadAt { get; init; }

    /// <summary>The name shown and stored as the owner's text: the display name, else DOMAIN\sam.</summary>
    public string Name => string.IsNullOrWhiteSpace(DisplayName) ? $"{DomainName}\\{SamAccountName}" : DisplayName;
}

/// <summary>D-436: an Application's owner or technical contact that is still text only.</summary>
public sealed record UnlinkedApplicationContact(int ApplicationKey, string Slot, string? Name, string? Email);

/// <summary>D-436: web.directory_person, and the owner links that point to it.</summary>
public sealed class DirectoryPersonRepository(IDbConnectionFactory connectionFactory)
{
    public const string SlotOwner = "Owner";
    public const string SlotTechnical = "Technical";

    private const string Columns = """
        DirectoryPersonKey, DirectoryType, ExternalId, DomainName, SamAccountName, UserPrincipalName, Email, DisplayName, DirectoryState, LastReadAt
        """;

    public async Task<DirectoryPerson?> GetAsync(int directoryPersonKey)
    {
        using var connection = connectionFactory.Create();
        return await connection.QuerySingleOrDefaultAsync<DirectoryPerson>(
            $"SELECT {Columns} FROM web.directory_person WHERE DirectoryPersonKey = @directoryPersonKey", new { directoryPersonKey });
    }

    /// <summary>Adds the person or brings their row up to date (matched on the SID); returns its key.</summary>
    public async Task<int> UpsertAsync(DirectoryPersonFound found)
    {
        using var connection = connectionFactory.Create();
        return await connection.QuerySingleAsync<int>("""
            MERGE web.directory_person WITH (HOLDLOCK) AS t
            USING (SELECT N'AD' AS DirectoryType, @ObjectSid AS ExternalId) AS s
               ON t.DirectoryType = s.DirectoryType AND t.ExternalId = s.ExternalId
            WHEN MATCHED THEN UPDATE SET
                DomainName = @DomainName, SamAccountName = @SamAccountName, UserPrincipalName = @UserPrincipalName,
                Email = @Email, DisplayName = @DisplayName, DirectoryState = @State, LastReadAt = SYSUTCDATETIME()
            WHEN NOT MATCHED THEN INSERT (DirectoryType, ExternalId, DomainName, SamAccountName, UserPrincipalName, Email, DisplayName, DirectoryState)
                VALUES (s.DirectoryType, s.ExternalId, @DomainName, @SamAccountName, @UserPrincipalName, @Email, @DisplayName, @State)
            OUTPUT inserted.DirectoryPersonKey;
            """, new
        {
            found.ObjectSid, found.DomainName, found.SamAccountName, found.UserPrincipalName, found.Email, found.DisplayName,
            State = found.IsEnabled ? DirectoryPerson.Active : DirectoryPerson.Disabled
        });
    }

    /// <summary>The people some account or Application points to: the ones the nightly refresh re-reads.</summary>
    public async Task<IReadOnlyList<DirectoryPerson>> GetReferencedAsync()
    {
        using var connection = connectionFactory.Create();
        return (await connection.QueryAsync<DirectoryPerson>($"""
            SELECT {Columns} FROM web.directory_person p
            WHERE EXISTS (SELECT 1 FROM dbo.fact_account_progress fap WHERE fap.OwnerPersonKey = p.DirectoryPersonKey)
               OR EXISTS (SELECT 1 FROM web.dim_application a WHERE a.OwnerPersonKey = p.DirectoryPersonKey OR a.TechnicalPersonKey = p.DirectoryPersonKey)
            """)).ToList();
    }

    /// <summary>Marks a person no longer found in their domain; true when that changed their state.</summary>
    public async Task<bool> MarkNotFoundAsync(int directoryPersonKey)
    {
        using var connection = connectionFactory.Create();
        return await connection.ExecuteAsync("""
            UPDATE web.directory_person SET DirectoryState = N'NotFound', LastReadAt = SYSUTCDATETIME()
            WHERE DirectoryPersonKey = @directoryPersonKey AND DirectoryState <> N'NotFound'
            """, new { directoryPersonKey }) > 0;
    }

    /// <summary>The distinct owner texts of accounts with no directory owner.</summary>
    public async Task<IReadOnlyList<string>> GetUnlinkedAccountOwnerNamesAsync()
    {
        using var connection = connectionFactory.Create();
        return (await connection.QueryAsync<string>("""
            SELECT DISTINCT LTRIM(RTRIM(OwnerName)) FROM dbo.fact_account_progress
            WHERE OwnerPersonKey IS NULL AND OwnerName IS NOT NULL AND LTRIM(RTRIM(OwnerName)) <> N''
            """)).ToList();
    }

    /// <summary>Links every account whose owner text is <paramref name="ownerName"/> and has no directory owner; the number linked.</summary>
    public async Task<int> LinkAccountOwnersAsync(string ownerName, int directoryPersonKey)
    {
        using var connection = connectionFactory.Create();
        return await connection.ExecuteAsync("""
            UPDATE dbo.fact_account_progress SET OwnerPersonKey = @directoryPersonKey
            WHERE OwnerPersonKey IS NULL AND LTRIM(RTRIM(OwnerName)) = @ownerName
            """, new { ownerName, directoryPersonKey });
    }

    public async Task<IReadOnlyList<UnlinkedApplicationContact>> GetUnlinkedApplicationContactsAsync()
    {
        using var connection = connectionFactory.Create();
        return (await connection.QueryAsync<UnlinkedApplicationContact>("""
            SELECT ApplicationKey, N'Owner' AS Slot, OwnerName AS Name, OwnerEmail AS Email FROM web.dim_application
            WHERE OwnerPersonKey IS NULL AND (NULLIF(LTRIM(RTRIM(OwnerName)), N'') IS NOT NULL OR NULLIF(LTRIM(RTRIM(OwnerEmail)), N'') IS NOT NULL)
            UNION ALL
            SELECT ApplicationKey, N'Technical', TechnicalName, TechnicalEmail FROM web.dim_application
            WHERE TechnicalPersonKey IS NULL AND (NULLIF(LTRIM(RTRIM(TechnicalName)), N'') IS NOT NULL OR NULLIF(LTRIM(RTRIM(TechnicalEmail)), N'') IS NOT NULL)
            """)).ToList();
    }

    /// <summary>Links one Application contact, only if it is still unlinked; the email stays as typed.</summary>
    public async Task<bool> LinkApplicationContactAsync(int applicationKey, string slot, int directoryPersonKey)
    {
        using var connection = connectionFactory.Create();
        var sql = slot == SlotTechnical
            ? "UPDATE web.dim_application SET TechnicalPersonKey = @directoryPersonKey WHERE ApplicationKey = @applicationKey AND TechnicalPersonKey IS NULL"
            : "UPDATE web.dim_application SET OwnerPersonKey = @directoryPersonKey WHERE ApplicationKey = @applicationKey AND OwnerPersonKey IS NULL";
        return await connection.ExecuteAsync(sql, new { applicationKey, directoryPersonKey }) > 0;
    }
}
