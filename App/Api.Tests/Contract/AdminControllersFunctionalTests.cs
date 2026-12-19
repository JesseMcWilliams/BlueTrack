using System.Net;
using System.Net.Http.Json;
using BlueTrack.Api.Data;
using BlueTrack.Api.Tests.Integration;
using Xunit;

namespace BlueTrack.Api.Tests.Contract;

/// <summary>
/// Layer 3: functional CRUD coverage for the Admin pages beyond the
/// permission-gate checks in AdminControllersPermissionTests. All state
/// created here is cleaned up by the test that created it (or, for the
/// singleton app_config row, restored to its original values) so this
/// class can run repeatedly without accumulating test data.
/// </summary>
public class AdminControllersFunctionalTests : IClassFixture<BlueTrackWebApplicationFactory>
{
    private readonly BlueTrackWebApplicationFactory _factory;

    public AdminControllersFunctionalTests(BlueTrackWebApplicationFactory factory)
    {
        _factory = factory;
    }

    private HttpClient AdminClient() =>
        WithHeader(_factory.CreateClient(), "TestUser.Admin");

    private static HttpClient WithHeader(HttpClient client, string username)
    {
        client.DefaultRequestHeaders.Add(TestAuthHandler.TestUserHeaderName, username);
        return client;
    }

    [Fact]
    public async Task Role_CreateUpdateDelete_RoundTrips()
    {
        var client = AdminClient();

        var createResponse = await client.PostAsJsonAsync("/api/admin/roles", new
        {
            roleName = "ContractTestRole",
            description = "Created by a contract test",
            permissionNames = new[] { "ViewDashboard" }
        });
        Assert.Equal(HttpStatusCode.Created, createResponse.StatusCode);
        var created = await createResponse.Content.ReadFromJsonAsync<RoleKeyResponse>();

        var updateResponse = await client.PutAsJsonAsync($"/api/admin/roles/{created!.RoleKey}", new
        {
            roleName = "ContractTestRole",
            description = "Updated by a contract test",
            permissionNames = new[] { "ViewDashboard", "ViewAuditLog" }
        });
        Assert.Equal(HttpStatusCode.NoContent, updateResponse.StatusCode);

        var roles = await client.GetFromJsonAsync<List<RoleSummaryResponse>>("/api/admin/roles");
        Assert.Contains(roles!, r => r.AppRoleKey == created.RoleKey && r.RoleName == "ContractTestRole");

        var deleteResponse = await client.DeleteAsync($"/api/admin/roles/{created.RoleKey}");
        Assert.Equal(HttpStatusCode.NoContent, deleteResponse.StatusCode);

        var rolesAfterDelete = await client.GetFromJsonAsync<List<RoleSummaryResponse>>("/api/admin/roles");
        Assert.DoesNotContain(rolesAfterDelete!, r => r.AppRoleKey == created.RoleKey);
    }

    [Fact]
    public async Task FieldMetadata_CreateUpdateDelete_RoundTrips()
    {
        var client = AdminClient();

        var createResponse = await client.PostAsJsonAsync("/api/admin/field-metadata", new
        {
            fieldName = "ContractTestField",
            displayLabel = "Contract Test Field",
            fieldType = "text",
            isRequired = false,
            displayOrder = 999
        });
        Assert.Equal(HttpStatusCode.Created, createResponse.StatusCode);
        var created = await createResponse.Content.ReadFromJsonAsync<FieldMetadataKeyResponse>();

        // D-214: Required Permission is chosen from the permission options; an unknown key is refused.
        var options = await client.GetFromJsonAsync<List<PermissionOption>>("/api/admin/field-metadata/permission-options");
        var approve = Assert.Single(options!, o => o.PermissionName == "ApproveExceptions");
        var badPermission = await client.PutAsJsonAsync($"/api/admin/field-metadata/{created!.FieldMetadataKey}", new
        {
            fieldName = "ContractTestField", displayLabel = "Updated Label", fieldType = "text", isRequired = true, requiredPermission = 999999, displayOrder = 999
        });
        Assert.Equal(HttpStatusCode.BadRequest, badPermission.StatusCode);

        var updateResponse = await client.PutAsJsonAsync($"/api/admin/field-metadata/{created!.FieldMetadataKey}", new
        {
            fieldName = "ContractTestField",
            displayLabel = "Updated Label",
            fieldType = "text",
            isRequired = true,
            requiredPermission = approve.PermissionKey,
            displayOrder = 999
        });
        Assert.Equal(HttpStatusCode.NoContent, updateResponse.StatusCode);
        var saved = (await client.GetFromJsonAsync<List<FieldMetadataResponse>>("/api/admin/field-metadata"))!
            .Single(f => f.FieldMetadataKey == created.FieldMetadataKey);
        Assert.Equal("ApproveExceptions", saved.RequiredPermissionName);

        var deleteResponse = await client.DeleteAsync($"/api/admin/field-metadata/{created.FieldMetadataKey}");
        Assert.Equal(HttpStatusCode.NoContent, deleteResponse.StatusCode);
    }

