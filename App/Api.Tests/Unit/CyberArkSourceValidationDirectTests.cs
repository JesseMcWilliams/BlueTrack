using BlueTrack.Api.DataFeeds;
using BlueTrack.Api.Models;
using BlueTrack.Api.Security;
using Microsoft.Extensions.Configuration;
using Xunit;

namespace BlueTrack.Api.Tests.Unit;

/// <summary>D-248: the checks on the Self-Hosted Direct settings.</summary>
public class CyberArkSourceValidationDirectTests
{
    private static readonly AllowedFileRoots NoRoots = new(new ConfigurationBuilder().Build());

    private static CyberArkSourceSettings Direct(string? url = "https://pvwa.example.com", int? credential = 3, string method = "CyberArk",
        string pullTime = "01:30", int percent = 20, bool selfHosted = true, int timeLimit = 45) => new()
    {
        ImportSelfHosted = selfHosted,
        SelfHostedSource = "Direct",
        PvwaBaseUrl = url,
        PvwaCredentialKey = credential,
        PvwaLogonMethod = method,
        DirectPullTime = pullTime,
        DirectMaxChangePercent = percent,
        DirectPullTimeLimitMinutes = timeLimit
    };

    private static IReadOnlyList<string> Check(CyberArkSourceSettings s) =>
        CyberArkSourceValidation.Validate(CyberArkSourceValidation.Normalize(s), NoRoots);

    [Fact]
    public void ADirectSource_WithAddressCredentialAndDefaults_IsValid() => Assert.Empty(Check(Direct()));

    [Theory]
    [InlineData("https://pvwa.example.com")]
    [InlineData("https://pvwa.example.com/")]
    [InlineData("https://pvwa.example.com/PasswordVault")]
    [InlineData("https://pvwa.example.com:8443/PasswordVault/")]
    public void Address_InEitherForm_IsAccepted(string url) => Assert.Empty(Check(Direct(url)));

    [Theory]
    [InlineData("http://pvwa.example.com")]                 // https only: the credential goes over this connection
    [InlineData("pvwa.example.com")]
    [InlineData("https://pvwa.example.com/other")]
    [InlineData("https://pvwa.example.com/PasswordVault/API")]
    [InlineData("https://pvwa.example.com/?x=1")]
    [InlineData("https://pvwa.example.com/#frag")]
    public void Address_OfTheWrongShape_IsRejected(string url) =>
        Assert.Contains(Check(Direct(url)), e => e.StartsWith("PVWA address must be https://host"));

    [Theory]
    [InlineData(5, true)]
    [InlineData(45, true)]
    [InlineData(720, true)]
    [InlineData(4, false)]
    [InlineData(721, false)]
    public void PullTimeLimit_IsFiveMinutesToTwelveHours(int minutes, bool valid)
    {
        var errors = Check(Direct(timeLimit: minutes));

        Assert.Equal(valid, !errors.Contains("Pull time limit must be between 5 and 720 minutes."));
    }

    [Fact]
    public void PullTimeLimit_DefaultsTo45Minutes() => Assert.Equal(45, CyberArkSourceValidation.Normalize(new CyberArkSourceSettings()).DirectPullTimeLimitMinutes);

    [Theory]
    [InlineData(1, 1, true)]
    [InlineData(365, 100_000, true)]
    [InlineData(0, 1000, false)]
    [InlineData(366, 1000, false)]
    [InlineData(7, 0, false)]
    [InlineData(7, 100_001, false)]
    public void DetailRefresh_IsEvery1To365Days_1To100000Accounts(int days, int max, bool valid)
    {
        var s = CyberArkSourceValidation.Normalize(Direct());
        var errors = CyberArkSourceValidation.Validate(new CyberArkSourceSettings
        {
            ImportSelfHosted = s.ImportSelfHosted, PvwaBaseUrl = s.PvwaBaseUrl, PvwaCredentialKey = s.PvwaCredentialKey,
            DetailRefreshEnabled = true, DetailRefreshDays = days, DetailRefreshMaxAccounts = max
        }, NoRoots);

        Assert.Equal(valid, errors.Count == 0);
    }

    [Fact]
    public void DetailRefresh_IsOffByDefault_Every7Days_1000Accounts()
    {
        var s = CyberArkSourceValidation.Normalize(new CyberArkSourceSettings());
        Assert.Equal((false, 7, 1000), (s.DetailRefreshEnabled, s.DetailRefreshDays, s.DetailRefreshMaxAccounts));
    }

