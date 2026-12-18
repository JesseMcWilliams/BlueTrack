using BlueTrack.Api.Models;
using Xunit;

namespace BlueTrack.Api.Tests.Unit;

/// <summary>D-408: a Target's domain as typed.</summary>
public class TargetDomainsTests
{
    [Theory]
    [InlineData(null, null)]
    [InlineData("   ", null)]
    [InlineData(".", null)]
    [InlineData(" Corp.Example.COM. ", "corp.example.com")]
    [InlineData(".lab_1-a.local", "lab_1-a.local")]
    public void Normalize_TrimsAndLowersIt_AndBlankIsNone(string? typed, string? expected)
    {
        var (error, domain) = TargetDomains.Normalize(typed);
        Assert.Null(error);
        Assert.Equal(expected, domain);
    }

    [Theory]
    [InlineData("corp example.com")]
    [InlineData("corp..example.com")]
    [InlineData("corp/example")]
    public void Normalize_RefusesWhatIsNotADomain(string typed)
    {
        var (error, domain) = TargetDomains.Normalize(typed);
        Assert.Contains("only letters, digits", error);
        Assert.Null(domain);
    }

    [Fact]
    public void Normalize_RefusesOneTooLong() =>
        Assert.Contains("255", TargetDomains.Normalize(new string('a', 256)).Error);
}
