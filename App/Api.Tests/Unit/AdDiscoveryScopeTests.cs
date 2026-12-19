using BlueTrack.Api.AdDiscovery;
using BlueTrack.Api.Models;
using Xunit;

namespace BlueTrack.Api.Tests.Unit;

/// <summary>
/// D-385: discovery scopes on their own -- validation, distinguished-name matching -- and what the Service class and
/// a scope's class do in AccountClassifier (a scope's class comes before the rules, after an override; a Service
/// account gets no owner from a name rule, and a Service name rule gives no owner).
/// </summary>
public class AdDiscoveryScopeTests
{
    private const string Domain = "corp.example";
    private static readonly AccountClassificationSettings On = new() { IsEnabled = true };
    private static int _nextKey = 1;

    private static AccountClassificationRule NameRule(string op, string value, string accountClass) => new()
    {
        AccountClassificationRuleKey = Interlocked.Increment(ref _nextKey),
        RuleType = "Name",
        AttributeName = "sAMAccountName",
        Operator = op,
        Value = value,
        AccountClass = accountClass,
        IsEnabled = true,
        DisplayOrder = 1
    };

    private static ClassificationSubject Account(string sam, string? scopeClass = null, string? classOverride = null, string? employeeId = null) =>
        new(Interlocked.Increment(ref _nextKey), Domain, sam, null, $"CN={sam},OU=Svc,DC=corp,DC=example", $"Name of {sam}", true,
            employeeId, null, new Dictionary<string, string>(), classOverride, null, scopeClass);

    private static ClassificationResult For(IReadOnlyList<ClassificationResult> results, ClassificationSubject subject) =>
        results.Single(r => r.DiscoveredAccountKey == subject.DiscoveredAccountKey);

    [Fact]
    public void Validate_CleansTheDn_AndChecksScoreAndClass()
    {
        var (error, scope) = AdDiscoveryScopes.Validate(new SaveAdDiscoveryScopeRequest
        {
            LdapConfigKey = 3, DistinguishedName = "  OU=Service Accounts , DC=corp,  DC=example ", BaseRiskScore = 600, AssignClass = "service"
        });
        Assert.Null(error);
        Assert.Equal("OU=Service Accounts,DC=corp,DC=example", scope!.DistinguishedName);
        Assert.Equal(600, scope.BaseRiskScore);
        Assert.Equal("Service", scope.AssignClass);

        Assert.Contains("distinguished name", AdDiscoveryScopes.Validate(new SaveAdDiscoveryScopeRequest { DistinguishedName = " " }).Error);
        Assert.Contains("doesn't look like", AdDiscoveryScopes.Validate(new SaveAdDiscoveryScopeRequest { DistinguishedName = "ServiceAccounts" }).Error);
        Assert.Contains("0 to 1000", AdDiscoveryScopes.Validate(new SaveAdDiscoveryScopeRequest { DistinguishedName = "OU=A,DC=b", BaseRiskScore = 1001 }).Error);
        Assert.Contains("class to assign", AdDiscoveryScopes.Validate(new SaveAdDiscoveryScopeRequest { DistinguishedName = "OU=A,DC=b", AssignClass = "Unknown" }).Error);
    }

    [Fact]
    public void Validate_AnExcludeScopeKeepsNoScoreOrClass()
    {
        var (_, scope) = AdDiscoveryScopes.Validate(new SaveAdDiscoveryScopeRequest
        {
            DistinguishedName = "OU=Disabled,OU=Svc,DC=corp,DC=example", IsExclude = true, BaseRiskScore = 600, AssignClass = "Service"
        });
        Assert.Equal(0, scope!.BaseRiskScore);
        Assert.Null(scope.AssignClass);
        Assert.Equal("Exclude OU=Disabled,OU=Svc,DC=corp,DC=example (subtree)", AdDiscoveryScopes.Describe(scope));
        // D-386: it leaves out users and computers alike, whatever was sent.
        Assert.True(scope.FindUsers && scope.FindComputers && scope.FindGroups);
    }

