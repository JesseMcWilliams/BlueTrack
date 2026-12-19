using System.Net;
using System.Text;
using BlueTrack.Api.CyberArkDirect;
using Xunit;

namespace BlueTrack.Api.Tests.Unit;

/// <summary>D-248: the PVWA REST client against a fake PVWA (the shapes were captured from the lab on 2026-10-19).</summary>
public class PvwaClientTests
{
    private const string Token = "TOKEN-VALUE";
    private static readonly Uri Root = PvwaClient.ApiRootFor("https://pvwa.example.com");

    /// <summary>Answers by path (and query when the key has one); records every request.</summary>
    private sealed class FakePvwa : HttpMessageHandler
    {
        public Dictionary<string, Func<HttpRequestMessage, HttpResponseMessage>> Routes { get; } = new(StringComparer.OrdinalIgnoreCase);
        public List<(HttpMethod Method, string PathAndQuery, string? Authorization, string? Body)> Requests { get; } = [];

        public FakePvwa Json(string pathAndQuery, string json, HttpStatusCode status = HttpStatusCode.OK)
        {
            Routes[pathAndQuery] = _ => new HttpResponseMessage(status) { Content = new StringContent(json, Encoding.UTF8, "application/json") };
            return this;
        }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var path = request.RequestUri!.AbsolutePath;
            var body = request.Content is null ? null : await request.Content.ReadAsStringAsync(cancellationToken);
            lock (Requests) Requests.Add((request.Method, request.RequestUri.PathAndQuery, request.Headers.TryGetValues("Authorization", out var a) ? a.Single() : null, body));
            // Try the full path and query, then the path alone.
            if (Routes.TryGetValue(request.RequestUri.PathAndQuery, out var exact)) return exact(request);
            if (Routes.TryGetValue(path, out var byPath)) return byPath(request);
            return new HttpResponseMessage(HttpStatusCode.NotFound) { Content = new StringContent("{\"ErrorMessage\":\"no route in the fake\"}") };
        }
    }

    private static PvwaClient Client(FakePvwa fake) => new(new HttpClient(fake), Root);

    private static string Accounts(params string[] ids) =>
        "{\"value\":[" + string.Join(",", ids.Select(id =>
            $"{{\"id\":\"{id}\",\"name\":\"acct-{id}\",\"address\":\"host\",\"userName\":\"u\",\"platformId\":\"UnixSSH\",\"safeName\":\"S\"," +
            "\"platformAccountProperties\":{\"LogonDomain\":\"CORP\"},\"secretManagement\":{\"automaticManagementEnabled\":true,\"lastModifiedTime\":1785196571}," +
            "\"createdTime\":1785188373}")) + "]}";

    /// <summary>A PVWA that answers the calls a pull makes with one of everything.</summary>
    private static FakePvwa FullPvwa()
    {
        var fake = new FakePvwa();
        fake.Json("/PasswordVault/API/Platforms", "{\"Platforms\":[{\"general\":{\"id\":\"UnixSSH\",\"name\":\"Unix via SSH\",\"active\":true,\"platformType\":\"Regular\"}}],\"Total\":1}");
        fake.Json("/PasswordVault/API/Safes", "{\"value\":[{\"safeUrlId\":\"My%20Safe\",\"safeName\":\"My Safe\",\"safeNumber\":59,\"location\":\"\\\\\",\"creator\":{\"id\":\"2\",\"name\":\"Administrator\"},\"creationTime\":1757462738,\"numberOfDaysRetention\":30,\"numberOfVersionsRetention\":null}]}");
        fake.Json("/PasswordVault/API/Accounts", Accounts("59_3", "59_4"));
        fake.Json("/PasswordVault/API/Safes/My%20Safe/Members", "{\"value\":[{\"memberId\":2,\"memberName\":\"Administrator\",\"memberType\":\"User\",\"membershipExpirationDate\":null,\"permissions\":{\"listAccounts\":true,\"retrieveAccounts\":false}}]}");
        fake.Json("/PasswordVault/API/Users", "{\"Users\":[{\"id\":47,\"username\":\"adm.jesse\",\"source\":\"LDAP\",\"userType\":\"EPVUser\",\"location\":\"\\\\\",\"enableUser\":true,\"personalDetails\":{\"firstName\":\"Jesse\",\"lastName\":\"Smith\"}}],\"Total\":1}");
        fake.Json("/PasswordVault/API/Users/47/", "{\"internet\":{\"businessEmail\":\"jesse@example.com\"}}");
        fake.Json("/PasswordVault/API/UserGroups", "{\"value\":[{\"id\":9,\"groupName\":\"Auditors\",\"groupType\":\"Vault\",\"location\":\"\\\\\",\"members\":[{\"username\":\"Auditor\",\"id\":3}]}]}");
        fake.Json("/PasswordVault/API/Platforms/Targets", "{\"Platforms\":[],\"Total\":0}");
        return fake;
    }

    /// <summary>D-270: the full shapes the lab's PVWA 14.6 returned on 2026-10-20 (values shortened).</summary>
    private static FakePvwa RichPvwa()
    {
        var fake = FullPvwa();
        fake.Json("/PasswordVault/API/Platforms", """
            {"Platforms":[{"general":{"id":"LNX_LOC_JLM_PW","name":"Linux local","systemType":"*NIX","active":true,"description":"d","platformBaseID":"UnixSSH","platformType":"regular"},
              "properties":{"required":[{"name":"Address","displayName":"Address"}],"optional":[{"name":"UseSudoOnReconcile","displayName":"Use Sudo On Reconcile"}]},
              "linkedAccounts":[{"name":"ReconcileAccount","displayName":"Reconcile Account"}],
              "credentialsManagement":{"allowedSafes":".*","allowManualChange":true,"performPeriodicChange":false,"requirePasswordChangeEveryXDays":90,
                "allowManualVerification":true,"performPeriodicVerification":true,"requirePasswordVerificationEveryXDays":7,
                "allowManualReconciliation":true,"automaticReconcileWhenUnsynched":false},
              "sessionManagement":{"requirePrivilegedSessionMonitoringAndIsolation":true,"recordAndSaveSessionActivity":true,"PSMServerID":"PSMServer_X"},
              "privilegedAccessWorkflows":{"requireDualControlPasswordAccessApproval":false,"enforceCheckinCheckoutExclusiveAccess":true,"enforceOnetimePasswordAccess":false}}],"Total":1}
            """);
        fake.Json("/PasswordVault/API/Platforms/Targets", """
            {"Platforms":[{"ID":21,"PlatformID":"LNX_LOC_JLM_PW","CredentialsManagementPolicy":{"Verification":{"AutoOnAdd":true},"Change":{"AutoOnAdd":false},
              "SecretUpdateConfiguration":{"ChangePasswordInResetMode":false}},
              "PrivilegedAccessWorkflows":{"RequireUsersToSpecifyReasonForAccess":{"IsActive":true,"IsAnException":false}}}],"Total":1}
            """);
        fake.Json("/PasswordVault/API/Safes", """
            {"value":[{"safeUrlId":"My%20Safe","safeName":"My Safe","safeNumber":59,"location":"\\","description":"Ops","creator":{"id":"2","name":"Administrator"},
              "olacEnabled":false,"managingCPM":"PasswordManager","numberOfVersionsRetention":5,"numberOfDaysRetention":30,"autoPurgeEnabled":false,
              "creationTime":1757462738,"lastModificationTime":1792455138631415,"isExpiredMember":false}]}
            """);
        fake.Json("/PasswordVault/API/Accounts", """
            {"value":[
              {"id":"60_6","name":"rec","address":"192.0.2.152","userName":"CyberArkSHRec","platformId":"LNX_LOC_JLM_PW","safeName":"My Safe","secretType":"password",
               "createdTime":1789088250,"categoryModificationTime":1792455167,"platformAccountProperties":{"LogonDomain":"Company","AVeryLongPropertyNameOverTwentyNine":"kept"},
               "secretManagement":{"automaticManagementEnabled":true,"status":"success","lastModifiedTime":1792455158,"lastReconciledTime":1792455153},
               "remoteMachinesAccess":{"remoteMachines":"a;b","accessRestrictedToRemoteMachines":true}},
              {"id":"60_7","name":"never","address":"h","userName":"u","platformId":"UnixSSH","safeName":"My Safe","secretType":"key",
               "secretManagement":{"automaticManagementEnabled":true,"lastModifiedTime":1789088251}}]}
            """);
        fake.Json("/PasswordVault/WebServices/PIMServices.svc/Accounts/60_6/Activities/", """
            {"GetAccountActivitiesSlashResult":[
              {"ActivityCode":295,"Activity":"Retrieve password","Time":"10/20/2026 00:24:45","UserName":"PasswordManager","Reason":"CPM"},
              {"ActivityCode":22,"Activity":"CPM Verify Password","Time":"10/20/2026 00:12:47","UserName":"PasswordManager","Reason":"VerificationPeriod","MoreInfo":"address=192.0.2.152"},
              {"ActivityCode":24,"Activity":"CPM Change Password","Time":"10/20/2026 00:12:41","UserName":"PasswordManager","Reason":"ImmediateTask"},
              {"ActivityCode":22,"Activity":"CPM Verify Password","Time":"10/13/2026 08:00:00","UserName":"PasswordManager","Reason":"older"}]}
            """);
        fake.Json("/PasswordVault/API/Safes/My%20Safe/Members", """
            {"value":[
              {"memberId":2,"memberName":"Administrator","memberType":"User","isPredefinedUser":true,"isReadOnly":true,"isExpiredMembershipEnable":false,
               "membershipExpirationDate":null,"permissions":{"listAccounts":true,"viewAuditLog":true,"requestsAuthorizationLevel2":false}},
              {"memberId":47,"memberName":"adm.jesse","memberType":"User","isPredefinedUser":false,"isReadOnly":false,"isExpiredMembershipEnable":false,
               "membershipExpirationDate":1800000000,"permissions":{"useAccounts":true}}]}
            """);
        fake.Json("/PasswordVault/API/Users", """
            {"Users":[{"id":47,"username":"adm.jesse","source":"LDAP","userType":"EPVUser","componentUser":false,"location":"\\","enableUser":true,"suspended":false,
              "vaultAuthorization":["AuditUsers"],"allowedAuthenticationMethods":["saml"],"personalDetails":{"firstName":"Jesse","middleName":"Q","lastName":"Smith"}}],"Total":1}
            """);
        fake.Json("/PasswordVault/API/Users/47/", """
            {"id":47,"userDN":"CN=Jesse,DC=example,DC=com","description":"admin","expiryDate":-62135568000,"lastSuccessfulLoginDate":1792455000,
             "passwordNeverExpires":false,"changePassOnNextLogon":false,"suspended":false,"vaultAuthorization":["AuditUsers","AddSafes"],
             "unAuthorizedInterfaces":["PSMP"],"authenticationMethod":["AuthTypeLDAP"],
             "internet":{"businessEmail":"jesse@example.com","homeEmail":"","otherEmail":"o@example.com","homePage":""},
             "personalDetails":{"organization":"IT","department":"PAM","title":"Engineer","profession":"","street":"1 Main St"},
             "phones":{"businessNumber":"555"},"businessAddress":{"workCity":"Springfield"}}
            """);
        fake.Json("/PasswordVault/API/UserGroups", """
            {"value":[{"id":30,"groupName":"CyberArk Vault Admins","groupType":"Directory","location":"\\","description":"","directory":"Company.com",
              "dn":"CN=CyberArk Vault Admins,DC=example,DC=com","members":[{"id":47,"username":"adm.jesse"}]}]}
            """);
        fake.Json(ApplicationsPath, """{"application":[]}""");   // D-282: read only by a real pull (PvwaPullOptions)
        return fake;
    }

    [Fact]
    public async Task PendingAccounts_AreReadOnlyWhenAskedFor_WithEveryField_InTheDocsAndTheLabShapes()
    {
        // D-391: the docs' example spells the discovery time discoveryDate and the SID sid; the lab PVWA sent
        // discoveryDateTime and SID. Both are read. 0 is never; an entry with no user name is skipped with a warning.
        var fake = FullPvwa();
        fake.Json("/PasswordVault/API/DiscoveredAccounts", """
            {"value":[
              {"id":"18_5","name":"win8-administrator-1","userName":"administrator","address":"win8.example.com","discoveryDateTime":1530635686,
               "accountEnabled":true,"osGroups":"Backup Operators,IIS_IUSRS","platformType":"Windows Server Local","domain":"example.com",
               "lastLogonDateTime":1530635686,"lastPasswordSetDateTime":0,"passwordNeverExpires":false,"osVersion":"Windows Server 2012 R2",
               "privileged":false,"privilegedCriteria":"Administrators;Backup Operators","userDisplayName":"Admin","description":"Built-in",
               "passwordExpirationDateTime":1530645686,"osFamily":"Server","organizationalUnit":"CN=Users,DC=example,DC=com",
               "platformTypeAccountProperties":{"SID":"S-1-5-21-1-500"},"additionalProperties":{"AccountType":"Local","Port":445},"numberOfDependencies":2},
              {"id":"18_6","userName":"svc","address":"example.com","discoveryDate":1530635688,"platformTypeAccountProperties":{"sid":"S-1-5-21-1-1104"}},
              {"id":"18_7","userName":"","address":"example.com"}
            ],"count":3}
            """);

        var without = await Client(fake).PullAsync(Token, CancellationToken.None, new PvwaPullOptions());
        Assert.Null(without.PendingAccounts);
        Assert.DoesNotContain(fake.Requests, r => r.PathAndQuery.Contains("DiscoveredAccounts"));

        var snapshot = await Client(fake).PullAsync(Token, CancellationToken.None, new PvwaPullOptions { ReadPendingAccounts = true });
        Assert.Contains(fake.Requests, r => r.PathAndQuery == "/PasswordVault/API/DiscoveredAccounts?limit=1000&offset=0");
        Assert.Equal(2, snapshot.PendingAccounts!.Count);
        var first = snapshot.PendingAccounts[0];
        Assert.Equal(("18_5", "win8-administrator-1", "administrator", "win8.example.com", "example.com"), (first.Id, first.FileName, first.UserName, first.Address, first.Domain));
        Assert.Equal(("Windows Server Local", "Local", false, "Administrators;Backup Operators", true), (first.PlatformType, first.AccountType, first.IsPrivileged, first.PrivilegedCriteria, first.IsEnabled));
        Assert.Equal(("Backup Operators,IIS_IUSRS", "Windows Server 2012 R2", "Server", "Admin", "Built-in"), (first.OsGroups, first.OsVersion, first.OsFamily, first.UserDisplayName, first.Description));
        Assert.Equal(("CN=Users,DC=example,DC=com", "S-1-5-21-1-500", 2), (first.OrganizationalUnit, first.Sid, first.DependencyCount));
        var at = DateTimeOffset.FromUnixTimeSeconds(1530635686).UtcDateTime;
        Assert.Equal((at, at, (DateTime?)null, DateTimeOffset.FromUnixTimeSeconds(1530645686).UtcDateTime, false),
            (first.DiscoveredAt, first.LastLogonAt, first.PasswordLastSetAt, first.PasswordExpiresAt, first.PasswordNeverExpires));
        var second = snapshot.PendingAccounts[1];
        Assert.Equal((DateTimeOffset.FromUnixTimeSeconds(1530635688).UtcDateTime, "S-1-5-21-1-1104"), (second.DiscoveredAt, second.Sid));
        Assert.Contains("1 pending account(s) without a user name or address were skipped.", snapshot.Warnings);
    }

    [Fact]
    public async Task PendingAccountsRefused_AreAWarningNamingTheRightsNeeded_AndThePullGoesOn()
    {
        var fake = FullPvwa();
        fake.Json("/PasswordVault/API/DiscoveredAccounts", "{\"ErrorMessage\":\"You are not authorized to perform this action.\"}", HttpStatusCode.Forbidden);

        var snapshot = await Client(fake).PullAsync(Token, CancellationToken.None, new PvwaPullOptions { ReadPendingAccounts = true });

        Assert.Null(snapshot.PendingAccounts);
        Assert.Single(snapshot.Safes);
        Assert.Contains(snapshot.Warnings, w => w.StartsWith("Pending accounts weren't read") && w.Contains("(403)") && w.Contains("Vault Admins or PVWAAccountsFeedAdmins"));
    }

    [Fact]
    public async Task Pull_KeepsEveryFieldRestReturns()
    {
        var snapshot = await Client(RichPvwa()).PullAsync(Token, CancellationToken.None);

        var platform = Assert.Single(snapshot.Platforms);
        Assert.Equal(("*NIX", "UnixSSH", ".*"), (platform.SystemType, platform.PlatformBaseId, platform.AllowedSafes));
        Assert.Equal(((bool?)true, (int?)7, (bool?)false, (int?)90), (platform.PerformPeriodicVerification, platform.VerifyEveryXDays, platform.PerformPeriodicChange, platform.ChangeEveryXDays));
        Assert.Equal(((bool?)true, (bool?)true, "PSMServer_X", (bool?)true), (platform.RequirePsm, platform.RecordSessions, platform.PsmServerId, platform.EnforceExclusiveAccess));
        Assert.Equal(((bool?)true, (bool?)true, (bool?)false, (bool?)false), (platform.RequireReasonForAccess, platform.VerifyOnAdd, platform.ChangeOnAdd, platform.ChangePasswordInResetMode));
        Assert.Equal([("Required", "Address", "Address"), ("Optional", "UseSudoOnReconcile", "Use Sudo On Reconcile"), ("LinkedAccount", "ReconcileAccount", "Reconcile Account")],
            platform.Properties);

        var safe = Assert.Single(snapshot.Safes);
        Assert.Equal(("Ops", "2", "PasswordManager", (bool?)false, (bool?)false), (safe.Description, safe.CreatorId, safe.ManagingCpm, safe.OlacEnabled, safe.IsExpiredMember));
        Assert.Equal(DateTimeOffset.FromUnixTimeSeconds(1792455138).UtcDateTime, safe.LastModificationTime);   // sent in microseconds

        var rec = snapshot.Accounts.Single(a => a.Id == "60_6");
        Assert.Equal(("password", "success", "a;b", (bool?)true), (rec.SecretType, rec.CpmStatus, rec.RemoteMachines, rec.AccessRestrictedToRemoteMachines));
        Assert.Equal(DateTimeOffset.FromUnixTimeSeconds(1792455153).UtcDateTime, rec.LastReconciledTime);
        Assert.Equal(DateTimeOffset.FromUnixTimeSeconds(1792455167).UtcDateTime, rec.CategoryModificationTime);
        Assert.Null(rec.LastVerifiedTime);   // the lab never sent it
        Assert.Equal("kept", rec.Properties["AVeryLongPropertyNameOverTwentyNine"]);
        var never = snapshot.Accounts.Single(a => a.Id == "60_7");
        Assert.Null(never.CpmStatus);
        Assert.Empty(never.CpmActivity);

        var admin = snapshot.Members.Single(m => m.MemberId == 2);
        Assert.Equal(("My%20Safe", "User", (bool?)true, (bool?)true), (admin.SafeUrlId, admin.MemberType, admin.IsPredefinedUser, admin.IsReadOnly));
        Assert.True(admin.Permissions["viewAuditLog"]);

        var user = Assert.Single(snapshot.Users);
        Assert.True(user.DetailsRead);
        Assert.Equal(("Q", "IT", "PAM", "Engineer", "o@example.com"), (user.MiddleName, user.Organization, user.Department, user.Title, user.OtherEmail));
        Assert.Equal(("CN=Jesse,DC=example,DC=com", "admin", (bool?)false), (user.UserDn, user.Description, user.PasswordNeverExpires));
        Assert.Null(user.ExpiryDate);   // year 1: never
        Assert.Equal(DateTimeOffset.FromUnixTimeSeconds(1792455000).UtcDateTime, user.LastSuccessfulLoginDate);
        Assert.Equal([("VaultAuthorization", "AuditUsers"), ("VaultAuthorization", "AddSafes"), ("UnauthorizedInterface", "PSMP"),
            ("AuthenticationMethod", "AuthTypeLDAP"), ("AllowedAuthenticationMethod", "saml")], user.Authorizations);

        var group = Assert.Single(snapshot.Groups);
        Assert.Equal(("Company.com", "CN=CyberArk Vault Admins,DC=example,DC=com", "adm.jesse"), (group.Directory, group.Dn, group.MemberNames[47]));
        Assert.Empty(snapshot.Warnings);
    }

    [Fact]
    public async Task CpmActivity_IsReadOnlyForAccountsTheCpmActedOn_KeepingTheLatestOfEachCpmCode()
    {
        var fake = RichPvwa();

        var snapshot = await Client(fake).PullAsync(Token, CancellationToken.None);

        var activityCalls = fake.Requests.Where(r => r.PathAndQuery.Contains("/Activities")).Select(r => r.PathAndQuery).ToList();
        Assert.Equal(["/PasswordVault/WebServices/PIMServices.svc/Accounts/60_6/Activities/"], activityCalls);   // 60_7 has no CPM status
        var activity = snapshot.Accounts.Single(a => a.Id == "60_6").CpmActivity;
        Assert.Equal([22, 24], activity.Select(a => a.Code));   // 295 (a retrieval) isn't a CPM action
        var verify = activity.Single(a => a.Code == 22);
        Assert.Equal(new DateTime(2026, 10, 20, 0, 12, 47, DateTimeKind.Utc), verify.Time);   // the later of the two verifies
        Assert.Equal(DateTimeKind.Utc, verify.Time!.Value.Kind);
        Assert.Equal(("CPM Verify Password", "PasswordManager", "VerificationPeriod", "address=192.0.2.152"), (verify.Activity, verify.UserName, verify.Reason, verify.MoreInfo));
    }

    [Fact]
    public async Task CpmActivityRefused_LosesOnlyThatAccountsHistory_WithAWarning()
    {
        var fake = RichPvwa();
        fake.Json("/PasswordVault/WebServices/PIMServices.svc/Accounts/60_6/Activities/", "{\"ErrorMessage\":\"Not allowed\"}", HttpStatusCode.Forbidden);

        var snapshot = await Client(fake).PullAsync(Token, CancellationToken.None);

        Assert.Empty(snapshot.Accounts.Single(a => a.Id == "60_6").CpmActivity);
        Assert.Equal(2, snapshot.Accounts.Count);
        Assert.Contains("Account '60_6': CPM activity not read", Assert.Single(snapshot.Warnings));
    }

    private const string Activities606 = "/PasswordVault/WebServices/PIMServices.svc/Accounts/60_6/Activities/";

    [Fact]
    public async Task CpmActivity_AFailedCallIsTriedOnceMore_BeforeItCountsAsFailed()
    {
        // D-380: a customer's PVWA answered some of these calls with a 302.
        var fake = RichPvwa();
        var real = fake.Routes[Activities606];
        var calls = 0;
        fake.Routes[Activities606] = request => Interlocked.Increment(ref calls) == 1 ? new HttpResponseMessage(HttpStatusCode.Redirect) : real(request);

        var snapshot = await Client(fake).PullAsync(Token, CancellationToken.None);

        Assert.Equal(2, calls);
        Assert.NotEmpty(snapshot.Accounts.Single(a => a.Id == "60_6").CpmActivity);
        Assert.DoesNotContain(snapshot.Warnings, w => w.Contains("60_6"));
    }

    [Fact]
    public async Task CpmActivity_ARedirectTwice_IsOneWarning_NamingWherePvwaSentIt()
    {
        // D-380: the warning says where the redirect pointed (a relative Location made absolute), never its query.
        var fake = RichPvwa();
        var calls = 0;
        fake.Routes[Activities606] = _ =>
        {
            Interlocked.Increment(ref calls);
            var redirect = new HttpResponseMessage(HttpStatusCode.Redirect);
            redirect.Headers.Location = new Uri("/PasswordVault/v10/logon?ReturnUrl=secret-ish", UriKind.Relative);
            return redirect;
        };

        var snapshot = await Client(fake).PullAsync(Token, CancellationToken.None);

        Assert.Equal(2, calls);
        var warning = Assert.Single(snapshot.Warnings);
        Assert.Contains("Account '60_6': CPM activity not read", warning);
        Assert.Contains("(302): redirected to https://pvwa.example.com/PasswordVault/v10/logon", warning);
        Assert.DoesNotContain("ReturnUrl", warning);
    }

    [Theory]
    [InlineData("https://pvwa2.example.com/PasswordVault/logon.aspx?x=1#f", "https://pvwa2.example.com/PasswordVault/logon.aspx")]
    [InlineData("/PasswordVault/v10/logon", "https://pvwa.example.com/PasswordVault/v10/logon")]
    [InlineData("logon?x=1", "https://pvwa.example.com/PasswordVault/API/logon")]
    public void RedirectTarget_IsAbsolute_WithoutQueryOrFragment(string location, string expected)
    {
        var request = new Uri("https://pvwa.example.com/PasswordVault/API/Accounts?limit=1000");
        Assert.Equal(expected, PvwaClient.RedirectTarget(request, new Uri(location, UriKind.RelativeOrAbsolute)));
    }

    [Fact]
    public void RedirectTarget_IsNull_WithoutALocation() => Assert.Null(PvwaClient.RedirectTarget(Root, null));

    private const string ClassicSearch = "/PasswordVault/WebServices/PIMServices.svc/Accounts";

    /// <summary>D-280: the classic search's shape as the lab answered it (2026-10-21): Properties and InternalProperties as Key/Value lists. PVWA returns only the first match (D-350); two are here so the AccountID check is tested.</summary>
    private const string ClassicRec = """
        {"Count":2,"accounts":[
          {"AccountID":"60_99","Properties":[{"Key":"DeviceType","Value":"Wrong One"}],"InternalProperties":[]},
          {"AccountID":"60_6","InternalProperties":[{"Key":"ExtraPass3Safe","Value":"Rec Safe"},{"Key":"ExtraPass3Folder","Value":"Root"},
             {"Key":"ExtraPass3Name","Value":"rec-acct"},{"Key":"ExtraPass1Safe","Value":"Logon Safe"},{"Key":"ExtraPass1Folder","Value":"Root\\Sub"},
             {"Key":"ExtraPass1Name","Value":"logon-acct"},{"Key":"CreationMethod","Value":"PVWA"},{"Key":"CPMStatus","Value":"success"}],
           "Properties":[{"Key":"Safe","Value":"My Safe"},{"Key":"UserName","Value":"CyberArkSHRec"},{"Key":"DeviceType","Value":"Operating System"}]}]}
        """;

    private static PvwaAccountDetail Cached(string id, DateTime? time, string deviceType) =>
        new(id, time, deviceType, "Old", null, null, null, null, null, null);

    [Fact]
    public async Task ClassicDetails_AreReadForNewOrChangedAccounts_ByUserNameAndAddress_MatchingTheAccountId()
    {
        var fake = RichPvwa();
        fake.Routes[ClassicSearch] = request => Ok(request.RequestUri!.Query.Contains("CyberArkSHRec") ? ClassicRec : """{"Count":0,"accounts":[]}""");
        var rec = DateTimeOffset.FromUnixTimeSeconds(1792455167).UtcDateTime;
        // 60_6 was read at an older time, so it changed; 60_7 has no CategoryModificationTime, so it is always read.
        var options = new PvwaPullOptions { CachedDetails = new Dictionary<string, PvwaAccountDetail> { ["60_6"] = Cached("60_6", rec.AddDays(-1), "Old type"), ["60_7"] = Cached("60_7", null, "Kept") } };

        var snapshot = await Client(fake).PullAsync(Token, CancellationToken.None, options);

        var calls = fake.Requests.Where(r => r.PathAndQuery.StartsWith(ClassicSearch + "?")).Select(r => r.PathAndQuery).ToList();
        Assert.Contains($"{ClassicSearch}?Keywords=CyberArkSHRec%20192.0.2.152&Safe=My%20Safe", calls);
        var detail = snapshot.Accounts.Single(a => a.Id == "60_6");
        Assert.True(detail.DetailReadThisPull);
        Assert.Equal(new PvwaAccountDetail("60_6", rec, "Operating System", "PVWA", "Logon Safe", "Root\\Sub", "logon-acct", "Rec Safe", "Root", "rec-acct"), detail.Detail);
        Assert.Equal([detail.Detail!], options.FreshDetails);

        // 60_7 wasn't found by "u h", "u" or "h": what was read before is kept, with one warning, and it is tried again next time.
        Assert.Equal(3, calls.Count(c => c.Contains("Safe=My%20Safe") && !c.Contains("CyberArkSHRec")));
        var never = snapshot.Accounts.Single(a => a.Id == "60_7");
        Assert.Equal(("Kept", false), (never.Detail!.DeviceType, never.DetailReadThisPull));
        Assert.Contains("60_7 (not found by user name and address)", Assert.Single(snapshot.Warnings));
    }

    /// <summary>D-350: as on the lab, 60_6 links 60_7 ("never" in My Safe) as its logon account, so the search for 60_7 finds 60_6.</summary>
    private const string ClassicLinksNever = """
        {"Count":2,"accounts":[
          {"AccountID":"60_6","InternalProperties":[{"Key":"ExtraPass1Safe","Value":"My Safe"},{"Key":"ExtraPass1Folder","Value":"Root\\Shared"},
             {"Key":"ExtraPass1Name","Value":"never"},{"Key":"CreationMethod","Value":"PVWA"}],
           "Properties":[{"Key":"DeviceType","Value":"Operating System"},{"Key":"Folder","Value":"Root"}]}]}
        """;

    [Fact]
    public async Task ClassicDetails_AnAccountTheSearchCantReturn_TakesItsFolderFromTheAccountThatLinksIt()
    {
        var fake = RichPvwa();
        fake.Routes[ClassicSearch] = _ => Ok(ClassicLinksNever);
        var options = new PvwaPullOptions { CachedDetails = new Dictionary<string, PvwaAccountDetail>() };

        var snapshot = await Client(fake).PullAsync(Token, CancellationToken.None, options);

        var never = snapshot.Accounts.Single(a => a.Id == "60_7");
        Assert.True(never.DetailReadThisPull);
        Assert.Equal(@"Root\Shared", never.Detail!.Folder);
        Assert.Equal((null, null), (never.Detail.DeviceType, never.Detail.CreationMethod));   // no source for these
        Assert.Contains(options.FreshDetails, d => d.AccountId == "60_7");
        Assert.Empty(snapshot.Warnings);   // not "not found" any more
    }

    [Fact]
    public void LinkFolders_MatchSafeAndNameIgnoringCase_AndTakeBothLinks()
    {
        var folders = PvwaClient.LinkFolders(
        [
            new PvwaAccountDetail("1", null, null, null, "Logon Safe", "Root", "logon-acct", "Rec Safe", @"Root\R", "Rec-Acct"),
            null,
            new PvwaAccountDetail("2", null, null, null, null, null, null, "rec safe", "Other", "rec-acct"),   // the first one wins
        ]);
        Assert.Equal("Root", folders[("logon safe", "LOGON-ACCT")]);
        Assert.Equal(@"Root\R", folders[("Rec Safe", "rec-acct")]);
        Assert.Equal(2, folders.Count);
    }

    [Fact]
    public async Task ClassicDetails_AnUnchangedAccountIsNotAskedAgain_AndTestReadsNone()
    {
        var fake = RichPvwa();
        fake.Routes[ClassicSearch] = _ => Ok(ClassicRec);
        var rec = DateTimeOffset.FromUnixTimeSeconds(1792455167).UtcDateTime;
        var options = new PvwaPullOptions { CachedDetails = new Dictionary<string, PvwaAccountDetail> { ["60_6"] = Cached("60_6", rec, "Cached type") } };

        var snapshot = await Client(fake).PullAsync(Token, CancellationToken.None, options);

        Assert.DoesNotContain(fake.Requests, r => r.PathAndQuery.Contains("Keywords=CyberArkSHRec"));
        Assert.Equal(("Cached type", false), (snapshot.Accounts.Single(a => a.Id == "60_6").Detail!.DeviceType, snapshot.Accounts.Single(a => a.Id == "60_6").DetailReadThisPull));

        // No options (Test): no classic search at all.
        var test = RichPvwa();
        test.Routes[ClassicSearch] = _ => Ok(ClassicRec);
        await Client(test).PullAsync(Token, CancellationToken.None);
        Assert.DoesNotContain(test.Requests, r => r.PathAndQuery.StartsWith(ClassicSearch + "?"));
    }

    [Fact]
    public async Task ClassicDetails_ReadTheFolder_AndAnUnchangedAccountReadBeforeTheRefreshDateIsReadAgain()
    {
        var fake = RichPvwa();
        fake.Routes[ClassicSearch] = _ => Ok(ClassicRec.Replace("""{"Key":"Safe","Value":"My Safe"}""", """{"Key":"Safe","Value":"My Safe"},{"Key":"Folder","Value":"Archive"}"""));
        var rec = DateTimeOffset.FromUnixTimeSeconds(1792455167).UtcDateTime;
        var now = DateTime.UtcNow;
        PvwaPullOptions Options(DateTime readAt, DateTime? before, int max) => new()
        {
            CachedDetails = new Dictionary<string, PvwaAccountDetail> { ["60_6"] = Cached("60_6", rec, "Cached type") with { ReadAt = readAt } },
            RefreshReadBefore = before, RefreshMaxAccounts = max
        };

        // D-299: read 10 days ago, refresh after 7: read again, with its folder.
        var snapshot = await Client(fake).PullAsync(Token, CancellationToken.None, Options(now.AddDays(-10), now.AddDays(-7), 5));
        var account = snapshot.Accounts.Single(a => a.Id == "60_6");
        Assert.Equal(("Archive", "Operating System", true), (account.Detail!.Folder, account.Detail.DeviceType, account.DetailReadThisPull));

        // Read 2 days ago, or no room left this pull: kept as it was.
        foreach (var options in new[] { Options(now.AddDays(-2), now.AddDays(-7), 5), Options(now.AddDays(-10), now.AddDays(-7), 0), Options(now.AddDays(-10), null, 5) })
        {
            var again = RichPvwa();
            again.Routes[ClassicSearch] = _ => Ok(ClassicRec);
            var kept = (await Client(again).PullAsync(Token, CancellationToken.None, options)).Accounts.Single(a => a.Id == "60_6");
            Assert.Equal(("Cached type", false), (kept.Detail!.DeviceType, kept.DetailReadThisPull));
        }
    }

    [Fact]
    public async Task ClassicDetails_AFailedCallIsTriedOnceMore_BeforeItCountsAsFailed()
    {
        // D-288: the lab's PVWA answered some of these calls with a 302 under load and the same call a moment later with a 200.
        var fake = RichPvwa();
        var calls = 0;
        fake.Routes[ClassicSearch] = request =>
        {
            if (!request.RequestUri!.Query.Contains("CyberArkSHRec")) return Ok("""{"Count":0,"accounts":[]}""");
            return Interlocked.Increment(ref calls) == 1 ? new HttpResponseMessage(HttpStatusCode.Redirect) : Ok(ClassicRec);
        };

        var snapshot = await Client(fake).PullAsync(Token, CancellationToken.None, new PvwaPullOptions { CachedDetails = new Dictionary<string, PvwaAccountDetail>() });

        Assert.Equal(2, calls);
        Assert.Equal("Operating System", snapshot.Accounts.Single(a => a.Id == "60_6").Detail!.DeviceType);
        Assert.DoesNotContain(snapshot.Warnings, w => w.Contains("60_6"));
    }

    [Fact]
    public async Task ClassicDetails_ReadTheDocumentedSpelling_AndAFailureIsOneWarning()
    {
        var fake = RichPvwa();
        // The documentation spells it "Internal Properties".
        fake.Routes[ClassicSearch] = request => request.RequestUri!.Query.Contains("CyberArkSHRec")
            ? Ok("""{"Count":1,"accounts":[{"AccountID":"60_6","Internal Properties":[{"Key":"CreationMethod","Value":"AutoDetected"}],"Properties":[]}]}""")
            : new HttpResponseMessage(HttpStatusCode.Forbidden) { Content = new StringContent("{\"ErrorMessage\":\"Not allowed\"}") };

        var snapshot = await Client(fake).PullAsync(Token, CancellationToken.None, new PvwaPullOptions { CachedDetails = new Dictionary<string, PvwaAccountDetail>() });

        Assert.Equal("AutoDetected", snapshot.Accounts.Single(a => a.Id == "60_6").Detail!.CreationMethod);
        Assert.Null(snapshot.Accounts.Single(a => a.Id == "60_7").Detail);
        var warning = Assert.Single(snapshot.Warnings);
        Assert.StartsWith("1 account(s): device type, creation method and linked accounts not read", warning);
        Assert.Contains("60_7 (PVWA refused", warning);
    }

    private const string ApplicationsPath = "/PasswordVault/WebServices/PIMServices.svc/Applications/";

    [Fact]
    public async Task Applications_AreReadWithTheirMethods_KeepingNoHashValue()
    {
        // D-282: the shapes the lab's PVWA returned on 2026-10-21 (values made up).
        var fake = RichPvwa();
        fake.Routes[ClassicSearch] = _ => Ok("""{"Count":0,"accounts":[]}""");
        fake.Json(ApplicationsPath, """
            {"application":[
              {"AccessPermittedFrom":0,"AccessPermittedTo":24,"AllowExtendedAuthenticationRestrictions":true,"AppID":"APP_A","BusinessOwnerEmail":"o@example.com",
               "BusinessOwnerFName":"Olga","BusinessOwnerLName":"","BusinessOwnerPhone":"","Description":"Payroll","Disabled":false,"ExpirationDate":null,"Location":"\\Applications"},
              {"AppID":"APP+B","Disabled":true}]}
            """);
        fake.Json(ApplicationsPath + "APP_A/Authentications/", """
            {"authentication":[
              {"AllowInternalScripts":null,"AppID":"APP_A","AuthType":"machineAddress","AuthValue":"192.0.2.10","Comment":null,"IsFolder":null,"authID":"1"},
              {"AllowInternalScripts":false,"AppID":"APP_A","AuthType":"hash","AuthValue":"9F3C55AA","Comment":"build 7","IsFolder":null,"authID":"2"},
              {"AppID":"APP_A","AuthType":"certificateattr","Subject":"CN=app","Issuer":"CN=ca","SubjectAlternativeName":"DNS Name=app.example.com","authID":"3"}]}
            """);

        var snapshot = await Client(fake).PullAsync(Token, CancellationToken.None, new PvwaPullOptions { CachedDetails = new Dictionary<string, PvwaAccountDetail>() });

        Assert.True(snapshot.ApplicationsRead);
        var a = snapshot.Applications.Single(x => x.AppId == "APP_A");
        Assert.Equal(("Payroll", "\\Applications", (bool?)false, (string?)null, (int?)0, (int?)24, (bool?)true), (a.Description, a.Location, a.Disabled, a.ExpirationDate, a.AccessPermittedFrom, a.AccessPermittedTo, a.AllowExtendedAuthenticationRestrictions));
        Assert.Equal(("Olga", (string?)null, "o@example.com"), (a.BusinessOwnerFirstName, a.BusinessOwnerLastName, a.BusinessOwnerEmail));
        Assert.True(a.AuthenticationsRead);
        Assert.Equal([("machineAddress", "192.0.2.10"), ("hash", (string?)null), ("certificateattr", null)], a.Authentications.Select(x => (x.AuthType, x.AuthValue)));
        Assert.Equal("build 7", a.Authentications[1].Comment);
        Assert.Equal(("CN=app", "CN=ca", "DNS Name=app.example.com"), (a.Authentications[2].Subject, a.Authentications[2].Issuer, a.Authentications[2].SubjectAlternativeName));

        // An AppID with + isn't sent; the application is still listed, its methods not read.
        var b = snapshot.Applications.Single(x => x.AppId == "APP+B");
        Assert.False(b.AuthenticationsRead);
        Assert.Contains(snapshot.Warnings, w => w.StartsWith("1 CyberArk Application(s): authentication methods not read") && w.Contains("APP+B (its name has + & or %)"));
        Assert.DoesNotContain(fake.Requests, r => r.PathAndQuery.Contains("APP%2BB"));
    }

    [Fact]
    public async Task Applications_AFailedMethodsCallIsTriedOnceMore_BeforeItCountsAsFailed()
    {
        // D-380: a customer's PVWA answered one of these calls with a 302.
        var fake = RichPvwa();
        fake.Routes[ClassicSearch] = _ => Ok("""{"Count":0,"accounts":[]}""");
        fake.Json(ApplicationsPath, """{"application":[{"AppID":"APP_A"}]}""");
        var calls = 0;
        fake.Routes[ApplicationsPath + "APP_A/Authentications/"] = _ => Interlocked.Increment(ref calls) == 1
            ? new HttpResponseMessage(HttpStatusCode.Redirect)
            : Ok("""{"authentication":[{"AppID":"APP_A","AuthType":"machineAddress","AuthValue":"192.0.2.10","authID":"1"}]}""");

        var snapshot = await Client(fake).PullAsync(Token, CancellationToken.None, new PvwaPullOptions { CachedDetails = new Dictionary<string, PvwaAccountDetail>() });

        Assert.Equal(2, calls);
        var a = snapshot.Applications.Single();
        Assert.True(a.AuthenticationsRead);
        Assert.Equal("192.0.2.10", Assert.Single(a.Authentications).AuthValue);
        Assert.DoesNotContain(snapshot.Warnings, w => w.Contains("authentication methods not read"));
    }

    [Fact]
    public async Task Applications_ListRefused_IsAWarning_AndNotReadByTest()
    {
        var fake = RichPvwa();
        fake.Routes[ClassicSearch] = _ => Ok("""{"Count":0,"accounts":[]}""");
        fake.Json(ApplicationsPath, "{\"ErrorMessage\":\"Not authorized\"}", HttpStatusCode.Forbidden);

        var snapshot = await Client(fake).PullAsync(Token, CancellationToken.None, new PvwaPullOptions { CachedDetails = new Dictionary<string, PvwaAccountDetail>() });

        Assert.False(snapshot.ApplicationsRead);
        Assert.Empty(snapshot.Applications);
        Assert.Contains(snapshot.Warnings, w => w.StartsWith("CyberArk Applications not read") && w.Contains("Audit Users"));

        var test = RichPvwa();
        await Client(test).PullAsync(Token, CancellationToken.None);
        Assert.DoesNotContain(test.Requests, r => r.PathAndQuery.Contains("/Applications"));
    }

    [Fact]
    public async Task TargetPlatformsRefused_IsAWarning_AndThePlatformListIsStillRead()
    {
        var fake = RichPvwa();
        fake.Json("/PasswordVault/API/Platforms/Targets", "{\"ErrorMessage\":\"Not allowed\"}", HttpStatusCode.Forbidden);

        var snapshot = await Client(fake).PullAsync(Token, CancellationToken.None);

        var platform = Assert.Single(snapshot.Platforms);
        Assert.Equal(7, platform.VerifyEveryXDays);
        Assert.Null(platform.RequireReasonForAccess);
        Assert.Contains("Target platform settings not read", Assert.Single(snapshot.Warnings));
    }

    [Fact]
    public async Task SafeMembers_AreAskedForWithPredefinedUsers()
    {
        var fake = FullPvwa();

        await Client(fake).PullAsync(Token, CancellationToken.None);

        var call = Assert.Single(fake.Requests, r => r.PathAndQuery.Contains("/Members"));
        Assert.StartsWith("/PasswordVault/API/Safes/My%20Safe/Members?filter=includePredefinedUsers%20eq%20true&limit=1000&offset=0", call.PathAndQuery);
    }

    [Theory]
    [InlineData("https://pvwa.example.com", "https://pvwa.example.com/PasswordVault/API/")]
    [InlineData("https://pvwa.example.com/", "https://pvwa.example.com/PasswordVault/API/")]
    [InlineData("https://pvwa.example.com/PasswordVault", "https://pvwa.example.com/PasswordVault/API/")]
    [InlineData("https://pvwa.example.com/passwordvault/", "https://pvwa.example.com/PasswordVault/API/")]
    public void ApiRootFor_AcceptsTheAddressInEitherForm(string input, string expected) =>
        Assert.Equal(expected, PvwaClient.ApiRootFor(input).ToString());

    [Fact]
    public async Task Logon_PostsUsernameAndPassword_AndReturnsTheTokenFromAJsonString()
    {
        var fake = new FakePvwa().Json("/PasswordVault/API/auth/Cyberark/Logon/", "\"" + Token + "\"");

        var token = await Client(fake).LogonAsync("Cyberark", "CA_User", "p@ss\"word", CancellationToken.None);

        Assert.Equal(Token, token);
        var request = Assert.Single(fake.Requests);
        Assert.Equal(HttpMethod.Post, request.Method);
        Assert.Contains("\"username\":\"CA_User\"", request.Body);
        Assert.Contains("\"password\":\"p@ss\\u0022word\"", request.Body);
        Assert.Contains("\"concurrentSession\":true", request.Body);
    }

    [Fact]
    public async Task Logon_UsesTheChosenMethodsUrl()
    {
        var fake = new FakePvwa().Json("/PasswordVault/API/auth/LDAP/Logon/", "\"t\"");

        await Client(fake).LogonAsync("LDAP", "u", "p", CancellationToken.None);

        Assert.Equal("/PasswordVault/API/auth/LDAP/Logon/", fake.Requests[0].PathAndQuery);
    }

    [Fact]
    public async Task Logon_Refused_SaysTheCredentialWasRefused_WithoutTheirPassword()
    {
        var fake = new FakePvwa().Json("/PasswordVault/API/auth/Cyberark/Logon/", "{\"ErrorCode\":\"ITATS003E\",\"ErrorMessage\":\"Authentication failure for User secret-user.\"}", HttpStatusCode.Unauthorized);

        var error = await Assert.ThrowsAsync<PvwaException>(() => Client(fake).LogonAsync("Cyberark", "secret-user", "hunter2", CancellationToken.None));

        Assert.Contains("the credential was refused", error.Message);
        Assert.DoesNotContain("hunter2", error.Message);
    }

    [Fact]
    public async Task Pull_ReadsEverything_IntoTheSnapshot()
    {
        var fake = FullPvwa();

        var snapshot = await Client(fake).PullAsync(Token, CancellationToken.None);

        var platform = Assert.Single(snapshot.Platforms);
        Assert.Equal(("UnixSSH", "Unix via SSH", true, "Regular"), (platform.Id, platform.Name, platform.Active, platform.PlatformType));

        var safe = Assert.Single(snapshot.Safes);
        Assert.Equal((59L, "My%20Safe", "My Safe", "Administrator", 30), (safe.SafeNumber, safe.SafeUrlId, safe.SafeName, safe.CreatorName, safe.DaysRetention));
        Assert.Null(safe.VersionsRetention);
        Assert.Equal(new DateTime(2025, 9, 10, 0, 5, 38, DateTimeKind.Utc), safe.CreationTime);

        Assert.Equal(["59_3", "59_4"], snapshot.Accounts.Select(a => $"{a.SafeNumber}_{a.FileId}"));
        var account = snapshot.Accounts[0];
        Assert.Equal(("acct-59_3", "host", "u", "UnixSSH", true), (account.Name, account.Address, account.UserName, account.PlatformId, account.AutoManaged));
        Assert.Equal("CORP", account.Properties["LogonDomain"]);
        Assert.Equal(DateTimeOffset.FromUnixTimeSeconds(1785196571).UtcDateTime, account.LastModifiedTime);

        var member = Assert.Single(snapshot.Members);
        Assert.Equal((59L, 2L, "Administrator", false), (member.SafeNumber, member.MemberId, member.MemberName, member.IsGroup));
        Assert.True(member.Permissions["listAccounts"]);
        Assert.False(member.Permissions["retrieveAccounts"]);

        var user = Assert.Single(snapshot.Users);
        Assert.Equal((47L, "adm.jesse", "LDAP", "Jesse", "Smith", "jesse@example.com"), (user.Id, user.UserName, user.Source, user.FirstName, user.LastName, user.Email));

        var group = Assert.Single(snapshot.Groups);
        Assert.Equal((9L, "Auditors"), (group.Id, group.Name));
        Assert.Equal([3L], group.MemberIds);
        Assert.Empty(snapshot.Warnings);
    }

    [Fact]
    public async Task Pull_SendsTheTokenOnEveryCall_AndNeverReadsDiscoveredAccounts()
    {
        var fake = FullPvwa();

        await Client(fake).PullAsync(Token, CancellationToken.None);

        Assert.All(fake.Requests, r => Assert.Equal(Token, r.Authorization));
        Assert.All(fake.Requests, r => Assert.Equal(HttpMethod.Get, r.Method));
        Assert.DoesNotContain(fake.Requests, r => r.PathAndQuery.Contains("DiscoveredAccounts", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task Accounts_ArePagedUntilAShortPage()
    {
        var fake = FullPvwa();
        var full = Enumerable.Range(1, 1000).Select(i => "59_" + i).ToArray();
        fake.Routes["/PasswordVault/API/Accounts?limit=1000&offset=0"] = _ => Ok(Accounts(full));
        fake.Routes["/PasswordVault/API/Accounts?limit=1000&offset=1000"] = _ => Ok(Accounts("60_1", "60_2"));

        var snapshot = await Client(fake).PullAsync(Token, CancellationToken.None);

        Assert.Equal(1002, snapshot.Accounts.Count);
        Assert.Equal(2, fake.Requests.Count(r => r.PathAndQuery.StartsWith("/PasswordVault/API/Accounts?")));
    }

    private static HttpResponseMessage Ok(string json) => new(HttpStatusCode.OK) { Content = new StringContent(json, Encoding.UTF8, "application/json") };

    [Fact]
    public async Task AccountIdThatIsNotSafeNumberUnderscoreFileId_IsSkippedWithAWarning()
    {
        var fake = FullPvwa();
        fake.Json("/PasswordVault/API/Accounts", Accounts("59_3", "weird-id", "x_y"));

        var snapshot = await Client(fake).PullAsync(Token, CancellationToken.None);

        Assert.Equal(["59_3"], snapshot.Accounts.Select(a => $"{a.SafeNumber}_{a.FileId}"));
        Assert.Equal(2, snapshot.Warnings.Count(w => w.Contains("isn't SafeNumber_FileId")));
    }

    [Fact]
    public async Task SafeMembersRefused403_IsAWarning_NotAFailure()
    {
        var fake = FullPvwa();
        fake.Json("/PasswordVault/API/Safes/My%20Safe/Members", "{\"ErrorMessage\":\"Not allowed\"}", HttpStatusCode.Forbidden);

        var snapshot = await Client(fake).PullAsync(Token, CancellationToken.None);

        Assert.Empty(snapshot.Members);
        Assert.Contains("Safe 'My Safe': members not read", Assert.Single(snapshot.Warnings));
    }

    [Fact]
    public async Task SafeMembersFailingWithAServerError_StopsThePull()
    {
        var fake = FullPvwa();
        fake.Json("/PasswordVault/API/Safes/My%20Safe/Members", "{\"ErrorMessage\":\"boom\"}", HttpStatusCode.InternalServerError);

        var error = await Assert.ThrowsAsync<PvwaException>(() => Client(fake).PullAsync(Token, CancellationToken.None));

        Assert.Contains("(500)", error.Message);
        Assert.Contains("boom", error.Message);
    }

    [Fact]
    public async Task UserDetailsFailing_LosesOnlyThatEmail_WithAWarning()
    {
        var fake = FullPvwa();
        fake.Json("/PasswordVault/API/Users/47/", "{}", HttpStatusCode.InternalServerError);

        var snapshot = await Client(fake).PullAsync(Token, CancellationToken.None);

        var user = Assert.Single(snapshot.Users);
        Assert.Null(user.Email);
        Assert.Contains("User 'adm.jesse': details not read", Assert.Single(snapshot.Warnings));
    }

    [Fact]
    public async Task UsersListShorterThanItsTotal_IsAWarning_NotAFailure()
    {
        var fake = FullPvwa();
        fake.Json("/PasswordVault/API/Users", "{\"Users\":[{\"id\":47,\"username\":\"a\"}],\"Total\":44}");

        var snapshot = await Client(fake).PullAsync(Token, CancellationToken.None);

        Assert.Single(snapshot.Users);
        var warning = Assert.Single(snapshot.Warnings);
        Assert.Contains("PVWA reported 44 users but returned 1; 43 user(s)", warning);
    }

    [Fact]
    public async Task Users_AreReadWithThePlainList_BecauseExtendedDetailsDropsTheMasterUser()
    {
        var fake = FullPvwa();

        await Client(fake).PullAsync(Token, CancellationToken.None);

        var call = Assert.Single(fake.Requests, r => r.PathAndQuery.StartsWith("/PasswordVault/API/Users") && !r.PathAndQuery.Contains("/Users/"));
        Assert.Equal("/PasswordVault/API/Users", call.PathAndQuery);
    }

    [Fact]
    public async Task ComponentAndBuiltInUsers_AreNotAskedForDetails()
    {
        var fake = FullPvwa();
        fake.Json("/PasswordVault/API/Users",
            "{\"Users\":[{\"id\":0,\"username\":\"Master\",\"componentUser\":false,\"userType\":\"Built-InAdmins\",\"enableUser\":true,\"personalDetails\":{}},"
            + "{\"id\":22,\"username\":\"PasswordManager\",\"componentUser\":true,\"userType\":\"CPM\"},"
            + "{\"id\":47,\"username\":\"adm.jesse\",\"componentUser\":false,\"userType\":\"EPVUser\"}],\"Total\":3}");

        var snapshot = await Client(fake).PullAsync(Token, CancellationToken.None);

        Assert.Equal([0L, 22L, 47L], snapshot.Users.Select(u => u.Id));
        Assert.DoesNotContain(fake.Requests, r => r.PathAndQuery == "/PasswordVault/API/Users/22/");
        Assert.DoesNotContain(fake.Requests, r => r.PathAndQuery == "/PasswordVault/API/Users/0/");   // Master: its details call returns a 500
        Assert.Contains(fake.Requests, r => r.PathAndQuery == "/PasswordVault/API/Users/47/");
        Assert.Null(snapshot.Users.Single(u => u.Id == 22).Email);
    }

    [Fact]
    public async Task PlatformWithoutAnId_IsSkipped_AndTheAccountsPlatformIdIsKeptAsIs()
    {
        var fake = FullPvwa();
        fake.Json("/PasswordVault/API/Platforms", "{\"Platforms\":[{\"general\":{\"name\":\"no id\"}},{\"general\":{\"id\":\"PSMSecureConnect\",\"name\":\"\",\"active\":false}}],\"Total\":2}");

        var snapshot = await Client(fake).PullAsync(Token, CancellationToken.None);

        Assert.Equal(["PSMSecureConnect"], snapshot.Platforms.Select(p => p.Id));
        Assert.Equal("UnixSSH", snapshot.Accounts[0].PlatformId);
    }

    [Fact]
    public async Task AccountTimes_ZeroNegativeOrYearOne_AreNull()
    {
        var fake = FullPvwa();
        fake.Json("/PasswordVault/API/Accounts",
            "{\"value\":[{\"id\":\"59_3\",\"name\":\"n\",\"createdTime\":0,\"secretManagement\":{\"lastModifiedTime\":-62135596800,\"lastVerifiedDateTime\":1785196571}}]}");

        var account = Assert.Single((await Client(fake).PullAsync(Token, CancellationToken.None)).Accounts);

        Assert.Null(account.CreatedTime);
        Assert.Null(account.LastModifiedTime);
        Assert.NotNull(account.LastVerifiedTime);
    }

    [Fact]
    public async Task ManualManagementReason_IsKeptWhenAutoManagementIsOff()
    {
        var fake = FullPvwa();
        fake.Json("/PasswordVault/API/Accounts",
            "{\"value\":[{\"id\":\"59_3\",\"name\":\"n\",\"secretManagement\":{\"automaticManagementEnabled\":false,\"manualManagementReason\":\"Owned by DBAs\"}}]}");

        var account = Assert.Single((await Client(fake).PullAsync(Token, CancellationToken.None)).Accounts);

        Assert.False(account.AutoManaged);
        Assert.Equal("Owned by DBAs", account.ManualReason);
    }

    [Fact]
    public async Task Unreachable_SaysSoInPlainWords()
    {
        var handler = new ThrowingHandler(new HttpRequestException("No such host is known."));

        var error = await Assert.ThrowsAsync<PvwaException>(() => new PvwaClient(new HttpClient(handler), Root).LogonAsync("Cyberark", "u", "p", CancellationToken.None));

        Assert.Contains("Couldn't reach PVWA to log on", error.Message);
    }

    [Fact]
    public async Task Logoff_SwallowsAConnectionFailure()
    {
        var handler = new ThrowingHandler(new HttpRequestException("gone"));

        await new PvwaClient(new HttpClient(handler), Root).LogoffAsync(Token, CancellationToken.None);   // must not throw
    }

    private sealed class ThrowingHandler(Exception exception) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) => throw exception;
    }
    // D-313: the quick Test's probe: one Safe and one account (limit=1), and PVWA's totals when it reports them.
    [Fact]
    public async Task Probe_AsksForOneSafeAndOneAccount_AndReadsTheTotals()
    {
        var fake = new FakePvwa()
            .Json("/PasswordVault/API/Safes", "{\"value\":[{\"safeName\":\"S\"}],\"count\":1769}")
            .Json("/PasswordVault/API/Accounts", "{\"value\":[{\"id\":\"1_1\"}],\"count\":5000}");

        var probe = await Client(fake).ProbeAsync(Token, CancellationToken.None);

        Assert.Equal(new PvwaProbe(1, 1769, 1, 5000), probe);
        Assert.Equal(["/PasswordVault/API/Safes?limit=1&offset=0", "/PasswordVault/API/Accounts?limit=1&offset=0"], fake.Requests.Select(r => r.PathAndQuery));
    }

    [Fact]
    public async Task Probe_WithoutTotals_ReportsNone()
    {
        var fake = new FakePvwa()
            .Json("/PasswordVault/API/Safes", "{\"value\":[]}")
            .Json("/PasswordVault/API/Accounts", "{\"value\":[]}");

        Assert.Equal(new PvwaProbe(0, null, 0, null), await Client(fake).ProbeAsync(Token, CancellationToken.None));
    }
    // D-327: with the option, the internal Safes the classic list adds (and REST's list leaves out) are read by name; one
    // that can't be read is a warning.
    [Fact]
    public async Task BuiltInSafes_AreReadFromTheClassicList_WhenAsked()
    {
        var fake = FullPvwa()
            .Json("/PasswordVault/WebServices/PIMServices.svc/Safes", "{\"GetSafesResult\":[{\"SafeName\":\"My Safe\"},{\"SafeName\":\"PVWAConfig\"},{\"SafeName\":\"PasswordManager_Info\"}]}")
            .Json("/PasswordVault/API/Safes/PVWAConfig/", "{\"safeUrlId\":\"PVWAConfig\",\"safeName\":\"PVWAConfig\",\"safeNumber\":5,\"location\":\"\\\\\"}")
            .Json("/PasswordVault/API/Safes/PVWAConfig/Members", "{\"value\":[]}");

        var without = await Client(fake).PullAsync(Token, CancellationToken.None);
        Assert.Equal(["My Safe"], without.Safes.Select(s => s.SafeName));

        var with = await Client(fake).PullAsync(Token, CancellationToken.None, includeBuiltInSafes: true);
        Assert.Equal(["My Safe", "PVWAConfig"], with.Safes.Select(s => s.SafeName));
        Assert.Equal(5, with.Safes.Single(s => s.SafeName == "PVWAConfig").SafeNumber);
        Assert.Contains(with.Warnings, w => w.Contains("built-in Safe(s) not read: PasswordManager_Info"));
    }
}
