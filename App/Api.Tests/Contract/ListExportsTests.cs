using System.Net;
using System.Net.Http.Json;
using System.Text;
using BlueTrack.Api.Tests.Integration;
using Dapper;
using Microsoft.Data.SqlClient;
using Xunit;

namespace BlueTrack.Api.Tests.Contract;

/// <summary>
/// D-420: Targets, Access Groups, Risk Exceptions and Applications export as CSV or Excel. The first three lists'
/// exports use their import's columns, so an exported file, changed and imported back, updates the same records;
/// the columns after those are only for reading and the import ignores them.
/// </summary>
public class ListExportsTests : IClassFixture<BlueTrackWebApplicationFactory>
{
    private readonly BlueTrackWebApplicationFactory _factory;

    public ListExportsTests(BlueTrackWebApplicationFactory factory) => _factory = factory;

    private HttpClient Client(string user)
    {
        var client = _factory.CreateClient();
        client.DefaultRequestHeaders.Add(TestAuthHandler.TestUserHeaderName, user);
        return client;
    }

    private static MultipartFormDataContent Upload(string csv)
    {
        var content = new MultipartFormDataContent();
        var file = new ByteArrayContent(Encoding.UTF8.GetBytes(csv));
        file.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("text/csv");
        content.Add(file, "file", "export.csv");
        return content;
    }

    private static string[] Lines(string csv) => csv.TrimStart('﻿').Split(["\r\n", "\n"], StringSplitOptions.RemoveEmptyEntries);

    private sealed class ImportResult
    {
        public int TotalRows { get; set; }
        public int CreatedCount { get; set; }
        public int UpdatedCount { get; set; }
        public List<ImportError> Errors { get; set; } = [];
    }

    private sealed class ImportError
    {
        public int RowNumber { get; set; }
        public string Error { get; set; } = "";
    }

    [Fact]
    public async Task Targets_ExportInTheImportsColumns_AndTheFileImportsBackOntoTheSameTarget()
    {
        var admin = Client("TestUser.Admin");
        var token = Guid.NewGuid().ToString("N")[..10];
        var name = $"ExportRT_{token}";
        var adGuid = Guid.NewGuid().ToString();
        await using var connection = new SqlConnection(TestDatabase.ConnectionString);
        try
        {
            var created = await (await admin.PostAsync("/api/admin/risk-scoring/import/target-inventory", Upload(
                $"TargetType,TargetName,RiskScore,Description,DiscoverySource,Domain,Tags,ADGuid\nServer,{name},300,Round trip,,corp-{token}.example,tag{token},{adGuid}\n")))
                .Content.ReadFromJsonAsync<ImportResult>();
            Assert.Empty(created!.Errors);

            var lines = Lines(await admin.GetStringAsync($"/api/admin/targets/export?format=csv&search={name}"));
            Assert.StartsWith("TargetType,TargetName,RiskScore,Description,DiscoverySource,Domain,Tags,", lines[0]);
            var headers = lines[0].Split(',');
            Assert.Equal(["Domain shown", "Application", "Linked to", "Accounts", "All identifiers", "Modified"], headers[^6..]);
            var row = Assert.Single(lines[1..]).Split(',');
            Assert.Equal(("Server", name, "300", $"corp-{token}.example", $"tag{token}"), (row[0], row[1], row[2], row[5], row[6]));
            Assert.Equal(adGuid, row[Array.IndexOf(headers, "ADGuid")]);
            Assert.Equal($"ADGuid: {adGuid}", row[Array.IndexOf(headers, "All identifiers")]);

            // The same file with a new score: the same target is updated, not a new one made.
            row[2] = "450";
            var reimported = await (await admin.PostAsync("/api/admin/risk-scoring/import/target-inventory", Upload($"{lines[0]}\n{string.Join(',', row)}\n")))
                .Content.ReadFromJsonAsync<ImportResult>();
            Assert.Empty(reimported!.Errors);
            Assert.Equal([450], await connection.QueryAsync<int>("SELECT RiskScore FROM web.dim_target WHERE TargetName = @name", new { name }));

            // An admin page: a viewer can't export it.
            Assert.Equal(HttpStatusCode.Forbidden, (await Client("TestUser.Viewer").GetAsync("/api/admin/targets/export?format=csv")).StatusCode);
        }
        finally
        {
            foreach (var key in await connection.QueryAsync<int>("SELECT TargetKey FROM web.dim_target WHERE TargetName = @name", new { name }))
            {
                await admin.DeleteAsync($"/api/admin/targets/{key}");
            }
        }
    }

