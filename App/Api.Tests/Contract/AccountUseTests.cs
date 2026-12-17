using System.Net.Http.Json;
using System.Text.Json.Nodes;
using BlueTrack.Api.Tests.Integration;
using Dapper;
using Microsoft.Data.SqlClient;
using Xunit;

namespace BlueTrack.Api.Tests.Contract;

/// <summary>
/// D-390: where an account is used as another account's logon or reconcile account -- the account page's Used by,
/// the Accounts list's Used as column, filter and export, and Reports > Logon and Reconcile Accounts. Accounts of its
/// own: tests that run alongside this one set links on the seeded accounts.
/// </summary>
public class AccountUseTests(BlueTrackWebApplicationFactory factory) : IClassFixture<BlueTrackWebApplicationFactory>, IAsyncLifetime
{
    private readonly CreatedRiskExceptions _created = new();
    private readonly string _tag = $"AcctUse{Guid.NewGuid():N}"[..16];
    private long _used, _logon1, _logon2, _reconcile, _deletedUser, _untrackedUser;
    private string _untrackedName = "";

    private HttpClient Viewer()
    {
        var client = factory.CreateClient();
        client.DefaultRequestHeaders.Add(TestAuthHandler.TestUserHeaderName, "TestUser.Viewer");
        return client;
    }

    public async Task InitializeAsync()
    {
        await using var connection = new SqlConnection(TestDatabase.ConnectionString);
        async Task<long> Account(string name, bool deleted = false)
        {
            var key = await connection.QuerySingleAsync<long>("""
                INSERT INTO dbo.fact_account (SourceSystemKey, SourceAccountId, AccountName, UserName, SafeKey, IsDeleted)
                OUTPUT inserted.AccountKey VALUES (1, @id, @name, @name, 1, @deleted)
                """, new { id = $"{_tag}_{Guid.NewGuid():N}", name = $"{_tag}-{name}", deleted });
            await connection.ExecuteAsync("""
                INSERT INTO dbo.fact_account_progress (AccountKey, CurrentStageKey, CurrentStatusKey)
                SELECT @key, (SELECT TOP (1) StageKey FROM dbo.dim_blueprint_stage ORDER BY StageOrder),
                       (SELECT StatusKey FROM dbo.dim_progress_status WHERE StatusName = 'In Progress')
                """, new { key });
            return _created.AddAccount(key);
        }
        _used = await Account("used");
        _logon1 = await Account("logon1");
        _logon2 = await Account("logon2");
        _reconcile = await Account("reconcile");
        _deletedUser = await Account("deleted", deleted: true);
        _untrackedUser = await Account("untracked");
        _untrackedName = $@"Gone Safe\{_tag}-gone";
        await connection.ExecuteAsync("""
            UPDATE dbo.fact_account SET LinkedLogonAccount = N'TestSafe01\used', LinkedLogonAccountKey = @used WHERE AccountKey IN (@logon1, @logon2, @deletedUser);
            UPDATE dbo.fact_account SET LinkedReconcileAccount = N'TestSafe01\used', LinkedReconcileAccountKey = @used WHERE AccountKey = @reconcile;
            UPDATE dbo.fact_account SET LinkedReconcileAccount = @untrackedName, LinkedReconcileAccountKey = NULL WHERE AccountKey = @untrackedUser;
            """, new { used = _used, logon1 = _logon1, logon2 = _logon2, deletedUser = _deletedUser, reconcile = _reconcile, untrackedUser = _untrackedUser, untrackedName = _untrackedName });
    }

    public Task DisposeAsync() => _created.DeleteAsync();

    [Fact]
    public async Task AccountDetail_ListsTheCurrentAccountsThatUseIt_LogonFirst()
    {
        var detail = await Viewer().GetFromJsonAsync<JsonObject>($"/api/account-progress/{_used}");

        var usedBy = detail!["usedBy"]!.AsArray().Select(u => (Type: u!["useType"]!.GetValue<string>(), Key: u["accountKey"]!.GetValue<long>(), HasPage: u["hasPage"]!.GetValue<bool>())).ToList();
        Assert.Equal(["Logon", "Logon", "Reconcile"], usedBy.Select(u => u.Type));
        Assert.Equal(new[] { _logon1, _logon2 }.Order(), usedBy.Take(2).Select(u => u.Key).Order());
        Assert.Equal(_reconcile, usedBy[2].Key);
        Assert.All(usedBy, u => Assert.True(u.HasPage));
        Assert.DoesNotContain(usedBy, u => u.Key == _deletedUser);   // a deleted account no longer uses it

        var unused = await Viewer().GetFromJsonAsync<JsonObject>($"/api/account-progress/{_logon1}");
        Assert.Empty(unused!["usedBy"]!.AsArray());
    }

    [Fact]
    public async Task AccountsList_UsedAsColumnAndFilter_AndTheExport()
    {
        var client = Viewer();
        async Task<List<JsonNode>> List(string usedAs) =>
            (await client.GetFromJsonAsync<JsonArray>($"/api/account-progress?search={_tag}&usedAs={usedAs}&pageSize=100"))!.Select(n => n!).ToList();

        var logon = Assert.Single(await List("Logon"));
        Assert.Equal(_used, logon["accountKey"]!.GetValue<long>());
        Assert.Equal(2, logon["usedAsLogonCount"]!.GetValue<int>());
        Assert.Equal(1, logon["usedAsReconcileCount"]!.GetValue<int>());
        Assert.Equal(_used, Assert.Single(await List("Reconcile"))["accountKey"]!.GetValue<long>());
        Assert.Equal(_used, Assert.Single(await List("Any"))["accountKey"]!.GetValue<long>());
        Assert.Equal(5, (await List("")).Count);   // every one of this test's accounts but the deleted one: no filter

        var csv = await client.GetStringAsync($"/api/account-progress/export?format=csv&search={_tag}&usedAs=Any");
        Assert.Contains("Used As", csv);
        Assert.Contains("Logon (2); Reconcile (1)", csv);
    }

    [Fact]
    public async Task Report_GroupsByTheUsedAccount_WithTheUntrackedOnesByName()
    {
        var rows = (await Viewer().GetFromJsonAsync<JsonArray>("/api/reports/account-use"))!;

        var used = rows.Single(r => r!["accountKey"]?.GetValue<long>() == _used)!;
        Assert.Equal(2, used["logonUses"]!.GetValue<int>());
        Assert.Equal(1, used["reconcileUses"]!.GetValue<int>());
        Assert.Contains("TestSafe01", used["usingSafes"]!.GetValue<string>());
        Assert.True(used["hasPage"]!.GetValue<bool>());

        var untracked = rows.Single(r => r!["cyberArkName"]!.GetValue<string>() == _untrackedName)!;
        Assert.Null(untracked["accountKey"]);
        Assert.Equal(1, untracked["reconcileUses"]!.GetValue<int>());

        var csv = await Viewer().GetStringAsync("/api/reports/account-use/export?format=csv");
        Assert.Contains("Reconcile account for", csv);
        Assert.Contains(_untrackedName, csv);
    }
}