    [Theory]
    [InlineData(true, true, true)]
    [InlineData(false, true, false)]
    [InlineData(true, false, false)]
    public void IncludeBuiltInSafes_IsKept_WhileSelfHostedIsOn(bool selfHosted, bool include, bool expected)
    {
        // D-379: Normalize left it out, so every save stored false.
        var s = CyberArkSourceValidation.Normalize(new CyberArkSourceSettings { ImportSelfHosted = selfHosted, IncludeBuiltInSafes = include });
        Assert.Equal(expected, s.IncludeBuiltInSafes);
    }

    [Theory]
    [InlineData(true, true, true)]
    [InlineData(false, true, false)]
    [InlineData(true, false, false)]
    public void ReadPendingAccounts_IsKept_WhileSelfHostedIsOn(bool selfHosted, bool read, bool expected)
    {
        // D-391: the Pending Accounts list is read by the Self-Hosted pull, so it is off while Self-Hosted is.
        var s = CyberArkSourceValidation.Normalize(new CyberArkSourceSettings { ImportSelfHosted = selfHosted, ReadPendingAccounts = read });
        Assert.Equal(expected, s.ReadPendingAccounts);
    }

    [Fact]
    public void Normalize_KeepsEverySetting_ThatIsAlreadyClean()
    {
        // D-379: a setting Normalize forgets is silently saved as its default. Every property gets a value that isn't its
        // default (so a new property must be added here), and an already-clean value must come back unchanged.
        var clean = new CyberArkSourceSettings
        {
            ImportPrivilegeCloud = true, ExportFolderPath = @"C:\Data\Exports",
            PlatformsFileName = "p.csv", UsersFileName = "u.csv", GroupsFileName = "g.csv", GroupMembersFileName = "gm.csv",
            SafesFileName = "s.csv", AccountsFileName = "a.csv", EntitlementsFileName = "e.csv",
            ImportSelfHosted = true, SelfHostedSource = "Direct", PvwaBaseUrl = "https://pvwa.example.com",
            PvwaFallbackUrls = "https://pvwa2.example.com", IncludeBuiltInSafes = true, ReadPendingAccounts = true, PvwaCredentialKey = 9, PvwaLogonMethod = "LDAP",
            DirectPullTime = "00:45", DirectMaxChangePercent = 33, DirectPullTimeLimitMinutes = 60,
            DetailRefreshEnabled = true, DetailRefreshDays = 3, DetailRefreshMaxAccounts = 50
        };
        var defaults = new CyberArkSourceSettings();
        var normalized = CyberArkSourceValidation.Normalize(clean);

        foreach (var property in typeof(CyberArkSourceSettings).GetProperties())
        {
            var value = property.GetValue(clean);
            if (property.Name != nameof(CyberArkSourceSettings.SelfHostedSource))   // always "Direct" (D-278)
            {
                Assert.False(Equals(value, property.GetValue(defaults)), $"{property.Name}: give it a value other than its default in this test");
            }
            Assert.True(Equals(value, property.GetValue(normalized)), $"{property.Name}: Normalize didn't keep it");
        }
    }

    [Fact]
    public void MissingAddressAndCredential_AreBothRequired()
    {
        var errors = Check(Direct(url: null, credential: null));

        Assert.Contains("PVWA address is required for Self-Hosted Direct.", errors);
        Assert.Contains("A credential is required for Self-Hosted Direct.", errors);
    }

    [Theory]
    [InlineData("Windows")]
    [InlineData("SAML")]
    [InlineData("")]
    public void OnlyCyberArkAndLdapLogon_AreOffered(string method) =>
        Assert.Contains("PVWA logon method must be CyberArk or LDAP.", Check(Direct(method: method)));

    [Fact]
    public void LdapLogon_IsAccepted() => Assert.Empty(Check(Direct(method: "LDAP")));

    [Theory]
    [InlineData("25:00")]
    [InlineData("1:30pm")]
    [InlineData("")]
    public void PullTime_MustBeHHmm(string time) =>
        Assert.Contains("Pull time must be a time as HH:mm (24-hour).", Check(Direct(pullTime: time)));

    [Theory]
    [InlineData(-1)]
    [InlineData(101)]
    public void AllowedChange_MustBeZeroToOneHundred(int percent) =>
        Assert.Contains("Allowed change must be between 0 and 100 percent.", Check(Direct(percent: percent)));

    [Theory]
    [InlineData(0)]
    [InlineData(100)]
    public void AllowedChange_AtTheEnds_IsAccepted(int percent) => Assert.Empty(Check(Direct(percent: percent)));