    // D-386: an Include scope finds users, computers or both.
    [Fact]
    public void Validate_AnIncludeScopeFindsUsersComputersOrBoth()
    {
        Assert.Contains("users, computers, groups, or more than one", AdDiscoveryScopes.Validate(new SaveAdDiscoveryScopeRequest
        {
            DistinguishedName = "OU=A,DC=b", FindUsers = false, FindComputers = false, FindGroups = false
        }).Error);

        var (error, scope) = AdDiscoveryScopes.Validate(new SaveAdDiscoveryScopeRequest
        {
            DistinguishedName = "OU=PCs,DC=b", FindUsers = false, FindComputers = true, BaseRiskScore = 300, IncludeSubtree = false
        });
        Assert.Null(error);
        Assert.Equal((false, true), (scope!.FindUsers, scope.FindComputers));
        Assert.Equal("Include OU=PCs,DC=b (computers, this OU only, base risk 300)", AdDiscoveryScopes.Describe(scope));
        Assert.Equal("Include OU=PCs,DC=b (users and computers, this OU only, base risk 300)",
            AdDiscoveryScopes.Describe(new AdDiscoveryScope { DistinguishedName = "OU=PCs,DC=b", FindComputers = true, BaseRiskScore = 300, IncludeSubtree = false }));
    }

    // D-387.
    [Fact]
    public void Describe_NamesEveryKindAScopeFinds()
    {
        var (_, scope) = AdDiscoveryScopes.Validate(new SaveAdDiscoveryScopeRequest { DistinguishedName = "OU=G,DC=b", FindUsers = false, FindGroups = true, BaseRiskScore = 500 });
        Assert.Equal("Include OU=G,DC=b (groups, subtree, base risk 500)", AdDiscoveryScopes.Describe(scope!));
        Assert.Equal("users, computers and groups", AdDiscoveryScopes.Finds(new AdDiscoveryScope { DistinguishedName = "OU=G,DC=b", FindComputers = true, FindGroups = true }));
    }

    [Theory]
    [InlineData("Windows Server 2022 Datacenter", "Server")]
    [InlineData("Windows Server® 2008 Standard", "Server")]
    [InlineData("Windows 11 Enterprise", "Desktop")]
    [InlineData("Mac OS X", "Desktop")]
    [InlineData("", "Other")]
    [InlineData(null, "Other")]
    public void TargetTypeOf_ReadsTheOperatingSystem(string? operatingSystem, string expected) =>
        Assert.Equal(expected, AdAccountDiscoveryService.TargetTypeOf(operatingSystem));

    [Fact]
    public void TargetIdentifiers_AreThoseAdHas_WithTheHostnameWithoutItsDollar()
    {
        var computer = new DirectoryComputer("WS01$", "CN=WS01,OU=PCs,DC=b", "0f8fad5b-d9cb-469f-a165-70867728950e", "S-1-5-21-1-2-3-1104", " ws01.corp.example ", null, true);
        Assert.Equal(
            [("ADGuid", "0f8fad5b-d9cb-469f-a165-70867728950e"), ("ADSid", "S-1-5-21-1-2-3-1104"), ("FQDN", "ws01.corp.example"), ("Hostname", "WS01")],
            AdAccountDiscoveryService.TargetIdentifiers(computer).Select(i => (i.IdentifierType, i.IdentifierValue)).ToArray());
        Assert.Equal([("Hostname", "WS02")],
            AdAccountDiscoveryService.TargetIdentifiers(new DirectoryComputer("WS02$", null, null, null, null, null, true)).Select(i => (i.IdentifierType, i.IdentifierValue)).ToArray());
    }

    [Theory]
    [InlineData("CN=svc1,OU=Svc,DC=corp,DC=example", "OU=Svc,DC=corp,DC=example", true)]
    [InlineData("CN=svc1, ou=SVC ,DC=corp,DC=example", "OU=Svc,DC=corp,DC=example", true)]
    [InlineData("OU=Svc,DC=corp,DC=example", "OU=Svc,DC=corp,DC=example", true)]
    [InlineData("CN=svc1,OU=MySvc,DC=corp,DC=example", "OU=Svc,DC=corp,DC=example", false)]
    [InlineData("CN=svc1,OU=Users,DC=corp,DC=example", "OU=Svc,DC=corp,DC=example", false)]
    [InlineData(null, "OU=Svc,DC=corp,DC=example", false)]
    public void IsUnder_MatchesWholeParts_CaseAndSpacesIgnored(string? dn, string container, bool expected) =>
        Assert.Equal(expected, DistinguishedNames.IsUnder(dn, container));

