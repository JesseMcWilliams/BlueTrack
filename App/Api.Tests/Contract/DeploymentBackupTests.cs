using System.Net;
using System.Net.Http.Json;
using Xunit;

namespace BlueTrack.Api.Tests.Contract;

/// <summary>
/// D-117: the Deployment page's "Backup App" button. Restores
/// web.app_config.BackupFolder to its original value afterward, matching
/// AdminControllersFunctionalTests's singleton-row convention. This test
/// does trigger a real BACKUP DATABASE against BlueTrackTest -- consistent
/// with this project's "real infrastructure, not mocks" testing philosophy
/// (Design_Testing-Strategy.md) -- writing a real (small, disposable-database)
/// .bak file into a folder the test owns (TestBackupFolder) and deletes
/// afterward. It used to write to SQL Server's own default backup directory
/// and never delete it: about 19 GB of test backups by 2026-12-17.
/// </summary>
public class DeploymentBackupTests : IClassFixture<BlueTrackWebApplicationFactory>
{
    private readonly BlueTrackWebApplicationFactory _factory;

    public DeploymentBackupTests(BlueTrackWebApplicationFactory factory)
    {
        _factory = factory;
    }

    private HttpClient AdminClient()
    {
        var client = _factory.CreateClient();
        client.DefaultRequestHeaders.Add(TestAuthHandler.TestUserHeaderName, "TestUser.Admin");
        return client;
    }

    [Fact]
    public async Task Backup_NoBackupFolderConfigured_ReturnsBadRequest()
    {
        var client = AdminClient();
        var original = await client.GetFromJsonAsync<ConfigResponse>("/api/admin/configuration");

        try
        {
            await SetBackupFolderAsync(client, original!, null);

            var response = await client.PostAsync("/api/admin/deployment/backup", null);

            Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        }
        finally
        {
            await SetBackupFolderAsync(client, original!, original!.BackupFolder);
        }
    }

    [Fact]
    public async Task Backup_RealBackupFolder_TriggersRealBackup_ReturnsDownloadableZip()
    {
        var client = AdminClient();
        var original = await client.GetFromJsonAsync<ConfigResponse>("/api/admin/configuration");
        var backupFolder = await BlueTrack.Api.Tests.Integration.TestBackupFolder.CreateAsync();

        try
        {
            await SetBackupFolderAsync(client, original!, backupFolder);

            var response = await client.PostAsync("/api/admin/deployment/backup", null);

            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            Assert.Equal("application/zip", response.Content.Headers.ContentType?.MediaType);
            var bytes = await response.Content.ReadAsByteArrayAsync();
            Assert.True(bytes.Length > 0);

            // A real zip file starts with the local file header signature "PK\x03\x04".
            Assert.Equal((byte)'P', bytes[0]);
            Assert.Equal((byte)'K', bytes[1]);
            Assert.Single(Directory.GetFiles(backupFolder, "*.bak"));
        }
        finally
        {
            await SetBackupFolderAsync(client, original!, original!.BackupFolder);
            Directory.Delete(backupFolder, recursive: true);
        }
    }

    private static Task SetBackupFolderAsync(HttpClient client, ConfigResponse based, string? backupFolder) =>
        client.PutAsJsonAsync("/api/admin/configuration", new
        {
            idleTimeoutMinutes = based.IdleTimeoutMinutes,
            breadcrumbPosition = based.BreadcrumbPosition,
            exceptionIdPattern = based.ExceptionIdPattern,
            lockTimeoutMinutes = based.LockTimeoutMinutes,
            retentionDays = based.RetentionDays,
            logReadEvents = based.LogReadEvents,
            backupFolder,
            activeRiskAlgorithm = based.ActiveRiskAlgorithm
        });

    private sealed class ConfigResponse
    {
        public int IdleTimeoutMinutes { get; set; }
        public string BreadcrumbPosition { get; set; } = "";
        public string ExceptionIdPattern { get; set; } = "";
        public int LockTimeoutMinutes { get; set; }
        public int? RetentionDays { get; set; }
        public bool LogReadEvents { get; set; }
        public string? BackupFolder { get; set; }
        public string ActiveRiskAlgorithm { get; set; } = "";
    }
}
