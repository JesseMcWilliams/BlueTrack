using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using BlueTrack.Api.Dna;
using BlueTrack.Api.Tests.Integration;
using ClosedXML.Excel;
using Dapper;
using Microsoft.Data.SqlClient;
using Xunit;

namespace BlueTrack.Api.Tests.Contract;

/// <summary>
/// D-446: DNA workbooks merge by system. For each machine and scan type the newest scan's rows are kept, whatever order the
/// workbooks are imported in; Replace drops everything first; a DNA feed imports every workbook it hasn't imported yet.
/// </summary>
[Collection("DnaImport")]
public class DnaMergeTests(BlueTrackWebApplicationFactory factory) : IClassFixture<BlueTrackWebApplicationFactory>, IAsyncLifetime
{
    private const string Windows = "Windows Scan";
    private const string Database = "Database Scan";
    private static readonly DateTime Older = new(2026, 11, 1, 9, 0, 0);
    private static readonly DateTime Newer = new(2026, 11, 5, 11, 10, 30);
    private readonly string _token = $"dm{Guid.NewGuid():N}"[..10];

    public Task InitializeAsync() => ClearAsync();
    public Task DisposeAsync() => ClearAsync();

    private static async Task ClearAsync()
    {
        await using var connection = new SqlConnection(TestDatabase.ConnectionString);
        await connection.ExecuteAsync("DELETE FROM web.dna_account; DELETE FROM web.dna_hard_coded_credential; DELETE FROM web.dna_import;");
    }

    private HttpClient Admin()
    {
        var client = factory.CreateClient();
        client.DefaultRequestHeaders.Add(TestAuthHandler.TestUserHeaderName, "TestUser.Admin");
        return client;
    }

    private sealed record Row(string Sheet, string? Machine, string Account, string Type = "Local");

    /// <summary>A workbook in the newer report's shape; <paramref name="scanned"/> null leaves the date line out; hardCoded null leaves its sheet out.</summary>
    private static byte[] Workbook(DateTime? scanned, IEnumerable<Row> rows, (string Machine, string Account)[]? hardCoded = null)
    {
        using var workbook = new XLWorkbook();
        // As in a real report: the Executive Summary shows a date left over from DNA's template, which must not be used.
        var summary = workbook.AddWorksheet("Executive Summary");
        summary.Cell(4, 2).Value = "Scan date";
        summary.Cell(4, 3).Value = "Tuesday, July 2, 2030 7:16:33 PM";
        foreach (var group in rows.GroupBy(r => r.Sheet))
        {
            var sheet = workbook.AddWorksheet(group.Key);
            sheet.Cell(1, 1).Value = "CyberArk DNA | Discovery and Audit Report";
            if (scanned is { } date) sheet.Cell(3, 3).Value = "Date: " + date.ToString("dddd, MMMM d, yyyy h:mm:ss tt", CultureInfo.InvariantCulture);
            sheet.Cell(11, 1).Value = "Machine Name"; sheet.Cell(11, 2).Value = "Account Name"; sheet.Cell(11, 3).Value = "Account Type";
            var r = 12;
            foreach (var row in group)
            {
                sheet.Cell(r, 1).Value = row.Machine; sheet.Cell(r, 2).Value = row.Account; sheet.Cell(r, 3).Value = row.Type;
                r++;
            }
        }
        if (hardCoded is not null)
        {
            var sheet = workbook.AddWorksheet("Hard-Coded Credentials");
            sheet.Cell(2, 1).Value = "Machine Name"; sheet.Cell(2, 2).Value = "Account Name"; sheet.Cell(2, 3).Value = "Hard-Coded in File";
            for (var i = 0; i < hardCoded.Length; i++)
            {
                sheet.Cell(3 + i, 1).Value = hardCoded[i].Machine; sheet.Cell(3 + i, 2).Value = hardCoded[i].Account; sheet.Cell(3 + i, 3).Value = @"C:\app\web.config";
            }
        }
        using var stream = new MemoryStream();
        workbook.SaveAs(stream);
        return stream.ToArray();
    }

    private async Task<HttpResponseMessage> PostAsync(byte[] bytes, string? mode = null, string? scanDate = null, string fileName = "dna.xlsx")
    {
        var content = new MultipartFormDataContent { { new ByteArrayContent(bytes), "file", fileName } };
        if (mode is not null) content.Add(new StringContent(mode), "mode");
        if (scanDate is not null) content.Add(new StringContent(scanDate), "scanDate");
        return await Admin().PostAsync("/api/admin/dna/import", content);
    }