    [Fact]
    public void LooksLikeDn_AllowsEscapedCommas()
    {
        Assert.True(DistinguishedNames.LooksLikeDn(@"OU=Smith\, John,DC=corp,DC=example"));
        Assert.False(DistinguishedNames.LooksLikeDn("OU=Svc,,DC=corp"));
    }

    [Fact]
    public void ScopeClass_ComesBeforeTheRules_ButAfterAnOverride()
    {
        var rules = new[] { NameRule("StartsWith", "adm", "Admin") };
        var byScope = Account("adm_backup", scopeClass: "Service");
        var overridden = Account("adm_other", scopeClass: "Service", classOverride: "Admin");
        var ruleOnly = Account("adm_jsmith");
        var results = AccountClassifier.Classify(On, rules, [byScope, overridden, ruleOnly], []);

        Assert.Equal(("Service", "Scope", (int?)null), (For(results, byScope).AccountClass, For(results, byScope).ClassSource, For(results, byScope).ClassRuleKey));
        Assert.Equal(("Admin", "Manual"), (For(results, overridden).AccountClass, For(results, overridden).ClassSource));
        Assert.Equal(("Admin", "Rule"), (For(results, ruleOnly).AccountClass, For(results, ruleOnly).ClassSource));
    }

    [Fact]
    public void ScopeClass_AppliesWhileClassificationIsOff()
    {
        var account = Account("svc_x", scopeClass: "Service");
        var result = AccountClassifier.Classify(new AccountClassificationSettings { IsEnabled = false }, [], [account], []).Single();
        Assert.Equal(("Service", "Scope"), (result.AccountClass, result.ClassSource));
    }

    [Fact]
    public void AServiceAccount_GetsNoOwnerFromANameRule_ButCanFromItsEmployeeId()
    {
        var person = Account("jsmith", classOverride: "Primary", employeeId: "E1");
        var adminRule = NameRule("StartsWith", "adm_", "Admin");
        var service = Account("adm_jsmith", scopeClass: "Service");
        var serviceWithId = Account("svc_report", scopeClass: "Service", employeeId: "E1");
        var settings = new AccountClassificationSettings { IsEnabled = true, OwnerByEmployeeId = true };
        var results = AccountClassifier.Classify(settings, [adminRule], [person, service, serviceWithId], []);

        Assert.Null(For(results, service).OwnerSamAccountName);
        Assert.Equal(("jsmith", "EmployeeId"), (For(results, serviceWithId).OwnerSamAccountName, For(results, serviceWithId).OwnerSource));
    }

    [Fact]
    public void AServiceNameRule_ClassifiesButGivesNoOwner()
    {
        var app = Account("app");
        var svc = Account("svc_app");
        var results = AccountClassifier.Classify(On, [NameRule("StartsWith", "svc_", "Service")], [app, svc], []);
        Assert.Equal("Service", For(results, svc).AccountClass);
        Assert.Null(For(results, svc).OwnerSamAccountName);
        Assert.False(AccountClassifier.IsOwnerNameRule(NameRule("StartsWith", "svc_", "Service")));
    }

    [Fact]
    public void ServiceIsARuleClass_AndAnOverrideClass()
    {
        Assert.Contains("Service", AccountClasses.RuleClasses);
        Assert.Contains("Service", AccountClasses.All);
        var (error, rule) = AccountClassifier.Validate(new SaveAccountClassificationRuleRequest
        {
            RuleType = "OU", Operator = "EndsWith", Value = "OU=Svc,DC=corp,DC=example", AccountClass = "service", IsEnabled = true
        });
        Assert.Null(error);
        Assert.Equal("Service", rule!.AccountClass);
    }

    [Theory]
    [InlineData(0, 600, 600)]     // found only by OU: the scope's base score
    [InlineData(450, 600, 600)]   // groups score lower: the base score
    [InlineData(820, 600, 820)]   // groups score higher: the group score, never raised by the base
    [InlineData(820, null, 820)]  // found only by group
    [InlineData(0, null, 0)]
    public void CombineScopeScore_IsTheHigherOfTheGroupScoreAndTheScopeBase_D406(int groupScore, int? scopeBase, int expected) =>
        Assert.Equal(expected, AdAccountDiscoveryService.CombineScopeScore(groupScore, scopeBase));
}