    [Fact]
    public async Task AccessGroups_ExportInTheImportsColumns_FilteredByTag_AndTheFileImportsBack()
    {
        var admin = Client("TestUser.Admin");
        var token = Guid.NewGuid().ToString("N")[..10];
        var identifier = $"S-1-5-21-{token}";
        await using var connection = new SqlConnection(TestDatabase.ConnectionString);
        try
        {
            var created = await (await admin.PostAsync("/api/admin/risk-scoring/import/access-group-inventory", Upload(
                $"GroupName,GroupIdentifier,GroupScope,BaseRiskScore,Description,Tags\nExportRT_{token},{identifier},Domain,200,Round trip,tag{token}\n")))
                .Content.ReadFromJsonAsync<ImportResult>();
            Assert.Empty(created!.Errors);

            var lines = Lines(await admin.GetStringAsync($"/api/admin/access-groups/export?format=csv&tag=tag{token}"));
            Assert.Equal("GroupName,GroupIdentifier,GroupScope,BaseRiskScore,Description,Tags,Computed risk score,Found on target,Source of record,Source of record address,Discovery source,Modified", lines[0]);
            var row = Assert.Single(lines[1..]).Split(',');
            Assert.Equal(($"ExportRT_{token}", identifier, "Domain", "200", "Round trip", $"tag{token}"), (row[0], row[1], row[2], row[3], row[4], row[5]));

            row[3] = "350";
            var reimported = await (await admin.PostAsync("/api/admin/risk-scoring/import/access-group-inventory", Upload($"{lines[0]}\n{string.Join(',', row)}\n")))
                .Content.ReadFromJsonAsync<ImportResult>();
            Assert.Empty(reimported!.Errors);
            Assert.Equal([350], await connection.QueryAsync<int>("SELECT BaseRiskScore FROM web.dim_access_group WHERE GroupIdentifier = @identifier", new { identifier }));

            Assert.Equal(HttpStatusCode.Forbidden, (await Client("TestUser.Viewer").GetAsync("/api/admin/access-groups/export?format=csv")).StatusCode);
        }
        finally
        {
            foreach (var key in await connection.QueryAsync<int>("SELECT AccessGroupKey FROM web.dim_access_group WHERE GroupIdentifier = @identifier", new { identifier }))
            {
                await admin.DeleteAsync($"/api/admin/access-groups/{key}");
            }
        }
    }

    [Fact]
    public async Task RiskExceptions_ExportTheListsColumns_WithItsStatusFilter()
    {
        var viewer = Client("TestUser.Viewer");
        var lines = Lines(await viewer.GetStringAsync("/api/risk-exceptions/export?format=csv&status=Active"));
        Assert.Equal("Exception ID,Scope,Applies to,Justification,Requested by,Approvals,Approved by,Approval date,Review date,Status,Ticket,Source tool,Source ID,Source URL", lines[0]);
        var matching = await viewer.GetAsync("/api/risk-exceptions?status=Active&pageSize=1");
        Assert.Equal(int.Parse(matching.Headers.GetValues("X-Filtered-Count").Single()), lines.Length - 1);
        Assert.Equal(HttpStatusCode.Forbidden, (await Client("TestUser.DoesNotExist").GetAsync("/api/risk-exceptions/export?format=csv")).StatusCode);
    }

    [Fact]
    public async Task Applications_ExportInTheImportsColumns_AndTheWholeFileImportsBackUnchanged()
    {
        var admin = Client("TestUser.Admin");
        var code = $"EX{Guid.NewGuid():N}"[..10];
        await using var connection = new SqlConnection(TestDatabase.ConnectionString);
        try
        {
            var created = await (await admin.PostAsync("/api/admin/application-mapping/import/applications", Upload(
                $"ApplicationCode,ApplicationName,OwnerName,OwnerEmail\n{code},Export {code},Jane Owner,jane@example.com\n"))).Content.ReadFromJsonAsync<ImportResult>();
            Assert.Empty(created!.Errors);

            var csv = await admin.GetStringAsync("/api/applications/export?format=csv");
            var lines = Lines(csv);
            Assert.Equal("ApplicationCode,ApplicationName,Description,OwnerName,OwnerEmail,TechnicalName,TechnicalEmail,Notes,Safes,Accounts,Targets,Risk exceptions", lines[0]);
            Assert.Contains($"{code},Export {code},,Jane Owner,jane@example.com,,,,0,0,0,0", lines);

            // The whole file, imported back as a preview, changes nothing.
            var preview = await (await admin.PostAsync("/api/admin/application-mapping/import/applications?dryRun=true", Upload(csv.TrimStart('﻿'))))
                .Content.ReadFromJsonAsync<ImportResult>();
            Assert.Equal((lines.Length - 1, 0, 0), (preview!.TotalRows, preview.CreatedCount, preview.UpdatedCount));
            Assert.Empty(preview.Errors);

            Assert.Equal(HttpStatusCode.Forbidden, (await Client("TestUser.Viewer").GetAsync("/api/applications/export?format=csv")).StatusCode);
        }
        finally
        {
            await connection.ExecuteAsync("DELETE FROM web.dim_application WHERE ApplicationCode = @code", new { code });
        }
    }
}
