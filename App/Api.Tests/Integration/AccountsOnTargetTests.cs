using BlueTrack.Api.Data;
using Dapper;
using Microsoft.Data.SqlClient;
using Xunit;

namespace BlueTrack.Api.Tests.Integration;

/// <summary>
/// D-407: the Accounts list's target filter (?target=) and the Targets list's account count. Both read
/// web.account_target_map: a target's own accounts, and on a primary those of the targets linked to it (D-229); a linked
/// target shows only its own. Deleted accounts are left out of the count, as the list hides them by default.
/// </summary>
public class AccountsOnTargetTests
{
    [Fact]
    public async Task TheTargetFilterAndTheAccountCount_FollowTheMap_AndTheLinkedTargets()
    {
        await using var connection = new SqlConnection(TestDatabase.ConnectionString);
        await connection.OpenAsync();
        var suffix = Guid.NewGuid().ToString("N")[..8];
        var stageKey = await connection.QuerySingleAsync<int>("SELECT StageKey FROM dbo.dim_blueprint_stage WHERE StageName = 'Discovered'");
        var statusKey = await connection.QuerySingleAsync<int>("SELECT StatusKey FROM dbo.dim_progress_status WHERE StatusName = 'Not Started'");

        async Task<long> Account(string name, bool deleted = false)
        {
            var key = await connection.QuerySingleAsync<long>(
                "INSERT INTO fact_account (SourceSystemKey, SourceAccountId, AccountName, UserName, IsDeleted) OUTPUT inserted.AccountKey VALUES (1, @Id, @Name, @Name, @Deleted)",
                new { Id = $"IntegrationTest_{Guid.NewGuid():N}", Name = $"OnTarget-{suffix}-{name}", Deleted = deleted });
            await connection.ExecuteAsync("INSERT INTO fact_account_progress (AccountKey, CurrentStageKey, CurrentStatusKey) VALUES (@key, @stageKey, @statusKey)",
                new { key, stageKey, statusKey });
            return key;
        }

        async Task<int> Target(string name) => await connection.QuerySingleAsync<int>("""
            INSERT INTO web.dim_target (TargetTypeKey, TargetName, RiskScore)
            OUTPUT inserted.TargetKey
            VALUES ((SELECT TargetTypeKey FROM web.dim_target_type WHERE TypeCode = 'Server'), @Name, 500)
            """, new { Name = $"IntegrationTest_OnTarget_{suffix}_{name}" });

        Task Map(long accountKey, int targetKey, string method) =>
            connection.ExecuteAsync("INSERT INTO web.account_target_map (AccountKey, TargetKey, SourceMethod) VALUES (@accountKey, @targetKey, @method)",
                new { accountKey, targetKey, method });

        var primary = await Target("primary");
        var linked = await Target("linked");
        var other = await Target("other");
        var onPrimary = await Account("a-primary");
        var onBoth = await Account("b-both");
        var onLinked = await Account("c-linked");
        var deleted = await Account("d-deleted", deleted: true);
        var elsewhere = await Account("e-elsewhere");
        long[] accounts = [onPrimary, onBoth, onLinked, deleted, elsewhere];

        try
        {
            await connection.ExecuteAsync("INSERT INTO web.target_link (LinkedTargetKey, PrimaryTargetKey, LinkMethod) VALUES (@linked, @primary, 'Manual')", new { linked, primary });
            await Map(onPrimary, primary, "AddressDerived");
            await Map(onBoth, primary, "ManualImport");
            await Map(onBoth, linked, "AddressDerived");   // counted once on the primary
            await Map(onLinked, linked, "ETL");
            await Map(deleted, primary, "ManualImport");
            await Map(elsewhere, other, "ManualImport");

            var repository = new AccountProgressRepository(new TestDbConnectionFactory());
            var sort = new List<(string, bool)> { ("userName", false) };

            var onPrimaryPage = await repository.GetSummaryListAsync(sortBy: sort, targetKey: primary);
            Assert.Equal([onPrimary, onBoth, onLinked], onPrimaryPage.Select(a => a.AccountKey));
            Assert.Equal(3, await repository.GetFilteredCountAsync(targetKey: primary));
            Assert.Equal([onBoth, onLinked], (await repository.GetSummaryListAsync(sortBy: sort, targetKey: linked)).Select(a => a.AccountKey));
            Assert.Equal([onPrimary, onBoth, onLinked, deleted], (await repository.GetSummaryListAsync(sortBy: sort, deleted: "Show", targetKey: primary)).Select(a => a.AccountKey));
            Assert.Equal([onPrimary, onBoth, onLinked], (await repository.GetFilteredKeysAsync(null, null, null, null, null, 100, targetKey: primary)).Order());
            Assert.Equal(3, (await repository.GetExportRowsAsync(null, null, null, null, sort, null, null, null, null, null, 100, targetKey: primary)).Count);

            var targets = new TargetRepository(new TestDbConnectionFactory());
            Assert.Equal(3, (await targets.GetByKeyAsync(primary))!.AccountCount);
            Assert.Equal(2, (await targets.GetByKeyAsync(linked))!.AccountCount);
            Assert.Equal(1, (await targets.GetByKeyAsync(other))!.AccountCount);

            var listed = await targets.GetAllAsync(sortBy: [("accountCount", true)], search: $"IntegrationTest_OnTarget_{suffix}_", linked: "Show");
            Assert.Equal([(primary, 3), (linked, 2), (other, 1)], listed.Select(t => (t.TargetKey, t.AccountCount)));
        }
        finally
        {
            await connection.ExecuteAsync("""
                DELETE FROM web.target_link WHERE LinkedTargetKey = @linked;
                DELETE FROM web.account_target_map WHERE AccountKey IN @accounts;
                DELETE FROM web.account_risk_score WHERE AccountKey IN @accounts;
                DELETE FROM dbo.fact_account_progress_history WHERE AccountKey IN @accounts;
                DELETE FROM dbo.fact_account_progress WHERE AccountKey IN @accounts;
                DELETE FROM fact_account WHERE AccountKey IN @accounts;
                DELETE FROM web.dim_target WHERE TargetKey IN @targets;
                """, new { linked, accounts, targets = new[] { primary, linked, other } });
        }
    }
}
