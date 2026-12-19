using BlueTrack.Api.Data;
using BlueTrack.Api.Models;
using Xunit;

namespace BlueTrack.Api.Tests.Unit;

/// <summary>D-413: a CyberArk Application's risk score from the highest score it can reach and its authentication methods.</summary>
public class ApplicationRiskScoreTests
{
    private static readonly Dictionary<string, int> Discounts = new()
    {
        ["machineAddress"] = 15, ["osUser"] = 15, ["path"] = 10, ["hash"] = 20, ["certificate"] = 25
    };

    private static CyberArkApplicationAuthentication Auth(string type, bool? isFolder = null) => new() { AuthType = type, IsFolder = isFolder };

    [Theory]
    [InlineData("machineAddress", "machineAddress")]
    [InlineData("MachineAddress", "machineAddress")]
    [InlineData("osUser", "osUser")]
    [InlineData("path", "path")]
    [InlineData("hash", "hash")]
    [InlineData("certificateserialnumber", "certificate")]
    [InlineData("certificateattr", "certificate")]
    [InlineData("fingerprint", null)]
    [InlineData(null, null)]
    public void MethodKind_GroupsTheCertificateTypes(string? authType, string? expected) =>
        Assert.Equal(expected, ApplicationRiskScore.MethodKind(authType));

    [Fact]
    public void NoMethod_LeavesTheWholeScore() =>
        Assert.Equal(100, ApplicationRiskScore.FactorPercent([], Discounts, 40));

    [Fact]
    public void EachKindCountsOnce_HoweverManyValuesItHas()
    {
        Assert.Equal(50, ApplicationRiskScore.FactorPercent([Auth("machineAddress"), Auth("machineAddress"), Auth("osUser"), Auth("hash")], Discounts, 40));
        Assert.Equal(75, ApplicationRiskScore.FactorPercent([Auth("certificateattr"), Auth("certificateserialnumber")], Discounts, 40));
    }

    [Fact]
    public void APathThatIsOnlyFolders_CountsHalf()
    {
        Assert.Equal(95, ApplicationRiskScore.FactorPercent([Auth("path", isFolder: true), Auth("path", isFolder: true)], Discounts, 40));
        Assert.Equal(90, ApplicationRiskScore.FactorPercent([Auth("path", isFolder: true), Auth("path", isFolder: false)], Discounts, 40));
    }

    [Fact]
    public void TheFactor_NeverGoesBelowTheFloor() =>
        Assert.Equal(40, ApplicationRiskScore.FactorPercent(
            [Auth("machineAddress"), Auth("osUser"), Auth("path"), Auth("hash"), Auth("certificateattr")], Discounts, 40));

    [Fact]
    public void AKindWithNoDiscount_LowersNothing() =>
        Assert.Equal(100, ApplicationRiskScore.FactorPercent([Auth("fingerprint")], new Dictionary<string, int>(), 40));

    [Theory]
    [InlineData(820, 50, 410)]
    [InlineData(5, 50, 3)]
    [InlineData(0, 40, 0)]
    public void Score_IsTheHighestTimesTheFactor(int highest, int factor, int expected) =>
        Assert.Equal(expected, ApplicationRiskScore.Score(highest, factor));

    [Fact]
    public void Score_IsNull_WhenNothingItReachesIsScored() =>
        Assert.Null(ApplicationRiskScore.Score(null, 50));
}
