using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using BlueTrack.Api.CyberArkDirect;
using BlueTrack.Api.PendingAccounts;
using BlueTrack.Api.Tests.Integration;
using Dapper;
using Microsoft.Data.SqlClient;
using Xunit;

namespace BlueTrack.Api.Tests.Contract;

/// <summary>
/// D-391: Reports > Pending Accounts. The list is saved as a pull saves it (PendingAccountRepository.ReplaceAsync), with
/// made-up accounts: one new, one CyberArk already has (same user name and address, another case), one whose SID is
/// another account's source ID. Everything created is deleted afterwards.
/// </summary>
[Collection("PendingAccounts")]   // a pull empties or replaces the list, so the pull's tests and these run one at a time
public class PendingAccountsTests(BlueTrackWebApplicationFactory factory) : IClassFixture<BlueTrackWebApplicationFactory>, IAsyncLifetime
{
    private readonly string _token = $"pa{Guid.NewGuid():N}"[..10];
    private readonly PendingAccountRepository _repository = new(new TestDbConnectionFactory());

    private HttpClient Client(string user)
    {
        var client = factory.CreateClient();
        client.DefaultRequestHeaders.Add(TestAuthHandler.TestUserHeaderName, user);
        return client;
    }

    private string NewUser => $"{_token}_new";
    private string VaultUser => $"{_token}_vault";
    private string SidUser => $"{_token}_sid";
    private string Sid => $"S-1-5-21-{_token}";

    public Task InitializeAsync() => Task.CompletedTask;

    public async Task DisposeAsync()
    {
        await using var connection = new SqlConnection(TestDatabase.ConnectionString);
        await connection.ExecuteAsync("""
            DELETE FROM web.pending_account;
            SELECT AccountKey INTO #mine FROM dbo.fact_account WHERE UserName LIKE @token + '%';
            DELETE FROM dbo.account_reconciliation WHERE LegacyAccountKey IN (SELECT AccountKey FROM #mine) OR CurrentAccountKey IN (SELECT AccountKey FROM #mine);
            DELETE FROM dbo.fact_account_progress_history WHERE AccountKey IN (SELECT AccountKey FROM #mine);
            DELETE FROM web.account_progress_lock WHERE AccountKey IN (SELECT AccountKey FROM #mine);
            DELETE FROM dbo.fact_account_progress WHERE AccountKey IN (SELECT AccountKey FROM #mine);
            DELETE FROM web.account_risk_score WHERE AccountKey IN (SELECT AccountKey FROM #mine);
            DELETE FROM dbo.fact_account WHERE AccountKey IN (SELECT AccountKey FROM #mine);
            """, new { token = _token });
    }

    private PvwaPendingAccount[] Rows() =>
    [
        new($"9_{_token}1", NewUser, "srv1.example.com")
        {
            PlatformType = "Windows Server Local", AccountType = "Local", IsPrivileged = true, PrivilegedCriteria = "Administrators", IsEnabled = true,
            OsGroups = "Administrators", UserDisplayName = "New Account", DiscoveredAt = new DateTime(2026, 12, 1), LastLogonAt = new DateTime(2026, 11, 30),
            DependencyCount = 2
        },
        new($"9_{_token}2", VaultUser.ToUpperInvariant(), "SRV2.example.com") { PlatformType = "Windows Domain", IsPrivileged = false, IsEnabled = false },
        new($"9_{_token}3", SidUser, "example.com") { PlatformType = "Windows Domain", Sid = Sid, IsPrivileged = true, IsEnabled = true }
    ];

    /// <summary>Two accounts BlueTrack already has from Self-Hosted: one by user name and address, one by the SID as its source ID.</summary>
    private async Task<(long ByName, long BySid)> SeedExistingAsync()
    {
        await using var connection = new SqlConnection(TestDatabase.ConnectionString);
        var source = await connection.QuerySingleAsync<int>("SELECT SourceSystemKey FROM dbo.dim_source_system WHERE SourceSystemCode = 'SELFHOSTED'");
        var byName = await connection.QuerySingleAsync<long>("""
            INSERT INTO dbo.fact_account (SourceSystemKey, SourceAccountId, AccountName, UserName, Address, IsDeleted, CreatedDate)
            OUTPUT inserted.AccountKey VALUES (@source, @id, @name, @user, 'srv2.example.com', 0, CAST(SYSDATETIME() AS DATE))
            """, new { source, id = $"{_token}_1", name = $"Operating System-{VaultUser}", user = VaultUser });
        var bySid = await connection.QuerySingleAsync<long>("""
            INSERT INTO dbo.fact_account (SourceSystemKey, SourceAccountId, AccountName, UserName, Address, IsDeleted, CreatedDate)
            OUTPUT inserted.AccountKey VALUES (@source, @sid, @name, @user, 'other.example.com', 0, CAST(SYSDATETIME() AS DATE))
            """, new { source, sid = Sid, name = $"Renamed-{SidUser}", user = $"{_token}_renamed" });
        return (byName, bySid);
    }

