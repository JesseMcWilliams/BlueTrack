using BlueTrack.Migrator;
using Xunit;

namespace BlueTrack.Api.Tests.Unit;

/// <summary>D-433: Database/*.sql runs by script number, so 100 comes after 99, not before 11.</summary>
public class NumberedScriptOrderTests
{
    [Fact]
    public void SortsByTheNumber_NotAsText()
    {
        string[] names = ["100_BlueTrack_Next.sql", "11_BlueTrack_X.sql", "99_BlueTrack_NotificationWebhooks.sql", "01_BlueTrack_Baseline_CoreSchema.sql", "2_BlueTrack_Y.sql"];
        Assert.Equal(
            ["01_BlueTrack_Baseline_CoreSchema.sql", "2_BlueTrack_Y.sql", "11_BlueTrack_X.sql", "99_BlueTrack_NotificationWebhooks.sql", "100_BlueTrack_Next.sql"],
            names.Order(NumberedScriptOrder.Instance));
    }

    [Fact]
    public void TheSameNumber_ThenByName_AndUnnumberedLast()
    {
        string[] names = ["README.sql", "05_BlueTrack_B.sql", "05_BlueTrack_A.sql", "1000_BlueTrack_Z.sql", "x_1.sql"];
        Assert.Equal(["05_BlueTrack_A.sql", "05_BlueTrack_B.sql", "1000_BlueTrack_Z.sql", "README.sql", "x_1.sql"], names.Order(NumberedScriptOrder.Instance));
    }

    [Fact]
    public void TheRealScripts_UpTo99_RunAsBefore_AndTheThreeDigitOnesAfter()
    {
        // Every script up to 99 has two digits, so the new order runs those exactly as the old one did.
        var folder = Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..", "Database");
        var names = Directory.GetFiles(folder, "*.sql").Select(Path.GetFileName).OfType<string>().ToList();
        Assert.True(names.Count >= 100, $"Expected the Database scripts in {folder}");
        var twoDigit = names.Where(n => NumberedScriptOrder.LeadingNumber(n).Number <= 99).ToList();
        Assert.Equal(twoDigit.Order(StringComparer.Ordinal), twoDigit.Order(NumberedScriptOrder.Instance));
        var ordered = names.Order(NumberedScriptOrder.Instance).ToList();
        Assert.Equal(ordered.Count - names.Count(n => NumberedScriptOrder.LeadingNumber(n).Number >= 100), ordered.FindIndex(n => n.StartsWith("100_", StringComparison.Ordinal)));
    }

    [Theory]
    [InlineData("98_BlueTrack_X.sql", true, 98)]
    [InlineData(@"C:\Scripts\100_BlueTrack_X.sql", true, 100)]
    [InlineData("BlueTrack_X.sql", false, 0)]
    [InlineData("_X.sql", false, 0)]
    [InlineData("1a_X.sql", false, 0)]
    public void LeadingNumber(string name, bool numbered, long number) =>
        Assert.Equal((numbered, number), NumberedScriptOrder.LeadingNumber(name));
}
