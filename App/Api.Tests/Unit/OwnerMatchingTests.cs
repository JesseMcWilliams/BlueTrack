using BlueTrack.Api.Owners;
using BlueTrack.Api.Tests.Integration;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace BlueTrack.Api.Tests.Unit;

/// <summary>D-436: how owner text is matched to directory people -- exactly one person, or no match.</summary>
public class OwnerMatchingTests
{
    private static readonly DirectoryPersonFound Jane = new("corp.example.com", "jsmith", "S-1-5-21-1-1001", "jane.smith@corp.example.com", "jane.smith@example.com", "Jane Smith", true);
    private static readonly DirectoryPersonFound Joe = new("corp.example.com", "jdoe", "S-1-5-21-1-1002", "joe.doe@corp.example.com", "joe@example.com", "J Doe", true);
    private static readonly DirectoryPersonFound Jim = new("corp.example.com", "jdoe2", "S-1-5-21-1-1003", "jim.doe@corp.example.com", null, "J Doe", true);
    private static readonly DirectoryPersonFound LabJane = new("lab.example.com", "jsmith", "S-1-5-21-2-1001", "jane.smith@lab.example.com", null, "Jane Smith (Lab)", true);

    private static OwnerDirectoryService Service(FakePeopleDirectory directory) =>
        new(null!, directory, NullLogger<OwnerDirectoryService>.Instance);   // ResolveAsync never touches the repository

    [Fact]
    public async Task Resolve_MatchesUpnEmailSamOrDisplayName_WhenExactlyOnePersonFits()
    {
        var service = Service(new FakePeopleDirectory([Jane, Joe, Jim, LabJane], "corp.example.com", "lab.example.com"));
        var (matches, skipped) = await service.ResolveAsync(
            ["JANE.SMITH@corp.example.com", "joe@example.com", "jdoe", "Jane Smith", "J Doe", "jsmith", "Nobody", "CORP\\jsmith", "lab\\jsmith"]);

        Assert.Null(skipped);
        Assert.Equal("S-1-5-21-1-1001", matches["JANE.SMITH@corp.example.com"].ObjectSid);   // UPN, any case
        Assert.Equal("S-1-5-21-1-1002", matches["joe@example.com"].ObjectSid);              // email
        Assert.Equal("S-1-5-21-1-1002", matches["jdoe"].ObjectSid);                         // sAMAccountName
        Assert.Equal("S-1-5-21-1-1001", matches["Jane Smith"].ObjectSid);                   // display name
        Assert.False(matches.ContainsKey("J Doe"));       // two people have that display name
        Assert.False(matches.ContainsKey("jsmith"));      // one in each domain
        Assert.False(matches.ContainsKey("Nobody"));
        Assert.Equal("S-1-5-21-1-1001", matches["CORP\\jsmith"].ObjectSid);                 // NetBIOS-style prefix picks the domain
        Assert.Equal("S-1-5-21-2-1001", matches["lab\\jsmith"].ObjectSid);
    }

    [Fact]
    public async Task Resolve_MatchesNothing_WhenADomainCannotBeRead_OrNoneIsSetUp()
    {
        var failing = new FakePeopleDirectory([Jane, LabJane], "corp.example.com", "lab.example.com") { FailingDomain = "lab.example.com" };
        var (matches, skipped) = await Service(failing).ResolveAsync(["jane.smith@corp.example.com"]);
        Assert.Empty(matches);
        Assert.Contains("lab.example.com", skipped);

        var (none, why) = await Service(new FakePeopleDirectory([Jane])).ResolveAsync(["Jane Smith"]);
        Assert.Empty(none);
        Assert.Contains("Use for integration", why);
    }

    [Theory]
    [InlineData("corp.example.com", "CORP", true)]
    [InlineData("corp.example.com", "corp.example.com", true)]
    [InlineData("corp.example.com", "cor", false)]
    [InlineData("corporate.example.com", "corp", false)]
    public void DomainMatches_TakesTheDnsNameOrItsFirstLabel(string configured, string prefix, bool expected) =>
        Assert.Equal(expected, LdapPeopleDirectory.DomainMatches(configured, prefix));
}