    private async Task<JsonObject> ImportAsync(byte[] bytes, string? mode = null, string? scanDate = null, string fileName = "dna.xlsx")
    {
        var response = await PostAsync(bytes, mode, scanDate, fileName);
        Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync());
        return (await response.Content.ReadFromJsonAsync<JsonObject>())!;
    }

    private static async Task<List<string>> StoredAsync(string table = "dna_account")
    {
        await using var connection = new SqlConnection(TestDatabase.ConnectionString);
        return (await connection.QueryAsync<string>($"SELECT CONCAT(MachineName, N'/', AccountName) FROM web.{table}")).Order(StringComparer.Ordinal).ToList();
    }

    private byte[] FirstScan() => Workbook(Older,
        [new(Windows, "SRV01", "a"), new(Windows, "SRV01", "removed"), new(Windows, "SRV02", "c"), new(Database, "SRV01", "sa", "Database Sql Login")]);

    private byte[] SecondScan() => Workbook(Newer, [new(Windows, "SRV01.corp.example", "a"), new(Windows, "SRV03", "d")]);

    private static readonly string[] Merged = ["SRV01.corp.example/a", "SRV01/sa", "SRV02/c", "SRV03/d"];

    [Fact]
    public async Task OverlappingScans_AddUp_AndTheNewestScanOfASystemWins_InEitherOrder()
    {
        await ImportAsync(FirstScan(), fileName: "first.xlsx");
        var second = await ImportAsync(SecondScan(), fileName: "second.xlsx");
        // SRV01 (the same machine by its short name) has the second scan's accounts only; SRV02 wasn't in it, so it stays,
        // and so does SRV01's database account, since the second workbook has no database scan.
        Assert.Equal(Merged, await StoredAsync());
        Assert.Equal(0, second["latest"]!["skippedAccountCount"]!.GetValue<int>());
        Assert.Equal(Newer, second["latest"]!["scannedAt"]!.GetValue<DateTime>());
        Assert.Equal([("second.xlsx", 2), ("first.xlsx", 2)],
            second["sources"]!.AsArray().Select(s => (s!["fileName"]!.GetValue<string>(), s["accountCount"]!.GetValue<int>())));

        // The older workbook again, late: SRV01's newer scan stays.
        var late = await ImportAsync(FirstScan(), fileName: "first-again.xlsx");
        Assert.Equal(Merged, await StoredAsync());
        Assert.Equal(2, late["latest"]!["skippedAccountCount"]!.GetValue<int>());

        await ClearAsync();
        await ImportAsync(SecondScan());
        await ImportAsync(FirstScan());
        Assert.Equal(Merged, await StoredAsync());
    }

    [Fact]
    public async Task TheReport_ShowsEachRowsScanAndWorkbook_AndSortsByScan()
    {
        await ImportAsync(FirstScan(), fileName: "first.xlsx");
        await ImportAsync(SecondScan(), fileName: "second.xlsx");
        var rows = (await Admin().GetFromJsonAsync<JsonArray>("/api/reports/dna-accounts?sort=ScannedAt:desc&pageSize=100"))!;
        Assert.Equal(["second.xlsx", "second.xlsx", "first.xlsx", "first.xlsx"], rows.Select(r => r!["sourceFile"]!.GetValue<string>()));
        Assert.Equal(Newer, rows[0]!["scannedAt"]!.GetValue<DateTime>());
        var csv = await Admin().GetStringAsync("/api/reports/dna-accounts/export?format=csv");
        Assert.Contains("Scan date,Workbook", csv);
        Assert.Contains("second.xlsx", csv);
    }

    [Fact]
    public async Task AShortNameTwoMachinesShare_IsItsOwnMachine()
    {
        await ImportAsync(Workbook(Older, [new(Windows, "WEB.one.example", "a"), new(Windows, "WEB.two.example", "b")]));
        await ImportAsync(Workbook(Newer, [new(Windows, "WEB", "c")]));
        Assert.Equal(["WEB.one.example/a", "WEB.two.example/b", "WEB/c"], await StoredAsync());
    }

    [Fact]
    public async Task ARowWithoutAMachine_IsReplacedByItsOwnDomainAndAccountOnly()
    {
        await ImportAsync(Workbook(Older, [new("NAC-DA-L", null, "svc", "Domain: one.example"), new("NAC-DA-L", null, "svc", "Domain: two.example"), new("NAC-DA-L", null, "old", "Domain: one.example")]));
        var second = await ImportAsync(Workbook(Newer, [new("NAC-DA-L", null, "SVC", "Domain: one.example")]));
        Assert.Equal(["/SVC", "/old", "/svc"], await StoredAsync());
        Assert.Equal(1, second["latest"]!["accountCount"]!.GetValue<int>());
    }

    [Fact]
    public async Task AHardCodedCredentialThatWasRemoved_Goes_ButOnlyWhenTheNewScanLookedForThem()
    {
        var account = new Row(Windows, "APP01", "a");
        await ImportAsync(Workbook(Older, [account], [("APP01", "fixed"), ("APP02", "kept")]));
        Assert.Equal(["APP01/fixed", "APP02/kept"], await StoredAsync("dna_hard_coded_credential"));

        await ImportAsync(Workbook(Newer, [account]));   // no hard-coded credentials sheet: it says nothing about them
        Assert.Equal(["APP01/fixed", "APP02/kept"], await StoredAsync("dna_hard_coded_credential"));

        await ImportAsync(Workbook(Newer.AddDays(1), [account], []));   // it looked, and APP01 has none
        Assert.Equal(["APP02/kept"], await StoredAsync("dna_hard_coded_credential"));

        await ImportAsync(Workbook(Older, [account], [("APP01", "fixed")]));   // the old scan again
        Assert.Equal(["APP02/kept"], await StoredAsync("dna_hard_coded_credential"));
    }

    [Fact]
    public async Task Replace_DropsEverythingStored_EvenANewerScan()
    {
        await ImportAsync(SecondScan());
        var replaced = await ImportAsync(FirstScan(), mode: "Replace");
        Assert.Equal(["SRV01/a", "SRV01/removed", "SRV01/sa", "SRV02/c"], await StoredAsync());
        Assert.Equal("Replace", replaced["latest"]!["importMode"]!.GetValue<string>());
        Assert.Equal(HttpStatusCode.BadRequest, (await PostAsync(FirstScan(), mode: "7")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await PostAsync(FirstScan(), mode: "Append")).StatusCode);
    }

    [Fact]
    public async Task AWorkbookWithoutAScanDate_NeedsOne_AndItsOwnDateComesFirst()
    {
        var undated = Workbook(null, [new(Windows, "SRV01", "undated")]);
        var refused = await PostAsync(undated);
        Assert.Equal(HttpStatusCode.BadRequest, refused.StatusCode);
        Assert.Contains("scan date", await refused.Content.ReadAsStringAsync());
        Assert.Equal(HttpStatusCode.BadRequest, (await PostAsync(undated, scanDate: "2199-01-01T00:00")).StatusCode);
        Assert.Empty(await StoredAsync());

        await ImportAsync(SecondScan(), scanDate: "2020-01-01T00:00");   // the workbook's own date is used
        await ImportAsync(undated, scanDate: "2026-11-02T08:00");
        Assert.Equal(["SRV01.corp.example/a", "SRV03/d"], await StoredAsync());
        await ImportAsync(undated, scanDate: "2026-11-09T08:00");
        Assert.Equal(["SRV01/undated", "SRV03/d"], await StoredAsync());
    }

    [Fact]
    public async Task DataImportedBeforeTheUpgrade_GivesWayToAnyScanOfTheSystem()
    {
        await using var connection = new SqlConnection(TestDatabase.ConnectionString);
        await connection.ExecuteAsync("""
            INSERT INTO web.dna_import (FileName, AccountCount) VALUES (N'before.xlsx', 2);
            DECLARE @k INT = SCOPE_IDENTITY();
            INSERT INTO web.dna_account (DnaImportKey, SheetCode, IsDomainAccount, MachineName, AccountName)
            VALUES (@k, N'Windows Scan', 0, N'SRV01', N'before'), (@k, N'Windows Scan', 0, N'SRV09', N'before');
            """);
        await ImportAsync(FirstScan());
        Assert.Equal(["SRV01/a", "SRV01/removed", "SRV01/sa", "SRV02/c", "SRV09/before"], await StoredAsync());
    }

    [Fact]
    public async Task ADnaFeed_MergesEveryWorkbookItHasntImported_Once()
    {
        var admin = Admin();
        var folder = Directory.CreateTempSubdirectory("BlueTrackDnaMerge_").FullName;
        int? key = null;
        try
        {
            string At(string name) => Path.Combine(folder, name);
            await File.WriteAllBytesAsync(At("first.xlsx"), FirstScan());
            await File.WriteAllBytesAsync(At("second.xlsx"), SecondScan());
            await File.WriteAllTextAsync(At("broken.xlsx"), "not a workbook");
            await File.WriteAllTextAsync(At("~$second.xlsx"), "Excel's lock file");

            var feed = new { displayName = $"{_token} DNA", feedType = "DnaReport", folderPath = folder, fileNamePattern = "*.xlsx", isEnabled = false, displayOrder = 971 };
            var created = await admin.PostAsJsonAsync("/api/admin/data-feeds", feed);
            Assert.Equal(HttpStatusCode.Created, created.StatusCode);
            key = (await created.Content.ReadFromJsonAsync<JsonObject>())!["dataFeedKey"]!.GetValue<int>();

            var run = await RunAsync(admin, key.Value, 1);
            Assert.Equal(("CompletedWithErrors", 6, 1), (run["outcome"]!.GetValue<string>(), run["totalRows"]!.GetValue<int>(), run["errorRows"]!.GetValue<int>()));
            Assert.Contains("broken.xlsx", run["errorMessage"]!.GetValue<string>());
            Assert.DoesNotContain("~$", run["errorMessage"]!.GetValue<string>());
            Assert.Equal(Merged, await StoredAsync());

            // Only the broken one is tried again; with it gone there is nothing new.
            Assert.Equal("Failed", (await RunAsync(admin, key.Value, 2))["outcome"]!.GetValue<string>());
            File.Delete(At("broken.xlsx"));
            run = await RunAsync(admin, key.Value, 3);
            Assert.Equal("Succeeded", run["outcome"]!.GetValue<string>());
            Assert.StartsWith("No new workbook", run["summary"]!.GetValue<string>());

            // A file saved again under its name is imported again.
            await File.WriteAllBytesAsync(At("first.xlsx"), Workbook(Newer.AddDays(2), [new(Windows, "SRV02", "changed")]));
            Assert.Equal(1, (await RunAsync(admin, key.Value, 4))["totalRows"]!.GetValue<int>());
            Assert.Equal(["SRV01.corp.example/a", "SRV01/sa", "SRV02/changed", "SRV03/d"], await StoredAsync());

            // Replace all: the newest file only, in place of everything.
            var update = await admin.PutAsJsonAsync($"/api/admin/data-feeds/{key}", new { feed.displayName, feed.feedType, feed.folderPath, feed.fileNamePattern, feed.isEnabled, feed.displayOrder, dnaReplaceAll = true });
            Assert.Equal(HttpStatusCode.NoContent, update.StatusCode);
            await RunAsync(admin, key.Value, 5);
            Assert.Equal(["SRV02/changed"], await StoredAsync());

            Assert.Equal(HttpStatusCode.BadRequest, (await admin.PostAsJsonAsync("/api/admin/data-feeds",
                new { displayName = $"{_token} bad", feedType = "Applications", folderPath = folder, fileNamePattern = "a.csv", dnaReplaceAll = true })).StatusCode);
        }
        finally
        {
            if (key is not null)
            {
                await using var connection = new SqlConnection(TestDatabase.ConnectionString);
                await connection.ExecuteAsync("DELETE FROM web.data_feed_run WHERE DataFeedKey = @key; DELETE FROM web.data_feed WHERE DataFeedKey = @key", new { key });
            }
            Directory.Delete(folder, recursive: true);
        }
    }

    /// <summary>Run now, then waits for the feed's <paramref name="runNumber"/>th run.</summary>
    private static async Task<JsonObject> RunAsync(HttpClient admin, int key, int runNumber)
    {
        for (var i = 0; i < 150; i++)
        {
            var started = await admin.PostAsJsonAsync("/api/admin/data-feeds/run", new { dataFeedKeys = new[] { key } });
            if (started.StatusCode == HttpStatusCode.Accepted) break;
            await Task.Delay(200);   // another test's feed run is going
        }
        for (var i = 0; i < 150; i++)
        {
            await Task.Delay(200);
            var runs = (await admin.GetFromJsonAsync<JsonArray>($"/api/admin/data-feeds/{key}/runs"))!;
            if (runs.Count >= runNumber) return runs[0]!.AsObject();
        }
        throw new TimeoutException($"Run {runNumber} of feed {key} didn't finish.");
    }

    [Theory]
    [InlineData(" Thursday, November 5, 2026 11:10:30 AM", "2026-11-05T11:10:30")]
    [InlineData("2026-11-05 11:10", "2026-11-05T11:10:00")]
    [InlineData("05/11/2026 11:10:30", null)]   // day or month first?
    [InlineData("not known", null)]
    public void AScanDate_IsReadOnlyWhenItCanMeanOneDay(string text, string? expected) =>
        Assert.Equal(expected is null ? (DateTime?)null : DateTime.Parse(expected, CultureInfo.InvariantCulture), DnaReportReader.ParseScanDate(text));

    [Fact]
    public void TheReader_TakesTheScanSheetsDate_NotTheExecutiveSummarys()
    {
        var workbook = DnaReportReader.ReadWorkbook(new MemoryStream(SecondScan()));
        Assert.Equal(Newer, workbook.ScannedAt);
        Assert.False(workbook.HasHardCodedSheet);
        Assert.Null(DnaReportReader.ReadWorkbook(new MemoryStream(Workbook(null, [new(Windows, "SRV01", "a")], []))).ScannedAt);
    }
}
