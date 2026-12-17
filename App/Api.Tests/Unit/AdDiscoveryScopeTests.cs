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
}