    [Fact]
    public void Direct_IsTheOnlySource_WhateverIsSent()
    {
        // D-278: the EVD was removed.
        Assert.Equal("Direct", new CyberArkSourceSettings().SelfHostedSource);
        Assert.Equal("Direct", CyberArkSourceValidation.Normalize(new CyberArkSourceSettings { ImportSelfHosted = true, SelfHostedSource = "Evd" }).SelfHostedSource);
    }

    [Fact]
    public void Normalize_WithSelfHostedOff_DropsThePvwaSettings()
    {
        var off = CyberArkSourceValidation.Normalize(new CyberArkSourceSettings
        {
            ImportPrivilegeCloud = true, ExportFolderPath = "D:\\x", ImportSelfHosted = false,
            PvwaBaseUrl = "https://pvwa.example.com", PvwaCredentialKey = 3
        });

        Assert.Null(off.PvwaBaseUrl);
        Assert.Null(off.PvwaCredentialKey);
    }

    [Fact]
    public void Normalize_TrimsThePvwaAddress()
    {
        var on = CyberArkSourceValidation.Normalize(new CyberArkSourceSettings { ImportSelfHosted = true, PvwaBaseUrl = " https://pvwa.example.com/ ", PvwaCredentialKey = 3 });

        Assert.Equal("https://pvwa.example.com", on.PvwaBaseUrl);
    }

    [Fact]
    public void ADirectSettingForASourceThatIsOff_IsNotValidated()
    {
        // Privilege Cloud only; the unused Direct fields hold nothing that could fail.
        var settings = new CyberArkSourceSettings { ImportPrivilegeCloud = true, ExportFolderPath = "D:\\Exports", ImportSelfHosted = false, SelfHostedSource = "Direct", PvwaBaseUrl = "http://bad" };

        Assert.Empty(Check(settings));
    }

    [Fact]
    public void OptionsOffered_AreTheThreeSources_WithPrivilegeCloudDirectPlanned()
    {
        var options = CyberArkSourceOption.All;

        Assert.Equal(["SelfHostedDirect", "PrivilegeCloudFolder", "PrivilegeCloudDirect"], options.Select(o => o.Key));
        Assert.Equal([true, true, false], options.Select(o => o.Available));
    }
    // D-320: the other PVWA addresses: one per line or comma-separated, each https, at most five; repeats and a trailing slash dropped.
    [Fact]
    public void OtherPvwaAddresses_AreNormalized_AndChecked()
    {
        var normalized = CyberArkSourceValidation.Normalize(new CyberArkSourceSettings
        {
            ImportSelfHosted = true, SelfHostedSource = "Direct", PvwaBaseUrl = "https://pvwa1.example.com", PvwaCredentialKey = 3,
            PvwaFallbackUrls = " https://pvwa2.example.com/ \r\nhttps://PVWA2.example.com, https://pvwa3.example.com/PasswordVault\n\n"
        });
        Assert.Equal("https://pvwa2.example.com\nhttps://pvwa3.example.com/PasswordVault", normalized.PvwaFallbackUrls);
        Assert.Empty(CyberArkSourceValidation.Validate(normalized, NoRoots));

        var bad = CyberArkSourceValidation.Normalize(new CyberArkSourceSettings
        {
            ImportSelfHosted = true, SelfHostedSource = "Direct", PvwaBaseUrl = "https://pvwa1.example.com", PvwaCredentialKey = 3,
            PvwaFallbackUrls = "http://plain.example.com"
        });
        Assert.Contains(CyberArkSourceValidation.Validate(bad, NoRoots), e => e.Contains("http://plain.example.com"));

        var many = CyberArkSourceValidation.Normalize(new CyberArkSourceSettings
        {
            ImportSelfHosted = true, SelfHostedSource = "Direct", PvwaBaseUrl = "https://pvwa1.example.com", PvwaCredentialKey = 3,
            PvwaFallbackUrls = string.Join("\n", Enumerable.Range(2, 6).Select(i => $"https://pvwa{i}.example.com"))
        });
        Assert.Contains(CyberArkSourceValidation.Validate(many, NoRoots), e => e.Contains("At most 5"));
    }

    [Theory]
    [InlineData(null, true)]   // HttpRequestException inside: no connection
    [InlineData(503, true)]
    [InlineData(504, true)]
    [InlineData(401, false)]
    [InlineData(403, false)]
    public void APvwaError_IsUnreachable_OnlyWhenNoPvwaAnswered(int? status, bool unreachable)
    {
        var ex = status is null
            ? new BlueTrack.Api.CyberArkDirect.PvwaException("no", new HttpRequestException("down"))
            : new BlueTrack.Api.CyberArkDirect.PvwaException("refused", statusCode: status);
        Assert.Equal(unreachable, ex.Unreachable);
    }
}