    [Fact]
    public async Task GroupRoleMapping_ResolveGroup_ResolvesAWellKnownBuiltInGroup()
    {
        var client = AdminClient();

        var response = await client.PostAsJsonAsync("/api/admin/group-role-mappings/resolve-group", new
        {
            groupName = "BUILTIN\\Users"
        });

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var result = await response.Content.ReadFromJsonAsync<ResolveGroupResultResponse>();
        Assert.NotNull(result);
        Assert.StartsWith("S-1-", result!.Sid);
    }

    [Fact]
    public async Task GroupRoleMapping_ResolveGroup_UnknownGroup_ReturnsNotFound()
    {
        var client = AdminClient();

        var response = await client.PostAsJsonAsync("/api/admin/group-role-mappings/resolve-group", new
        {
            groupName = "NoSuchGroup_ContractTest_9f8e7d"
        });

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    /// <summary>
    /// D-107/Archive_Planning_Outstanding-Work-Survey-2026-09-16.md: the generated script substitutes
    /// the resolved account name into Database/Manual/03_BlueTrack_GrantBackupStatusReaderRole.sql's
    /// __TARGET_ACCOUNT__ placeholder -- confirms the substitution actually
    /// happened (not just that a file came back) and that no placeholder
    /// text survives into the download.
    /// </summary>
    [Fact]
    public async Task GroupRoleMapping_GenerateBackupStatusReaderScript_SubstitutesResolvedAccount()
    {
        var client = AdminClient();

        var response = await client.PostAsJsonAsync("/api/admin/group-role-mappings/generate-backupstatus-reader-script", new
        {
            groupName = "BUILTIN\\Users"
        });

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("text/plain", response.Content.Headers.ContentType!.MediaType);
        var script = await response.Content.ReadAsStringAsync();
        Assert.Contains("db_backupstatus_reader", script);
        Assert.Contains("ALTER ROLE db_backupstatus_reader ADD MEMBER [BUILTIN\\Users]", script);
        Assert.DoesNotContain("__TARGET_ACCOUNT__", script);
    }

    [Fact]
    public async Task GroupRoleMapping_GenerateBackupStatusReaderScript_UnknownGroup_ReturnsNotFound()
    {
        var client = AdminClient();

        var response = await client.PostAsJsonAsync("/api/admin/group-role-mappings/generate-backupstatus-reader-script", new
        {
            groupName = "NoSuchGroup_ContractTest_9f8e7d"
        });

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task GroupRoleMapping_CreateAndDelete_RoundTrips()
    {
        var client = AdminClient();

        var createResponse = await client.PostAsJsonAsync("/api/admin/group-role-mappings", new
        {
            groupName = "BUILTIN\\Users",
            roleName = "Viewer"
        });
        Assert.Equal(HttpStatusCode.Created, createResponse.StatusCode);
        var created = await createResponse.Content.ReadFromJsonAsync<MappingKeyResponse>();

        var deleteResponse = await client.DeleteAsync($"/api/admin/group-role-mappings/{created!.MappingKey}");
        Assert.Equal(HttpStatusCode.NoContent, deleteResponse.StatusCode);
    }

    /// <summary>D-422: a mapping's role can be changed (audited); the provider and group can't, and a group can't hold a role twice.</summary>
    [Fact]
    public async Task GroupRoleMapping_Update_ChangesTheRole_RefusesADuplicate_AndIsAudited()
    {
        var client = AdminClient();
        var providers = await client.GetFromJsonAsync<List<MappableProviderItem>>("/api/admin/group-role-mappings/providers");
        var saml = Assert.Single(providers!, p => p.ProviderType == "SAML");
        var groupName = $"ContractTest-{Guid.NewGuid():N}"[..30];
        var first = (await (await client.PostAsJsonAsync("/api/admin/group-role-mappings", new { groupName, roleName = "Analyst", providerKey = saml.ProviderKey }))
            .Content.ReadFromJsonAsync<MappingKeyResponse>())!.MappingKey;
        var second = (await (await client.PostAsJsonAsync("/api/admin/group-role-mappings", new { groupName, roleName = "Approver", providerKey = saml.ProviderKey }))
            .Content.ReadFromJsonAsync<MappingKeyResponse>())!.MappingKey;
        try
        {
            Assert.Equal(HttpStatusCode.NoContent, (await client.PutAsJsonAsync($"/api/admin/group-role-mappings/{first}", new { roleName = "Viewer" })).StatusCode);
            var mappings = await client.GetFromJsonAsync<List<MappingListItemWithProvider>>("/api/admin/group-role-mappings");
            Assert.Equal("Viewer", Assert.Single(mappings!, m => m.MappingKey == first).RoleName);
            Assert.Equal(("Analyst", "Viewer"), await AuditFieldChanges.LatestAsync("identity_group_role_map", first.ToString(), "Role"));

            Assert.Equal(HttpStatusCode.Conflict, (await client.PutAsJsonAsync($"/api/admin/group-role-mappings/{first}", new { roleName = "Approver" })).StatusCode);
            Assert.Equal(HttpStatusCode.BadRequest, (await client.PutAsJsonAsync($"/api/admin/group-role-mappings/{first}", new { roleName = "NoSuchRole" })).StatusCode);
            Assert.Equal(HttpStatusCode.NotFound, (await client.PutAsJsonAsync("/api/admin/group-role-mappings/0", new { roleName = "Viewer" })).StatusCode);
            Assert.Equal(HttpStatusCode.Forbidden, (await WithHeader(_factory.CreateClient(), "TestUser.Viewer").PutAsJsonAsync($"/api/admin/group-role-mappings/{first}", new { roleName = "Admin" })).StatusCode);
        }
        finally
        {
            await client.DeleteAsync($"/api/admin/group-role-mappings/{first}");
            await client.DeleteAsync($"/api/admin/group-role-mappings/{second}");
        }
    }

    /// <summary>D-179: the list resolves each WindowsIntegrated SID to its group name for display.</summary>
    [Fact]
    public async Task GroupRoleMapping_GetAll_ResolvesWindowsSidsToGroupNames()
    {
        var client = AdminClient();

        var mappings = await client.GetFromJsonAsync<List<GroupRoleMappingListItem>>("/api/admin/group-role-mappings");

        // Seeded by 05_BlueTrack_Baseline_WebSeed.sql: BUILTIN\Administrators -> Admin.
        var bootstrap = Assert.Single(mappings!, m => m.ProviderType == "WindowsIntegrated" && m.IdentityGroupName == "S-1-5-32-544");
        Assert.Equal(@"BUILTIN\Administrators", bootstrap.GroupDisplayName);
    }

    private sealed record GroupRoleMappingListItem(int MappingKey, string ProviderType, string IdentityGroupName, string RoleName, string? GroupDisplayName);
    private sealed record MappableProviderItem(int ProviderKey, string ProviderType, string DisplayName, bool IsEnabled, string? GroupClaimType);
    private sealed record MappingListItemWithProvider(int MappingKey, int ProviderKey, string ProviderDisplayName, string IdentityGroupName, string RoleName);
    private sealed record ResolvedGroup(string ResolvedAccountName, string Sid, List<string> CurrentRoleNames);

    /// <summary>D-204: OIDC/SAML groups are mapped by their claim value, per provider; Windows stays the default.</summary>
    [Fact]
    public async Task GroupRoleMapping_SamlGroup_CreateResolveConflictAndDelete()
    {
        var client = AdminClient();
        var providers = await client.GetFromJsonAsync<List<MappableProviderItem>>("/api/admin/group-role-mappings/providers");
        var saml = Assert.Single(providers!, p => p.ProviderType == "SAML");
        Assert.Contains(providers!, p => p.ProviderType == "WindowsIntegrated" && p.GroupClaimType is null);
        Assert.DoesNotContain(providers!, p => p.ProviderType == "DevFakeAuth");
        var groupName = $"ContractTest-{Guid.NewGuid():N}"[..30];

        var create = await client.PostAsJsonAsync("/api/admin/group-role-mappings", new { groupName = $"  {groupName} ", roleName = "Analyst", providerKey = saml.ProviderKey });
        Assert.Equal(HttpStatusCode.Created, create.StatusCode);
        var created = await create.Content.ReadFromJsonAsync<MappingKeyResponse>();
        try
        {
            var mappings = await client.GetFromJsonAsync<List<MappingListItemWithProvider>>("/api/admin/group-role-mappings");
            var row = Assert.Single(mappings!, m => m.MappingKey == created!.MappingKey);
            Assert.Equal(groupName, row.IdentityGroupName); // stored as typed, trimmed -- no SID lookup
            Assert.Equal(saml.ProviderKey, row.ProviderKey);
            Assert.Equal(saml.DisplayName, row.ProviderDisplayName);

            var resolved = await (await client.PostAsJsonAsync("/api/admin/group-role-mappings/resolve-group", new { groupName, providerKey = saml.ProviderKey }))
                .Content.ReadFromJsonAsync<ResolvedGroup>();
            Assert.Equal(groupName, resolved!.Sid);
            Assert.Equal(["Analyst"], resolved.CurrentRoleNames);

            var duplicate = await client.PostAsJsonAsync("/api/admin/group-role-mappings", new { groupName, roleName = "Analyst", providerKey = saml.ProviderKey });
            Assert.Equal(HttpStatusCode.Conflict, duplicate.StatusCode);
        }
        finally
        {
            Assert.Equal(HttpStatusCode.NoContent, (await client.DeleteAsync($"/api/admin/group-role-mappings/{created!.MappingKey}")).StatusCode);
        }
    }

    [Fact]
    public async Task GroupRoleMapping_Create_UnknownProviderOrBlankClaimGroup_Returns400()
    {
        var client = AdminClient();
        var providers = await client.GetFromJsonAsync<List<MappableProviderItem>>("/api/admin/group-role-mappings/providers");
        var oidc = Assert.Single(providers!, p => p.ProviderType == "OIDC");

        Assert.Equal(HttpStatusCode.BadRequest,
            (await client.PostAsJsonAsync("/api/admin/group-role-mappings", new { groupName = "Anything", roleName = "Viewer", providerKey = 999999 })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest,
            (await client.PostAsJsonAsync("/api/admin/group-role-mappings", new { groupName = "   ", roleName = "Viewer", providerKey = oidc.ProviderKey })).StatusCode);
    }

    /// <summary>Backs the Role dropdown on the Group → Role Mapping admin page's Add Mapping form.</summary>
    [Fact]
    public async Task GroupRoleMapping_GetRoles_ReturnsTheRealRoleCatalog()
    {
        var client = AdminClient();

        var roles = await client.GetFromJsonAsync<List<RoleSummaryResponse>>("/api/admin/group-role-mappings/roles");

        Assert.NotNull(roles);
        Assert.Contains(roles!, r => r.RoleName == "Admin");
    }

    [Fact]
    public async Task IdentityProvider_CreateUpdateDelete_RoundTrips()
    {
        var client = AdminClient();

        var createResponse = await client.PostAsJsonAsync("/api/admin/identity-providers", new
        {
            providerType = "OIDC",
            displayName = "Contract Test Provider",
            isEnabled = false,
            displayOrder = 999
        });
        Assert.Equal(HttpStatusCode.Created, createResponse.StatusCode);
        var created = await createResponse.Content.ReadFromJsonAsync<ProviderKeyResponse>();

        var updateResponse = await client.PutAsJsonAsync($"/api/admin/identity-providers/{created!.ProviderKey}", new
        {
            providerType = "OIDC",
            displayName = "Contract Test Provider (Updated)",
            isEnabled = false,
            displayOrder = 999
        });
        Assert.Equal(HttpStatusCode.NoContent, updateResponse.StatusCode);

        var deleteResponse = await client.DeleteAsync($"/api/admin/identity-providers/{created.ProviderKey}");
        Assert.Equal(HttpStatusCode.NoContent, deleteResponse.StatusCode);
    }

    [Fact]
    public async Task GlobalApplicationConfig_Update_PersistsThenRestoresOriginalValues()
    {
        var client = AdminClient();
        var before = await client.GetFromJsonAsync<ConfigResponse>("/api/admin/configuration");
        Assert.NotNull(before);

        var updateResponse = await client.PutAsJsonAsync("/api/admin/configuration", new
        {
            idleTimeoutMinutes = before!.IdleTimeoutMinutes + 1,
            breadcrumbPosition = before.BreadcrumbPosition,
            exceptionIdPattern = before.ExceptionIdPattern,
            lockTimeoutMinutes = before.LockTimeoutMinutes,
            retentionDays = before.RetentionDays,
            logReadEvents = before.LogReadEvents,
            activeRiskAlgorithm = before.ActiveRiskAlgorithm
        });
        Assert.Equal(HttpStatusCode.NoContent, updateResponse.StatusCode);

        var after = await client.GetFromJsonAsync<ConfigResponse>("/api/admin/configuration");
        Assert.Equal(before.IdleTimeoutMinutes + 1, after!.IdleTimeoutMinutes);

        // Restore, since this is a shared singleton row other tests/manual testing also read.
        var restoreResponse = await client.PutAsJsonAsync("/api/admin/configuration", new
        {
            idleTimeoutMinutes = before.IdleTimeoutMinutes,
            breadcrumbPosition = before.BreadcrumbPosition,
            exceptionIdPattern = before.ExceptionIdPattern,
            lockTimeoutMinutes = before.LockTimeoutMinutes,
            retentionDays = before.RetentionDays,
            logReadEvents = before.LogReadEvents,
            activeRiskAlgorithm = before.ActiveRiskAlgorithm
        });
        Assert.Equal(HttpStatusCode.NoContent, restoreResponse.StatusCode);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(721)]
    public async Task GlobalApplicationConfig_Update_RejectsALockTimeoutOutside1To720(int lockTimeoutMinutes)
    {
        var client = AdminClient();
        var before = await client.GetFromJsonAsync<ConfigResponse>("/api/admin/configuration");

        var response = await client.PutAsJsonAsync("/api/admin/configuration", new
        {
            idleTimeoutMinutes = before!.IdleTimeoutMinutes,
            breadcrumbPosition = before.BreadcrumbPosition,
            exceptionIdPattern = before.ExceptionIdPattern,
            lockTimeoutMinutes,
            retentionDays = before.RetentionDays,
            logReadEvents = before.LogReadEvents,
            activeRiskAlgorithm = before.ActiveRiskAlgorithm
        });

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var after = await client.GetFromJsonAsync<ConfigResponse>("/api/admin/configuration");
        Assert.Equal(before.LockTimeoutMinutes, after!.LockTimeoutMinutes);
    }

    [Fact]
    public async Task Application_CreateThenUpdate_RoundTrips()
    {
        var client = AdminClient();
        // web.dim_application.ApplicationName has its own UNIQUE constraint
        // (confirmed directly -- a fixed literal name collided with a
        // leftover row from a previous run, since ApplicationsController
        // has no Delete endpoint to clean up through). Both Code and Name
        // need the same unique suffix, not just Code.
        var suffix = Guid.NewGuid().ToString("N")[..12];

        var createResponse = await client.PostAsJsonAsync("/api/applications", new
        {
            applicationCode = $"CTAPP{suffix}",
            applicationName = $"Contract Test Application {suffix}"
        });
        Assert.Equal(HttpStatusCode.Created, createResponse.StatusCode);
        var created = await createResponse.Content.ReadFromJsonAsync<ApplicationKeyResponse>();

        var updateResponse = await client.PutAsJsonAsync($"/api/applications/{created!.ApplicationKey}", new
        {
            applicationCode = $"CTAPP{suffix}",
            applicationName = $"Contract Test Application {suffix} (Updated)"
        });
        Assert.Equal(HttpStatusCode.NoContent, updateResponse.StatusCode);

        var detailed = await client.GetFromJsonAsync<List<ApplicationSummaryResponse>>("/api/applications/detailed");
        Assert.Contains(detailed!, a => a.ApplicationKey == created.ApplicationKey && a.ApplicationName == $"Contract Test Application {suffix} (Updated)");

        await DeleteApplicationDirectlyAsync(created.ApplicationKey);
    }

    [Fact]
    public async Task Safe_AssignAndClearApplication_RoundTrips()
    {
        var client = AdminClient();
        var safeKey = await LookupSafeKeyAsync("TestSafe01");
        var suffix = Guid.NewGuid().ToString("N")[..12];
        var appCreate = await client.PostAsJsonAsync("/api/applications", new
        {
            applicationCode = $"CTSAFE{suffix}",
            applicationName = $"Safe Assignment Test Application {suffix}"
        });
        appCreate.EnsureSuccessStatusCode();
        var app = await appCreate.Content.ReadFromJsonAsync<ApplicationKeyResponse>();

        var assignResponse = await client.PutAsJsonAsync($"/api/safes/{safeKey}/application", app!.ApplicationKey);
        Assert.Equal(HttpStatusCode.NoContent, assignResponse.StatusCode);

        var safes = await client.GetFromJsonAsync<List<SafeSummaryResponse>>("/api/safes");
        Assert.Contains(safes!, s => s.SafeKey == safeKey && s.ApplicationKey == app.ApplicationKey);

        // Clear the assignment so this synthetic fixture is left the way other tests expect it.
        var clearResponse = await client.PutAsJsonAsync($"/api/safes/{safeKey}/application", (int?)null);
        Assert.Equal(HttpStatusCode.NoContent, clearResponse.StatusCode);

        await DeleteApplicationDirectlyAsync(app.ApplicationKey);
    }

    [Fact]
    public async Task Roles_GetPermissionCatalog_ReturnsTheKnownPermissionCatalog()
    {
        var client = AdminClient();

        var catalog = await client.GetFromJsonAsync<List<PermissionCatalogItemResponse>>("/api/admin/permissions");

        Assert.NotNull(catalog);
        Assert.Contains(catalog!, p => p.PermissionName == "ViewDashboard");
        Assert.Contains(catalog!, p => p.PermissionName == "ManageRolesAndPermissions");
    }

    [Fact]
    public async Task SecretsStore_GetAll_ReturnsAllSeededBackendsRedacted()
    {
        var client = AdminClient();

        var backends = await client.GetFromJsonAsync<List<SecretsStoreBackendResponse>>("/api/admin/secrets-store");

        Assert.NotNull(backends);
        Assert.Contains(backends!, b => b.BackendType == "WindowsDpapi" && b.IsActive);
        Assert.Contains(backends!, b => b.BackendType == "AzureKeyVault");
    }

    [Fact]
    public async Task SecretsStore_SetActive_ActivatesTheRequestedBackendThenRestoresWindowsDpapi()
    {
        var client = AdminClient();

        try
        {
            var setActiveResponse = await client.PutAsJsonAsync("/api/admin/secrets-store/active", new
            {
                backendType = "CyberArkCP",
                backendSettings = (string?)null
            });
            Assert.Equal(HttpStatusCode.NoContent, setActiveResponse.StatusCode);

            var backends = await client.GetFromJsonAsync<List<SecretsStoreBackendResponse>>("/api/admin/secrets-store");
            Assert.Contains(backends!, b => b.BackendType == "CyberArkCP" && b.IsActive);
            Assert.Contains(backends!, b => b.BackendType == "WindowsDpapi" && !b.IsActive);
        }
        finally
        {
            var restoreResponse = await client.PutAsJsonAsync("/api/admin/secrets-store/active", new
            {
                backendType = "WindowsDpapi",
                backendSettings = (string?)null
            });
            Assert.Equal(HttpStatusCode.NoContent, restoreResponse.StatusCode);
        }
    }

    [Fact]
    public async Task SecretsStore_SetActive_RejectsAnHttpBackendUrl_AndKeepsTheActiveBackend()
    {
        var client = AdminClient();

        var response = await client.PutAsJsonAsync("/api/admin/secrets-store/active", new
        {
            backendType = "CyberArkCCP",
            backendSettings = """{"BaseUrl":"http://pvwa.contract-test.example","AppId":"ContractTest"}"""
        });

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode); // D-202
        var backends = await client.GetFromJsonAsync<List<SecretsStoreBackendResponse>>("/api/admin/secrets-store");
        Assert.Contains(backends!, b => b.BackendType == "WindowsDpapi" && b.IsActive);
    }

    /// <summary>
    /// WindowsDpapi is the default active backend (seeded, and every other
    /// test here restores it) and has no IVaultSecretProvider implementation
    /// at all (its own doc comment: "DPAPI does NOT implement this
    /// interface"), so this exercises VaultSecretProviderResolver's
    /// no-provider-for-active-backend branch without ever reaching a real
    /// vault -- in scope per Design_Testing-Strategy.md, unlike the actual
    /// live-call paths of the CyberArk/Azure/AWS providers.
    /// </summary>
    [Fact]
    public async Task SecretsStore_TestConnection_WindowsDpapiActive_UnknownCredentialName_ReturnsFailureNotFound()
    {
        // D-118: WindowsDpapi is now a real IVaultSecretProvider (previously
        // this scenario asserted "no provider implementation exists yet" --
        // that gap is exactly what D-118 closed). Object names a
        // web.credential row directly; Safe/Folder are accepted but ignored.
        var client = AdminClient();
        var objectName = $"NoSuchCredential_{Guid.NewGuid():N}";

        var response = await client.PostAsJsonAsync("/api/admin/secrets-store/test", new
        {
            safe = "TestSafe01",
            folder = "Root",
            @object = objectName
        });

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var result = await response.Content.ReadFromJsonAsync<TestSecretResultResponse>();
        Assert.NotNull(result);
        Assert.False(result!.Success);
        Assert.Equal("NotFound", result.ErrorCategory);

        // D-210: the test is audit-logged with what was asked and the outcome.
        var detail = await ConnectionTestAudit.LatestDetailAsync("secrets_store", objectName);
        Assert.NotNull(detail);
        Assert.Contains("Safe 'TestSafe01', Folder 'Root'", detail);
        Assert.Contains("failed (NotFound)", detail);
    }

    [Fact]
    public async Task AuditLog_GetEvents_FiltersByEntityKeyAndReturnsFieldChangesForThatEvent()
    {
        // AccountProgressController.Update logs a real FieldEdit event with
        // fieldChanges (unlike FieldMetadataController's admin CRUD, which
        // logs a Detail string only, no field-level diff) -- reuse that
        // real edit flow, the same one AccountProgressEditingTests already
        // exercises, so this test proves the Audit Log Viewer's endpoints
        // against production traffic rather than a hand-inserted row.
        var accountKey = await TestAccounts.GetAccountKeyAsync("TestAccount04");
        var lockRepository = new AccountProgressLockRepository(new TestDbConnectionFactory());
        await lockRepository.ForceReleaseAsync(accountKey);
        var approverClient = WithHeader(_factory.CreateClient(), "TestUser.Approver");
        var uniqueOwnerName = $"AuditLogContractTestOwner_{Guid.NewGuid():N}";

        var lockResponse = await approverClient.PostAsync($"/api/account-progress/{accountKey}/lock", null);
        Assert.Equal(HttpStatusCode.OK, lockResponse.StatusCode);
        var updateResponse = await approverClient.PutAsJsonAsync($"/api/account-progress/{accountKey}", new
        {
            currentStageKey = await LookupStageKeyAsync("Onboarded to Vault"),
            currentStatusKey = await LookupStatusKeyAsync("In Progress"),
            ownerName = uniqueOwnerName
        });
        Assert.Equal(HttpStatusCode.NoContent, updateResponse.StatusCode);

        var adminClient = AdminClient();
        var events = await adminClient.GetFromJsonAsync<List<AuditEventSummaryResponse>>(
            $"/api/audit-log?entityName=fact_account_progress&eventType=FieldEdit&performedByUserKey={await TestUsers.GetUserKeyAsync("TestUser.Approver")}");
        Assert.NotNull(events);
        // Other test runs have left plenty of prior FieldEdit events against
        // this same account/user pair (RiskExceptionsController.Update etc.
        // have no cleanup, matching the accumulation already noted in
        // permission-boundaries.spec.js) -- the one this test just created
        // is the highest AuditEventKey among the matches, not the only match.
        var candidates = events!.Where(e => e.EntityKey == accountKey.ToString()).ToList();
        Assert.NotEmpty(candidates);
        var match = candidates.OrderByDescending(e => e.AuditEventKey).First();

        var fieldChanges = await adminClient.GetFromJsonAsync<List<AuditFieldChangeResponse>>($"/api/audit-log/{match.AuditEventKey}/field-changes");
        Assert.NotNull(fieldChanges);
        Assert.Contains(fieldChanges!, c => c.FieldName == "OwnerName" && c.NewValue == uniqueOwnerName);
    }

    /// <summary>
    /// D-121: X-Total-Count carries the unfiltered grand total; the JSON
    /// body shape (a bare array) is unchanged. Applies a filter here
    /// specifically to prove the header ignores it, unlike the body.
    /// D-124 Phase 3: also confirms the new X-Filtered-Count DOES narrow
    /// with that same filter (down to 0, since it matches nothing) -- the
    /// opposite of X-Total-Count.
    /// </summary>
    [Fact]
    public async Task AuditLog_GetEvents_SetsTotalCountHeader_IgnoringTheRequestsOwnFilter()
    {
        var adminClient = AdminClient();

        var unfilteredResponse = await adminClient.GetAsync("/api/audit-log");
        var unfilteredTotal = int.Parse(unfilteredResponse.Headers.GetValues("X-Total-Count").Single());

        var filteredResponse = await adminClient.GetAsync("/api/audit-log?entityName=this_entity_name_matches_nothing");
        var filteredBody = await filteredResponse.Content.ReadFromJsonAsync<List<AuditEventSummaryResponse>>();
        var filteredTotal = int.Parse(filteredResponse.Headers.GetValues("X-Total-Count").Single());
        var filteredFilteredCount = int.Parse(filteredResponse.Headers.GetValues("X-Filtered-Count").Single());

        Assert.Empty(filteredBody!);
        Assert.Equal(unfilteredTotal, filteredTotal);
        Assert.Equal(0, filteredFilteredCount);
    }

    private static async Task<int> LookupStageKeyAsync(string stageName)
    {
        await using var connection = new Microsoft.Data.SqlClient.SqlConnection(TestDatabase.ConnectionString);
        return await Dapper.SqlMapper.QuerySingleAsync<int>(connection,
            "SELECT StageKey FROM dbo.dim_blueprint_stage WHERE StageName = @StageName", new { StageName = stageName });
    }

    private static async Task<int> LookupStatusKeyAsync(string statusName)
    {
        await using var connection = new Microsoft.Data.SqlClient.SqlConnection(TestDatabase.ConnectionString);
        return await Dapper.SqlMapper.QuerySingleAsync<int>(connection,
            "SELECT StatusKey FROM dbo.dim_progress_status WHERE StatusName = @StatusName", new { StatusName = statusName });
    }

    private static async Task<int> LookupSafeKeyAsync(string safeName)
    {
        await using var connection = new Microsoft.Data.SqlClient.SqlConnection(TestDatabase.ConnectionString);
        return await Dapper.SqlMapper.QuerySingleAsync<int>(connection,
            "SELECT SafeKey FROM dbo.dim_safe WHERE SafeName = @SafeName", new { SafeName = safeName });
    }

    /// <summary>
    /// ApplicationsController has no Delete endpoint (not built yet) --
    /// this goes around the API directly to clean up test-created rows,
    /// since ApplicationName's UNIQUE constraint means a leftover row
    /// breaks the next run otherwise.
    /// </summary>
    private static async Task DeleteApplicationDirectlyAsync(int applicationKey)
    {
        await using var connection = new Microsoft.Data.SqlClient.SqlConnection(TestDatabase.ConnectionString);
        await Dapper.SqlMapper.ExecuteAsync(connection,
            "DELETE FROM web.dim_application WHERE ApplicationKey = @ApplicationKey", new { ApplicationKey = applicationKey });
    }

    private sealed class ApplicationKeyResponse
    {
        public int ApplicationKey { get; set; }
    }

    private sealed class ApplicationSummaryResponse
    {
        public int ApplicationKey { get; set; }
        public string ApplicationName { get; set; } = "";
    }

    private sealed class SafeSummaryResponse
    {
        public int SafeKey { get; set; }
        public int? ApplicationKey { get; set; }
    }

    private sealed class RoleKeyResponse
    {
        public int RoleKey { get; set; }
    }

    private sealed class RoleSummaryResponse
    {
        public int AppRoleKey { get; set; }
        public string RoleName { get; set; } = "";
    }

    private sealed class FieldMetadataKeyResponse
    {
        public int FieldMetadataKey { get; set; }
    }

    private sealed class ResolveGroupResultResponse
    {
        public string Sid { get; set; } = "";
    }

    private sealed class MappingKeyResponse
    {
        public int MappingKey { get; set; }
    }

    private sealed class TestSecretResultResponse
    {
        public bool Success { get; set; }
        public string? Error { get; set; }
        public string? ErrorCategory { get; set; }
    }

    private sealed class ProviderKeyResponse
    {
        public int ProviderKey { get; set; }
    }

    private sealed class ConfigResponse
    {
        public int IdleTimeoutMinutes { get; set; }
        public string BreadcrumbPosition { get; set; } = "";
        public string ExceptionIdPattern { get; set; } = "";
        public int LockTimeoutMinutes { get; set; }
        public int? RetentionDays { get; set; }
        public bool LogReadEvents { get; set; }
        public string ActiveRiskAlgorithm { get; set; } = "";
    }

    private sealed class PermissionCatalogItemResponse
    {
        public int PermissionKey { get; set; }
        public string PermissionName { get; set; } = "";
    }

    private sealed class SecretsStoreBackendResponse
    {
        public int SecretStoreKey { get; set; }
        public string BackendType { get; set; } = "";
        public bool IsActive { get; set; }
        public string? BackendSettings { get; set; }
    }

    private sealed record PermissionOption(int PermissionKey, string PermissionName);
    private sealed record FieldMetadataResponse(int FieldMetadataKey, string? RequiredPermissionName);

    private sealed class AuditEventSummaryResponse
    {
        public long AuditEventKey { get; set; }
        public string EventTypeName { get; set; } = "";
        public string? EntityKey { get; set; }
    }

    private sealed class AuditFieldChangeResponse
    {
        public string FieldName { get; set; } = "";
        public string? OldValue { get; set; }
        public string? NewValue { get; set; }
    }
}