    private async Task<JsonArray> ListAsync(string query = "")
    {
        var response = await Client("TestUser.Admin").GetAsync($"/api/reports/pending-accounts?search={_token}{query}");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<JsonArray>())!;
    }

    private static JsonObject Row(JsonArray rows, string userName) =>
        rows.Select(r => r!.AsObject()).Single(r => string.Equals(r["userName"]!.GetValue<string>(), userName, StringComparison.OrdinalIgnoreCase));

    [Fact]
    public async Task TheList_IsMatchedToBlueTrackAccounts_ByNameAndAddress_OrBySid_AndFilters()
    {
        var (byName, bySid) = await SeedExistingAsync();
        Assert.Equal(2, await _repository.ReplaceAsync(Rows(), DateTime.UtcNow));

        var rows = await ListAsync();
        Assert.Equal(3, rows.Count);
        Assert.Null(Row(rows, NewUser)["trackedAccountKey"]);
        Assert.Equal(byName, Row(rows, VaultUser)["trackedAccountKey"]!.GetValue<long>());
        Assert.Equal(bySid, Row(rows, SidUser)["trackedAccountKey"]!.GetValue<long>());
        Assert.Null(Row(rows, VaultUser)["trackedBy"]);   // matched by itself, not tracked by anyone
        Assert.Equal("Administrators", Row(rows, NewUser)["privilegedCriteria"]!.GetValue<string>());

        Assert.Equal([NewUser], (await ListAsync("&tracked=false")).Select(r => r!["userName"]!.GetValue<string>()));
        Assert.Equal(2, (await ListAsync("&privileged=true")).Count);
        Assert.Single(await ListAsync("&enabled=false"));
        Assert.Equal(2, (await ListAsync("&platformType=Windows%20Domain")).Count);
        Assert.Equal(VaultUser.ToUpperInvariant(), (await ListAsync("&sort=IsEnabled:asc"))[0]!["userName"]!.GetValue<string>());

        var summary = (await Client("TestUser.Admin").GetFromJsonAsync<JsonObject>("/api/reports/pending-accounts/summary"))!;
        Assert.Equal(3, summary["accountCount"]!.GetValue<int>());
        Assert.Equal(2, summary["trackedCount"]!.GetValue<int>());
        Assert.Contains("Windows Server Local", summary["platformTypes"]!.AsArray().Select(p => p!.GetValue<string>()));
    }

    [Fact]
    public async Task Tracking_MakesABlueTrackAccountAtTheFirstStage_OncePerIdentity_KeptAcrossReads()
    {
        await _repository.ReplaceAsync(Rows(), DateTime.UtcNow);
        var key = Row(await ListAsync(), NewUser)["pendingAccountKey"]!.GetValue<int>();

        var response = await Client("TestUser.Admin").PostAsJsonAsync("/api/reports/pending-accounts/track", new { pendingAccountKeys = new[] { key } });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(1, (await response.Content.ReadFromJsonAsync<JsonObject>())!["tracked"]!.GetValue<int>());

        await using var connection = new SqlConnection(TestDatabase.ConnectionString);
        var account = await connection.QuerySingleAsync<(long AccountKey, string Code, string SourceAccountId, int Stage, int StartStage)>("""
            SELECT fa.AccountKey, s.SourceSystemCode, fa.SourceAccountId, p.CurrentStageKey, dbo.fn_StartStageKey()
            FROM dbo.fact_account fa
            JOIN dbo.dim_source_system s ON s.SourceSystemKey = fa.SourceSystemKey
            JOIN dbo.fact_account_progress p ON p.AccountKey = fa.AccountKey
            WHERE fa.UserName = @user
            """, new { user = NewUser });
        Assert.Equal(("PENDING", $"{NewUser}@srv1.example.com".ToLowerInvariant()), (account.Code, account.SourceAccountId));
        Assert.Equal(account.StartStage, account.Stage);
        var tracked = Row(await ListAsync(), NewUser);
        Assert.Equal(account.AccountKey, tracked["trackedAccountKey"]!.GetValue<long>());
        Assert.Equal("CyberArk Pending Accounts", tracked["trackedSource"]!.GetValue<string>());
        Assert.False(string.IsNullOrEmpty(tracked["trackedBy"]?.GetValue<string>()));

        // A new read keeps the link and who made it; tracking it again does nothing.
        await _repository.ReplaceAsync(Rows(), DateTime.UtcNow);
        var again = Row(await ListAsync(), NewUser);
        Assert.Equal(account.AccountKey, again["trackedAccountKey"]!.GetValue<long>());
        Assert.Equal(tracked["trackedBy"]!.GetValue<string>(), again["trackedBy"]!.GetValue<string>());
        var second = await Client("TestUser.Admin").PostAsJsonAsync("/api/reports/pending-accounts/track",
            new { pendingAccountKeys = new[] { again["pendingAccountKey"]!.GetValue<int>() } });
        Assert.Equal(0, (await second.Content.ReadFromJsonAsync<JsonObject>())!["tracked"]!.GetValue<int>());
        Assert.Equal(1, await connection.QuerySingleAsync<int>("SELECT COUNT(*) FROM dbo.fact_account WHERE UserName = @user", new { user = NewUser }));
    }

    [Fact]
    public async Task ATrackedAccount_CyberArkNowHas_IsLinkedToIt_AndMovesToOnboarded()
    {
        await _repository.ReplaceAsync(Rows(), DateTime.UtcNow);
        var key = Row(await ListAsync(), NewUser)["pendingAccountKey"]!.GetValue<int>();
        await Client("TestUser.Admin").PostAsJsonAsync("/api/reports/pending-accounts/track", new { pendingAccountKeys = new[] { key } });

        // Onboarded since, so the next Load brings it in from Self-Hosted; the next pull links it.
        await using var connection = new SqlConnection(TestDatabase.ConnectionString);
        var vault = await connection.QuerySingleAsync<long>("""
            INSERT INTO dbo.fact_account (SourceSystemKey, SourceAccountId, AccountName, UserName, Address, IsDeleted, CreatedDate)
            OUTPUT inserted.AccountKey
            SELECT SourceSystemKey, @id, @name, @user, 'SRV1.example.com', 0, CAST(SYSDATETIME() AS DATE) FROM dbo.dim_source_system WHERE SourceSystemCode = 'SELFHOSTED'
            """, new { id = $"{_token}_2", name = $"Operating System-{NewUser}", user = NewUser.ToUpperInvariant() });
        var userKey = await connection.QuerySingleAsync<int>("SELECT MIN(UserKey) FROM web.app_user");
        var (linked, _) = await _repository.LinkOnboardedAsync(userKey);
        Assert.True(linked >= 1);

        var (linkedTo, stage, onboarded) = await connection.QuerySingleAsync<(long, int, int?)>("""
            SELECT l.LinkedAccountKey, p.CurrentStageKey, dbo.fn_MilestoneStageKey(N'Onboarded')
            FROM dbo.fact_account fa
            JOIN dbo.dim_source_system s ON s.SourceSystemKey = fa.SourceSystemKey AND s.SourceSystemCode = 'PENDING'
            JOIN dbo.vw_linked_feed_account l ON l.AccountKey = fa.AccountKey
            JOIN dbo.fact_account_progress p ON p.AccountKey = fa.AccountKey
            WHERE fa.UserName = @user
            """, new { user = NewUser });
        Assert.Equal(vault, linkedTo);
        if (onboarded is not null) Assert.Equal(onboarded.Value, stage);
    }

    [Fact]
    public async Task TheList_NeedsViewDiscoveredAccounts_AndTrackingNeedsManageDiscoveredAccounts()
    {
        var viewer = Client("TestUser.Viewer");
        Assert.Equal(HttpStatusCode.Forbidden, (await viewer.GetAsync("/api/reports/pending-accounts")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await viewer.GetAsync("/api/reports/pending-accounts/summary")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await viewer.GetAsync("/api/reports/pending-accounts/export?format=csv")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await viewer.PostAsJsonAsync("/api/reports/pending-accounts/track", new { pendingAccountKeys = new[] { 1 } })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest,
            (await Client("TestUser.Admin").PostAsJsonAsync("/api/reports/pending-accounts/track", new { pendingAccountKeys = Array.Empty<int>() })).StatusCode);
    }

    [Fact]
    public async Task TheExport_IsTheFilteredList_WithItsColumns()
    {
        await _repository.ReplaceAsync(Rows(), DateTime.UtcNow);
        var csv = await Client("TestUser.Admin").GetStringAsync($"/api/reports/pending-accounts/export?format=csv&search={_token}&privileged=false");
        Assert.Contains("Platform type,Account type,Address,Domain,Username,Display name,Privileged,Privileged because,Enabled", csv);
        Assert.Contains(VaultUser.ToUpperInvariant(), csv);   // the only one not privileged
        Assert.DoesNotContain(NewUser, csv);
    }

    [Fact]
    public async Task Clearing_EmptiesTheList_ButKeepsTheAccountsTracked()
    {
        await _repository.ReplaceAsync(Rows(), DateTime.UtcNow);
        var key = Row(await ListAsync(), NewUser)["pendingAccountKey"]!.GetValue<int>();
        await Client("TestUser.Admin").PostAsJsonAsync("/api/reports/pending-accounts/track", new { pendingAccountKeys = new[] { key } });

        Assert.Equal(3, await _repository.ClearAsync());
        Assert.Empty(await ListAsync());
        await using var connection = new SqlConnection(TestDatabase.ConnectionString);
        Assert.Equal(1, await connection.QuerySingleAsync<int>("SELECT COUNT(*) FROM dbo.fact_account WHERE UserName = @user AND IsDeleted = 0", new { user = NewUser }));
    }
}
