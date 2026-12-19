using BlueTrack.Api.Data;
using Xunit;

namespace BlueTrack.Api.Tests.Unit;

/// <summary>D-409: tags as typed.</summary>
public class TagNormalizeTests
{
    [Fact]
    public void Normalize_TrimsCollapsesSpaces_DropsBlanksAndRepeats_KeepingOrder()
    {
        var (error, tags) = TagRepository.Normalize([" DC ", null, "web   tier", "", "dc", "ESX"]);
        Assert.Null(error);
        Assert.Equal(["DC", "web tier", "ESX"], tags);
    }

    [Theory]
    [InlineData("a,b", "comma")]
    [InlineData("xxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxx", "50 characters")]
    public void Normalize_RefusesACommaOrOneTooLong(string tag, string expected)
    {
        var (error, tags) = TagRepository.Normalize([tag]);
        Assert.Contains(expected, error);
        Assert.Empty(tags);
    }

    [Fact]
    public void Normalize_RefusesMoreThanTwenty()
    {
        Assert.Null(TagRepository.Normalize(Enumerable.Range(1, 20).Select(i => $"t{i}")).Error);
        Assert.Contains("At most 20", TagRepository.Normalize(Enumerable.Range(1, 21).Select(i => $"t{i}")).Error);
    }
}
